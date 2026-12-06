using System.IO;
using Corion.Shell;

var root = Path.Combine(Path.GetTempPath(), "Corion-default-speed-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var path = Path.Combine(root,"logins.bin");
    var original = new LoginVault(path);
    var saved = original.Save("https://example.com", "fixture", "fixture-secret");
    var lazy = new LoginVault(path);
    File.Move(path,path+".retained");
    Check(lazy.Summaries.Count==0,"constructing the unused vault does not read/decrypt the file before first demand");
    File.Move(path+".retained",path);
    var loaded = new LoginVault(path);
    Check(loaded.Summaries.Single().Username=="fixture" && loaded.ReadPassword(saved.Id)=="fixture-secret","on-demand vault loads existing encrypted content");
    var invalidPath = Path.Combine(root,"invalid.bin");
    File.WriteAllBytes(invalidPath,[1,2,3]);
    var invalid = new LoginVault(invalidPath);
    Check(invalid.LoadError is not null,"on-demand corrupt vault reports its read failure");
    try { invalid.Save("https://example.com","user","secret"); throw new Exception("unreadable vault overwritten"); }
    catch(InvalidOperationException) { }
    Check(File.ReadAllBytes(invalidPath).SequenceEqual(new byte[]{1,2,3}),"ordinary saves preserve unreadable vault bytes");
    File.Copy(path,invalidPath,true);
    Check(invalid.Save("https://example.com","second","second-secret").Username=="second","a repaired vault can recover on explicit save");
    invalid.Clear();
    Check(invalid.Summaries.Count==0 && new LoginVault(invalidPath).Summaries.Count==0,"explicit reset remains durable after deferred initialization");
    Check(!AutomaticBackgroundPolicy.PollMusicDiscovery(true,true,true,false,false,false),"no audio candidate means no periodic music-discovery wakeups");
    Check(!AutomaticBackgroundPolicy.PollMusicDiscovery(true,false,true,false,true,false) &&
        !AutomaticBackgroundPolicy.PollMusicDiscovery(true,true,false,false,true,false) &&
        !AutomaticBackgroundPolicy.PollMusicDiscovery(true,true,true,true,true,false),"hidden, inactive and minimized windows do not run optional discovery");
    Check(!AutomaticBackgroundPolicy.PollMusicDiscovery(true,true,true,false,true,true),"an existing controller does not need duplicate discovery");
    Check(AutomaticBackgroundPolicy.PollMusicDiscovery(true,true,true,false,true,false),"visible active audio remains discoverable");
    Check(!AutomaticBackgroundPolicy.PollMusicDiscovery(false,true,true,false,true,false),"explicitly disabled music widget remains off");
    Console.WriteLine("PASS 11 default-speed startup, encrypted-data safety and background policy checks");
}
finally { Directory.Delete(root,true); }
static void Check(bool value,string message) { if(!value) throw new Exception(message); Console.WriteLine("PASS: "+message); }
namespace Corion.Shell { internal static class ProfilePaths { internal static string FilePath(string name)=>Path.Combine(Path.GetTempPath(),name); } }
