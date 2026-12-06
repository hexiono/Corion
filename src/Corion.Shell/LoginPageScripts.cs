namespace Corion.Shell;

internal static class LoginPageScripts
{
    // Main frame only, installed by native code on normal HTTPS documents.
    internal const string Observe = """
        (() => {
          if (location.protocol !== 'https:' || !window.isSecureContext || window.__corionLoginObserver) return;
          window.__corionLoginObserver = true;
          window.corionLoginCaptureEnabled = true;
          let sentAt = 0;
          const visible = (input) => !input.disabled && !input.readOnly && input.getClientRects().length > 0;
          const username = (root) => Array.from(root.querySelectorAll('input[autocomplete~="username" i],input[type="email"],input[name="identifier"],input[name*="user" i],input[name*="email" i],input[name*="login" i]')).find((input) => ['text','email','tel'].includes(input.type) && visible(input));
          function capture(root) {
            if (!window.corionLoginCaptureEnabled || !window.CefSharp || Date.now() - sentAt < 800) return;
            const passwords = Array.from(root.querySelectorAll('input[type="password"]')).filter(visible);
            if (passwords.some((input) => input.autocomplete.toLowerCase().split(/\s+/).some((token) => ['new-password','one-time-code'].includes(token))) || passwords.length > 1) return;
            const user = username(root) || username(document);
            const secret = passwords[0];
            if (!secret && !user) return;
            if (secret && (!secret.value || secret.value.length > 4096)) return;
            const account = user ? user.value.trim().slice(0, 512) : '';
            if (!secret && !account) return;
            sentAt = Date.now();
            CefSharp.PostMessage({type:'corion.login.submit', username:account, password:secret ? secret.value : ''});
          }
          document.addEventListener('submit', (event) => { if (event.isTrusted) capture(event.target); }, true);
          document.addEventListener('click', (event) => {
            if (!event.isTrusted) return;
            const button = event.target.closest && event.target.closest('button,input[type="submit"],[role="button"]');
            if (button && ((button.form && button.type === 'submit') ||
                /^(next|sign\s*in|log\s*in|login|continue|submit)$/i.test((button.innerText || button.value || button.getAttribute('aria-label') || '').trim())))
              capture(button.form || document);
          }, true);
        })();
        """;

    internal const string Read = """
        (() => {
          if (location.protocol !== 'https:' || !window.isSecureContext) return null;
          const visible = (input) => !input.disabled && !input.readOnly && input.getClientRects().length > 0;
          const user = Array.from(document.querySelectorAll('input[autocomplete~="username" i],input[type="email"],input[name="identifier"],input[name*="user" i],input[name*="email" i],input[name*="login" i]')).find((input) => ['text','email','tel'].includes(input.type) && visible(input));
          const passwords = Array.from(document.querySelectorAll('input[type="password"]')).filter(visible);
          const secret = passwords.length === 1 && !passwords[0].autocomplete.toLowerCase().split(/\s+/).some((token) => ['new-password','one-time-code'].includes(token)) ? passwords[0] : null;
          return JSON.stringify({origin:location.origin, username:user ? user.value.slice(0,512) : '', password:secret ? secret.value.slice(0,4096) : ''});
        })();
        """;

    // Native code appends JSON literals for origin, username and password.
    internal const string FillFunction = """
        (expected, username, password) => {
          if (location.origin !== expected || location.protocol !== 'https:' || !window.isSecureContext) return false;
          const visible = (input) => !input.disabled && !input.readOnly && input.getClientRects().length > 0;
          const passwords = Array.from(document.querySelectorAll('input[type="password"]')).filter(visible);
          if (passwords.some((input) => input.autocomplete.toLowerCase().split(/\s+/).some((token) => ['new-password','one-time-code'].includes(token))) || passwords.length > 1) return false;
          const secret = passwords[0];
          const root = secret && secret.form ? secret.form : document;
          const user = Array.from(root.querySelectorAll('input[autocomplete~="username" i],input[type="email"],input[name="identifier"],input[name*="user" i],input[name*="email" i],input[name*="login" i]')).find((input) => ['text','email','tel'].includes(input.type) && visible(input));
          const set = (input, value) => {
            Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(input, value);
            input.dispatchEvent(new Event('input', {bubbles:true}));
            input.dispatchEvent(new Event('change', {bubbles:true}));
          };
          if (user) set(user, username);
          if (secret) set(secret, password);
          if (secret || user) { (secret || user).focus(); return true; }
          return false;
        }
        """;
}
