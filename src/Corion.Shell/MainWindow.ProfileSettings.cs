using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace Corion.Shell;

// Settings → Profiles and Manage profiles (2 Dec 2026). The page asks; names, PINs and deletions are all checked here.
public partial class MainWindow
{
    // Documents that gave the Manage PIN. Leaving Settings or reloading it forgets.
    private readonly HashSet<string> manageUnlocked = new(StringComparer.Ordinal);

    private bool CanManageProfiles(string documentId) => !ProfileRules.HasPin(ProfileRules.Manage) || manageUnlocked.Contains(documentId);

    private object ProfilesForSettings(string documentId)
    {
        var open = CanManageProfiles(documentId);
        return new
        {
            startup = ProfileRules.Startup, managePin = ProfileRules.HasPin(ProfileRules.Manage), unlocked = open,
            list = ProfileCatalog.Read().Select(profile =>
            {
                var key = ProfileRules.KeyFor(profile.Id);
                return new { id = key, name = profile.Name, current = ProfilePaths.Matches(profile.Id), running = ProfileGate.IsRunning(profile.Id), pin = ProfileRules.HasPin(key),
                    off = open ? ProfileRules.OffFor(key) : [], sites = open ? string.Join("\n", ProfileRules.SitesFor(key)) : "", limited = ProfileRules.OffFor(key).Length + ProfileRules.SitesFor(key).Length > 0,
                    picture = profilePictures.Read(profile.Id)?.DataUri };
            }).ToArray()
        };
    }

    private async Task<string> ApplyProfileAction(string action, string documentId, string? key, object? value)
    {
        string Text() => value as string ?? throw new ArgumentException("Something is missing. Try again.");
        BrowserProfile Profile() => ProfileCatalog.Read().FirstOrDefault(profile => ProfileRules.KeyFor(profile.Id) == key) ?? throw new ArgumentException("This profile no longer exists.");
        void MustManage() { if (!CanManageProfiles(documentId)) throw new InvalidOperationException("Open Manage profiles with its PIN first."); }
        switch (action)
        {
            case "open":
            {
                var profile = Profile();
                if (ProfilePaths.Matches(profile.Id)) return "You are already in " + profile.Name + ".";
                await Task.Run(() => ProfileCatalog.Launch(profile, activateExisting: true));
                return profile.Name + " opens in its own window.";
            }
            case "picture": return ChooseProfilePicture(Profile().Id, this) ? "Picture saved." : "No picture chosen.";
            case "picture.reset": ResetProfilePicture(Profile().Id); return "Picture removed.";
            case "create": MustManage(); ProfileCatalog.Create(Text()); return "Profile added.";
            case "rename": MustManage(); ProfileCatalog.Rename(Profile().Id, Text()); RefreshProfileName(); return "Renamed.";
            case "delete":
            {
                MustManage();
                var profile = Profile();
                if (profile.Id is null) throw new InvalidOperationException("The Default profile can't be deleted.");
                if (ProfilePaths.Matches(profile.Id)) throw new InvalidOperationException("You are in this profile. Open another one first.");
                if (ProfileGate.IsRunning(profile.Id)) throw new InvalidOperationException("Close " + profile.Name + "'s windows first.");
                if (!PinWindow.Ask(this, "Delete " + profile.Name, "This profile is locked. Type its PIN to delete it.", key!)) return "Nothing was deleted.";
                if (CorionMessageBox.Show(this, "Delete the profile \"" + profile.Name + "\"?\n\nIts history, bookmarks, sign-ins, extensions and settings go to the Recycle Bin. Files you downloaded stay.", "Delete profile", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return "Nothing was deleted.";
                await Task.Run(() => DeleteProfile(profile.Id));
                return profile.Name + " was deleted.";
            }
            case "unlock":
                if (!PinWindow.Ask(this, "Manage profiles", "Type the PIN for managing profiles.", ProfileRules.Manage)) return "Still locked.";
                manageUnlocked.Add(documentId); return "Unlocked.";
            case "lock": manageUnlocked.Remove(documentId); return "Locked.";
            case "pin":
            {
                MustManage();
                var profile = Profile();
                if (!PinWindow.Ask(this, profile.Name + "'s PIN", "Type the PIN it has now.", key!)) return "The PIN was not changed.";
                var chosen = PinWindow.Choose(this, "A PIN for " + profile.Name, "4 to 8 digits. Corion asks for it when this profile opens.");
                if (chosen is null) return "The PIN was not changed.";
                ProfileRules.SetPin(key!, chosen); return profile.Name + " is locked with a PIN.";
            }
            case "pin.remove":
            {
                MustManage();
                var profile = Profile();
                if (!PinWindow.Ask(this, "Remove " + profile.Name + "'s PIN", "Type the PIN it has now.", key!)) return "The PIN was not changed.";
                ProfileRules.RemovePin(key!); return profile.Name + " opens without a PIN.";
            }
            case "managepin":
            {
                MustManage();
                var chosen = PinWindow.Choose(this, "A PIN for managing", "Without it nobody can change locks, limits or the start-up profile.");
                if (chosen is null) return "The PIN was not changed.";
                ProfileRules.SetPin(ProfileRules.Manage, chosen); manageUnlocked.Add(documentId); return "Manage profiles is locked with a PIN.";
            }
            case "managepin.remove": MustManage(); ProfileRules.RemovePin(ProfileRules.Manage); return "Manage profiles opens without a PIN.";
            case "startup": MustManage(); ProfileRules.SetStartup(Text()); return "Saved.";
            case "limit":
            {
                MustManage(); _ = Profile();
                var parts = Text().Split('=', 2);
                ProfileRules.SetLimit(key!, parts[0], parts.Length == 2 && parts[1] == "off"); return "Saved.";
            }
            case "sites": MustManage(); _ = Profile(); ProfileRules.SetSites(key!, Text()); return "Saved.";
            default: throw new ArgumentException("Unknown profile action.");
        }
    }

    private static void DeleteProfile(string id)
    {
        if (ProfileGate.IsRunning(id)) throw new InvalidOperationException("Close that profile's windows first.");
        var folder = ProfilePaths.DirectoryFor(id); ProfilePaths.AssertNoLinks(folder);
        // The data first: if Windows can't move it, the profile stays in the list.
        if (Directory.Exists(folder)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folder, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        ProfileCatalog.Remove(id); ProfileRules.Forget(id);
    }

    private void RefreshProfileName()
    {
        ProfileName.Text = ProfilePaths.CurrentDisplayName;
        ProfileButton.ToolTip = "Current profile: " + ProfilePaths.CurrentDisplayName + " · Switch profile";
    }

    // ---------- limits ----------

    private void ListenForRefusals()
    {
        ProfileRules.Refused += TellRefused;
        Closed += (_, _) => ProfileRules.Refused -= TellRefused;
    }

    private void TellRefused(string words) => Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
    {
        if (!closed && IsActive && activeTab is { } tab) ShowTabNote(tab, "Not in this profile", words);
    });

    private static bool CancelBlockedSite(string address)
    {
        if (address.StartsWith("chrome://extensions", StringComparison.OrdinalIgnoreCase)) return ProfileRules.Refuses("extensions");
        if (!ProfileRules.Blocks(address)) return false;
        ProfileRules.SayBlocked(address); return true;
    }
}
