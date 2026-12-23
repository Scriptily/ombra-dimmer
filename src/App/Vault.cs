using System.Runtime.InteropServices;
using System.Text;

namespace Ombra.Shared;

/// <summary>
/// Ombra's files on disk, sealed for the signed-in Windows user: the settings, the brightness owed to a dimmed
/// display, the last version that ran. Windows' data protection (DPAPI) encrypts each file with a key tied to the
/// user's sign-in, so the files are unreadable to other accounts, on another computer, or in a backup; each also
/// carries Windows' integrity check, so one changed on disk is refused instead of half read. (The same as Isola's.)
/// <para>
/// A plain file (from an older Ombra, or written by a tool) is still read, and sealed the next time it's saved;
/// <see cref="SealInPlace"/> seals the old ones at start. If Windows ever refuses to seal, the file is written plain
/// rather than not at all: losing a setting would be worse. One that can't be opened (sealed by another user or
/// computer) is set aside as <c>.unreadable</c>, never overwritten.
/// </para>
/// </summary>
public static partial class Vault
{
    static readonly byte[] Magic = "OMBRA-SEALED-1\n"u8.ToArray();
    static readonly byte[] Entropy = "Ombra data v1"u8.ToArray();

    /// <summary>Where a problem is reported (the app's log, or the installer's).</summary>
    public static Action<string> Warn = _ => { };

    [StructLayout(LayoutKind.Sequential)] struct Blob { public int Size; public nint Data; }
    [LibraryImport("crypt32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(ref Blob input, nint description, ref Blob entropy, nint reserved, nint prompt, int flags, out Blob output);
    [LibraryImport("crypt32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(ref Blob input, nint description, ref Blob entropy, nint reserved, nint prompt, int flags, out Blob output);
    [LibraryImport("kernel32.dll")] private static partial nint LocalFree(nint h);

    /// <summary>The bytes encrypted for this user, or null if Windows refused.</summary>
    public static unsafe byte[] Protect(byte[] data, byte[] entropy) => Transform(data, entropy, true);
    /// <summary>The bytes decrypted, or null if they weren't sealed for this user here, or were changed.</summary>
    public static unsafe byte[] Unprotect(byte[] data, byte[] entropy) => Transform(data, entropy, false);

    static unsafe byte[] Transform(byte[] data, byte[] ent, bool protect)
    {
        if (data.Length == 0) return protect ? Array.Empty<byte>() : null;
        fixed (byte* d = data) fixed (byte* e = ent)
        {
            var input = new Blob { Size = data.Length, Data = (nint)d };
            var entropy = new Blob { Size = ent.Length, Data = (nint)e };
            bool ok = protect
                ? CryptProtectData(ref input, 0, ref entropy, 0, 0, 0x1 /* no UI */, out var output)
                : CryptUnprotectData(ref input, 0, ref entropy, 0, 0, 0x1, out output);
            if (!ok) return null;
            try { var r = new byte[output.Size]; Marshal.Copy(output.Data, r, 0, output.Size); return r; }
            finally { LocalFree(output.Data); }
        }
    }

    public static bool IsSealed(byte[] b) => b.Length >= Magic.Length && b.AsSpan(0, Magic.Length).SequenceEqual(Magic);

    /// <summary>Whether the file on disk is sealed (false for a missing or plain one).</summary>
    public static bool IsSealed(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var f = File.OpenRead(path);
            var head = new byte[Magic.Length];
            return f.Read(head, 0, head.Length) == head.Length && IsSealed(head);
        }
        catch { return false; }
    }

    /// <summary>The text sealed: the marker, then Windows' encrypted copy. Plain if Windows refuses.</summary>
    public static byte[] Seal(string text)
    {
        var plain = Encoding.UTF8.GetBytes(text ?? "");
        var enc = Protect(plain, Entropy);
        if (enc == null) { Warn("Windows wouldn't encrypt a file; it was saved unencrypted"); return plain; }
        var r = new byte[Magic.Length + enc.Length];
        Magic.CopyTo(r, 0); enc.CopyTo(r, Magic.Length);
        return r;
    }

    /// <summary>The text of a file's bytes: opened if sealed, as it is if plain. Null if sealed but not openable here.</summary>
    public static string Open(byte[] b)
    {
        if (!IsSealed(b))
        {
            // plain: skip a byte order mark, as File.ReadAllText would
            int skip = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF ? 3 : 0;
            return Encoding.UTF8.GetString(b, skip, b.Length - skip);
        }
        var dec = Unprotect(b[Magic.Length..], Entropy);
        return dec == null ? null : Encoding.UTF8.GetString(dec);
    }

    /// <summary>
    /// A file's text, sealed or plain; null if there's no file. One that can't be opened (sealed for another user or
    /// computer, or damaged) is moved aside as <c>.unreadable</c> and reads as missing, so Ombra starts fresh
    /// instead of failing, and the old file is kept.
    /// </summary>
    public static string ReadText(string path)
    {
        if (!File.Exists(path)) return null;
        var bytes = ReadShared(path);
        // asked again before giving up on it: right at sign-in, Windows may not have the user's keys ready yet
        for (int i = 0; ; i++)
        {
            if (Open(bytes) is { } text) return text;
            if (i == 3) break;
            Thread.Sleep(150);
        }
        Warn($"{Path.GetFileName(path)} can't be opened on this account or computer: set aside, starting fresh");
        try { File.Move(path, path + ".unreadable", true); } catch { }
        return null;
    }

    /// <summary>Writes the text sealed, through a temporary file, so a crash mid-save never leaves half a file.</summary>
    public static void WriteText(string path, string text)
    {
        string tmp = path + ".tmp";
        // all the way to the disk: when the PC stops without warning, a file still in Windows' cache came back empty
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            f.Write(Seal(text));
            f.Flush(true);
        }
        Patiently(5, () =>
        {
            if (MoveFileExW(tmp, path, REPLACE_EXISTING | WRITE_THROUGH)) return true;
            File.Move(tmp, path, true);
            return true;
        });
    }

    const uint REPLACE_EXISTING = 1, WRITE_THROUGH = 8;
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileExW(string from, string to, uint flags);

    static byte[] ReadShared(string path) => Patiently(15, () =>
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var b = new byte[f.Length];
        f.ReadExactly(b);
        return b;
    });

    /// <summary>
    /// Antivirus or a backup can hold a file for a moment. Given up on at once, the settings read as missing, and the
    /// defaults were saved over them; so it's tried again, every tenth of a second.
    /// </summary>
    static T Patiently<T>(int tries, Func<T> act)
    {
        for (int i = 0; ; i++)
        {
            try { return act(); }
            catch (Exception ex) when (i < tries && ex is IOException or UnauthorizedAccessException && ex is not (FileNotFoundException or DirectoryNotFoundException)) { Thread.Sleep(100); }
        }
    }

    /// <summary>Seals a plain file where it is (one from before files were sealed). True if it was plain and now isn't.</summary>
    public static bool SealInPlace(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var b = ReadShared(path);
            if (IsSealed(b)) return false;
            WriteText(path, Open(b));
            return IsSealed(path);
        }
        catch (Exception ex) { Warn($"couldn't encrypt {Path.GetFileName(path)}: {ex.Message}"); return false; }
    }
}
