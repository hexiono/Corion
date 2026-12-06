namespace Corion.Shell;

/// <summary>Benchmarks only: CORION_BENCH_OFF=a,b turns named parts off to measure their cost. Never set by Corion.</summary>
internal static class BenchSwitches
{
    private static readonly string[] OffList =
        (Environment.GetEnvironmentVariable("CORION_BENCH_OFF") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    internal static bool Off(string name) => Array.IndexOf(OffList, name) >= 0;
}
