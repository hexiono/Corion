using Corion.Shell;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
int assertions = 0;
void Assert(bool value, string name) { if (!value) throw new Exception(name); assertions++; }
void Reject(Action action, string name) { try { action(); } catch (Exception e) when (e is InvalidDataException or CryptographicException or ArgumentException) { assertions++; return; } throw new Exception(name); }
using var rsa = RSA.Create(3072);
var key = rsa.ExportSubjectPublicKeyInfoPem();
var endpoint = new Uri("https://updates.example.test/stable.json");
var manifest = new AutomaticUpdateManifest(1, "stable", "4.1.0", DateTimeOffset.UtcNow.AddDays(1), "https://updates.example.test/setup.exe", 100, new string('a',64));
byte[] Sign(AutomaticUpdateManifest m) { var payload=JsonSerializer.SerializeToUtf8Bytes(m); return JsonSerializer.SerializeToUtf8Bytes(new { Payload=Convert.ToBase64String(payload), Signature=Convert.ToBase64String(rsa.SignData(payload,HashAlgorithmName.SHA256,RSASignaturePadding.Pss)) }); }
var signed=Sign(manifest);
Assert(AutomaticUpdateSecurity.ReadManifest(signed,key,endpoint,"stable",new Version(4,0,0)).Version=="4.1.0","trusted release");
Reject(()=>AutomaticUpdateSecurity.ReadManifest(signed,key,endpoint,"preview",new Version(4,0,0)),"channel mismatch");
Reject(()=>AutomaticUpdateSecurity.ReadManifest(signed,key,endpoint,"stable",new Version(5,0,0)),"downgrade");
Reject(()=>AutomaticUpdateSecurity.ReadManifest(Sign(manifest with { ExpiresUtc=DateTimeOffset.UtcNow.AddMinutes(-1) }),key,endpoint,"stable",new Version(4,0,0)),"expired");
Reject(()=>AutomaticUpdateSecurity.ReadManifest(Sign(manifest with { Url="https://evil.test/setup.exe" }),key,endpoint,"stable",new Version(4,0,0)),"origin mismatch");
Reject(()=>AutomaticUpdateSecurity.ReadManifest(Sign(manifest with { ByteLength=long.MaxValue }),key,endpoint,"stable",new Version(4,0,0)),"oversize");
using var other=RSA.Create(3072);
Reject(()=>AutomaticUpdateSecurity.ReadManifest(signed,other.ExportSubjectPublicKeyInfoPem(),endpoint,"stable",new Version(4,0,0)),"publisher mismatch");
var corrupt=Encoding.UTF8.GetString(signed).Replace("Payload\":\"","Payload\":\"A");
Reject(()=>AutomaticUpdateSecurity.ReadManifest(Encoding.UTF8.GetBytes(corrupt),key,endpoint,"stable",new Version(4,0,0)),"tampered envelope");
Assert(AutomaticUpdateSecurity.ReadManifest(Sign(manifest with { Version="4.0.0" }),key,endpoint,"stable",new Version(4,0,0)).Version=="4.0.0","equal current signed metadata");
Reject(()=>AutomaticUpdateSecurity.ReadManifest(Sign(manifest with { Url="http://updates.example.test/setup.exe" }),key,endpoint,"stable",new Version(4,0,0)),"cleartext package rejected");
Reject(()=>AutomaticUpdateSecurity.ReadManifest(Sign(manifest with { Version="4.1.0.0" }),key,endpoint,"stable",new Version(4,0,0)),"four part version rejected");
var package=Path.Combine(Path.GetTempPath(),"CorionUpdaterTest-"+Guid.NewGuid().ToString("N"));
try {
 await File.WriteAllBytesAsync(package,new byte[]{1,2,3});
 var hashManifest=manifest with { ByteLength=3,Sha256=Convert.ToHexString(SHA256.HashData(new byte[]{1,2,3})) };
 await AutomaticUpdateSecurity.VerifyHashAsync(package,hashManifest,CancellationToken.None); assertions++;
 await File.WriteAllBytesAsync(package,new byte[]{1,2,4});
 try { await AutomaticUpdateSecurity.VerifyHashAsync(package,hashManifest,CancellationToken.None); throw new Exception("changed installer accepted"); } catch(CryptographicException) { assertions++; }
 await File.WriteAllBytesAsync(package,new byte[]{1});
 try { await AutomaticUpdateSecurity.VerifyHashAsync(package,hashManifest,CancellationToken.None); throw new Exception("truncated installer accepted"); } catch(CryptographicException) { assertions++; }
} finally { File.Delete(package); }
// QA COR-025: the shipped configuration is real and its key verifies manifests made by the release tool.
var production=AutomaticUpdateDeployment.Configuration;
Assert(production is not null && production.Stable.AbsoluteUri=="https://corion.space/updates/stable.json" && production.Preview.Host=="corion.space","production feed configured");
Assert(production!.HelperSha256.Length==64 && production.HelperSha256.All(Uri.IsHexDigit),"helper pin compiled in");
var helperFile=Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","packaging","update-helper.ps1");
if(File.Exists(helperFile)) Assert(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(helperFile))).Equals(production.HelperSha256,StringComparison.OrdinalIgnoreCase),"helper pin matches packaging/update-helper.ps1");
var tool=Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","tools","update-signing","corion-update.mjs");
var keyFile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CorionDev","update-signing","manifest-private.pem");
if(File.Exists(tool) && File.Exists(keyFile))
{
 var fakeInstaller=Path.Combine(Path.GetTempPath(),"CorionToolTest-"+Guid.NewGuid().ToString("N")+".exe");
 var outFile=Path.ChangeExtension(fakeInstaller,".json");
 try
 {
  await File.WriteAllBytesAsync(fakeInstaller,new byte[]{7,7,7});
  var start=new System.Diagnostics.ProcessStartInfo("node"){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
  foreach(var a in new[]{tool,"sign","--installer",fakeInstaller,"--url","https://corion.space/files/Corion-9.9.9-win-x64-setup.exe","--version","9.9.9","--out",outFile}) start.ArgumentList.Add(a);
  using var node=System.Diagnostics.Process.Start(start)!; await node.WaitForExitAsync();
  Assert(node.ExitCode==0,"release tool signs: "+await node.StandardError.ReadToEndAsync());
  var real=AutomaticUpdateSecurity.ReadManifest(await File.ReadAllBytesAsync(outFile),production.ManifestPublicKeyPem,production.Stable,"stable",new Version(5,0,0));
  Assert(real.Version=="9.9.9" && real.ByteLength==3 && real.Sha256==Convert.ToHexString(SHA256.HashData(new byte[]{7,7,7})).ToLowerInvariant(),"Node RSA-PSS manifest verifies in Corion");
 }
 finally { File.Delete(fakeInstaller); File.Delete(outFile); }
}
else Console.WriteLine("SKIP release-tool interop (no node tool or no signing key on this PC)");
var backend=new FakeBackend();
var service=new AutomaticUpdateCoordinator(backend);
await service.CheckAsync(); Assert(service.State==AutomaticUpdateState.Unconfigured && backend.Downloads==0,"unconfigured no download");
backend.Configured=true;
var states=new List<AutomaticUpdateState>(); service.Changed+=()=>states.Add(service.State);
await service.CheckAsync(); Assert(service.State==AutomaticUpdateState.Ready && backend.Downloads==1 && backend.Restarts==0,"background download never restarts");
Assert(states.SequenceEqual(new[]{AutomaticUpdateState.Checking,AutomaticUpdateState.Downloading,AutomaticUpdateState.Ready}),"normal transitions");
backend.Reject=true; await service.RestartAsync(); Assert(service.State==AutomaticUpdateState.Failed && backend.Restarts==0,"recheck tamper blocks restart");
backend.Reject=false; await service.CheckAsync(); await service.RestartAsync(); Assert(backend.Restarts==1,"explicit restart");
backend.Cancel=true; await service.CheckAsync(); Assert(service.State==AutomaticUpdateState.Cancelled,"cancel safe state");
backend.Cancel=false; await service.CheckAsync(); Assert(service.State==AutomaticUpdateState.Ready,"retry recovery");
using(var cancelled=new CancellationTokenSource()) { cancelled.Cancel(); await service.CheckAsync(cancelled.Token); Assert(service.State==AutomaticUpdateState.Cancelled,"already cancelled token safe"); }
var beforePreference=backend.Downloads; bool preferenceSaved=false;
await service.ChangePreferencesAsync(()=>preferenceSaved=true,checkForUpdates:false,automaticEnabled:false);
Assert(preferenceSaved && backend.Downloads==beforePreference,"disabling automatic updates persists without starting transfer");
await service.ChangePreferencesAsync(()=>{},checkForUpdates:true,automaticEnabled:false);
Assert(backend.Downloads==beforePreference+1,"explicit channel check still downloads with automatic off");
backend.HoldDownloads=true;
backend.Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
var automaticTransfer=service.CheckAsync(automatic:true);
await backend.Started.Task;
await service.ChangePreferencesAsync(()=>{},checkForUpdates:false,automaticEnabled:false);
await automaticTransfer;
Assert(service.State==AutomaticUpdateState.Cancelled,"disabling cancels an ongoing automatic transfer");
backend.Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
using(var manualCancellation=new CancellationTokenSource()) {
 var manualTransfer=service.CheckAsync(manualCancellation.Token);
 await backend.Started.Task;
 await service.ChangePreferencesAsync(()=>{},checkForUpdates:false,automaticEnabled:false);
 Assert(!backend.LastDownloadToken.IsCancellationRequested,"disabling preserves explicit manual transfer");
 manualCancellation.Cancel(); await manualTransfer;
}
Console.WriteLine($"PASS {assertions} updater assertions");
sealed class FakeBackend : IAutomaticUpdateBackend {
 public bool Configured {get;set;} public bool Reject; public bool Cancel; public int Downloads; public int Restarts;
 public bool HoldDownloads; public TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously); public CancellationToken LastDownloadToken;
 public Task<bool> CheckAsync(CancellationToken token) { if(Cancel) throw new OperationCanceledException(); return Task.FromResult(true); }
 public Task DownloadAsync(CancellationToken token) { Downloads++; LastDownloadToken=token; Started.TrySetResult(); return HoldDownloads?Task.Delay(Timeout.Infinite,token):Task.CompletedTask; }
 public Task PrepareRestartAsync(CancellationToken token) { if(Reject) throw new CryptographicException("tampered"); return Task.CompletedTask; }
 public void Restart() { Restarts++; }
}


