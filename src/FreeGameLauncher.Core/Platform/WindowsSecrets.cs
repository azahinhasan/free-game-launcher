using System.Runtime.InteropServices;

namespace FreeGameLauncher.Core.Platform;

/// <summary>Windows DPAPI: data only this Windows user, on this PC, can decrypt.</summary>
public static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)] struct Blob { public int Size; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true)] static extern bool CryptProtectData(ref Blob input, string? desc, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob output);
    [DllImport("crypt32.dll", SetLastError = true)] static extern bool CryptUnprotectData(ref Blob input, IntPtr desc, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob output);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
    const int NoUi = 1;

    public static byte[] Protect(byte[] data) => Run(data, true) ?? throw new InvalidOperationException("Windows could not encrypt the data.");

    /// <summary>Null when the data is not readable by this user (another user's, another PC's, or damaged).</summary>
    public static byte[]? Unprotect(byte[] data) => Run(data, false);

    static byte[]? Run(byte[] data, bool protect)
    {
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var input = new Blob { Size = data.Length, Data = pin.AddrOfPinnedObject() };
            var output = new Blob();
            var ok = protect
                ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, NoUi, ref output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, NoUi, ref output);
            if (!ok) return null;
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            LocalFree(output.Data);
            return result;
        }
        finally { pin.Free(); }
    }
}

/// <summary>A saved Windows credential (Credential Manager, generic type).</summary>
public sealed record StoredCredential(string? UserName, byte[] Secret);

/// <summary>Windows Credential Manager, behind an interface so tests never touch the real one.</summary>
public interface ICredentialStore
{
    StoredCredential? Read(string target);
    void Write(string target, StoredCredential credential);
    void Delete(string target);
}

public sealed class WindowsCredentialStore : ICredentialStore
{
    const int Generic = 1, PersistLocalMachine = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Credential
    {
        public int Flags, Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist, AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias, UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredReadW(string target, int type, int flags, out IntPtr credential);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredWriteW(ref Credential credential, int flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredDeleteW(string target, int type, int flags);
    [DllImport("advapi32.dll")] static extern void CredFree(IntPtr buffer);

    public StoredCredential? Read(string target)
    {
        if (!CredReadW(target, Generic, 0, out var p)) return null;
        try
        {
            var c = Marshal.PtrToStructure<Credential>(p);
            var secret = new byte[c.CredentialBlobSize];
            if (c.CredentialBlobSize > 0) Marshal.Copy(c.CredentialBlob, secret, 0, c.CredentialBlobSize);
            return new StoredCredential(c.UserName, secret);
        }
        finally { CredFree(p); }
    }

    public void Write(string target, StoredCredential credential)
    {
        var pin = GCHandle.Alloc(credential.Secret, GCHandleType.Pinned);
        try
        {
            var c = new Credential
            {
                Type = Generic, TargetName = target, UserName = credential.UserName, Persist = PersistLocalMachine,
                CredentialBlobSize = credential.Secret.Length, CredentialBlob = pin.AddrOfPinnedObject(),
            };
            if (!CredWriteW(ref c, 0)) throw new IOException($"Windows could not save the sign-in (error {Marshal.GetLastWin32Error()}).");
        }
        finally { pin.Free(); }
    }

    public void Delete(string target) => CredDeleteW(target, Generic, 0);
}
