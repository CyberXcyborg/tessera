#if ANDROID
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
#else
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
#endif
using System.Text;

namespace Tessera.Storage;

/// <summary>
/// Encrypts the sign-in to a server with a key that the system keeps for this user: Keychain on macOS, DPAPI on Windows,
/// the keyring (Secret Service) on Linux, Keystore on Android. A copy of the file alone is useless on another computer.
/// </summary>
public static class Vault
{
    /// <summary>Null when the system has no protected storage. The secret must then not be written to the disk at all.</summary>
    public static string? Seal(string secret)
    {
        try
        {
            var bytes = Encrypt(Encoding.UTF8.GetBytes(secret));
            return bytes is null ? null : Convert.ToBase64String(bytes);
        }
        catch (Exception e) { Report(e); return null; }
    }

    /// <summary>Null when it was sealed on another computer, or the user did not unlock the keyring.</summary>
    public static string? Open(string? box)
    {
        if (box is null) return null;
        try { return Decrypt(Convert.FromBase64String(box)) is { } bytes ? Encoding.UTF8.GetString(bytes) : null; }
        catch (Exception e) { Report(e); return null; }
    }

    // Every system fails in its own way, and for all of them the answer is the same: sign in again.
    static void Report(Exception e) => Console.Error.WriteLine($"Protected storage: {e.GetType().Name}: {e.Message}");

#if ANDROID
    const string Name = "tessera", Method = "AES/GCM/NoPadding";

    // The key never leaves the Keystore; on most phones it is in a separate chip.
    static IKey Key()
    {
        var store = KeyStore.GetInstance("AndroidKeyStore")!;
        store.Load(null);
        if (store.GetKey(Name, null) is { } known) return known;
        var maker = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore")!;
        maker.Init(new KeyGenParameterSpec.Builder(Name, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm).SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone).SetKeySize(256).Build());
        return maker.GenerateKey()!;
    }

    static byte[]? Encrypt(byte[] plain)
    {
        var cipher = Cipher.GetInstance(Method)!;
        cipher.Init(CipherMode.EncryptMode, Key());
        return [.. cipher.GetIV()!, .. cipher.DoFinal(plain)!];
    }

    static byte[]? Decrypt(byte[] box)
    {
        var cipher = Cipher.GetInstance(Method)!;
        cipher.Init(CipherMode.DecryptMode, Key(), new GCMParameterSpec(128, box, 0, 12));
        return cipher.DoFinal(box, 12, box.Length - 12);
    }
#else
    static byte[]? Encrypt(byte[] plain)
    {
        if (OperatingSystem.IsWindows()) return Dpapi(plain, true);
        if (Key(true) is not { } key) return null;
        var box = new byte[12 + plain.Length + 16];
        RandomNumberGenerator.Fill(box.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(box.AsSpan(0, 12), plain, box.AsSpan(12, plain.Length), box.AsSpan(12 + plain.Length));
        return box;
    }

    static byte[]? Decrypt(byte[] box)
    {
        if (OperatingSystem.IsWindows()) return Dpapi(box, false);
        if (box.Length < 28 || Key(false) is not { } key) return null;
        var plain = new byte[box.Length - 28];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(box.AsSpan(0, 12), box.AsSpan(12, plain.Length), box.AsSpan(12 + plain.Length), plain);
        return plain;
    }

    // ---- macOS and Linux: the system keeps one key, read once for each start of the program

    static byte[]? _key;

    /// <summary>Tests put their own place here, so that they leave the keychain of the developer alone.</summary>
    public static (Func<string?> Read, Action<string> Write) Keyring { get; set; } = OperatingSystem.IsMacOS() ? (ReadKeychain, WriteKeychain) : (ReadSecret, WriteSecret);
    public static void Forget() => _key = null;

    static byte[]? Key(bool create)
    {
        if (_key is not null) return _key;
        // Reading throws when the keyring is locked or broken. Only a key that is really not there may be made new.
        var text = Keyring.Read();
        if (text is null && create)
        {
            Keyring.Write(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            text = Keyring.Read();
        }
        return _key = text is null ? null : Convert.FromBase64String(text);
    }

    // Through Apple's own tool: for a program without a paid signature the Keychain would ask for the password again after every update.
    static (int Code, string Text) Security(string[] args, string? input = null)
    {
        var start = new ProcessStartInfo("/usr/bin/security", args) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(start)!;
        // The key goes through the input, because other programs can see the arguments.
        if (input is not null) p.StandardInput.WriteLine(input);
        p.StandardInput.Close();
        var error = p.StandardError.ReadToEndAsync();
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        error.Wait();
        return (p.ExitCode, text.Trim());
    }

    static string? ReadKeychain() => Security(["find-generic-password", "-s", "Tessera", "-a", "sign-in key", "-w"]) switch
    {
        (0, var key) => key,
        (44, _) => null, // not found
        var (code, _) => throw new InvalidOperationException($"the Keychain answered {code}"),
    };

    static void WriteKeychain(string key) => Security(["-i"], $"add-generic-password -s Tessera -a \"sign-in key\" -w {key}");

    const string Secret = "libsecret-1.so.0", Glib = "libglib-2.0.so.0";
    [DllImport(Secret)] static extern nint secret_password_lookupv_sync(nint schema, nint attributes, nint cancel, out nint error);
    [DllImport(Secret)] static extern bool secret_password_storev_sync(nint schema, nint attributes, nint collection, [MarshalAs(UnmanagedType.LPUTF8Str)] string label, [MarshalAs(UnmanagedType.LPUTF8Str)] string password, nint cancel, out nint error);
    [DllImport(Secret)] static extern void secret_password_free(nint password);
    [DllImport(Glib)] static extern nint g_hash_table_new(nint hash, nint equal);
    [DllImport(Glib)] static extern bool g_hash_table_insert(nint table, nint key, nint value);
    [DllImport(Glib)] static extern void g_hash_table_unref(nint table);

    [StructLayout(LayoutKind.Sequential)] struct GError { public uint Domain; public int Code; public nint Message; }

    static T WithAttributes<T>(Func<nint, T> use)
    {
        var glib = NativeLibrary.Load(Glib);
        nint name = Marshal.StringToCoTaskMemUTF8("application"), value = Marshal.StringToCoTaskMemUTF8("app.tessera.desktop");
        var table = g_hash_table_new(NativeLibrary.GetExport(glib, "g_str_hash"), NativeLibrary.GetExport(glib, "g_str_equal"));
        try { g_hash_table_insert(table, name, value); return use(table); }
        finally { g_hash_table_unref(table); Marshal.FreeCoTaskMem(name); Marshal.FreeCoTaskMem(value); }
    }

    static void Check(nint error)
    {
        if (error != 0) throw new InvalidOperationException(Marshal.PtrToStringUTF8(Marshal.PtrToStructure<GError>(error).Message));
    }

    static string? ReadSecret() => WithAttributes(a =>
    {
        var found = secret_password_lookupv_sync(0, a, 0, out var error);
        Check(error);
        if (found == 0) return null;
        try { return Marshal.PtrToStringUTF8(found); } finally { secret_password_free(found); }
    });

    static void WriteSecret(string key) => WithAttributes(a => { var ok = secret_password_storev_sync(0, a, 0, "Tessera sign-in key", key, 0, out var error); Check(error); return ok; });

    // ---- Windows: encrypts for the signed-in user by itself

    [StructLayout(LayoutKind.Sequential)] struct Blob { public int Size; public nint Data; }
    [DllImport("crypt32", SetLastError = true)] static extern bool CryptProtectData(in Blob data, nint name, nint entropy, nint reserved, nint prompt, int flags, out Blob result);
    [DllImport("crypt32", SetLastError = true)] static extern bool CryptUnprotectData(in Blob data, nint name, nint entropy, nint reserved, nint prompt, int flags, out Blob result);

    static byte[] Dpapi(byte[] data, bool protect)
    {
        const int noWindows = 1;
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var from = new Blob { Size = data.Length, Data = pin.AddrOfPinnedObject() };
            if (!(protect ? CryptProtectData(from, 0, 0, 0, 0, noWindows, out var to) : CryptUnprotectData(from, 0, 0, 0, 0, noWindows, out to))) throw new System.ComponentModel.Win32Exception();
            var result = new byte[to.Size];
            Marshal.Copy(to.Data, result, 0, to.Size);
            Marshal.FreeHGlobal(to.Data); // LocalFree
            return result;
        }
        finally { pin.Free(); }
    }
#endif
}
