using System.Runtime.InteropServices;
using System.Windows.Shell;
using Corion.WindowsIntegration;

namespace Corion.Shell;

internal sealed record JumpListPublication(JumpTask[] Accepted, JumpTask[] Removed, JumpTask[] Rejected,
    string[] RemovedArguments, uint VisibleSlots, string[] Errors);

/// <summary>Publishes explicitly identified links without relying on a process-inferred list ID.</summary>
internal static class NativeJumpListPublisher
{
    private static readonly Guid DestinationListClass = new("77F10CF0-3DB5-4966-B520-B7C54FD35ED6");
    private static readonly Guid CollectionClass = new("2D3468C1-36A7-43B6-AC24-D3F02FD9607A");
    private static readonly Guid ShellLinkInterface = new("000214F9-0000-0000-C000-000000000046");

    internal static JumpListPublication Publish(string appId, string executable, IReadOnlyList<JumpTask> tasks)
    {
        var list = (IDestinationList)Activator.CreateInstance(Type.GetTypeFromCLSID(DestinationListClass, throwOnError: true)!)!;
        IObjectArray? removedObjects = null;
        var accepted = new List<JumpTask>();
        var removed = new List<JumpTask>();
        var rejected = new List<JumpTask>();
        var errors = new List<string>();
        var removedArguments = new HashSet<string>(StringComparer.Ordinal);
        var begun = false;
        var committed = false;
        try
        {
            list.SetAppID(appId);
            var arrayId = typeof(IObjectArray).GUID;
            list.BeginList(out var slots, ref arrayId, out removedObjects);
            begun = true;
            removedObjects.GetCount(out var count);
            for (uint index = 0; index < count; index++)
            {
                object? link = null;
                try
                {
                    var linkId = ShellLinkInterface;
                    removedObjects.GetAt(index, ref linkId, out link);
                    if (ShortcutIdentity.TryReadTaskArguments(link, executable, out var arguments))
                        removedArguments.Add(arguments);
                }
                catch (COMException) { /* A removed ShellItem is not a Corion command link. */ }
                finally { Release(link); }
            }

            // Tasks are published independently of optional history categories.
            // Windows privacy/category rejection must not hide basic actions.
            var groups = tasks.GroupBy(task => task.CustomCategory ?? string.Empty)
                .OrderBy(group => group.Key.Length == 0 ? 0 : 1);
            foreach (var group in groups)
            {
                var collection = (IObjectCollection)Activator.CreateInstance(Type.GetTypeFromCLSID(CollectionClass, throwOnError: true)!)!;
                var links = new List<object>();
                var candidates = new List<JumpTask>();
                try
                {
                    foreach (var task in group)
                    {
                        if (removedArguments.Contains(task.Arguments)) { removed.Add(task); continue; }
                        try
                        {
                            var link = ShortcutIdentity.CreateTaskLink(task.ApplicationPath, task.Arguments, task.Title,
                                task.Description, task.WorkingDirectory, appId);
                            links.Add(link);
                            collection.AddObject(link);
                            candidates.Add(task);
                        }
                        catch (COMException error)
                        {
                            rejected.Add(task);
                            errors.Add($"Link creation: 0x{error.HResult:X8}");
                        }
                    }
                    if (candidates.Count == 0) continue;
                    var array = (IObjectArray)collection;
                    var result = group.Key.Length == 0 ? list.AddUserTasks(array) : list.AppendCategory(group.Key, array);
                    if (result >= 0) accepted.AddRange(candidates);
                    else
                    {
                        rejected.AddRange(candidates);
                        errors.Add($"{(group.Key.Length == 0 ? "Tasks" : group.Key)}: 0x{result:X8}");
                    }
                }
                finally
                {
                    Release(collection);
                    foreach (var link in links) Release(link);
                }
            }
            list.CommitList();
            committed = true;
            return new(accepted.ToArray(), removed.ToArray(), rejected.ToArray(), removedArguments.ToArray(), slots, errors.ToArray());
        }
        finally
        {
            if (begun && !committed)
            {
                try { list.AbortList(); } catch (COMException) { }
            }
            Release(removedObjects);
            Release(list);
        }
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
    }

    [ComImport, Guid("6332DEBF-87B5-4670-90C0-5E57B408A49E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDestinationList
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        void BeginList(out uint minimumSlots, ref Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out IObjectArray removed);
        [PreserveSig] int AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string name, IObjectArray items);
        [PreserveSig] int AppendKnownCategory(uint category);
        [PreserveSig] int AddUserTasks(IObjectArray items);
        void CommitList();
        void GetRemovedDestinations(ref Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out IObjectArray removed);
        void DeleteList([MarshalAs(UnmanagedType.LPWStr)] string appId);
        void AbortList();
    }

    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        void GetCount(out uint count);
        void GetAt(uint index, ref Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out object value);
    }

    [ComImport, Guid("5632B1A4-E38A-400A-928A-D4CD63230295"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectCollection
    {
        void GetCount(out uint count);
        void GetAt(uint index, ref Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out object value);
        void AddObject([MarshalAs(UnmanagedType.IUnknown)] object value);
        void AddFromArray(IObjectArray source);
        void RemoveObjectAt(uint index);
        void Clear();
    }
}
