# Splits one process's memory by kind (like Sysinternals VMMap, without downloading it):
# image (exe/dll code), mapped files, private (heaps, GC heap, Chromium allocations).
# Shows committed and resident (working set) sizes, plus the biggest image modules.
param([Parameter(Mandatory)][int]$ProcessId, [int]$TopModules = 12)
Add-Type -TypeDefinition @"
using System; using System.Runtime.InteropServices; using System.Collections.Generic;
public static class MemMap {
  [StructLayout(LayoutKind.Sequential)] public struct MBI { public IntPtr BaseAddress, AllocationBase; public uint AllocationProtect; public ushort PartitionId; public IntPtr RegionSize; public uint State, Protect, Type; }
  [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint a, bool b, int pid);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  [DllImport("kernel32.dll")] static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MBI mbi, IntPtr len);
  [DllImport("psapi.dll", CharSet=CharSet.Unicode)] static extern uint GetMappedFileNameW(IntPtr h, IntPtr addr, System.Text.StringBuilder sb, uint n);
  [StructLayout(LayoutKind.Sequential)] public struct WSEX { public IntPtr VirtualAddress; public IntPtr Attributes; }
  [DllImport("psapi.dll")] static extern bool QueryWorkingSetEx(IntPtr h, [In, Out] WSEX[] pv, int cb);
  public static Dictionary<string,long[]> Run(int pid, Dictionary<string,long[]> modules) {
    var r = new Dictionary<string,long[]>(); IntPtr h = OpenProcess(0x0410, false, pid);
    if (h == IntPtr.Zero) throw new Exception("OpenProcess failed");
    long addr = 0; MBI m; var sb = new System.Text.StringBuilder(1024);
    while (VirtualQueryEx(h, (IntPtr)addr, out m, (IntPtr)Marshal.SizeOf(typeof(MBI))) != IntPtr.Zero) {
      long size = (long)m.RegionSize;
      if (m.State == 0x1000) {
        string kind = m.Type == 0x1000000 ? "image" : m.Type == 0x40000 ? "mapped" : "private";
        long pages = size / 4096; long resident = 0;
        for (long i = 0; i < pages; i += 4096) {
          int n = (int)Math.Min(4096, pages - i); var ws = new WSEX[n];
          for (int j = 0; j < n; j++) ws[j].VirtualAddress = (IntPtr)(addr + (i + j) * 4096);
          if (QueryWorkingSetEx(h, ws, n * Marshal.SizeOf(typeof(WSEX)))) foreach (var w in ws) if (((long)w.Attributes & 1) != 0) resident += 4096;
        }
        if (!r.ContainsKey(kind)) r[kind] = new long[2];
        r[kind][0] += size; r[kind][1] += resident;
        if (kind == "image") { sb.Clear(); GetMappedFileNameW(h, m.AllocationBase, sb, 1024); var name = System.IO.Path.GetFileName(sb.ToString());
          if (!modules.ContainsKey(name)) modules[name] = new long[2]; modules[name][0] += size; modules[name][1] += resident; }
      }
      addr += size; if (addr <= 0) break;
    }
    CloseHandle(h); return r;
  }
}
"@
$mods = New-Object 'System.Collections.Generic.Dictionary[string,long[]]'
$r = [MemMap]::Run($ProcessId, $mods)
$r.GetEnumerator() | ForEach-Object { [pscustomobject]@{ Kind = $_.Key; CommittedMB = [math]::Round($_.Value[0] / 1MB); ResidentMB = [math]::Round($_.Value[1] / 1MB) } } | Sort-Object ResidentMB -Descending | Format-Table -AutoSize | Out-String
"Top image modules (resident MB):"
$mods.GetEnumerator() | Sort-Object { $_.Value[1] } -Descending | Select-Object -First $TopModules | ForEach-Object { "  {0,-40} {1,6}" -f $_.Key, [math]::Round($_.Value[1] / 1MB, 1) }
