using System.ComponentModel;
using System.Diagnostics;

namespace Corion.Platform;

internal sealed class ProcessRunner : IProcessRunner
{
    public async Task RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        bool started;
        try
        {
            started = process.Start();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"Could not start '{fileName}'. The platform command is unavailable or could not be launched.", error);
        }

        if (!started)
            throw new InvalidOperationException(
                $"Could not start '{fileName}'. The platform command is unavailable or could not be launched.");

        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            TryKill(process);
            throw;
        }

        var output = await Task.WhenAll(standardOutput, standardError).ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            var detail = output[1].Trim();
            throw new InvalidOperationException(
                $"'{fileName}' exited with code {process.ExitCode}." +
                (detail.Length == 0 ? "" : " " + detail));
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // The process may have exited between the wait and the kill.
        }
    }
}
