using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;

namespace Corion.Shell;

// Production trust is compiled into a reviewed release, never accepted from a web feed or profile setting.
internal sealed record AutomaticUpdateConfiguration(Uri Stable, Uri Preview, string ManifestPublicKeyPem, string PublisherCertificateSha256, string HelperSha256);
internal static class AutomaticUpdateDeployment
{
    // QA COR-025: production feed on corion.space (Cloudflare in front, Altare behind).
    // Trust = an RSA-3072 PSS signature on the manifest (private key only on the release
    // PC, see tools/update-signing) + the installer SHA-256 inside it + the pinned helper.
    // Corion's installer has no Windows code-signing certificate yet, so the publisher pin
    // is the "unsigned" value of 64 zeros; set the real certificate SHA-256 once one exists.
    internal const string UnsignedPublisher = "0000000000000000000000000000000000000000000000000000000000000000";
    private const string ManifestPublicKey = AutomaticUpdateKey.ManifestPublicKey;
    // A separate tester edition (Corion Early) is updated by CorionUpdater.exe, not by
    // the in-browser helper, so the browser's own background updater stays off there.
    internal static AutomaticUpdateConfiguration? Configuration { get; } = AppEdition.IsSeparate ? null : new(
        new Uri("https://corion.space/updates/stable.json"),
        new Uri("https://corion.space/updates/preview.json"),
        ManifestPublicKey, UnsignedPublisher, AutomaticUpdateHelperPin.Sha256);
}
internal sealed record AutomaticUpdatePreferences(string Channel = "stable", bool Automatic = true);
internal sealed class AutomaticUpdateBackend : IAutomaticUpdateBackend, IDisposable
{
    private readonly AutomaticUpdateConfiguration? configuration;
    private readonly Version current;
    private readonly string installDirectory;
    private readonly string profileArgument;
    private readonly string root;
    private readonly string helper;
    private readonly HttpClient client = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, Credentials = null, AutomaticDecompression = DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(10) }) { Timeout = TimeSpan.FromMinutes(20) };
    private AutomaticUpdateManifest? staged;
    private string? stagedPath;
    private string? verifiedHelperScript;
    internal AutomaticUpdatePreferences Preferences { get; private set; }
    public bool Configured => configuration is not null;
    internal AutomaticUpdateBackend(AutomaticUpdateConfiguration? configuration, Version current, string installDirectory, string profileArgument)
    {
        this.configuration = configuration; this.current = new Version(current.Major,current.Minor,Math.Max(0,current.Build)); this.installDirectory = Path.GetFullPath(installDirectory); this.profileArgument = profileArgument;
        root = AppEdition.UpdatesDirectory;
        helper = Path.Combine(installDirectory, "Update", "update-helper.ps1");
        Preferences = ReadPreferences();
    }
    private AutomaticUpdatePreferences ReadPreferences()
    {
        try { var path=Path.Combine(root,"preferences.json"); if(new FileInfo(path).Length>4096) return new(); var p=JsonSerializer.Deserialize<AutomaticUpdatePreferences>(File.ReadAllText(path)); return p is {Channel: "stable" or "preview"} ? p : new(); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    internal void SavePreferences(string channel, bool automatic)
    {
        if(channel is not ("stable" or "preview")) throw new ArgumentException("Unknown update channel.");
        AssertNoLinks(root); Directory.CreateDirectory(root);
        var next=new AutomaticUpdatePreferences(channel,automatic);
        var temporary=Path.Combine(root,Guid.NewGuid().ToString("N")+".tmp");
        File.WriteAllText(temporary,JsonSerializer.Serialize(next)); File.Move(temporary,Path.Combine(root,"preferences.json"),true);
        var changedChannel=Preferences.Channel!=next.Channel;
        Preferences=next;
        if(changedChannel) { staged=null; stagedPath=null; }
    }
    private Uri Endpoint => Preferences.Channel == "preview" ? configuration!.Preview : configuration!.Stable;
    public async Task<bool> CheckAsync(CancellationToken cancellation)
    {
        staged=null; stagedPath=null;
        if(configuration is null) return false;
        RequireInstalledLocation();
        var bytes=await FetchAsync(Endpoint,64*1024,cancellation).ConfigureAwait(false);
        staged=AutomaticUpdateSecurity.ReadManifest(bytes,configuration.ManifestPublicKeyPem,Endpoint,Preferences.Channel,current);
        if(Version.Parse(staged.Version)==current) { staged=null; return false; }
        return true;
    }
    public async Task DownloadAsync(CancellationToken cancellation)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation); deadline.CancelAfter(TimeSpan.FromMinutes(20)); cancellation=deadline.Token;
        var manifest=staged ?? throw new InvalidOperationException("No verified release selected.");
        AssertNoLinks(root); Directory.CreateDirectory(root);
        var path=Path.Combine(root,Guid.NewGuid().ToString("N")+".exe");
        try
        {
            using var response=await client.GetAsync(new Uri(manifest.Url),HttpCompletionOption.ResponseHeadersRead,cancellation).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength is long length && length!=manifest.ByteLength) throw new InvalidDataException("Unexpected installer size.");
            await using(var input=await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false))
            await using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                var buffer=new byte[81920]; long total=0; int count;
                while((count=await input.ReadAsync(buffer,cancellation).ConfigureAwait(false))>0)
                { total+=count; if(total>manifest.ByteLength) throw new InvalidDataException("Update exceeded its declared size."); await output.WriteAsync(buffer.AsMemory(0,count),cancellation).ConfigureAwait(false); }
            }
            await AutomaticUpdateSecurity.VerifyHashAsync(path,manifest,cancellation).ConfigureAwait(false);
            await VerifyHelperAndInstallerAsync(path,manifest,cancellation).ConfigureAwait(false);
            stagedPath=path;
        }
        catch { try { File.Delete(path); } catch(IOException) { } throw; }
    }
    private async Task<byte[]> FetchAsync(Uri uri,int maximum,CancellationToken cancellation)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation); deadline.CancelAfter(TimeSpan.FromSeconds(20)); cancellation=deadline.Token;
        AutomaticUpdateSecurity.RequireHttps(uri);
        using var response=await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,cancellation).ConfigureAwait(false); response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength>maximum) throw new InvalidDataException("Update manifest too large.");
        await using var input=await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false); using var output=new MemoryStream(); var buffer=new byte[8192]; int count;
        while((count=await input.ReadAsync(buffer,cancellation).ConfigureAwait(false))>0) { if(output.Length+count>maximum) throw new InvalidDataException("Update manifest too large."); output.Write(buffer,0,count); }
        return output.ToArray();
    }
    public async Task PrepareRestartAsync(CancellationToken cancellation)
    {
        RequireInstalledLocation();
        if(staged is null || stagedPath is null || staged.ExpiresUtc<=DateTimeOffset.UtcNow) throw new InvalidOperationException("Check for a fresh update before restarting.");
        await AutomaticUpdateSecurity.VerifyHashAsync(stagedPath,staged,cancellation).ConfigureAwait(false);
        await VerifyHelperAndInstallerAsync(stagedPath,staged,cancellation).ConfigureAwait(false);
    }
    private async Task VerifyHelperAndInstallerAsync(string path,AutomaticUpdateManifest manifest,CancellationToken cancellation)
    {
        if(configuration is null || configuration.HelperSha256.Length!=64 || configuration.PublisherCertificateSha256.Length!=64) throw new InvalidDataException("Production update trust is incomplete.");
        AssertNoLinks(helper); AssertNoLinks(path);
        var scriptBytes=await File.ReadAllBytesAsync(helper,cancellation).ConfigureAwait(false);
        var hash=SHA256.HashData(scriptBytes);
        if(!CryptographicOperations.FixedTimeEquals(hash,Convert.FromHexString(configuration.HelperSha256))) throw new CryptographicException("The update helper is not trusted.");
        verifiedHelperScript=Encoding.UTF8.GetString(scriptBytes).TrimStart('\ufeff');
        using var process=Process.Start(HelperProcess(path,manifest,true)) ?? throw new IOException("Could not verify installer publisher.");
        using var registration=cancellation.Register(()=> { try { process.Kill(); } catch(InvalidOperationException) { } });
        await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
        if(process.ExitCode!=0) throw new CryptographicException("Windows did not trust the expected installer publisher.");
    }
    private ProcessStartInfo HelperProcess(string path,AutomaticUpdateManifest manifest,bool verifyOnly)
    {
        var info=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell","v1.0","powershell.exe")) {UseShellExecute=false,CreateNoWindow=true};
        if(verifiedHelperScript is null) throw new CryptographicException("The update helper has not been verified.");
        static string Literal(string value)=>"'"+value.Replace("'","''",StringComparison.Ordinal)+"'";
        var command="& {\n"+verifiedHelperScript+"\n} -Installer "+Literal(path)+" -Sha256 "+Literal(manifest.Sha256)+
            " -PublisherSha256 "+Literal(configuration!.PublisherCertificateSha256)+" -InstallDirectory "+Literal(installDirectory)+
            " -ParentId "+Environment.ProcessId+" -ExpectedVersion "+Literal(manifest.Version);
        if(verifyOnly) command+=" -VerifyOnly";
        if(!string.IsNullOrEmpty(profileArgument)) command+=" -ProfileArgument "+Literal(profileArgument);
        foreach(var argument in new[]{"-NoLogo","-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(command))}) info.ArgumentList.Add(argument);
        return info;
    }
    public void Restart()
    {
        if(staged is null || stagedPath is null) throw new InvalidOperationException("No prepared update.");
        // Deliberately does not exit or kill Corion. The user closes normally after saving work.
        using var process=Process.Start(HelperProcess(stagedPath,staged,false)) ?? throw new IOException("Could not start the update helper.");
    }
    private void RequireInstalledLocation()
    {
        var expected=AppEdition.InstallDirectory;
        if(!string.Equals(Path.TrimEndingDirectorySeparator(installDirectory),expected,StringComparison.OrdinalIgnoreCase) || !File.Exists(Path.Combine(installDirectory,"install-state.ini")))
            throw new InvalidOperationException("Automatic installation requires the managed per-user Corion installation. Development and portable copies cannot install updates.");
        AssertNoLinks(installDirectory);
    }
    private static void AssertNoLinks(string path)
    {
        for(string? cursor=Path.GetFullPath(path); cursor is not null; cursor=Path.GetDirectoryName(cursor))
        { try { if((File.GetAttributes(cursor)&FileAttributes.ReparsePoint)!=0) throw new IOException("Update paths cannot use links."); } catch(FileNotFoundException) { } catch(DirectoryNotFoundException) { } }
    }
    public void Dispose()=>client.Dispose();
}


