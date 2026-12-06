using System.Dynamic;
using System.Text.Json;
using CefSharp;
using CefSharp.DevTools.Runtime;

namespace Corion.Shell;

/// <summary>
/// Page processes without .NET (27 Nov 2026).
///
/// CefSharp's page-process side is a .NET program; every Chromium page process Corion opened booted the .NET
/// runtime only to carry two things: <c>CefSharp.PostMessage</c> from Corion's pages, and the results of
/// <c>EvaluateScriptAsync</c>. Measured 26 Nov: ~30 MB owned per page process (Reddit page 123 -> 91 MB,
/// its reCAPTCHA frame 71 -> 41 MB when native).
///
/// With this on, page processes start natively (native\helper\corion_helper.c) and both jobs move to the
/// browser side over DevTools, which Corion already uses for Shield:
///   - PostMessage: the pages' <c>CefSharp.PostMessage</c> shim calls a DevTools binding (<see cref="PageScriptBridge"/>);
///     the browser side checks which frame really sent it, as before.
///   - Script results: <see cref="CorionEvaluateAsync"/> uses DevTools Runtime.evaluate on the main frame.
///
///   CORION_NATIVE_RENDERER=0   page processes load CefSharp's .NET side again (old behaviour)
/// </summary>
internal static class NativeRenderer
{
    internal static readonly bool Enabled = Environment.GetEnvironmentVariable("CORION_NATIVE_RENDERER") != "0";

    /// <summary>Tells CorionHelper.exe (inherited environment) to start page processes without .NET.</summary>
    internal static void ConfigureHelper()
    {
        if (Enabled) Environment.SetEnvironmentVariable("CORION_HELPER_RENDERER", "native");
    }

    internal sealed record ScriptResponse(bool Success, string? Message, object? Result);

    /// <summary>Same contract as CefSharp's EvaluateScriptAsync (main frame, result as .NET values).</summary>
    internal static async Task<ScriptResponse> CorionEvaluateAsync(this IWebBrowser browser, string script, TimeSpan? timeout = null)
    {
        if (!Enabled)
        {
            var response = await browser.EvaluateScriptAsync(script, timeout);
            return new(response.Success, response.Message, response.Result);
        }
        if (browser.IsDisposed || !browser.IsBrowserInitialized) return new(false, "Browser not ready", null);
        return await EvaluateOverDevToolsAsync(browser.GetBrowser(), script, awaitPromise: false, timeout);
    }

    /// <summary>Same contract as CefSharp's EvaluateScriptAsPromiseAsync (script is a function body that returns).</summary>
    internal static async Task<ScriptResponse> CorionEvaluatePromiseAsync(this IWebBrowser browser, string script, TimeSpan? timeout = null)
    {
        if (!Enabled)
        {
            var response = await browser.EvaluateScriptAsPromiseAsync(script, timeout);
            return new(response.Success, response.Message, response.Result);
        }
        if (browser.IsDisposed || !browser.IsBrowserInitialized) return new(false, "Browser not ready", null);
        return await EvaluateOverDevToolsAsync(browser.GetBrowser(), "(async function () {\n" + script + "\n})()", awaitPromise: true, timeout);
    }

    /// <summary>The same for a core browser (IBrowser), as used by the annotation resolver.</summary>
    internal static async Task<ScriptResponse> CorionEvaluatePromiseAsync(this IBrowser browser, string script, TimeSpan? timeout = null)
    {
        if (!Enabled)
        {
            var response = await browser.EvaluateScriptAsPromiseAsync(script, timeout);
            return new(response.Success, response.Message, response.Result);
        }
        return await EvaluateOverDevToolsAsync(browser, "(async function () {\n" + script + "\n})()", awaitPromise: true, timeout);
    }

    /// <summary>CefSharp's CanExecuteJavascriptInMainFrame comes from its .NET page-process side; without it, a live main frame is enough.</summary>
    internal static bool CorionCanRunScripts(this IWebBrowser browser)
    {
        if (!Enabled) return browser.CanExecuteJavascriptInMainFrame;
        try
        {
            if (browser.IsDisposed || !browser.IsBrowserInitialized) return false;
            var main = browser.BrowserCore?.MainFrame;
            return main is { IsValid: true };
        }
        catch (ObjectDisposedException) { return false; }
    }

    private static async Task<ScriptResponse> EvaluateOverDevToolsAsync(IBrowser? browser, string expression, bool awaitPromise, TimeSpan? timeout)
    {
        try
        {
            if (browser is null || browser.IsDisposed) return new(false, "Browser not ready", null);
            using var client = browser.GetDevToolsClient();
            var call = client.Runtime.EvaluateAsync(expression, returnByValue: true, awaitPromise: awaitPromise, userGesture: false);
            var result = timeout is { } limit ? await call.WaitObservedAsync(limit) : await call;
            if (result.ExceptionDetails is { } failure)
                return new(false, failure.Exception?.Description ?? failure.Text, null);
            return new(true, null, ToNet(result.Result));
        }
        catch (Exception error) when (error is TimeoutException or TaskCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            return new(false, error.Message, null);
        }
        catch (CefSharp.DevTools.DevToolsClientException error)
        {
            // The script ran but its result was lost; level the numbering so the caller's next try works.
            // Not retried here: the script may have changed the page.
            DevToolsMessageIds.TryHeal(browser, error);
            return new(false, error.Message, null);
        }
    }

    private static object? ToNet(RemoteObject? value)
    {
        if (value is null || value.Value is null) return null;
        return value.Value is JsonElement element ? ToNet(element) : value.Value;
    }

    /// <summary>JSON from the page in CefSharp's shapes: objects as ExpandoObject, arrays as List, whole numbers as int.</summary>
    internal static object? ToNet(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                IDictionary<string, object?> map = new ExpandoObject();
                foreach (var property in element.EnumerateObject()) map[property.Name] = ToNet(property.Value);
                return map;
            case JsonValueKind.Array:
                var list = new List<object?>();
                foreach (var item in element.EnumerateArray()) list.Add(ToNet(item));
                return list;
            case JsonValueKind.String: return element.GetString();
            case JsonValueKind.Number:
                if (element.TryGetInt32(out var whole)) return whole;
                return element.GetDouble();
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            default: return null;
        }
    }
}
