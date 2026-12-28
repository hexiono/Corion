using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Corion.Storage;

/// <summary>
/// Linux Secret Service storage through libsecret. Secrets are stored as binary
/// values in the default collection; no plaintext file or application key is used.
/// The synchronous libsecret calls can block while the Secret Service responds.
/// </summary>
public sealed class LibSecretStorage : ISecretStorage
{
    private const string SchemaName = "io.corion.SecretStorage";
    private const string AttributeName = "name";
    private const string Label = "Corion secret";
    private const string ContentType = "application/octet-stream";

    public LibSecretStorage()
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Linux libsecret secret storage is available only on Linux.");
        if (!LibSecretNative.IsAvailable)
            throw new PlatformNotSupportedException(
                "Linux libsecret with the binary SecretValue API is not available.");
    }

    /// <summary>Whether the required Linux native libraries can be loaded.</summary>
    public static bool IsAvailable => OperatingSystem.IsLinux() && LibSecretNative.IsAvailable;

    public void Set(string name, ReadOnlySpan<byte> secret)
    {
        SecretStorageValidation.Name(name);
        SecretStorageValidation.Secret(secret);

        using var schema = new Schema();
        using var attributes = new GHashTable(freeValues: true);
        attributes.Insert(AttributeName, name);
        var value = CreateValue(secret);
        try
        {
            var error = IntPtr.Zero;
            var result = LibSecretNative.secret_password_storev_binary_sync(
                schema.Handle, attributes.Handle, collection: null, Label, value, IntPtr.Zero, out error);
            if (result == 0 || error != IntPtr.Zero)
                throw NativeError("libsecret could not store the secret", error);
        }
        finally { LibSecretNative.secret_value_unref(value); }
    }

    public byte[]? Get(string name)
    {
        SecretStorageValidation.Name(name);

        using var schema = new Schema();
        using var attributes = new GHashTable(freeValues: true);
        attributes.Insert(AttributeName, name);
        var error = IntPtr.Zero;
        var value = LibSecretNative.secret_password_lookupv_binary_sync(
            schema.Handle, attributes.Handle, IntPtr.Zero, out error);
        if (error != IntPtr.Zero)
        {
            if (value != IntPtr.Zero) LibSecretNative.secret_value_unref(value);
            throw NativeError("libsecret could not read the secret", error);
        }
        if (value == IntPtr.Zero) return null;

        try
        {
            var data = LibSecretNative.secret_value_get(value, out var nativeLength);
            var length = nativeLength.ToUInt64();
            if (length > SecretStorageValidation.MaxSecretLength)
                throw new InvalidDataException("The stored libsecret value exceeds the storage limit.");
            if (length != 0 && data == IntPtr.Zero)
                throw new InvalidDataException("libsecret returned an invalid secret buffer.");

            var result = new byte[checked((int)length)];
            try
            {
                if (result.Length != 0) Marshal.Copy(data, result, 0, result.Length);
                return result;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(result);
                throw;
            }
        }
        finally { LibSecretNative.secret_value_unref(value); }
    }

    public void Delete(string name)
    {
        SecretStorageValidation.Name(name);

        using var schema = new Schema();
        using var attributes = new GHashTable(freeValues: true);
        attributes.Insert(AttributeName, name);
        var error = IntPtr.Zero;
        _ = LibSecretNative.secret_password_clearv_sync(
            schema.Handle, attributes.Handle, IntPtr.Zero, out error);
        // A false result without an error means that no matching item existed.
        if (error != IntPtr.Zero) throw NativeError("libsecret could not delete the secret", error);
    }

    private static IntPtr CreateValue(ReadOnlySpan<byte> secret)
    {
        var copy = secret.ToArray();
        var handle = default(GCHandle);
        try
        {
            handle = GCHandle.Alloc(copy, GCHandleType.Pinned);
            var value = LibSecretNative.secret_value_new(
                handle.AddrOfPinnedObject(), new IntPtr(copy.Length), ContentType);
            if (value == IntPtr.Zero)
                throw new InvalidOperationException("libsecret could not allocate a secure secret value.");
            return value;
        }
        finally
        {
            if (handle.IsAllocated) handle.Free();
            CryptographicOperations.ZeroMemory(copy);
        }
    }

    private static InvalidOperationException NativeError(string operation, IntPtr error)
    {
        if (error == IntPtr.Zero) return new InvalidOperationException(operation + " failed without a libsecret error.");
        try
        {
            var nativeError = Marshal.PtrToStructure<GError>(error);
            var message = nativeError.Message == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(nativeError.Message);
            return new InvalidOperationException(
                $"{operation} (libsecret error {nativeError.Code}): {message ?? "unknown error"}");
        }
        finally { LibSecretNative.g_error_free(error); }
    }

    private sealed class Schema : IDisposable
    {
        private IntPtr _handle;

        internal Schema()
        {
            using var definitions = new GHashTable(freeValues: false);
            definitions.Insert(AttributeName, 0); // SECRET_SCHEMA_ATTRIBUTE_STRING
            _handle = LibSecretNative.secret_schema_newv(SchemaName, 0, definitions.Handle);
            if (_handle == IntPtr.Zero)
                throw new InvalidOperationException("libsecret could not create the Corion schema.");
        }

        internal IntPtr Handle => _handle;

        public void Dispose()
        {
            if (_handle == IntPtr.Zero) return;
            LibSecretNative.secret_schema_unref(_handle);
            _handle = IntPtr.Zero;
        }
    }

    private sealed class GHashTable : IDisposable
    {
        private IntPtr _handle;

        internal GHashTable(bool freeValues)
        {
            _handle = LibSecretNative.g_hash_table_new_full(
                LibSecretNative.StringHash, LibSecretNative.StringEqual, LibSecretNative.Free,
                freeValues ? LibSecretNative.Free : IntPtr.Zero);
            if (_handle == IntPtr.Zero)
                throw new InvalidOperationException("GLib could not allocate a libsecret attribute table.");
        }

        internal IntPtr Handle => _handle;

        internal void Insert(string key, string value)
        {
            var nativeKey = LibSecretNative.g_strdup(key);
            var nativeValue = LibSecretNative.g_strdup(value);
            if (nativeKey == IntPtr.Zero || nativeValue == IntPtr.Zero)
            {
                if (nativeKey != IntPtr.Zero) LibSecretNative.g_free(nativeKey);
                if (nativeValue != IntPtr.Zero) LibSecretNative.g_free(nativeValue);
                throw new InvalidOperationException("GLib could not allocate a libsecret attribute.");
            }
            _ = LibSecretNative.g_hash_table_insert(_handle, nativeKey, nativeValue);
        }

        internal void Insert(string key, int value)
        {
            var nativeKey = LibSecretNative.g_strdup(key);
            if (nativeKey == IntPtr.Zero)
                throw new InvalidOperationException("GLib could not allocate a libsecret schema attribute.");
            _ = LibSecretNative.g_hash_table_insert(_handle, nativeKey, (IntPtr)value);
        }

        public void Dispose()
        {
            if (_handle == IntPtr.Zero) return;
            LibSecretNative.g_hash_table_unref(_handle);
            _handle = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GError
    {
        internal uint Domain;
        internal int Code;
        internal IntPtr Message;
    }
}
