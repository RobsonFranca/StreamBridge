using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace StreamBridge.Desktop.Auth;

internal sealed record OAuthTokens(string ClientId, string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt, string[] Scopes);

internal sealed class OAuthVault(string profile, string platform)
{
    private string FilePath => Path.Combine(profile, "oauth", platform + ".dpapi");

    internal OAuthTokens? Read()
    {
        if (!File.Exists(FilePath) || new FileInfo(FilePath).Length > 128 * 1024) return null;
        var plaintext = Protect(File.ReadAllBytes(FilePath), decrypt: true);
        try { return JsonSerializer.Deserialize<OAuthTokens>(plaintext); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    internal void Write(OAuthTokens session)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(session);
        byte[] encrypted;
        try { encrypted = Protect(json, decrypt: false); }
        finally { CryptographicOperations.ZeroMemory(json); }
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew))
            {
                stream.Write(encrypted);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, FilePath, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void Remove() => File.Delete(FilePath);

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { internal int Length; internal IntPtr Data; }

    private byte[] Protect(byte[] bytes, bool decrypt)
    {
        var entropy = System.Text.Encoding.ASCII.GetBytes("StreamBridge OAuth v1 " + platform);
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        var pinnedEntropy = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        Blob output = default;
        try
        {
            var source = new Blob { Length = bytes.Length, Data = pinned.AddrOfPinnedObject() };
            var context = new Blob { Length = entropy.Length, Data = pinnedEntropy.AddrOfPinnedObject() };
            const int noPrompt = 1;
            var success = decrypt
                ? CryptUnprotectData(ref source, IntPtr.Zero, ref context, IntPtr.Zero, IntPtr.Zero, noPrompt, out output)
                : CryptProtectData(ref source, null, ref context, IntPtr.Zero, IntPtr.Zero, noPrompt, out output);
            if (!success) throw new CryptographicException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
            var result = new byte[output.Length];
            Marshal.Copy(output.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (output.Data != IntPtr.Zero)
            {
                if (decrypt) for (var i = 0; i < output.Length; i++) Marshal.WriteByte(output.Data, i, 0);
                LocalFree(output.Data);
            }
            pinnedEntropy.Free();
            pinned.Free();
        }
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob data, string? description, ref Blob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out Blob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob data, IntPtr description, ref Blob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out Blob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
