namespace Corion.Platform;

internal interface IProcessRunner
{
    Task RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}
