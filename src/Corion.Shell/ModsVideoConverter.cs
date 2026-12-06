using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace Corion.Shell;

/// <summary>Profile-local, hash-pinned optional converter; never modifies the chosen source.</summary>
internal static class ModsVideoConverter
{
    internal const string ArchiveUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/autobuild-2026-09-30-13-08/ffmpeg-n8.1.3-9-g29e619e767-win64-lgpl-shared-8.1.zip";
    internal const string ArchiveSha256 = "3e47bda1607740550141e37c0e49d1e5182b34699f15adfd137ee266d346811a";
    internal const long ArchiveBytes = 80_733_362;
    private const string SourceCommit = "29e619e767cde9045a75c29bc9a8278ae7b3a98b";
    private static readonly SemaphoreSlim SetupGate = new(1, 1);
    private static readonly SemaphoreSlim ConversionGate = new(1, 1);
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static string ToolsDirectory => ProfilePaths.FilePath("Mods", "Tools", "ffmpeg-8.1.3-29e619e767");
    private sealed record CachedToolFile(string Name, string Sha256);
    private sealed record ToolManifest(string ArchiveSha256, CachedToolFile[] Files);

    internal sealed record ShortcutConversion(int Width, int Height, double Duration);
    internal static async Task ConvertTabSkinAsync(string source, string clip, string poster,
        IProgress<string> progress, CancellationToken cancellation)
    {
        await ConversionGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var executable = await EnsureConverterAsync(progress, cancellation).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var probe = await RunShortcutProcessAsync(executable, ["-nostdin","-hide_banner","-max_alloc","67108864",
                "-protocol_whitelist","file,pipe","-i",Path.GetFullPath(source)], progress, timeout.Token, true).ConfigureAwait(false);
            var match = Regex.Match(probe, @"Duration:\s*(\d{1,3}):(\d{2}):(\d{2}(?:\.\d+)?)", RegexOptions.CultureInvariant);
            if (!match.Success) throw new IOException("This MP4 has no readable duration.");
            var duration = int.Parse(match.Groups[1].Value)*3600 + int.Parse(match.Groups[2].Value)*60 +
                double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            if (duration <= 0 || duration > 10.05) throw new ArgumentException("Tab MP4 clips must be no longer than 10 seconds.");
            progress.Report("Creating a muted native tab loop and poster…");
            await RunShortcutProcessAsync(executable, ["-nostdin","-hide_banner","-loglevel","error","-max_alloc","67108864",
                "-protocol_whitelist","file,pipe","-i",Path.GetFullPath(source),"-map","0:v:0","-an","-sn","-dn",
                "-t","10","-vf","scale=480:96:force_original_aspect_ratio=increase,crop=480:96,fps=24",
                "-c:v","h264_mf","-hw_encoding","0","-b:v","700k","-pix_fmt","yuv420p","-threads","2",
                "-movflags","+faststart","-fs","3145728","-n",clip], progress, timeout.Token).ConfigureAwait(false);
            if (!File.Exists(clip) || new FileInfo(clip).Length is <= 0 or > 3L*1024*1024)
                throw new IOException("The normalized tab video could not fit within 3 MiB.");
            await RunShortcutProcessAsync(executable, ["-nostdin","-hide_banner","-loglevel","error","-protocol_whitelist","file,pipe",
                "-i",clip,"-frames:v","1","-an","-sn","-dn","-threads","2","-n",poster],progress,timeout.Token).ConfigureAwait(false);
            if (!File.Exists(poster) || new FileInfo(poster).Length is <= 0 or > 512L*1024)
                throw new IOException("The tab poster could not be produced.");
        }
        finally { ConversionGate.Release(); }
    }

    /// <summary>Explicit tile purpose: GIF/MP4/WebM, short muted VP9 and a selected PNG poster.</summary>
    internal static async Task<ShortcutConversion> ConvertShortcutAsync(string source, string clip, string poster,
        ShortcutImportOptions options, IProgress<string> progress, CancellationToken cancellation)
    {
        if (!double.IsFinite(options.Start) || options.Start is < 0 or > 86400 ||
            !double.IsFinite(options.Duration) || options.Duration is <= 0 or > 10 ||
            !double.IsFinite(options.Poster) || options.Poster < 0 || options.Poster > options.Duration)
            throw new ArgumentException("Choose a start time, a loop up to 10 seconds and a poster within that loop.");
        await ConversionGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var executable = await EnsureConverterAsync(progress, cancellation).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var probe = await RunShortcutProcessAsync(executable, ["-nostdin", "-hide_banner", "-max_alloc", "67108864",
                "-protocol_whitelist", "file,pipe", "-i", Path.GetFullPath(source)], progress, timeout.Token, acceptProbeFailure: true).ConfigureAwait(false);
            var dimensions = Regex.Match(probe, @"Video:[^\r\n]*?\b(\d{1,6})x(\d{1,6})\b", RegexOptions.CultureInvariant);
            var length = Regex.Match(probe, @"Duration:\s*(\d{1,3}):(\d{2}):(\d{2}(?:\.\d+)?)", RegexOptions.CultureInvariant);
            if (!dimensions.Success || !int.TryParse(dimensions.Groups[1].Value, out var width) || !int.TryParse(dimensions.Groups[2].Value, out var height) ||
                width < 1 || height < 1 || (long)width * height > 16_000_000 || !length.Success)
                throw new IOException("This media has unsupported dimensions or duration (maximum 16 megapixels).");
            var sourceDuration = double.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 +
                double.Parse(length.Groups[2].Value, CultureInfo.InvariantCulture) * 60 + double.Parse(length.Groups[3].Value, CultureInfo.InvariantCulture);
            if (options.Start >= sourceDuration) throw new ArgumentException($"Start must be before the end of this {sourceDuration:F2} second clip.");
            var duration = Math.Min(options.Duration, sourceDuration - options.Start);
            if (duration < 1d / 24) throw new ArgumentException("Choose a segment at least one frame long.");
            var frames = Math.Max(1, (int)Math.Floor(duration * 24));
            var normalizedDuration = frames / 24d;
            if (options.Poster >= normalizedDuration && options.Poster > 0) throw new ArgumentException($"Choose a poster before {normalizedDuration:F2} seconds into this segment.");
            string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
            progress.Report($"Converting {options.Start:F2}–{options.Start + duration:F2}s to a muted 256px / 24fps cover…");
            await RunShortcutProcessAsync(executable, ["-nostdin", "-hide_banner", "-loglevel", "error", "-nostats", "-progress", "pipe:1",
                "-max_alloc", "67108864", "-threads", "2", "-protocol_whitelist", "file,pipe", "-ss", Number(options.Start), "-i", Path.GetFullPath(source),
                "-map", "0:v:0", "-an", "-sn", "-dn", "-t", Number(duration), "-frames:v", frames.ToString(CultureInfo.InvariantCulture),
                "-vf", "scale=256:256:force_original_aspect_ratio=decrease:force_divisible_by=2,fps=24", "-c:v", "libvpx-vp9", "-deadline", "realtime",
                "-cpu-used", "6", "-row-mt", "1", "-threads", "2", "-b:v", "350k", "-maxrate", "700k", "-bufsize", "1400k", "-pix_fmt", "yuv420p", "-fs", "4194305", "-n", clip],
                progress, timeout.Token).ConfigureAwait(false);
            if (!File.Exists(clip) || new FileInfo(clip).Length is <= 0 or > 4L * 1024 * 1024) throw new IOException("The cover could not fit within 4 MB. Choose a shorter segment.");
            // Generate from the normalized clip so the poster exactly matches its crop/colors.
            var selectedPoster = Math.Min(options.Poster, Math.Max(0, normalizedDuration - 1d / 24));
            await RunShortcutProcessAsync(executable, ["-nostdin", "-hide_banner", "-loglevel", "error", "-max_alloc", "67108864", "-threads", "2",
                "-protocol_whitelist", "file,pipe", "-ss", Number(selectedPoster), "-i", clip, "-map", "0:v:0", "-frames:v", "1", "-an", "-sn", "-dn", "-threads", "2", "-n", poster],
                progress, timeout.Token).ConfigureAwait(false);
            if (!File.Exists(poster) || new FileInfo(poster).Length is <= 0 or > 512L * 1024) throw new IOException("The selected poster frame could not be created within 512 KB.");
            using var input = File.OpenRead(poster);
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            if (frame.PixelWidth is < 1 or > 256 || frame.PixelHeight is < 1 or > 256) throw new IOException("The normalized cover dimensions are invalid.");
            cancellation.ThrowIfCancellationRequested();
            progress.Report("Muted animation and selected poster are ready.");
            return new(frame.PixelWidth, frame.PixelHeight, normalizedDuration);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { throw new IOException("Shortcut conversion exceeded ten minutes. Choose a shorter source and retry."); }
        finally { ConversionGate.Release(); }
    }

    private static async Task<string> RunShortcutProcessAsync(string executable, string[] arguments,
        IProgress<string> progress, CancellationToken cancellation, bool acceptProbeFailure = false)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = ToolsDirectory };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        if (!process.Start()) throw new IOException("The local shortcut converter could not start.");
        using var kill = cancellation.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { } });
        var errors = ReadLimitedErrorAsync(process.StandardError, cancellation);
        var output = ReadConversionProgressAsync(process.StandardOutput, progress, Stopwatch.StartNew(), cancellation);
        try { await process.WaitForExitAsync(cancellation).ConfigureAwait(false); await output.ConfigureAwait(false); }
        catch (OperationCanceledException) { try { await process.WaitForExitAsync().WaitObservedAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch (TimeoutException) { } throw; }
        var error = await errors.ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        if (!acceptProbeFailure && process.ExitCode != 0) throw new IOException("This media could not be converted. " + error.Trim());
        return error;
    }

    internal static async Task<string> ImportMp4Async(string source, IProgress<string> progress, CancellationToken cancellation)
    {
        var sourceInfo = new FileInfo(source);
        if (!sourceInfo.Exists || sourceInfo.Length is <= 0 or > 200L * 1024 * 1024 || sourceInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new ArgumentException("Choose a regular local MP4 file up to 200 MB.");
        await ConversionGate.WaitAsync(cancellation).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            var executable = await EnsureConverterAsync(progress, cancellation).ConfigureAwait(false);
            var imports = ProfilePaths.FilePath("Mods", "Import");
            ModsMediaStore.RejectLinkedAncestors(imports); Directory.CreateDirectory(imports);
            temporary = Path.Combine(imports, Guid.NewGuid().ToString("N") + ".webm");
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = ToolsDirectory
            };
            string[] arguments = ["-nostdin", "-hide_banner", "-loglevel", "error", "-nostats", "-progress", "pipe:1",
                "-protocol_whitelist", "file,pipe", "-i", Path.GetFullPath(source), "-map", "0:v:0", "-an", "-sn", "-dn",
                "-t", "120", "-vf", "scale='min(1920,iw)':'min(1080,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2,fps=30",
                "-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "6", "-row-mt", "1", "-threads", "2",
                "-b:v", "1800k", "-maxrate", "2500k", "-bufsize", "5000k", "-pix_fmt", "yuv420p", "-fs", "209715200", "-n", temporary];
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            using var process = new Process { StartInfo = start };
            if (!process.Start()) throw new IOException("The local video converter could not start.");
            using var kill = timeout.Token.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { } });
            var clock = Stopwatch.StartNew();
            progress.Report("Converting MP4 to muted WebM (up to 1080p, 30 fps, 2 minutes)…");
            var errors = ReadLimitedErrorAsync(process.StandardError, timeout.Token);
            var updates = ReadConversionProgressAsync(process.StandardOutput, progress, clock, timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); await updates.ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { await process.WaitForExitAsync().WaitObservedAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch (TimeoutException) { }
                if (!cancellation.IsCancellationRequested) throw new IOException("Video conversion exceeded 10 minutes. Choose a shorter or smaller MP4.");
                throw;
            }
            var error = await errors.ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new IOException("This MP4 could not be converted. " + error.Trim());
            var resultInfo = new FileInfo(temporary);
            if (!resultInfo.Exists || resultInfo.Length is <= 0 or >= 200L * 1024 * 1024)
                throw new IOException("The converted wallpaper is empty or exceeded 200 MB.");
            var result = await Task.Run(() => ModsMediaStore.Import(temporary, false, cancellation), cancellation).ConfigureAwait(false);
            progress.Report($"MP4 converted to WebM: {resultInfo.Length / (1024d * 1024):F1} MB in {clock.Elapsed.TotalSeconds:F0} seconds.");
            return result;
        }
        finally
        {
            try { if (temporary is not null && File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { System.Diagnostics.Trace.TraceWarning("Temporary video cleanup failed: {0}", error.Message); }
            finally { ConversionGate.Release(); }
        }
    }

    private static async Task<string> EnsureConverterAsync(IProgress<string> progress, CancellationToken cancellation)
    {
        await SetupGate.WaitAsync(cancellation).ConfigureAwait(false);
        string? archivePath = null;
        var extracted = new List<string>();
        try
        {
            ModsMediaStore.RejectLinkedAncestors(ToolsDirectory); Directory.CreateDirectory(ToolsDirectory);
            var manifestPath = Path.Combine(ToolsDirectory, "verified.json");
            if (File.Exists(manifestPath))
            {
                var manifest = JsonSerializer.Deserialize<ToolManifest>(await File.ReadAllTextAsync(manifestPath, cancellation).ConfigureAwait(false));
                if (manifest is null || manifest.ArchiveSha256 != ArchiveSha256 || manifest.Files is null || manifest.Files.Length is 0 or > 32 ||
                    !manifest.Files.Any(file => file?.Name == "ffmpeg.exe"))
                    throw new IOException("The cached converter metadata is invalid. Remove this profile's Mods/Tools cache and retry.");
                foreach (var file in manifest.Files)
                {
                    if (file is null || string.IsNullOrEmpty(file.Name) || Path.GetFileName(file.Name) != file.Name || file.Sha256 is null || file.Sha256.Length != 64)
                        throw new IOException("The cached converter metadata is invalid.");
                    var path = Path.Combine(ToolsDirectory, file.Name);
                    ModsMediaStore.RejectLinkedAncestors(path);
                    using var input = File.OpenRead(path);
                    var actual = Convert.ToHexString(await SHA256.HashDataAsync(input, cancellation).ConfigureAwait(false)).ToLowerInvariant();
                    if (actual != file.Sha256) throw new IOException("The cached converter failed its integrity check. Remove this profile's Mods/Tools cache and retry.");
                }
                return Path.Combine(ToolsDirectory, "ffmpeg.exe");
            }
            archivePath = Path.Combine(ToolsDirectory, "download-" + Guid.NewGuid().ToString("N") + ".zip");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation); timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var clock = Stopwatch.StartNew();
            progress.Report("First MP4 import downloads an 80,733,362 byte converter (77.0 MB). Your video stays on this computer.");
            using var response = await Http.GetAsync(ArchiveUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is { } announced && announced != ArchiveBytes)
                throw new IOException("The pinned converter download has an unexpected size.");
            await using (var network = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
            await using (var output = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buffer = new byte[65536]; long received = 0, lastUpdate = 0;
                int count;
                while ((count = await network.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    received += count; if (received > ArchiveBytes) throw new IOException("The converter download exceeded its pinned size.");
                    await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
                    if (clock.ElapsedMilliseconds - lastUpdate > 250)
                    { lastUpdate = clock.ElapsedMilliseconds; progress.Report($"Converter: {received:N0} / {ArchiveBytes:N0} bytes ({received * 100 / ArchiveBytes}%), {clock.Elapsed.TotalSeconds:F0} seconds."); }
                }
                if (received != ArchiveBytes) throw new IOException("The converter download was incomplete.");
            }
            using (var input = File.OpenRead(archivePath))
                if (Convert.ToHexString(await SHA256.HashDataAsync(input, cancellation).ConfigureAwait(false)).ToLowerInvariant() != ArchiveSha256)
                    throw new IOException("The converter failed its pinned SHA-256 check.");
            progress.Report($"Downloaded {ArchiveBytes:N0} bytes in {clock.Elapsed.TotalSeconds:F0} seconds. Preparing converter…");
            using var archive = ZipFile.OpenRead(archivePath);
            long extractedBytes = 0;
            foreach (var entry in archive.Entries)
            {
                cancellation.ThrowIfCancellationRequested();
                var name = Path.GetFileName(entry.FullName);
                var normalized = entry.FullName.Replace('\\', '/');
                var binary = normalized.Contains("/bin/", StringComparison.Ordinal) && (name == "ffmpeg.exe" || name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
                var notice = name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase) || name.StartsWith("COPYING", StringComparison.OrdinalIgnoreCase) || name.StartsWith("README", StringComparison.OrdinalIgnoreCase);
                if (!binary && !notice) continue;
                if (name.Length is 0 or > 180 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || entry.Length > 256L * 1024 * 1024)
                    throw new IOException("The converter archive contains an invalid file.");
                extractedBytes += entry.Length;
                if (extractedBytes > 350L * 1024 * 1024) throw new IOException("The converter archive exceeded its extraction limit.");
                var target = Path.GetFullPath(Path.Combine(ToolsDirectory, name));
                if (!string.Equals(Path.GetDirectoryName(target), ToolsDirectory, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The converter archive attempted to leave its cache folder.");
                if (extracted.Contains(target, StringComparer.OrdinalIgnoreCase)) continue;
                ModsMediaStore.RejectLinkedAncestors(target);
                await using var input = entry.Open();
                await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
                extracted.Add(target); await input.CopyToAsync(output, cancellation).ConfigureAwait(false);
            }
            if (!File.Exists(Path.Combine(ToolsDirectory, "ffmpeg.exe")) || !extracted.Any(path => Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase)))
                throw new IOException("The converter archive did not contain its expected executable and libraries.");
            var files = new List<CachedToolFile>();
            foreach (var path in extracted)
            {
                using var input = File.OpenRead(path);
                files.Add(new(Path.GetFileName(path), Convert.ToHexString(await SHA256.HashDataAsync(input, cancellation).ConfigureAwait(false)).ToLowerInvariant()));
            }
            var sourceNotice = $"FFmpeg 8.1.3-9-g29e619e767 (LGPL shared build), BtbN September 2026 monthly release.\nArchive: {ArchiveUrl}\nArchive SHA-256: {ArchiveSha256}\nFFmpeg source commit: {SourceCommit}\nMatching FFmpeg source: https://github.com/FFmpeg/FFmpeg/archive/{SourceCommit}.zip\nBuild recipe and dependency sources: https://github.com/BtbN/FFmpeg-Builds/tree/autobuild-2026-09-30-13-08\nFFmpeg project and license information: https://ffmpeg.org/legal.html\nThe original build's license/readme files are retained beside this notice.\n";
            await File.WriteAllTextAsync(Path.Combine(ToolsDirectory, "CORION_SOURCE_NOTICE.txt"), sourceNotice, cancellation).ConfigureAwait(false);
            var temporaryManifest = manifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporaryManifest, JsonSerializer.Serialize(new ToolManifest(ArchiveSha256, files.ToArray())), cancellation).ConfigureAwait(false);
                File.Move(temporaryManifest, manifestPath, true);
            }
            finally { if (File.Exists(temporaryManifest)) File.Delete(temporaryManifest); }
            return Path.Combine(ToolsDirectory, "ffmpeg.exe");
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { foreach (var path in extracted) if (File.Exists(path)) File.Delete(path); throw new IOException("Converter setup exceeded three minutes. Check your connection and retry."); }
        catch
        { foreach (var path in extracted) if (File.Exists(path)) File.Delete(path); throw; }
        finally
        {
            try { if (archivePath is not null && File.Exists(archivePath)) File.Delete(archivePath); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { System.Diagnostics.Trace.TraceWarning("Temporary converter cleanup failed: {0}", error.Message); }
            finally { SetupGate.Release(); }
        }
    }

    private static async Task<string> ReadLimitedErrorAsync(StreamReader input, CancellationToken cancellation)
    {
        var message = new StringBuilder(); var buffer = new char[512]; int count;
        while ((count = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
            if (message.Length < 4096) message.Append(buffer, 0, Math.Min(count, 4096 - message.Length));
        return message.ToString();
    }
    private static async Task ReadConversionProgressAsync(StreamReader input, IProgress<string> progress, Stopwatch clock, CancellationToken cancellation)
    {
        while (await input.ReadLineAsync(cancellation).ConfigureAwait(false) is { } line)
            if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line[12..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var microseconds))
                progress.Report($"Converting: {microseconds / 1_000_000d:F1} video seconds; {clock.Elapsed.TotalSeconds:F0} seconds elapsed.");
    }
}
