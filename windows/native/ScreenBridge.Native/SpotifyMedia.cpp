#define NOMINMAX
#include <windows.h>
#include <objbase.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Media.h>
#include <winrt/Windows.Media.Control.h>
#include <winrt/Windows.Storage.Streams.h>
#include <algorithm>
#include <atomic>
#include <condition_variable>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

namespace
{
    using namespace winrt::Windows::Media;
    using namespace winrt::Windows::Media::Control;
    using namespace winrt::Windows::Storage::Streams;
    std::mutex gate;
    std::wstring artworkKey;
    std::vector<uint8_t> artworkBytes;

    struct Apartment
    {
        HRESULT result = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        ~Apartment() { if (SUCCEEDED(result)) CoUninitialize(); }
    };

    bool IsSpotify(winrt::hstring const& app)
    {
        std::wstring name(app);
        std::transform(name.begin(), name.end(), name.begin(), towlower);
        return name == L"spotify.exe" || name == L"spotify"
            || name.rfind(L"spotifyab.spotifymusic_", 0) == 0;
    }

    GlobalSystemMediaTransportControlsSession Session()
    {
        // WinRT objects must be released before this call's COM apartment
        // ends, not from DLL static destructors under the loader lock.
        auto manager = GlobalSystemMediaTransportControlsSessionManager::RequestAsync().get();
        auto current = manager.GetCurrentSession();
        if (current && IsSpotify(current.SourceAppUserModelId())) return current;
        for (auto const& session : manager.GetSessions())
            if (IsSpotify(session.SourceAppUserModelId())) return session;
        return nullptr;
    }

    template<size_t Size> void Copy(wchar_t (&into)[Size], winrt::hstring const& value)
    {
        wcsncpy_s(into, value.c_str(), _TRUNCATE);
    }

    // 0 means "no change reporting", which tells the caller to keep reading
    // the session itself. It becomes 1 once the handlers are attached and
    // climbs from there, so a caller that sees the same number twice knows
    // the track, the play state and the controls have not moved.
    std::atomic<unsigned long long> revision{0};
    std::atomic<HRESULT> watchStatus{E_PENDING};
    std::mutex changeGate;
    std::condition_variable changed;
    std::mutex watchGate;
    std::once_flag watchStarted;

    void ReportChange()
    {
        {
            std::lock_guard<std::mutex> lock(changeGate);
            revision.fetch_add(1, std::memory_order_relaxed);
        }
        changed.notify_all();
    }

    struct Watch
    {
        GlobalSystemMediaTransportControlsSessionManager manager{nullptr};
        GlobalSystemMediaTransportControlsSession session{nullptr};
        winrt::event_token media{};
        winrt::event_token playback{};
        winrt::event_token timeline{};

        void Bump() { ReportChange(); }

        // Spotify's session comes and goes with the app, so the handlers are
        // re-attached whenever the manager says the set of sessions changed.
        // Timeline events include seeks made outside ScreenBridge. Between
        // events the caller still advances progress using its local clock.
        void Follow()
        {
            std::lock_guard<std::mutex> lock(watchGate);
            if (session)
            {
                try
                {
                    session.MediaPropertiesChanged(media);
                    session.PlaybackInfoChanged(playback);
                    session.TimelinePropertiesChanged(timeline);
                }
                catch (...) {}
                session = nullptr;
            }
            try
            {
                auto current = manager.GetCurrentSession();
                if (current && IsSpotify(current.SourceAppUserModelId())) session = current;
                else for (auto const& candidate : manager.GetSessions())
                    if (IsSpotify(candidate.SourceAppUserModelId())) { session = candidate; break; }
                if (!session) return;
                media = session.MediaPropertiesChanged([this](auto&&, auto&&) { Bump(); });
                playback = session.PlaybackInfoChanged([this](auto&&, auto&&) { Bump(); });
                timeline = session.TimelinePropertiesChanged([this](auto&&, auto&&) { Bump(); });
            }
            catch (...) { session = nullptr; }
        }
    };

    void StartWatch()
    {
        // Owned by a thread that is never joined and never freed. A WinRT
        // handler must not be revoked from a DLL static destructor under the
        // loader lock, and the host process outlives the watch either way.
        std::thread([]
        {
            Apartment apartment;
            if (FAILED(apartment.result))
            {
                watchStatus.store(apartment.result);
                changed.notify_all();
                return;
            }
            try
            {
                auto watch = new Watch();
                watch->manager = GlobalSystemMediaTransportControlsSessionManager::RequestAsync().get();
                watch->manager.SessionsChanged([watch](auto&&, auto&&) { watch->Bump(); watch->Follow(); });
                watch->manager.CurrentSessionChanged([watch](auto&&, auto&&) { watch->Bump(); watch->Follow(); });
                watch->Follow();
                watchStatus.store(S_OK);
                ReportChange();
            }
            catch (...)
            {
                watchStatus.store(winrt::to_hresult());
                changed.notify_all();
                return;
            }
            // MTA callbacks arrive on pool threads, so there is nothing to
            // pump. The thread only has to stay alive to hold the apartment.
            SleepEx(INFINITE, FALSE);
        }).detach();
    }
}

struct ScreenBridgeSpotifyReading
{
    int Playing;
    int ShuffleKnown;
    int Shuffle;
    int RepeatKnown;
    int RepeatMode; // 0 off, 1 context, 2 track (not WinRT enum values)
    int CanSeek;
    int CanNext;
    int CanPrevious;
    int CanPlay;
    int CanPause;
    int CanShuffle;
    int CanRepeat;
    long long PositionTicks;
    long long DurationTicks;
    wchar_t Title[512];
    wchar_t Artist[512];
    wchar_t ArtworkKey[1100];
    wchar_t Source[256];
};

extern "C" __declspec(dllexport) HRESULT WINAPI ScreenBridgeSpotifyRead(ScreenBridgeSpotifyReading* result)
{
    if (!result) return E_POINTER;
    *result = {};
    Apartment apartment;
    std::lock_guard<std::mutex> lock(gate);
    try
    {
        auto session = Session();
        if (!session) return S_FALSE;
        auto media = session.TryGetMediaPropertiesAsync().get();
        auto info = session.GetPlaybackInfo();
        auto controls = info.Controls();
        auto timeline = session.GetTimelineProperties();
        result->Playing = info.PlaybackStatus() == GlobalSystemMediaTransportControlsSessionPlaybackStatus::Playing;
        if (auto shuffle = info.IsShuffleActive()) { result->ShuffleKnown = 1; result->Shuffle = shuffle.Value(); }
        if (auto repeat = info.AutoRepeatMode())
        {
            result->RepeatKnown = 1;
            result->RepeatMode = repeat.Value() == MediaPlaybackAutoRepeatMode::Track ? 2
                : repeat.Value() == MediaPlaybackAutoRepeatMode::List ? 1 : 0;
        }
        result->CanSeek = controls.IsPlaybackPositionEnabled();
        result->CanNext = controls.IsNextEnabled();
        result->CanPrevious = controls.IsPreviousEnabled();
        result->CanPlay = controls.IsPlayEnabled() || controls.IsPlayPauseToggleEnabled();
        result->CanPause = controls.IsPauseEnabled() || controls.IsPlayPauseToggleEnabled();
        result->CanShuffle = controls.IsShuffleEnabled();
        result->CanRepeat = controls.IsRepeatEnabled();
        auto start = timeline.StartTime().count();
        auto duration = (timeline.EndTime() - timeline.StartTime()).count();
        auto position = timeline.Position().count();
        if (result->Playing)
        {
            auto elapsed = winrt::clock::now() - timeline.LastUpdatedTime();
            if (elapsed.count() > 0 && elapsed < std::chrono::minutes(1)) position += elapsed.count();
        }
        result->DurationTicks = std::max(0LL, duration);
        result->PositionTicks = std::clamp(position - start, 0LL, result->DurationTicks);
        Copy(result->Title, media.Title());
        Copy(result->Artist, media.Artist());
        Copy(result->Source, session.SourceAppUserModelId());
        std::wstring key = std::wstring(media.Title()) + L"\n" + std::wstring(media.Artist())
            + L"\n" + std::wstring(media.AlbumTitle());
        Copy(result->ArtworkKey, winrt::hstring(key));
        if (key != artworkKey) { artworkBytes.clear(); artworkKey = key; }
        if (artworkBytes.empty() && media.Thumbnail())
        {
            try
            {
                auto stream = media.Thumbnail().OpenReadAsync().get();
                if (stream.Size() > 0 && stream.Size() <= 2 * 1024 * 1024)
                {
                    auto size = static_cast<uint32_t>(stream.Size());
                    DataReader reader(stream);
                    if (reader.LoadAsync(size).get() == size)
                    {
                        artworkBytes.resize(size);
                        reader.ReadBytes(artworkBytes);
                    }
                }
            }
            catch (...) { artworkBytes.clear(); }
        }
        return S_OK;
    }
    catch (...) { return winrt::to_hresult(); }
}

extern "C" __declspec(dllexport) HRESULT WINAPI ScreenBridgeSpotifyExecute(int operation, long long argument)
{
    Apartment apartment;
    std::lock_guard<std::mutex> lock(gate);
    try
    {
        auto session = Session();
        if (!session) return S_FALSE;
        bool accepted = false;
        switch (operation)
        {
        case 1: accepted = session.TryPlayAsync().get(); break;
        case 2: accepted = session.TryPauseAsync().get(); break;
        case 3: accepted = session.TrySkipNextAsync().get(); break;
        case 4: accepted = session.TrySkipPreviousAsync().get(); break;
        case 5:
            accepted = session.TryChangePlaybackPositionAsync(session.GetTimelineProperties().StartTime().count() + argument).get();
            break;
        case 6: accepted = session.TryChangeShuffleActiveAsync(argument != 0).get(); break;
        case 7:
            accepted = session.TryChangeAutoRepeatModeAsync(argument == 2 ? MediaPlaybackAutoRepeatMode::Track
                : argument == 1 ? MediaPlaybackAutoRepeatMode::List : MediaPlaybackAutoRepeatMode::None).get();
            break;
        default: return E_INVALIDARG;
        }
        return accepted ? S_OK : S_FALSE;
    }
    catch (...) { return winrt::to_hresult(); }
}

// How many times the Windows media session has reported a change. Reading
// the session costs two WinRT round trips and a COM apartment; this costs an
// atomic load, so a caller can poll it every second and only do the real read
// when the answer moves. 0 means the watch could not be set up.
extern "C" __declspec(dllexport) HRESULT WINAPI ScreenBridgeSpotifyRevision(unsigned long long* value)
{
    if (!value) return E_POINTER;
    std::call_once(watchStarted, StartWatch);
    *value = revision.load(std::memory_order_relaxed);
    HRESULT status = watchStatus.load();
    return status == E_PENDING ? S_FALSE : status;
}

// A bounded event wait, not a Spotify/network poll. Each waiter sees the
// revision, so a burst is coalesced and no change is lost between waits.
extern "C" __declspec(dllexport) HRESULT WINAPI ScreenBridgeSpotifyWaitForChange(
    unsigned long long previous, unsigned long long* value)
{
    if (!value) return E_POINTER;
    std::call_once(watchStarted, StartWatch);
    std::unique_lock<std::mutex> lock(changeGate);
    changed.wait_for(lock, std::chrono::milliseconds(250), [previous]
        { return revision.load(std::memory_order_relaxed) != previous
            || (FAILED(watchStatus.load()) && watchStatus.load() != E_PENDING); });
    *value = revision.load(std::memory_order_relaxed);
    HRESULT status = watchStatus.load();
    return status == E_PENDING ? S_FALSE : status;
}

extern "C" __declspec(dllexport) HRESULT WINAPI ScreenBridgeSpotifyArtwork(const wchar_t* expectedKey, void** bytes, int* length)
{
    if (!expectedKey || !bytes || !length) return E_POINTER;
    *bytes = nullptr;
    *length = 0;
    std::lock_guard<std::mutex> lock(gate);
    try
    {
        if (expectedKey != artworkKey || artworkBytes.empty()) return S_FALSE;
        auto buffer = CoTaskMemAlloc(artworkBytes.size());
        if (!buffer) return E_OUTOFMEMORY;
        memcpy(buffer, artworkBytes.data(), artworkBytes.size());
        *bytes = buffer;
        *length = static_cast<int>(artworkBytes.size());
        return S_OK;
    }
    catch (...) { return winrt::to_hresult(); }
}
