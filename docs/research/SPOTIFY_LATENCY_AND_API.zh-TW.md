# Spotify：低延遲與低 API 用量的原始碼研究

研究日期：2026-10-11。範圍是 9 個相關專案的播放控制、狀態同步、播放清單、佇列、封面快取與限流路徑，以及 Spotify／Microsoft 官方文件。下列 GitHub 連結固定到此次讀取的 commit，避免日後程式變動讓結論失去依據。

這是研究紀錄與 SB 改造建議，不是完成實作或實機驗收的宣告。此次沒有呼叫使用者的 Spotify API、刷新 token、修改冷卻紀錄或安裝其他播放器。公開專案的程式行為也不等於已在使用者電腦上量過延遲。

## 結論

最有效的省 API 方式，是讓播放狀態由播放器事件送來，雲端只負責本機缺少的資料。進度條每幀更新、Desktop Deck 與 Android 同步，都不應各自查詢 Spotify。

SB 已有 Windows 媒體事件與跨程序 broker，不能把這兩項重新包裝成待新增的功能。接下來的重點是縮減選曲確認查詢、細分快取失效，以及補足 context／queue 的觀測來源。

有一個能力邊界必須先承認：Windows 媒體資訊沒有 Spotify 的播放清單 context 或佇列 item UID；同一首歌換到另一份清單，可能完全沒有可用的歌曲變更通知。只靠這些資訊與低頻 Web API 查詢，無法保證此情境即時更新。這是對 [Windows 媒體屬性](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmediaproperties?view=winrt-26100) 與下述專案實作的推論，不是已量出的平台延遲。

若保留官方 Spotify 桌面程式，又要求 context／queue 的即時同步，Spicetify 類本機橋接值得做能力驗證；它需要修改 Spotify 客戶端、承擔版本相容性成本，必須是使用者明確選擇的方案。不能默默安裝，也不能宣稱已有官方保證。

## 429 的兩種限制

一般 rate limit 以滾動 30 秒視窗計算；Development Mode 的 quota 是另一套限制，端點會分組共用配額。官方未在這些文件公布可供 SB 計算剩餘量的固定數字與重置週期。不能把所有 429 都解釋成「剛才按太快」，也不能自行假設午夜解除。[Rate limits](https://developer.spotify.com/documentation/web-api/concepts/rate-limits)、[Quota modes](https://developer.spotify.com/documentation/web-api/concepts/quota-modes)。

2026 年 7 月起，同一個 developer account 的 Development Mode Client IDs 共用 quota buckets。因此讓每個使用者用自己的 Client ID 可以隔離不同開發者帳號的流量，但同一帳號再建一個 Client ID 不是增加配額的方法。[July 2026 changelog](https://developer.spotify.com/documentation/web-api/references/changes/july-2026)。

收到 `QUOTA_EXCEEDED` 時應保留伺服器的 Retry-After 與診斷資料，停止冷卻期間的雲端探測。SB 自己記錄的 HTTP 次數只能代表 SB 的流量，不能代表同一開發者帳號所有 app 的用量，也不能反推出 Spotify 未公開的 bucket 剩餘額度。

## 逐專案的實作與可採用部分

### 1. Simply Spotify／spotify-streamdeck

讀取 [player.ts](https://github.com/ImNotMikeParker/spotify-streamdeck/blob/ce2120368148bd210edc1fb6743d46d64598b9c5/src/spotify/player.ts)、[local.ts](https://github.com/ImNotMikeParker/spotify-streamdeck/blob/ce2120368148bd210edc1fb6743d46d64598b9c5/src/spotify/local.ts)、[client.ts](https://github.com/ImNotMikeParker/spotify-streamdeck/blob/ce2120368148bd210edc1fb6743d46d64598b9c5/src/spotify/client.ts)。

- 共用一個 PlayerMonitor；Windows 每秒讀視窗標題，標題改變才通知監控器。這是本機檢查，不是每秒 GET Spotify。
- 本機播放的背景校正為 90 秒，暫停為 300 秒；遠端播放則為 10／45 秒。新歌曲的標題通知另排一次查詢，不能只拿 90 秒計算整體用量。
- 進度用取樣位置加本機時間差推算。Seek／音量分別以 250／150 ms 合併操作；封面依 URL 共用記憶體快取，完成後檢查歌曲仍相同才更新。
- 分辨普通 429 與 `QUOTA_EXCEEDED`，後者停止短時間重試。

可採用的是共用監控器、事件觸發、連續控制合併、封面完成時的版本檢查。不能照抄的是每首歌自動查收藏、開清單前後各設定一次 shuffle，以及沒有 Retry-After 時猜下個 UTC 整點。標題監控也沒有解決同歌換 context；90 秒背景校正不是即時保證。

### 2. Spicetify

讀取 [player-events.js](https://github.com/spicetify/cli/blob/8c92e3067de9659caca4c9da7979da3897458e27/src/jsHelper/spicetifyWrapper/player-events.js)、[core.js](https://github.com/spicetify/cli/blob/8c92e3067de9659caca4c9da7979da3897458e27/src/jsHelper/spicetifyWrapper/core.js)、[platform.js](https://github.com/spicetify/cli/blob/8c92e3067de9659caca4c9da7979da3897458e27/src/jsHelper/spicetifyWrapper/platform.js)、[型別定義](https://github.com/spicetify/cli/blob/8c92e3067de9659caca4c9da7979da3897458e27/globals.d.ts)。

播放器底層 `update` 事件先更新完整 state，再依 item URI／isPaused 是否變化派發 songchange／onplaypause。Progress 每 100 ms 由本機時鐘產生，控制呼叫播放器本身。型別包含 context、track UID，以及 Queue 的 queueRevision。

這個順序很重要：只訂閱 songchange，仍會漏掉歌曲不變的 context 變更；橋接應比較完整 state 的 context、session、queue revision，不只是歌曲標題。讀到 queue 欄位不代表「保留原推薦佇列直接跳指定 UID」已經驗證成功，這項需要獨立實測。

另一個容易誤解的地方是 CosmosAsync：實作會把 `api.spotify.com` 請求送往公開 API，也會處理客戶端內部協定。不能將這個 wrapper 當成「所有查詢免配額」的證據。SB 應取既有本機 state，不應改用它偷偷重做大量雲端查詢或擷取客戶端 token。

### 3. WebNowPlaying-Spicetify

讀取 [sockets/index.ts](https://github.com/keifufu/WebNowPlaying-Spicetify/blob/3117f22a1d2a081324527e8efa938d15d3cc03ba/src/sockets/index.ts)、[sockets/socket.ts](https://github.com/keifufu/WebNowPlaying-Spicetify/blob/3117f22a1d2a081324527e8efa938d15d3cc03ba/src/sockets/socket.ts)。

訂閱播放器內部狀態；本機每 250 ms 更新 position／volume，透過 localhost WebSocket 傳給各種 adapter。Socket 逐欄比較上一次值，只送改變的欄位；重連時清掉傳送快取，讓新連線得到完整狀態。播放、Seek、Repeat、Shuffle 都呼叫 Spicetify.Player。

可採用的是本機推送、差異傳送、重連快照。但這份橋接 payload 沒有完整 context／queue，不能直接拿來宣稱解決 Tracks。它還會查 LibraryAPI.contains，這是另一條服務呼叫，不能把整個 extension 的網路用量當成零。

### 4. Macro Deck Spicetify Bridge

讀取 [extension](https://github.com/NiyahVE/MDBridgeSpicetify/blob/2e3d4f2127c30fde364b08f93f525b20943c3589/spicetify-extension/macrodeck-bridge.js)、[WebSocket server](https://github.com/NiyahVE/MDBridgeSpicetify/blob/2e3d4f2127c30fde364b08f93f525b20943c3589/Bridge/SpiceWebSocketServer.cs)、[PlayerStateUpdate](https://github.com/NiyahVE/MDBridgeSpicetify/blob/2e3d4f2127c30fde364b08f93f525b20943c3589/Models/PlayerStateUpdate.cs)。

歌曲／播放事件即時傳完整 state；progress 限制為每秒一次，另每 2 秒讀本機 state 補音量、shuffle 等變更。部分命令後 300 ms 再送本機快照，沒有因此 GET `/me/player`。這證明快速確認不一定需要公開 API。

但它也沒有傳 context 或完整 queue；playUri 不能直接推論成保留既有推薦佇列的選曲。伺服器只綁 loopback，已讀的連線處理沒有驗證握手憑證或 Origin。SB 若採用這種架構，需自行補配對、連線身分、訊息大小上限與命令驗證，不能照抄開放端口的做法。

### 5. spotify-player

讀取 [事件處理](https://github.com/aome510/spotify-player/blob/7dc9d17a7bf5671eb6129fdf9127729f659637fc/spotify_player/src/client/handlers.rs)、[streaming](https://github.com/aome510/spotify-player/blob/7dc9d17a7bf5671eb6129fdf9127729f659637fc/spotify_player/src/streaming.rs)、[client](https://github.com/aome510/spotify-player/blob/7dc9d17a7bf5671eb6129fdf9127729f659637fc/spotify_player/src/client/mod.rs)、[middleware](https://github.com/aome510/spotify-player/blob/7dc9d17a7bf5671eb6129fdf9127729f659637fc/spotify_player/src/client/middleware.rs)、[Web API client](https://github.com/aome510/spotify-player/blob/7dc9d17a7bf5671eb6129fdf9127729f659637fc/spotify_player/src/client/spotify.rs)，以及 state/player.rs、state/data.rs 的相關路徑。

- 相同 GET 共享進行中的工作與 1 秒內完成結果，query 參數正規化後才比較；全域保留最晚 Retry-After。
- 分開本機 buffered playback 與雲端讀回的 state，用單調時鐘推算進度。
- Queue／context 只在需要、快取不符時刷新，對相同目標另有節流；部分資料與封面可以寫入檔案快取。

有兩項不適合照抄：第一，`update_playback_non_blocking` 等 1 秒 GET 一次，再等 2 秒又 GET 一次；有事件不代表沒有確認風暴。第二，這個版本的 WebApiClient 可在 4xx 後切 ncspot client 重試。SB 應遵守只用使用者自己的 Client ID，不採用別人的 client 作為限流替代路徑。

### 6. librespot

讀取 [spirc.rs](https://github.com/librespot-org/librespot/blob/4a005903e078d512456fb008aaa9ba6246881bd9/connect/src/spirc.rs)、[dealer](https://github.com/librespot-org/librespot/blob/4a005903e078d512456fb008aaa9ba6246881bd9/core/src/dealer/mod.rs)、connect/src/state/tracks.rs 的佇列路徑與 [README](https://github.com/librespot-org/librespot/blob/4a005903e078d512456fb008aaa9ba6246881bd9/README.md)。

用 Dealer 長連線接收 Connect cluster、音量、清單與 session 的更新；命令接收與狀態更新是兩件事。帶指定 track URI 的 next 處理可以在自己的記憶體佇列移動後載入一次，並非向公開 API 連發可聽見的下一首命令。

它是 Spotify Connect 接收器，實際擁有自己的播放狀態，且專案要求 Premium。這與監控官方 Spotify 桌面程式不是同一種產品。不能為了節省 GET 就無聲無息把 SB 換成另一個播放器；內部協定也不是 Spotify 對第三方公開的穩定契約。

### 7. ncspot

讀取 [spotify_worker.rs](https://github.com/hrkfdn/ncspot/blob/cec0f536d1d38f2f2d38633b10e3cb7d65a5f9f5/src/spotify_worker.rs)、[queue.rs](https://github.com/hrkfdn/ncspot/blob/cec0f536d1d38f2f2d38633b10e3cb7d65a5f9f5/src/queue.rs)、[spotify_api.rs](https://github.com/hrkfdn/ncspot/blob/cec0f536d1d38f2f2d38633b10e3cb7d65a5f9f5/src/spotify_api.rs) 與 src/events.rs。

播放控制與事件來自 librespot；400 ms 的 UI tick 是本機重繪。直接選曲呼叫自己的 `load(track, true, 0)` 一次，清單、收藏等另用 Web API。它能直接選自己的佇列，不能證明 SB 可以透過公開 API 跳到官方桌面程式的既有推薦項目。

其一般 429 包裝會等 Retry-After 再重試，沒有 SB 需要的完整 bucket／quota 分類與跨程序持久冷卻策略，不適合作為限流架構直接複製。

### 8. spotify-qt

讀取 [mainwindow.cpp](https://github.com/kraxarn/spotify-qt/blob/c20be07e14e663bab4d0d402ca5c8bb9dd4ca0f6/src/mainwindow.cpp)、[maintoolbar.cpp](https://github.com/kraxarn/spotify-qt/blob/c20be07e14e663bab4d0d402ca5c8bb9dd4ca0f6/src/view/maintoolbar.cpp)、[tracks.cpp](https://github.com/kraxarn/spotify-qt/blob/c20be07e14e663bab4d0d402ca5c8bb9dd4ca0f6/src/list/tracks.cpp)、[JSON cache](https://github.com/kraxarn/spotify-qt/blob/c20be07e14e663bab4d0d402ca5c8bb9dd4ca0f6/lib/src/cache/jsoncache.cpp)、[player API](https://github.com/kraxarn/spotify-qt/blob/c20be07e14e663bab4d0d402ca5c8bb9dd4ca0f6/lib/src/spotifyapi/player.cpp)，以及 lib/src/spotify/api.cpp、src/util/image.cpp。

每秒讓進度前進，但只在設定的校正週期或預測歌尾時讀雲端。清單與封面落磁碟；打開清單先顯示快取，再讀 metadata 比較 snapshot／曲目總數，沒有變化就不重抓所有頁。Seek 在 sliderReleased 才送。

清單選曲使用 context_uri＋offset，一次 PUT；任意 URI 清單則另有 uris 陣列播放路徑。後者是在指定新的播放內容，不能當成保留 Spotify 推薦 context 的方法。Snapshot 比較仍需要 metadata 查詢，並非每次驗證都零 API。

### 9. Home Assistant 的 Spotify integration

讀取 [coordinator.py](https://github.com/home-assistant/core/blob/c1a000e4f3ae647042a7a71eb56698524c7ec1a5/homeassistant/components/spotify/coordinator.py)、[media_player.py](https://github.com/home-assistant/core/blob/c1a000e4f3ae647042a7a71eb56698524c7ec1a5/homeassistant/components/spotify/media_player.py)。此處只研究 Spotify，不涉及 SB Smart Home 的修改。

播放狀態共用 30 秒 coordinator，裝置另用 5 分鐘 coordinator；清單 metadata 在 context 改變時讀取。接近歌尾時調整下一次取樣時機；控制後等 1 秒再 refresh。清單 metadata 的 403／404 不應拖垮核心播放狀態。

可採用資料生命週期分離與共用查詢，不能把 30 秒輪詢或操作後固定等待當成 SB 的最低延遲解答。

## 公開 API 能做什麼，不能從哪裡推論

一般 playlist／album 的選曲可用 context_uri＋offset；若省略 device_id，會作用於目前的 active device，未必是使用者這台 PC。SB 要固定本機播放目標，不能照抄「取第一個 computer」或「取目前 active device」的選擇。[Start/Resume Playback](https://developer.spotify.com/documentation/web-api/reference/start-a-users-playback)。

公開 Queue API 回傳歌曲／episode 資料；此次核對的 Player API 沒有「指定既有 queue item UID 直接跳轉」命令。以 uris 重建播放內容，或連續 Next 跳過前面的歌，都不是使用者要求的保留原推薦佇列直接選曲。[Get Queue](https://developer.spotify.com/documentation/web-api/reference/get-queue)。

官方 Web Playback SDK 的 player_state_changed 是 SDK 自己建立的 Connect player 的事件，且通知頻率不保證固定；它不是官方桌面程式所有狀態的 webhook。採用 SDK 會改變播放擁有者，不能當成只加一個 listener。[Web Playback SDK reference](https://developer.spotify.com/documentation/web-playback-sdk/reference)。

「零公開 Web API 查詢」也不代表 Spotify 沒有網路流量。客戶端本身、內部 RPC、串流和封面下載仍會通訊，統計要分開。

## 對照 SB 目前程式的缺口

本節是對目前工作樹的靜態檢查，沒有在冷卻中執行 Spotify 功能。

| 路徑 | 目前行為 | 應修正的重點 |
| --- | --- | --- |
| SpotifyLocalObservation.cs、SpotifyMedia.cpp | 共用 Windows 媒體變更通知 | 保留；無須換成標題輪詢。仍要驗證 Spotify 實際回報與命令成功，不把 capability flag 當實測 |
| SpotifyBroker.cs | App／Host 透過命名管線共用後端 | 保留；測量多視窗／多手機是否確實只形成一份雲端查詢 |
| SpotifyClient.cs | 本機 metadata 最大年齡 2 分鐘，非本機背景為 30 秒 | 歌曲事件可提前更新，但無法據此保證同歌換 context 即時 |
| SpotifyTrackSelection.cs | 每次確認都無快取 GET me/player，約每 250 ms 重查，最多等 3 秒 | 優先用播放器事件確認；公開 API 補確認必須設固定讀取預算，不能只限制總等待時間 |
| SpotifyReadCache.cs | maxAge 為零直接 fetch，不合併進行中的同一查詢 | 「不接受舊結果」與「不共用正在查的結果」要分開；強制刷新仍可合併同一世代的查詢 |
| SpotifyLocalMedia.cs、SpotifyClient.cs | 換歌／多種成功命令使整個 ApiReads generation 失效 | 依資源失效；播放位置變動不應使裝置、已快取清單和收藏全部失效 |
| SpotifyTrackList.cs | TrackLists 以 ApiBase＋button ID 保存；底層 URL 快取會部分共用 | 改成帳號＋context＋snapshot＋分頁共用資料，button 只保留視圖。不能說現在每個按鈕一定重抓，但結構仍不利共用 |
| ArtworkReads、CoverReads、TrackLists | 記憶體快取 | 加入有大小／期限／帳號隔離的磁碟快取；換頁與重啟不應反覆下載相同內容 |
| SpotifyCapabilities.cs | 已明列 context-only realtime 與推薦佇列直接選曲未支援 | 接到 UI 與驗收，讓未知／受限有別於 OFF，而非只留內部報告 |

選曲的查詢鏈目前包括：讀 player、確認清單該位置、準備本機播放目標、送 play、反覆確認、重讀 Tracks。需要整條鏈計數，不能只說一次 PUT 就等於選曲只花一次 API。裝置已知且有效、token 未過期、不計封面與其他同時工作的條件下，這條成功鏈為 `4 + K` 次 Web API，其中 K 是確認 GET 次數；第一次即確認是 5 次，接近整個等待窗才確認則可能到十幾次。這是由程式推導，並非此次實測數字；HTTP 往返時間會減少輪數。

另外，選曲期間同時持有 PlaybackGate 與 TrackListGate，直到確認完成。這對避免操作交錯有用，但不能讓整個 UI 的更新都等雲端確認；待確認命令與已確認 snapshot 需要分開表示。

## 建議的狀態與查詢分工

採用一個權威狀態來源，共用命令與取樣；Editor 預覽、Desktop Deck、Android 都訂閱同一版狀態。按鈕只送 intent，不自行翻轉 ON／OFF。

- Snapshot 至少區分 player session、revision、track、context、repeat 的三態、shuffle、時間基準、source、觀測時間及 confirmed／pending／stale／unknown。
- 同歌換 context、queue 改動、收藏改動分開失效。播放清單按鈕是否 ON 由 context 決定，不能用「這首歌也在清單裡」推算。
- 進度用單調時鐘本機推算；Seek 拖動時 UI 先顯示游標，命令與確認另處理，舊 snapshot 不得把游標拉回零。
- 新封面下載完成時檢查 track／revision；限流或暫時空狀態保留同一歌曲的最後已知圖，不得把上一首封面誤套到下一首。
- 以帳號、資源、參數與世代合併進行中的 GET，包含強制刷新。完整 access token 不應成為磁碟快取鍵、日誌或診斷輸出。
- 寫入以使用者意圖處理：Seek／音量合併到最新值，連續換歌不得把尚未確認的非冪等命令自動重送。收到 HTTP 成功只代表接受命令，不等於所有狀態已確認。
- 查詢排程優先處理使用者操作所缺的資料，延後不可見的 metadata；冷卻結束只讓一個受控工作恢復，重新檢查當下需求，不把累積的全部 GET 一起放行。

### 可選路線的取捨

| 路線 | 播放／進度 | 同歌換清單、queue 更新 | 整合代價 |
| --- | --- | --- | --- |
| 官方桌面程式＋Windows 媒體事件 | 本機事件與控制，能力受實際播放器回報限制 | 缺少完整本機訊號，仍需雲端校正，無法同時承諾極少 GET 與嚴格即時 | 最適合維持目前預設體驗 |
| 明確選用的 Spicetify 本機 bridge | 本機推送；現有 WNP／Macro Deck 已證明基本路徑 | 需擴充完整 state、context、queueRevision／UID，直接跳項另驗證 | 修改 Spotify、版本相容性與安全配對 |
| SDK／librespot 自己做 player | 擁有播放器事件，可避免輪詢自身狀態 | 可管理自己的 queue，但不等於保留官方桌面推薦佇列 | 播放擁有者改變，產品範圍擴大 |

本次建議：先完成預設路線可確定的省 API 重構；針對真正缺少的 context／queue 訊號，用獨立 PoC 驗證 bridge，不將猜測加入正式流程。若不同意改 Spotify 客戶端，就保留明確的能力限制，不能拿加長 TTL 假裝完成即時同步。

## 呼叫量如何計算

下面是設計預算，不是目前 SB 的實測結果，也不是 Spotify 核准的安全額度。數字只計 `api.spotify.com` 的 HTTP 請求；OAuth、圖片下載、內部協定與本機操作分開統計。

| 操作／資料 | 可達的公開 Web API 成本 | 條件與例外 |
| --- | --- | --- |
| 進度重繪、Desktop／Android 分送狀態 | 0 | 本機時間基準、共用 broker，不在 render／按鈕內查 API |
| 播放／暫停、上下首、Seek、Repeat、Shuffle | 0 | 本機 provider 確實支援且成功；改走雲端時每次命令至少 1 次寫入，缺資料另計 |
| Windows Spotify 音訊 session 音量 | 0 | 這是 Windows mixer level，不等同 Spotify Connect device volume，不應混為同一狀態 |
| 雲端 Seek 拖曳 | 一次完成拖曳 1 次寫入 | 只送 release；若要拖動中也生效，採 leading＋trailing 節流，成本會較高但不應每個 pointer move 都送 |
| 原清單中直接選曲 | 已知有效 target／context 時，1 次寫入＋0～1 次補讀的目標 | 先用 native／bridge 事件確認；若資料過期、權限或目標未知，額外讀取要記帳。不能犧牲清單版本安全檢查 |
| 清單切換到已有有效快取的資料 | 0 次清單頁查詢 | 是否已真的開始該 context 需狀態來源確認，不把點擊意圖當真值 |
| 第一次取得未快取清單 | 每個要求的分頁 1 次 | 現有 SB page size 50；需要 N 筆的頁成本為 ceil(N/50)，context／metadata 補讀另計 |
| Snapshot 未變的清單驗證 | 通常 1 次 metadata，0 次整份頁重抓 | Snapshot 不是免費事件；只在可見且需要時驗證 |
| 收藏狀態 | 本機來源／有效快取為 0，缺資料時查 1 次或批次 | 沒有收藏元件時不查；可見多首的未知狀態批次處理 |
| 裝置發現 | 有效已知目標為 0，新目標需查詢 | 不跟隨進度或每個按鈕讀一次；目標失效後受控重查 |
| 封面 | 快取命中 0 次下載 | 圖片 URL 的下載另記，不與 player GET 混算；先用 Windows 提供的 thumbnail |
| 推薦佇列直接選項 | 目前沒有已驗證的公開 API 解法 | 不連續 Next、不用 uris 偷換 context；bridge 的既有 UID 選取須實測後才承諾 |

固定輪詢單一端點的背景成本是 `3600 / P` 次／小時，P 為秒。以下都還沒加使用者操作、換歌事件、清單分頁或重試：

| P | 每小時 GET |
| --- | ---: |
| 1 秒 | 3600 |
| 2 秒 | 1800 |
| 5 秒 | 720 |
| 30 秒 | 120 |
| 90 秒 | 40 |
| 120 秒 | 30 |

若只有定期取樣、外部變更時刻與取樣相位獨立且均勻，偵測等待平均約 P/2，最差接近 P，另加網路與渲染時間。把週期從 2 秒延長到 120 秒雖省 GET，卻不符合即時更新要求；有完整變更事件才可以一起減少延遲與查詢。

總量應計 `背景校正＋事件補讀＋命令寫入＋確認讀取＋清單／收藏／裝置缺頁＋重試`，並記快取命中與合併成功數。同一桌面開 10 個按鈕、兩台 Android，不應使同一資源的 GET 乘上顯示端數量。

## 實作後的驗收方法

冷卻中只做離線程式驗證。真實 API 恢復後，再用單一受控測試時段驗證，不用「一直 Scan」測可用性。

1. 每個動作記錄 click、命令送出、provider 回報、broker publish、Desktop／Android render 的時間；分別統計控制延遲、已確認狀態延遲的 P50／P95／最大值，不能把 UI 立即翻色當成播放成功。
2. 記錄每個 HTTP method／endpoint／觸發原因／合併數。用相同操作腳本比較修改前後，不能只比較背景 polling interval。
3. 測官方 Spotify 外部切清單、同一首歌換 context、未設按鈕的清單、推薦佇列追加／變更、Repeat OFF→ALL→ONE、Pause／Seek 與快速操作交錯。
4. 同時開 Editor、Desktop Deck、多個 Host／Android；確認一份後端、相同 revision、相同 repeat/context，沒有各端自己的 ON／OFF 推算。
5. 冷啟動、重新連線、403／404、普通 429、QUOTA_EXCEEDED、慢回應亂序都要測；限制期間保留適當快取，未知不可顯示成 OFF。
6. 對 bridge 先驗證同歌 context、queue revision、重複 URI 的 UID、直接跳推薦項後原佇列是否完整；失敗就維持不支援，不能加入連續跳歌或重建佇列的替代行為。

這份研究支持「本機事件／推送＋共用狀態＋按需資料＋固定確認預算」的方向。它沒有提供能繞過配額的祕方，也沒有證明目前 SB 已達到最低延遲；後者需要以上逐階段時間戳與真實操作結果。

## 2026-10-11 整合紀錄

現有 Broker 保留為共用入口。`SpotifyReadCache` 的強制讀取也會合併同時進行的要求；個別讀取取消不會取消其他訂閱者，新 generation 也不必等待舊查詢結束。播放操作只讓 player／queue 等受影響的資源失效，收藏操作另外處理 library。

Tracks 改為按帳號和 context 共用內容及分頁，按鈕只保留自己的資料綁定。清單與封面加入帳號隔離的磁碟快取，上限 256 個檔案、64 MiB、單檔 8 MiB；不寫入 access token、refresh token 或播放狀態。重新授權建立的 cache namespace 會跟著 token refresh 保留。

選曲確認由本機事件喚醒，雲端確認最多 3 次；這是確認階段的上限，不包含事前 context／歌曲位置驗證、裝置查詢、命令寫入或後續讀取。它不是「每次選曲只需 1 次 API」的宣稱。暫時讀不到 player 時保留舊資料並標為 stale／unknown，不能把它當成播放、Repeat 或 Shuffle 已關閉。

離線檢查與實測必須分開看。[驗證報告](../../artifacts/spotify/integration-verified.json) 記錄假 Spotify 服務的要求次數與假本機事件延遲；跨程序 named pipe 測試受此執行環境的權限限制，沒有算通過。Android 的狀態排序、清單手勢及資產快取單元測試另由 Gradle 執行。

[Spicetify 唯讀原型](../../experiments/spotify-bridge/README.md) 已用假播放器檢查同歌換 context、queue revision、重複 URI 的 UID 及狀態排序。原型尚未接入正式流程，也未在真實 Spotify 驗證；推薦佇列直接選曲仍未支援。
