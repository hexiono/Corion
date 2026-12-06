using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Corion.Shell;

internal sealed record AutomaticUpdateManifest(int Schema, string Channel, string Version, DateTimeOffset ExpiresUtc, string Url, long ByteLength, string Sha256);
internal static class AutomaticUpdateSecurity
{
    internal const long MaximumPackageBytes = 2L * 1024 * 1024 * 1024;
    private sealed record Envelope(string Payload, string Signature);
    internal static AutomaticUpdateManifest ReadManifest(byte[] bytes, string publicKey, Uri endpoint, string channel, Version current)
    {
        if (bytes.Length > 64 * 1024) throw new InvalidDataException("Update manifest exceeds its limit.");
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(bytes) ?? throw new InvalidDataException("Empty update manifest.");
            var payload = Convert.FromBase64String(envelope.Payload);
            using var rsa = RSA.Create(); rsa.ImportFromPem(publicKey);
            if (rsa.KeySize < 3072 || !rsa.VerifyData(payload, Convert.FromBase64String(envelope.Signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new CryptographicException("The update publisher signature is invalid.");
            var manifest = JsonSerializer.Deserialize<AutomaticUpdateManifest>(payload) ?? throw new InvalidDataException("Empty signed update manifest.");
            RequireHttps(endpoint);
            if (manifest.Schema != 1 || manifest.Channel != channel || channel is not ("stable" or "preview" or "early") ||
                manifest.Version is null || manifest.Version.Split('.').Length != 3 || !Version.TryParse(manifest.Version, out var version) || version < current || version.Revision > 0 ||
                manifest.ExpiresUtc <= DateTimeOffset.UtcNow || manifest.ExpiresUtc > DateTimeOffset.UtcNow.AddDays(14) ||
                manifest.ByteLength is < 1 or > MaximumPackageBytes || manifest.Sha256 is null || manifest.Sha256.Length != 64 ||
                !manifest.Sha256.All(Uri.IsHexDigit) || !Uri.TryCreate(manifest.Url, UriKind.Absolute, out var package))
                throw new InvalidDataException("The signed release is expired, incompatible, or outside its bounds.");
            RequireHttps(package);
            if (package.GetLeftPart(UriPartial.Authority) != endpoint.GetLeftPart(UriPartial.Authority) || !package.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The update installer must belong to the configured HTTPS origin.");
            return manifest;
        }
        catch (Exception error) when (error is FormatException or JsonException or NullReferenceException)
        { throw new InvalidDataException("Malformed signed update manifest.", error); }
    }
    internal static void RequireHttps(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != "https" || uri.IsLoopback || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Fragment) || uri.AbsoluteUri.Length > 2048)
            throw new InvalidDataException("Updates require a configured HTTPS address.");
    }
    internal static async Task VerifyHashAsync(string path, AutomaticUpdateManifest manifest, CancellationToken cancellation)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length != manifest.ByteLength) throw new CryptographicException("Update installer length mismatch.");
        var actual = await SHA256.HashDataAsync(stream, cancellation).ConfigureAwait(false);
        if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(manifest.Sha256)))
            throw new CryptographicException("Update installer was changed or corrupted.");
    }
}

internal enum AutomaticUpdateState { Unconfigured, Idle, Checking, Current, Downloading, Ready, Restarting, Failed, Cancelled }
internal interface IAutomaticUpdateBackend
{
    bool Configured { get; }
    Task<bool> CheckAsync(CancellationToken cancellation);
    Task DownloadAsync(CancellationToken cancellation);
    Task PrepareRestartAsync(CancellationToken cancellation);
    void Restart();
}
internal sealed class AutomaticUpdateCoordinator(IAutomaticUpdateBackend backend)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object automaticCheckGate = new();
    private CancellationTokenSource? pendingAutomaticCheck;
    internal AutomaticUpdateState State { get; private set; } = backend.Configured ? AutomaticUpdateState.Idle : AutomaticUpdateState.Unconfigured;
    internal string Message { get; private set; } = backend.Configured ? "Ready to check for updates." : "Automatic updates are not configured for this development build. No online check or download has been performed.";
    internal event Action? Changed;
    private void Set(AutomaticUpdateState state, string message) { State = state; Message = message; Changed?.Invoke(); }
    internal async Task ChangePreferencesAsync(Action persist, bool checkForUpdates, bool automaticEnabled)
    {
        if (!automaticEnabled || checkForUpdates) lock (automaticCheckGate) pendingAutomaticCheck?.Cancel();
        if (checkForUpdates)
        {
            await gate.WaitAsync();
            try { persist(); } finally { gate.Release(); }
        }
        else persist();
        Changed?.Invoke();
        if (checkForUpdates) await CheckAsync().ConfigureAwait(false);
    }
    internal async Task CheckAsync(CancellationToken cancellation = default, bool automatic = false)
    {
        if (!await gate.WaitAsync(0).ConfigureAwait(false)) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        if (automatic) lock (automaticCheckGate) pendingAutomaticCheck = operation;
        cancellation = operation.Token;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (!backend.Configured) { Set(AutomaticUpdateState.Unconfigured, "Automatic updates are not configured. No online check or download has been performed."); return; }
            Set(AutomaticUpdateState.Checking, "Checking the selected update channel…");
            if (!await backend.CheckAsync(cancellation).ConfigureAwait(false)) { Set(AutomaticUpdateState.Current, "No newer release is published on this channel."); return; }
            Set(AutomaticUpdateState.Downloading, "Downloading and verifying the update in the background. Keep browsing.");
            await backend.DownloadAsync(cancellation).ConfigureAwait(false);
            Set(AutomaticUpdateState.Ready, "Verified update ready. Save your work, then choose Restart to update.");
        }
        catch (OperationCanceledException) { Set(AutomaticUpdateState.Cancelled, "Update cancelled. Your installed browser is unchanged. You can retry."); }
        catch (Exception error) { Set(AutomaticUpdateState.Failed, "Update failed safely. Your installed browser is unchanged. " + error.Message); }
        finally
        {
            lock (automaticCheckGate) { if (ReferenceEquals(pendingAutomaticCheck, operation)) pendingAutomaticCheck = null; }
            gate.Release();
        }
    }
    internal async Task RestartAsync(CancellationToken cancellation = default)
    {
        if (!await gate.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (State != AutomaticUpdateState.Ready) return;
            await backend.PrepareRestartAsync(cancellation).ConfigureAwait(false);
            backend.Restart();
            Set(AutomaticUpdateState.Restarting, "Update helper started. Close Corion when your work is saved; it will update and reopen this profile.");
        }
        catch (OperationCanceledException) { Set(AutomaticUpdateState.Cancelled, "Restart cancelled. Corion remains open."); }
        catch (Exception error) { Set(AutomaticUpdateState.Failed, "Could not prepare the update. Corion remains open. " + error.Message); }
        finally { gate.Release(); }
    }
}



