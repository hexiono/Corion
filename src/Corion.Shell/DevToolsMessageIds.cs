using System.Text.RegularExpressions;
using CefSharp;
using CefSharp.DevTools;

namespace Corion.Shell;

/// <summary>
/// Keeps CefSharp's and CEF's DevTools message numbers level for a tab (27 Nov 2026).
///
/// Every DevTools client of a tab (Shield, the page bridge, script results, the idle purge) shares one CEF
/// session. CefSharp numbers each command from the tab's counter; CEF needs numbers that only go up and gives a
/// command whose number it has already passed the next free one. CefSharp then throws "Generated MessageId A
/// doesn't match returned Message Id S" (note: A is the number CEF used, S the one CefSharp asked for). The
/// command still ran, but its answer is lost, and once CEF is ahead every later command on that tab fails the
/// same way: about 1 launch in 3 left the start page without its shortcuts and its ready check.
///
/// Anything sent with message id 0 (CEF numbers it) moves CEF ahead, so Corion never does that;
/// <see cref="TryHeal"/> catches up after a mismatch by skipping CefSharp's counter past CEF's.
/// </summary>
internal static partial class DevToolsMessageIds
{
    [GeneratedRegex(@"Generated MessageId (\d+) doesn't match returned Message Id (\d+)")]
    private static partial Regex Mismatch();

    internal static bool IsMismatch(Exception error) => error is DevToolsClientException && Mismatch().IsMatch(error.Message);

    /// <summary>
    /// Sends again after a numbering mismatch (the first send ran, only its answer was lost).
    /// Only for commands that are safe to repeat (enable, add binding, read state).
    /// </summary>
    internal static async Task<T> SendAsync<T>(IBrowser? browser, Func<Task<T>> send)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await send().ConfigureAwait(false); }
            catch (Exception error) when (attempt < 3 && TryHeal(browser, error)) { }
        }
    }

    /// <summary>True when <paramref name="error"/> was a numbering mismatch and CefSharp's counter was moved past CEF's.</summary>
    internal static bool TryHeal(IBrowser? browser, Exception error)
    {
        if (browser is null || browser.IsDisposed || error is not DevToolsClientException) return false;
        var match = Mismatch().Match(error.Message);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var used) || !int.TryParse(match.Groups[2].Value, out var asked)) return false;
        var behind = used - asked;
        if (behind is <= 0 or > 4096) return false;
        try
        {
            var host = browser.GetHost();
            for (var i = 0; i < behind; i++) host.GetNextDevToolsMessageId();
            return true;
        }
        catch (Exception) { return false; }
    }
}
