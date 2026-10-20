using Microsoft.Web.WebView2.Wpf;

namespace ScreenBridge.App;

internal sealed record StreamDeckHtmlConnection(bool Started, string EntryPoint, string Error);

internal static class StreamDeckHtmlBootstrap
{
    // Both the background HTML plugin and its inspector use this contract.
    // Some older published packages expose connectSocket, not the newer name.
    internal static string Script(params string[] arguments)
    {
        return "(() => { const modern = typeof window.connectElgatoStreamDeckSocket === 'function'; "
            + "const legacy = typeof window.connectSocket === 'function'; "
            + "const name = modern ? 'connectElgatoStreamDeckSocket' : legacy ? 'connectSocket' : ''; "
            + "if (!name) return { Started: false, EntryPoint: '', Error: 'No supported Stream Deck HTML connection entry point was found.' }; "
            + "try { window[name].apply(window, " + JsonSerializer.Serialize(arguments) + "); "
            + "return { Started: true, EntryPoint: name, Error: '' }; "
            + "} catch (error) { return { Started: false, EntryPoint: name, Error: String(error && error.message || error) }; } })()";
    }

    internal static async Task<string> ConnectAsync(WebView2 browser, params string[] arguments)
    {
        string json = await browser.ExecuteScriptAsync(Script(arguments));
        StreamDeckHtmlConnection? result = JsonSerializer.Deserialize<StreamDeckHtmlConnection>(json);
        if (result is not { Started: true })
            throw new InvalidOperationException(result?.Error ?? "The Stream Deck HTML connection returned no result.");
        return result.EntryPoint;
    }
}
