using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Corion.Shell;

internal sealed class BraveNativeEngine : SafeHandleZeroOrMinusOneIsInvalid
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    private BraveNativeEngine() : base(true) { }

    /// <summary>
    /// Builds the engine from the filter lists. The configuration JSON
    /// ({"lists":[{"text":…,"permissionMask":n}],"resources":[…]}) is written straight into one
    /// plain buffer: JsonSerializer would build it (~10 M characters) in ArrayPool buffers that .NET
    /// then keeps for reuse (measured 26 Nov 2026: 2×16 MB byte[] + 32 MB char[] held for good).
    /// </summary>
    internal static BraveNativeEngine Create(IReadOnlyList<(string Text, byte PermissionMask)> lists, string resourcesJson)
    {
        long estimate = resourcesJson.Length + 1024;
        foreach (var list in lists) estimate += list.Text.Length + 64;
        var output = new MemoryStream((int)Math.Min(int.MaxValue / 2, estimate + estimate / 8));
        var scratch = new byte[64 * 1024];
        Ascii(output, "{\"lists\":[");
        for (var i = 0; i < lists.Count; i++)
        {
            Ascii(output, i == 0 ? "{\"text\":\"" : ",{\"text\":\"");
            WriteEscaped(output, lists[i].Text, scratch);
            Ascii(output, "\",\"permissionMask\":" + lists[i].PermissionMask.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}");
        }
        Ascii(output, "],\"resources\":");
        WriteUtf8(output, resourcesJson, scratch);
        Ascii(output, "}");
        output.WriteByte(0); // the native side reads a NUL-terminated UTF-8 string
        var pointer = Native.CreateUtf8(output.GetBuffer());
        if (pointer == IntPtr.Zero) throw new InvalidOperationException("Brave's engine could not load the filter bundle.");
        var engine = new BraveNativeEngine();
        engine.SetHandle(pointer);
        return engine;
    }

    private static void Ascii(MemoryStream output, string text) { foreach (var c in text) output.WriteByte((byte)c); }

    /// <summary>JSON string content: escapes quote, backslash and control characters; everything else as UTF-8.</summary>
    private static void WriteEscaped(MemoryStream output, string text, byte[] scratch)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c != '"' && c != '\\' && c >= ' ') continue;
            WriteUtf8(output, text.AsSpan(start, i - start), scratch);
            switch (c)
            {
                case '"': Ascii(output, "\\\""); break;
                case '\\': Ascii(output, "\\\\"); break;
                case '\n': Ascii(output, "\\n"); break;
                case '\r': Ascii(output, "\\r"); break;
                case '\t': Ascii(output, "\\t"); break;
                default: Ascii(output, "\\u" + ((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture)); break;
            }
            start = i + 1;
        }
        WriteUtf8(output, text.AsSpan(start), scratch);
    }

    private static void WriteUtf8(MemoryStream output, ReadOnlySpan<char> text, byte[] scratch)
    {
        // 16K characters encode to at most 48 KB; never split a surrogate pair between chunks.
        while (!text.IsEmpty)
        {
            var take = Math.Min(text.Length, 16 * 1024);
            if (take < text.Length && char.IsHighSurrogate(text[take - 1])) take--;
            var written = System.Text.Encoding.UTF8.GetBytes(text[..take], scratch);
            output.Write(scratch, 0, written);
            text = text[take..];
        }
    }

    internal NetworkDecision Check(string url, string sourceUrl, string requestType, string method) =>
        Read<NetworkDecision>(Native.Check(this, JsonSerializer.Serialize(new { url, sourceUrl, requestType, method }, Json))) ?? new();

    internal CosmeticRules Cosmetics(string url) => Read<CosmeticRules>(Native.Cosmetics(this, url)) ?? new();

    internal string[] Selectors(string[] classes, string[] ids, string[] exceptions) =>
        Read<string[]>(Native.Selectors(this, JsonSerializer.Serialize(new { classes, ids, exceptions }, Json))) ?? [];

    private static T? Read<T>(IntPtr pointer)
    {
        if (pointer == IntPtr.Zero) return default;
        try
        {
            var json = Marshal.PtrToStringUTF8(pointer);
            return json is null ? default : JsonSerializer.Deserialize<T>(json, Json);
        }
        finally { Native.FreeString(pointer); }
    }

    protected override bool ReleaseHandle() { Native.Destroy(handle); return true; }

    private static class Native
    {
        private const string Library = "corion_adblock.dll";
        // NUL-terminated UTF-8 bytes; a blittable byte[] is pinned and passed as a pointer, no copy.
        [DllImport(Library, EntryPoint = "corion_adblock_create", CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr CreateUtf8(byte[] configuration);
        [DllImport(Library, EntryPoint = "corion_adblock_check", CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr Check(BraveNativeEngine engine, [MarshalAs(UnmanagedType.LPUTF8Str)] string request);
        [DllImport(Library, EntryPoint = "corion_adblock_cosmetics", CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr Cosmetics(BraveNativeEngine engine, [MarshalAs(UnmanagedType.LPUTF8Str)] string url);
        [DllImport(Library, EntryPoint = "corion_adblock_selectors", CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr Selectors(BraveNativeEngine engine, [MarshalAs(UnmanagedType.LPUTF8Str)] string request);
        [DllImport(Library, EntryPoint = "corion_adblock_destroy", CallingConvention = CallingConvention.Cdecl)]
        internal static extern void Destroy(IntPtr engine);
        [DllImport(Library, EntryPoint = "corion_adblock_free_string", CallingConvention = CallingConvention.Cdecl)]
        internal static extern void FreeString(IntPtr result);
    }
}

internal sealed class NetworkDecision
{
    public NetworkDecision() { }
    public bool Matched { get; set; }
    public bool Exception { get; set; }
    public string? Redirect { get; set; }
    public string? RewrittenUrl { get; set; }
    public string? Error { get; set; }
}

internal sealed class CosmeticRules
{
    public CosmeticRules() { }
    public string[] HideSelectors { get; set; } = [];
    public string[] Exceptions { get; set; } = [];
    public bool Generichide { get; set; }
    public string InjectedScript { get; set; } = string.Empty;
    public JsonElement[] ProceduralActions { get; set; } = [];
}
