using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

// Payment cards: Settings → Payments, the key icon's "Pay with a saved card", and the offer after a purchase.
public partial class MainWindow
{
    private static CardVault? cardVault;
    private static CardVault Cards => cardVault ??= new CardVault(ProfilePaths.FilePath("cards.bin"));
    private bool cardWindowOpen;
    private DateTime lastCardOffer;
    private static readonly HashSet<string> cardOffersSeen = new(StringComparer.Ordinal);
    // Payment services that show the card fields in a frame of their own on the shop's page.
    private static readonly string[] paymentFrames = ["stripe.com", "adyen.com", "braintreegateway.com", "paypal.com", "checkout.com", "squareup.com", "squarecdn.com", "worldpay.com", "mollie.com", "klarna.com", "shopifycs.com"];

    /// <summary>What Settings shows. Never a number, a name or a date.</summary>
    private static object CardsForSettings()
    {
        try { var (cards, code, ways) = Cards.Look(); return new { exists = Cards.Exists, cards, code, ways = ways.Select(way => new { way.Id, way.Kind, way.Title, added = way.Added.ToString("d") }).ToArray(), problem = "" }; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or System.Security.Cryptography.CryptographicException)
        { return new { exists = true, cards = 0, code = false, ways = Array.Empty<object>(), problem = "The vault can't be read on this Windows account." }; }
    }

    private async Task<string> ApplyCardAction(string action, string? key)
    {
        if (cardWindowOpen) return "Finish the other window first.";
        cardWindowOpen = true;
        try
        {
            switch (action)
            {
                case "open":
                {
                    var open = OpenCards("Type or show your way in to see your cards.");
                    if (open is null) return "Still locked.";
                    new CardVaultWindow(this, open).ShowDialog(); return "Locked.";
                }
                case "way.add":
                {
                    if (!Cards.Exists) { using var made = VaultSetupWindow.Create(this, Cards); return made is null ? "No vault was made." : "The vault is ready."; }
                    using var open = OpenCards("Open the vault to add another way in.");
                    return open is null ? "Still locked." : VaultSetupWindow.Add(this, Cards, open) ? "Saved." : "Nothing was changed.";
                }
                case "way.remove":
                {
                    using var open = OpenCards("Open the vault to take a way in off.");
                    if (open is null) return "Still locked.";
                    var kind = Cards.Look().Ways.FirstOrDefault(way => way.Id == key)?.Kind;
                    open.RemoveWay(key ?? ""); if (kind == CardVault.Hello && !Cards.Look().Ways.Any(way => way.Kind == CardVault.Hello)) await HelloKey.ForgetAsync();
                    return "Taken off.";
                }
                case "code.remove":
                {
                    using var open = OpenCards("Open the vault to turn the authenticator off.");
                    if (open is null) return "Still locked.";
                    open.SetAuthenticator(null, 0); return "The authenticator is off.";
                }
                case "destroy":
                    if (CorionMessageBox.Show(this, "Delete the vault and every card in it?\n\nThis can't be undone. Nobody can bring the cards back.", "Payment cards", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return "Nothing was deleted.";
                    Cards.Destroy(); await HelloKey.ForgetAsync(); return "The vault is gone.";
                default: throw new ArgumentException("Unknown card action.");
            }
        }
        finally { cardWindowOpen = false; }
    }

    /// <summary>Asks for a way in; makes the vault first if there is none.</summary>
    private OpenVault? OpenCards(string why) => Cards.Exists ? VaultUnlockWindow.Open(this, Cards, why) : VaultSetupWindow.Create(this, Cards);

    private bool CanUseCards(BrowserTab tab, ChromiumWebBrowser browser) => !closed && !clearingBrowsingData && !tab.IsPrivate && !tab.IsBurning && tab.BurnError is null && IsCurrentBrowser(tab, browser) && CardOrigin(browser.Address) is not null;

    private static string? CardOrigin(string? address)
    {
#if DEBUG
        if (testRendering && address?.StartsWith(TestHost, StringComparison.Ordinal) == true) return TestHost.TrimEnd('/');
#endif
        return LoginVault.Origin(address);
    }

    private void InstallCardObserver(BrowserTab tab, ChromiumWebBrowser browser, string loadedAddress)
    {
        if (!settings.Current.AskToSaveCards || !CanUseCards(tab, browser) || CardOrigin(browser.Address) != CardOrigin(loadedAddress) || !browser.CorionCanRunScripts()) return;
        browser.ExecuteScriptAsync(CardPageScripts.Observe);
    }

    private void ReceiveCardSubmission(BrowserTab tab, ChromiumWebBrowser browser, string frameAddress, IDictionary<string, object> message)
    {
        if (tab.IsPrivate || !settings.Current.AskToSaveCards || CardOrigin(frameAddress) is not { } origin) return;
        string Text(string key, int longest) => message.TryGetValue(key, out var value) && value is string text && text.Length <= longest ? text : "";
        var number = CardNumbers.Digits(Text("number", 40)); if (!CardNumbers.IsValid(number)) return;
        var name = Text("name", 80).Trim(); int.TryParse(Text("month", 2), out var month); int.TryParse(Text("year", 4), out var year); if (year is > 0 and < 100) year += 2000;
        var now = DateTime.Now; if (month is < 1 or > 12 || year < now.Year || year > now.Year + 30) { month = 0; year = 0; }
        QueueUi(() =>
        {
            if (!CanUseCards(tab, browser) || activeTab != tab || cardWindowOpen || CardOrigin(browser.Address) != origin || NeverOffers().Contains(origin) || DateTime.UtcNow - lastCardOffer < TimeSpan.FromSeconds(20)) return;
            // The same card is offered once while Corion is open; only a hash of it is remembered.
            var seen = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(cardSalt + number)));
            if (!cardOffersSeen.Add(seen)) return;
            lastCardOffer = DateTime.UtcNow; CloseAllPopups(); cardWindowOpen = true;
            try { OfferCard(new SavedCard("", "", name, number, month, year), origin); } finally { cardWindowOpen = false; }
        });
    }
#if DEBUG
    private SavedCard? testOffer;
#endif
    private static readonly string cardSalt = Guid.NewGuid().ToString("N");

    private void OfferCard(SavedCard card, string origin)
    {
#if DEBUG
        if (testRendering) { testOffer = card; return; }
#endif
        var site = new Uri(origin).Host;
        var offer = new CardOfferWindow(this, card, site);
        if (offer.ShowDialog() != true) { if (offer.Never) KeepNever(origin); return; }
        using var open = OpenCards("Open the vault to keep this card.");
        if (open is null) return;
        if (open.Cards.Any(kept => kept.Number == card.Number && kept.Month == card.Month && kept.Year == card.Year)) { ShowPlayerNotice("Payment cards", "This card is in your vault already."); return; }
        var edit = new CardEditWindow(this, card, "Keep this card");
        if (edit.ShowDialog() != true || edit.Result is not { } made) return;
        try { open.Put(made); ShowPlayerNotice("Payment cards", "Kept, encrypted."); } catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { ShowPlayerNotice("Payment cards", error.Message); }
    }

    private static string NeverFile => ProfilePaths.FilePath("cards-never.json");
    private static string[] NeverOffers() { try { return File.Exists(NeverFile) ? JsonSerializer.Deserialize<string[]>(File.ReadAllText(NeverFile)) ?? [] : []; } catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return []; } }
    private static void KeepNever(string origin) { try { File.WriteAllText(NeverFile, JsonSerializer.Serialize(NeverOffers().Append(origin).Distinct().TakeLast(200).ToArray())); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } }

    /// <summary>The key icon's row. Fills only after the vault was opened for it.</summary>
    private async void PayWithCard(BrowserTab tab)
    {
        var browser = tab.Browser;
        if (cardWindowOpen || activeTab != tab || !CanUseCards(tab, browser)) return;
        CloseAllPopups();
        if (!Cards.Exists) { OpenSettingsTab("payments"); return; }
        var origin = CardOrigin(browser.Address)!; cardWindowOpen = true;
        try
        {
            using var open = VaultUnlockWindow.Open(this, Cards, "To pay on " + new Uri(origin).Host + ".");
            if (open is null || !CanUseCards(tab, browser) || activeTab != tab || CardOrigin(browser.Address) != origin) return;
            if (open.Cards.Count == 0) { ShowPlayerNotice("Payment cards", "There are no cards in the vault yet."); return; }
            var pick = new CardPickWindow(this, open.Cards, new Uri(origin).Host);
            if (pick.ShowDialog() != true || pick.Picked is not { } card) return;
            await FillCardAsync(tab, browser, origin, card);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException) { ShowPlayerNotice("Payment cards", error.Message); }
        finally { cardWindowOpen = false; }
    }

    private async Task FillCardAsync(BrowserTab tab, ChromiumWebBrowser browser, string origin, SavedCard card)
    {
        if (!CanUseCards(tab, browser) || CardOrigin(browser.Address) != origin) return;
        var script = CardPageScripts.Fill(origin, card);
        var result = await browser.CorionEvaluateAsync(script, timeout: TimeSpan.FromSeconds(2));
        if (result.Success && result.Result is not null && Convert.ToInt32(result.Result) > 0) { browser.Focus(); return; }
        // No card fields on the page itself: a known payment service's own frame, if the person says so.
        var native = browser.GetBrowser(); var frames = new List<IFrame>();
        foreach (var id in native.GetFrameIdentifiers())
        {
            var frame = native.GetFrameByIdentifier(id);
            if (frame is { IsValid: true, IsMain: false } && Uri.TryCreate(frame.Url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && paymentFrames.Any(host => uri.IdnHost == host || uri.IdnHost.EndsWith("." + host, StringComparison.Ordinal))) frames.Add(frame);
            else frame?.Dispose();
        }
        try
        {
            if (frames.Count == 0) { ShowPlayerNotice("Payment cards", "No card fields were found on this page."); return; }
            var services = string.Join(", ", frames.Select(frame => new Uri(frame.Url).Host).Distinct());
            if (CorionMessageBox.Show(this, "The card fields belong to " + services + ", inside " + new Uri(origin).Host + ".\n\nFill your card in there?", "Payment cards", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!CanUseCards(tab, browser) || CardOrigin(browser.Address) != origin) return;
            foreach (var frame in frames) if (frame.IsValid && Uri.TryCreate(frame.Url, UriKind.Absolute, out var place)) frame.ExecuteJavaScriptAsync(CardPageScripts.Fill(place.GetLeftPart(UriPartial.Authority), card));
            browser.Focus();
        }
        finally { foreach (var frame in frames) frame.Dispose(); }
    }
}

internal static class CardPageScripts
{
    private const string Find = """
        const visible = input => !input.disabled && !input.readOnly && input.getClientRects().length > 0;
        const said = input => [input.autocomplete, input.name, input.id, input.placeholder, input.getAttribute('aria-label'), input.labels && input.labels[0] ? input.labels[0].textContent : ''].join(' ').toLowerCase();
        const all = () => Array.from(document.querySelectorAll('input,select')).filter(visible);
        const kind = input => {
          const token = (input.autocomplete || '').toLowerCase(); const words = said(input);
          if (input.type === 'password' && !/cc-/.test(token)) return '';
          if (/cc-csc/.test(token) || /\bcv[cv2]\b|security.?code|card.?code|csc/.test(words)) return 'csc';
          if (/cc-number/.test(token) || /(card|cc|credit|debit).{0,4}(number|num|no\b|nr)|cardnumber|kreditkarte|tarjeta|broj.?kartice/.test(words)) return 'number';
          if (/cc-exp-month/.test(token) || /(exp|card).{0,12}month|\bmm\b(?!.{0,3}(\/|yy))/.test(words)) return 'month';
          if (/cc-exp-year/.test(token) || /(exp|card).{0,12}year|^\s*yy(yy)?\s*$/.test(words)) return 'year';
          if (/cc-exp\b/.test(token) || /expir|exp.?date|mm\s*\/\s*yy|valid.?(thru|until)|ablauf|caducidad/.test(words)) return 'exp';
          if (/cc-(name|given-name|family-name)/.test(token) || /name.?on.?card|card.?holder|holder.?name|karteninhaber|titular/.test(words)) return 'name';
          return '';
        };
        """;

    /// <summary>Main frame, normal HTTPS pages. Looks only when a form is sent or a pay button is pressed; the security code is not read.</summary>
    internal const string Observe = "(() => { if (!window.isSecureContext || window.__corionCardObserver) return; window.__corionCardObserver = true; let sentAt = 0;" + Find + """
          const right = digits => { let sum = 0; for (let k = 0; k < digits.length; k++) { let d = +digits[digits.length - 1 - k]; if (k % 2) { d *= 2; if (d > 9) d -= 9; } sum += d; } return digits.length >= 12 && digits.length <= 19 && sum % 10 === 0; };
          const look = () => {
            if (!window.CefSharp || Date.now() - sentAt < 1500) return;
            const found = {}; for (const input of all()) { const what = kind(input); if (what && what !== 'csc' && !found[what] && input.value) found[what] = input.value.slice(0, 80); }
            const number = (found.number || '').replace(/\D/g, ''); if (!right(number)) return;
            let month = found.month || '', year = found.year || ''; if (found.exp) { const m = found.exp.match(/(\d{1,2})\s*[\/\-. ]?\s*(\d{4}|\d{2})\s*$/); if (m) { month = m[1]; year = m[2]; } }
            sentAt = Date.now(); CefSharp.PostMessage({ type: 'corion.card.submit', number, name: found.name || '', month: month.replace(/\D/g, '').slice(0, 2), year: year.replace(/\D/g, '').slice(-4) });
          };
          document.addEventListener('submit', event => { if (event.isTrusted) look(); }, true);
          document.addEventListener('click', event => { if (!event.isTrusted) return; const button = event.target.closest && event.target.closest('button,input[type="submit"],[role="button"]'); if (button && ((button.form && button.type === 'submit') || /pay|buy|order|checkout|purchase|subscribe|donate|place|continue|next|confirm|bezahl|kaufen|pagar|comprar|plati|kupi/i.test((button.innerText || button.value || button.getAttribute('aria-label') || '').trim()))) look(); }, true);
        })();
        """;

    /// <summary>Fills what it finds and says how many. The security code is left for the person.</summary>
    internal static string Fill(string origin, SavedCard card) => "((expected, card) => { if (location.origin !== expected || !window.isSecureContext) return 0; let done = 0;" + Find + """
          const set = (input, value) => {
            if (input.tagName === 'SELECT') { const two = value.padStart(2, '0'), option = Array.from(input.options).find(item => [value, two, value.slice(-2)].includes(item.value) || [value, two].includes(item.text.trim()) || item.text.trim().startsWith(two + ' ')); if (!option) return; input.value = option.value; }
            else Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(input, value);
            for (const name of ['input', 'change', 'blur']) input.dispatchEvent(new Event(name, { bubbles: true })); done++;
          };
          const used = new Set();
          for (const input of all()) {
            const what = kind(input); if (!what || used.has(what)) continue;
            if (what === 'csc') { used.add(what); continue; }
            used.add(what);
            const short = input.maxLength > 0 && input.maxLength <= 2;
            set(input, what === 'number' ? card.number : what === 'name' ? card.name : what === 'month' ? (input.tagName === 'SELECT' ? String(+card.month) : card.month) : what === 'year' ? (short ? card.year.slice(-2) : card.year) : card.month + (input.maxLength === 4 ? '' : ' / '.slice(input.maxLength > 0 && input.maxLength <= 5 ? 1 : 0, input.maxLength > 0 && input.maxLength <= 5 ? 2 : 3)) + (input.maxLength >= 7 && /yyyy/i.test(said(input)) ? card.year : card.year.slice(-2)));
          }
          const code = all().find(input => kind(input) === 'csc'); if (done && code) code.focus();
          return done;
        })(
        """ + JsonSerializer.Serialize(origin) + "," + JsonSerializer.Serialize(new { number = card.Number, name = card.Name, month = card.Month.ToString("00"), year = card.Year.ToString("0000") }) + ");";
}
