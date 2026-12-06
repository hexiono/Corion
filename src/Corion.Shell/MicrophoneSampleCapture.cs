using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Corion.Shell;

/// <summary>One bounded, explicit microphone sample. No callback, file or recording history.</summary>
internal static class MicrophoneSampleCapture
{
    internal const int SampleRate = 16000, Seconds = 12;
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat { public ushort Format, Channels; public uint Rate, BytesPerSecond; public ushort BlockAlign, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader { public IntPtr Data; public uint Length, Recorded; public UIntPtr User; public uint Flags, Loops; public IntPtr Next; public UIntPtr Reserved; }
    [DllImport("winmm.dll")] private static extern uint waveInOpen(out IntPtr handle, uint device, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] private static extern uint waveInPrepareHeader(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveInUnprepareHeader(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveInAddBuffer(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveInStart(IntPtr handle);
    [DllImport("winmm.dll")] private static extern uint waveInStop(IntPtr handle);
    [DllImport("winmm.dll")] private static extern uint waveInReset(IntPtr handle);
    [DllImport("winmm.dll")] private static extern uint waveInClose(IntPtr handle);
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern uint waveInGetErrorTextW(uint error, StringBuilder text, uint length);

    internal static Task<short[]> CaptureAsync(IProgress<int> progress, CancellationToken cancellation) => Task.Run(async () =>
    {
        cancellation.ThrowIfCancellationRequested();
        var format = new WaveFormat { Format = 1, Channels = 1, Rate = SampleRate, BytesPerSecond = SampleRate * 2, BlockAlign = 2, Bits = 16 };
        Check(waveInOpen(out var handle, uint.MaxValue, ref format, IntPtr.Zero, IntPtr.Zero, 0));
        var buffer = IntPtr.Zero; var headerPointer = IntPtr.Zero; var prepared = false;
        var capacity = SampleRate * Seconds * 2; var headerSize = (uint)Marshal.SizeOf<WaveHeader>();
        try
        {
            buffer = Marshal.AllocHGlobal(capacity); headerPointer = Marshal.AllocHGlobal((int)headerSize);
            Marshal.StructureToPtr(new WaveHeader { Data = buffer, Length = (uint)capacity }, headerPointer, false);
            Check(waveInPrepareHeader(handle, headerPointer, headerSize)); prepared = true;
            Check(waveInAddBuffer(handle, headerPointer, headerSize)); cancellation.ThrowIfCancellationRequested(); Check(waveInStart(handle));
            for (var second = 0; second < Seconds; second++) { progress.Report(Seconds - second); await Task.Delay(1000, cancellation).ConfigureAwait(false); }
            Check(waveInReset(handle)); cancellation.ThrowIfCancellationRequested();
            var header = Marshal.PtrToStructure<WaveHeader>(headerPointer);
            var bytes = (int)Math.Min(header.Recorded, (uint)capacity); bytes -= bytes % 2;
            if (bytes < SampleRate * 3 * 2) throw new InvalidOperationException("Too little microphone audio was captured. Check the input device and Windows microphone settings.");
            var pcm = new short[bytes / 2]; Marshal.Copy(buffer, pcm, 0, pcm.Length); return pcm;
        }
        finally
        {
            waveInStop(handle);
            waveInReset(handle);
            if (prepared) waveInUnprepareHeader(handle, headerPointer, headerSize);
            var closed = waveInClose(handle) == 0;
            // Never release buffers still owned by a failed native device close.
            if (closed)
            {
                if (buffer != IntPtr.Zero) { Marshal.Copy(new byte[capacity], 0, buffer, capacity); Marshal.FreeHGlobal(buffer); }
                if (headerPointer != IntPtr.Zero) Marshal.FreeHGlobal(headerPointer);
            }
            else CrashLog.Write("Microphone device did not acknowledge close; native buffers retained for safety");
        }
    }, cancellation);
    private static void Check(uint result)
    {
        if (result == 0) return;
        var text = new StringBuilder(256); waveInGetErrorTextW(result, text, 256);
        throw new InvalidOperationException("Microphone unavailable. " + text + " Check Windows Settings → Privacy → Microphone and allow desktop apps.");
    }
    internal static void Wipe(short[] samples) => CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(samples.AsSpan()));
}
