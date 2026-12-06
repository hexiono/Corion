using System.Collections;
using System.Diagnostics;
using System.Reflection;
using Corion.Shell;

// CORION_BURN_REPRO=1: two tabs, burn one, then burn the last one; the window must close by itself.
internal static class BurnRepro
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static object? Call(object target, string name, params object?[] args)
    {
        var method = target.GetType().GetMethods(All).First(m => m.Name == name && m.GetParameters().Length >= args.Length && m.GetParameters().Skip(args.Length).All(p => p.HasDefaultValue));
        return method.Invoke(target, method.GetParameters().Select((p, i) => i < args.Length ? args[i] : p.DefaultValue).ToArray());
    }
    static object Get(object target, string name)
    {
        for (var type = target.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetProperty(name, All) is { } property) return property.GetValue(target)!;
            if (type.GetField(name, All) is { } field) return field.GetValue(target)!;
        }
        throw new Exception(name);
    }
    internal static async Task Run(MainWindow window)
    {
        var tabs = (IList)Get(window, "tabs");
        var start = new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Pages", "start.html")).AbsoluteUri;
        await Task.Delay(3000);
        Call(window, "AddTab", start);
        await Task.Delay(3000);
        Console.WriteLine("tabs before: " + tabs.Count);
        var closedTcs = new TaskCompletionSource();
        window.Closed += (_, _) => closedTcs.TrySetResult();
        var watch = Stopwatch.StartNew();
        await (Task)Call(window, "BurnTabAsync", tabs[1])!;
        Console.WriteLine($"first burn done in {watch.ElapsedMilliseconds} ms, tabs {tabs.Count}");
        await Task.Delay(1500);
        watch.Restart();
        var last = (Task)Call(window, "BurnTabAsync", tabs[0])!;
        var done = await Task.WhenAny(closedTcs.Task, Task.Delay(15000));
        Console.WriteLine(done == closedTcs.Task ? $"BURN REPRO: window closed after {watch.ElapsedMilliseconds} ms" : $"BURN REPRO FAIL: window still open, tabs {tabs.Count}, closed={Get(window, "closed")}, closingNativeViews={Get(window, "closingNativeViews")}");
        try { await last.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception e) { Console.WriteLine("burn task: " + e.GetType().Name + " " + e.Message); }
    }
}
