using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Corion.Storage;

/// <summary>
/// Current-user Windows DPAPI storage. Each named secret is stored as a separate
/// DPAPI ciphertext file; no plaintext or key file is created.
/// </summary>
public sealed class DpapiSecretStorage : ISecretStorage
{
    private const uint UiForbidden = 0x1;
    private const int CiphertextOverheadAllowance = 4096;
    private readonly string _directory;

    public DpapiSecretStorage() : this(DefaultDirectory()) { }

    public DpapiSecretStorage(string directory)
    {
        EnsureWindows();
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("A storage directory is required.", nameof(directory));
        _directory = Path.GetFullPath(directory);
    }

    public void Set(string name, ReadOnlySpan<byte> secret)
    {
        EnsureWindows();
        SecretStorageValidation.Name(name);
        SecretStorageValidation.Secret(secret);

        byte[] encrypted;
        try { encrypted = Protect(secret); }
        catch (CryptographicException error)
        {
            throw new InvalidOperationException("Windows DPAPI could not protect the secret.", error);
        }

        try { WriteEncrypted(PathFor(name), encrypted); }
        finally { CryptographicOperations.ZeroMemory(encrypted); }
    }

    public byte[]? Get(string name)
    {
        EnsureWindows();
        SecretStorageValidation.Name(name);

        var encrypted = ReadEncrypted(PathFor(name));
        if (encrypted is null) return null;
        try
        {
            try { return Unprotect(encrypted); }
            catch (CryptographicException error)
            {
                throw new InvalidDataException("The stored secret cannot be decrypted.", error);
            }
        }
        finally { CryptographicOperations.ZeroMemory(encrypted); }
    }

    public void Delete(string name)
    {
        EnsureWindows();
        SecretStorageValidation.Name(name);
        File.Delete(PathFor(name));
    }

    /// <summary>Protects bytes with current-user DPAPI and returns ciphertext.</summary>
    public byte[] Protect(ReadOnlySpan<byte> plaintext) => Protect(plaintext, ReadOnlySpan<byte>.Empty);

    /// <summary>Protects bytes with current-user DPAPI and optional caller-supplied entropy.</summary>
    public byte[] Protect(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> optionalEntropy)
    {
        EnsureWindows();
        SecretStorageValidation.Secret(plaintext);
        return ProtectCore(plaintext, optionalEntropy);
    }

    /// <summary>Unprotects current-user DPAPI ciphertext. The caller owns and should wipe the result.</summary>
    public byte[] Unprotect(ReadOnlySpan<byte> ciphertext) => Unprotect(ciphertext, ReadOnlySpan<byte>.Empty);

    /// <summary>Unprotects current-user DPAPI ciphertext with optional caller-supplied entropy.</summary>
    public byte[] Unprotect(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> optionalEntropy)
    {
        EnsureWindows();
        return UnprotectCore(ciphertext, optionalEntropy);
    }

    /// <summary>Matches ProtectedData.Protect with CurrentUser scope and optional entropy.</summary>
    public static byte[] ProtectCurrentUser(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> optionalEntropy)
    {
        EnsureWindows();
        SecretStorageValidation.Secret(plaintext);
        return ProtectCore(plaintext, optionalEntropy, uiForbidden: false, description: null);
    }

    /// <summary>Matches ProtectedData.Unprotect with CurrentUser scope and optional entropy.</summary>
    public static byte[] UnprotectCurrentUser(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> optionalEntropy)
    {
        EnsureWindows();
        return UnprotectCore(ciphertext, optionalEntropy, uiForbidden: false);
    }

    private static string DefaultDirectory()
    {
        EnsureWindows();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local))
            throw new InvalidOperationException("The current user's local application-data directory is unavailable.");
        return Path.Combine(local, "Corion", "Secrets");
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows DPAPI secret storage is available only on Windows.");
    }

    private string PathFor(string name)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(name));
        return Path.Combine(_directory, Convert.ToHexString(hash) + ".dpapi");
    }

    private void WriteEncrypted(string path, byte[] encrypted)
    {
        Directory.CreateDirectory(_directory);
        var temporary = Path.Combine(_directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(encrypted);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static byte[]? ReadEncrypted(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length == 0 || stream.Length > SecretStorageValidation.MaxSecretLength + CiphertextOverheadAllowance)
                throw new InvalidDataException("The stored DPAPI ciphertext has an invalid size.");
            var encrypted = new byte[checked((int)stream.Length)];
            stream.ReadExactly(encrypted);
            return encrypted;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static byte[] ProtectCore(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> optionalEntropy,
        bool uiForbidden = true, string? description = "Corion secret")
    {
        var plainCopy = plaintext.ToArray();
        var entropyCopy = optionalEntropy.ToArray();
        var plainHandle = default(GCHandle);
        var entropyHandle = default(GCHandle);
        var entropyPointer = IntPtr.Zero;
        var output = default(DataBlob);
        try
        {
            plainHandle = GCHandle.Alloc(plainCopy, GCHandleType.Pinned);
            entropyHandle = GCHandle.Alloc(entropyCopy, GCHandleType.Pinned);
            entropyPointer = MakeEntropy(entropyCopy, entropyHandle);
            var input = MakeBlob(plainCopy, plainHandle);
            if (!CryptProtectData(ref input, description, entropyPointer, IntPtr.Zero, IntPtr.Zero,
                    uiForbidden ? UiForbidden : 0, out output))
                throw DpapiError("CryptProtectData");
            return CopyOutput(ref output);
        }
        finally
        {
            FreeOutput(ref output);
            if (entropyPointer != IntPtr.Zero) Marshal.FreeHGlobal(entropyPointer);
            if (plainHandle.IsAllocated) plainHandle.Free();
            if (entropyHandle.IsAllocated) entropyHandle.Free();
            CryptographicOperations.ZeroMemory(plainCopy);
            CryptographicOperations.ZeroMemory(entropyCopy);
        }
    }

    private static byte[] UnprotectCore(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> optionalEntropy,
        bool uiForbidden = true)
    {
        var encryptedCopy = ciphertext.ToArray();
        var entropyCopy = optionalEntropy.ToArray();
        var encryptedHandle = default(GCHandle);
        var entropyHandle = default(GCHandle);
        var entropyPointer = IntPtr.Zero;
        var description = IntPtr.Zero;
        var output = default(DataBlob);
        try
        {
            encryptedHandle = GCHandle.Alloc(encryptedCopy, GCHandleType.Pinned);
            entropyHandle = GCHandle.Alloc(entropyCopy, GCHandleType.Pinned);
            entropyPointer = MakeEntropy(entropyCopy, entropyHandle);
            var input = MakeBlob(encryptedCopy, encryptedHandle);
            if (!CryptUnprotectData(ref input, out description, entropyPointer, IntPtr.Zero, IntPtr.Zero,
                    uiForbidden ? UiForbidden : 0, out output))
                throw DpapiError("CryptUnprotectData");
            return CopyOutput(ref output);
        }
        finally
        {
            if (description != IntPtr.Zero) LocalFree(description);
            FreeOutput(ref output);
            if (entropyPointer != IntPtr.Zero) Marshal.FreeHGlobal(entropyPointer);
            if (encryptedHandle.IsAllocated) encryptedHandle.Free();
            if (entropyHandle.IsAllocated) entropyHandle.Free();
            CryptographicOperations.ZeroMemory(encryptedCopy);
            CryptographicOperations.ZeroMemory(entropyCopy);
        }
    }

    private static DataBlob MakeBlob(byte[] bytes, GCHandle handle) => new()
    {
        Length = checked((uint)bytes.Length),
        Data = handle.AddrOfPinnedObject()
    };

    private static IntPtr MakeEntropy(byte[] entropy, GCHandle handle)
    {
        if (entropy.Length == 0) return IntPtr.Zero;
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<DataBlob>());
        try
        {
            Marshal.StructureToPtr(MakeBlob(entropy, handle), pointer, false);
            return pointer;
        }
        catch
        {
            Marshal.FreeHGlobal(pointer);
            throw;
        }
    }

    private static byte[] CopyOutput(ref DataBlob output)
    {
        if (output.Length == 0) return [];
        if (output.Data == IntPtr.Zero) throw new CryptographicException("DPAPI returned an invalid output buffer.");
        var result = new byte[checked((int)output.Length)];
        Marshal.Copy(output.Data, result, 0, result.Length);
        return result;
    }

    private static unsafe void FreeOutput(ref DataBlob output)
    {
        if (output.Data == IntPtr.Zero) return;
        try
        {
            if (output.Length != 0)
                CryptographicOperations.ZeroMemory(new Span<byte>(output.Data.ToPointer(), checked((int)output.Length)));
        }
        finally
        {
            LocalFree(output.Data);
            output = default;
        }
    }

    private static CryptographicException DpapiError(string operation)
    {
        var error = new Win32Exception(Marshal.GetLastWin32Error());
        return new CryptographicException(operation + " failed: " + error.Message, error);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        internal uint Length;
        internal IntPtr Data;
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        [MarshalAs(UnmanagedType.LPWStr)] string? dataDescription,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        uint flags,
        out DataBlob dataOut);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        out IntPtr dataDescription,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        uint flags,
        out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
