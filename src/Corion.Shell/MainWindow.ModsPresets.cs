using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace Corion.Shell;

public partial class MainWindow
{
    private AppearancePreset[] ReadModsPresets(out string? error)
    {
        error = null;
        try { return services.AppearancePresets.List().Prepend(new AppearancePreset("readability", "Readability", AppearanceOptions.Readability)).ToArray(); }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            error = "Saved appearance presets could not be read. Their original file is preserved. Other Mods controls remain available.";
            return [new AppearancePreset("readability", "Readability", AppearanceOptions.Readability)];
        }
    }
    private static readonly JsonSerializerOptions PresetJson = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 8
    };

    private async Task ManageModsPresetAsync(string action, string json)
    {
        var edit = modsEdit;
        if (edit is null || modsEditLifetime is not { } lifetime) return;
        using var input = JsonDocument.Parse(json);
        var name = input.RootElement.TryGetProperty("name", out var title) ? title.GetString()?.Trim() ?? "" : "";
        var id = input.RootElement.TryGetProperty("id", out var identity) ? identity.GetString() ?? "" : "";
        bool Current() => !closed && modsEdit == edit && !lifetime.IsCancellationRequested;
        modsEditBusy = true; PublishModsEditor();
        try
        {
            if (action is "preset.save" or "preset.export")
            {
                if (name.Length is < 1 or > 80 || name.Any(char.IsControl))
                    throw new ArgumentException("Use a preset name from 1 to 80 characters.");
                var preset = new AppearancePreset(Guid.NewGuid().ToString("N"), name, AppearanceOptions.From(edit.Draft));
                AppearanceOptions.Validate(preset.Options);
                if (action == "preset.save")
                {
                    await Task.Run(() => services.AppearancePresets.Save(preset), lifetime.Token);
                    if (Current()) PublishModsEditor("Named appearance preset saved. Use Save to apply the current design.");
                }
                else
                {
                    var picker = new SaveFileDialog { Filter = "Corion appearance (*.json)|*.json", FileName = "corion-appearance.json", OverwritePrompt = true };
                    if (picker.ShowDialog(this) == true)
                        await ResearchExportService.ExportAsync(JsonSerializer.Serialize(preset, PresetJson), picker.FileName,
                            File.Exists(picker.FileName), Current, lifetime.Token);
                }
            }
            else if (action == "preset.remove")
            {
                if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("Select a saved preset to remove.");
                await Task.Run(() => services.AppearancePresets.Remove(id), lifetime.Token);
                if (Current()) PublishModsEditor("Preset removed from the library. The current design is unchanged.");
            }
            else if (action == "preset.import")
            {
                var picker = new OpenFileDialog { Filter = "Corion appearance (*.json)|*.json" };
                if (picker.ShowDialog(this) != true) return;
                var preset = await Task.Run(() => {
                    using var stream = File.OpenRead(picker.FileName);
                    if (stream.Length > 64 * 1024) throw new InvalidDataException("Preset exceeds 64 KiB.");
                    var value = JsonSerializer.Deserialize<AppearancePreset>(stream, PresetJson) ?? throw new InvalidDataException("Empty preset.");
                    if (value.Name is not { Length: > 0 and <= 80 } || value.Name.Any(char.IsControl) || value.Options is null)
                        throw new InvalidDataException("Invalid appearance preset.");
                    AppearanceOptions.Validate(value.Options); return value;
                }, lifetime.Token);
                if (!Current()) return;
                edit.Update(preset.Options.Apply(edit.Draft));
                RefreshModsPreview();
                PublishModsEditor("Imported appearance for preview. Save applies it; Cancel restores your design. Missing media must be relinked or reset.", replaceDraft: true);
            }
        }
        catch (Exception error) { if (Current()) PublishModsEditor(error.Message); }
        finally
        {
            // An operation from a retired editor must never unlock or publish into its replacement.
            if (modsEdit == edit) { modsEditBusy = false; if (Current()) PublishModsEditor(); }
        }
    }
}
