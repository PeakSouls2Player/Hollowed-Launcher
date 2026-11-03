using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DSCollection.Core.Launch;

/// <summary>A file's identity: (volume, file index) on Windows, (st_dev, st_ino) on Linux. Every hard link to a file shares it.</summary>
public readonly record struct FileId(ulong Volume, ulong Index)
{
    public override string ToString() => $"{Volume:x}:{Index:x}";

    public static FileId? Parse(string? s)
    {
        if (s is null) return null;
        int c = s.IndexOf(':');
        if (c <= 0) return null;
        return ulong.TryParse(s.AsSpan(0, c), System.Globalization.NumberStyles.HexNumber, null, out var v)
            && ulong.TryParse(s.AsSpan(c + 1), System.Globalization.NumberStyles.HexNumber, null, out var i)
            ? new FileId(v, i) : null;
    }
}

/// <summary>
/// Every file-system operation the mount engine performs. The default implementation uses NTFS hard links and directory
/// junctions on Windows, and link(2)/symlinks on Linux (where the tests run). Tests subclass it to inject a locked file,
/// another volume or a crash at a given step.
/// </summary>
public class ModMountFileSystem
{
    public static readonly ModMountFileSystem Default = new();

    static bool IsWindows => OperatingSystem.IsWindows();

    // ---- queries -------------------------------------------------------------------------------------------------

    /// <summary>A file, a folder or a link (even a dangling one) is at <paramref name="path"/>.</summary>
    public virtual bool Exists(string path) => File.Exists(path) || Directory.Exists(path) || LinkTargetOf(path) != null;

    public virtual bool IsDirectory(string path) => Directory.Exists(path) && LinkTargetOf(path) == null;

    public virtual bool IsFile(string path) => File.Exists(path) && LinkTargetOf(path) == null;

    /// <summary>The target of the junction or symbolic link at <paramref name="path"/>; null when it is not a link.</summary>
    public virtual string? LinkTargetOf(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget is null) return null;
            return info.LinkTarget ?? new DirectoryInfo(path).LinkTarget;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public virtual string Sha256(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    /// <summary>The file's identity, or null when there is no file at <paramref name="path"/>.</summary>
    public virtual FileId? IdOf(string path)
    {
        if (!File.Exists(path)) return null;
        if (IsWindows) return Win.IdOf(path);
        return Posix.IdOf(path);
    }

    // ---- changes -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Creates <paramref name="link"/> as a hard link to <paramref name="source"/>. Returns false (with the reason) when the
    /// two are on different volumes or the volume has no hard links, so the caller copies instead; throws on other errors.
    /// </summary>
    public virtual bool TryCreateHardLink(string link, string source, out string? whyNot)
    {
        whyNot = null;
        if (IsWindows) return Win.TryHardLink(link, source, out whyNot);
        return Posix.TryHardLink(link, source, out whyNot);
    }

    /// <summary>Creates <paramref name="link"/> as a directory junction (Windows) or a symbolic link (elsewhere) to <paramref name="target"/>.</summary>
    public virtual void CreateJunction(string link, string target)
    {
        if (IsWindows) Win.CreateJunction(link, Path.GetFullPath(target));
        else Directory.CreateSymbolicLink(link, Path.GetFullPath(target));
    }

    /// <summary>Removes the junction or link at <paramref name="path"/> itself. Refuses anything that is not a link: it never recurses.</summary>
    public virtual void RemoveLink(string path)
    {
        if (LinkTargetOf(path) is null) throw new IOException($"{path} is not a link; refusing to delete it.");
        if (IsWindows) Directory.Delete(path, recursive: false); // RemoveDirectoryW on the reparse point: the link only
        else File.Delete(path); // unlink(2) on the symlink
    }

    public virtual void Move(string from, string to)
    {
        if (IsDirectory(from)) Directory.Move(from, to);
        else File.Move(from, to, overwrite: false);
    }

    public virtual void CopyFile(string from, string to) => File.Copy(from, to, overwrite: false);

    public virtual void DeleteFile(string path) => File.Delete(path);

    public virtual void CreateDirectory(string path) => Directory.CreateDirectory(path);

    /// <summary>Removes an empty folder; returns false when it is not empty (nothing is deleted then).</summary>
    public virtual bool TryDeleteEmptyDirectory(string path)
    {
        if (!IsDirectory(path) || Directory.EnumerateFileSystemEntries(path).Any()) return false;
        try { Directory.Delete(path, recursive: false); return true; }
        catch (IOException) { return false; }
    }

    /// <summary>
    /// Reads a journal or record without blocking its writer: shares Read, Write and Delete. File.ReadAllText shares Read
    /// only, and on Windows the writer's rename over the file (MoveFileEx REPLACE_EXISTING needs DELETE access on the target)
    /// then fails while the reader has it open, e.g. a <c>dsc mods status</c> during a mount (audit 2026-10-30).
    /// </summary>
    public static string ReadAllTextShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>The temp name <see cref="WriteAllTextAtomic"/> writes beside <paramref name="path"/> before the rename.</summary>
    public static string AtomicTempOf(string path) => path + ".tmp";

    /// <summary>Writes a small text file atomically (temp file, flush to disk, rename over).</summary>
    public virtual void WriteAllTextAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = AtomicTempOf(path);
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(Encoding.UTF8.GetBytes(text));
            fs.Flush(flushToDisk: true);
        }
        // Over an existing file, Replace (ReplaceFile): on Windows MoveFileEx REPLACE_EXISTING is refused while a reader has the
        // target open, even one sharing Delete (observed 2026-11-03, Windows 11 26200); ReplaceFile is not.
        if (File.Exists(path)) File.Replace(tmp, path, null, ignoreMetadataErrors: true);
        else File.Move(tmp, path, overwrite: true);
    }

    // ---- natives -------------------------------------------------------------------------------------------------

    static class Posix
    {
        const int EXDEV = 18, EPERM = 1, EOPNOTSUPP = 95;

        [DllImport("libc", SetLastError = true, EntryPoint = "link")]
        static extern int link([MarshalAs(UnmanagedType.LPUTF8Str)] string oldpath, [MarshalAs(UnmanagedType.LPUTF8Str)] string newpath);

        [DllImport("libc", SetLastError = true, EntryPoint = "stat")]
        static extern int stat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[] buf);

        public static bool TryHardLink(string linkPath, string source, out string? whyNot)
        {
            whyNot = null;
            if (link(source, linkPath) == 0) return true;
            int err = Marshal.GetLastPInvokeError();
            if (err is EXDEV or EOPNOTSUPP or EPERM)
            {
                whyNot = err == EXDEV ? "the source is on another volume" : $"the volume has no hard links (errno {err})";
                return false;
            }
            throw new IOException($"link({source}, {linkPath}) failed: errno {err}");
        }

        public static FileId? IdOf(string path)
        {
            // struct stat on x86_64 and aarch64 glibc: st_dev at 0, st_ino at 8 (both 64-bit).
            var buf = new byte[256];
            if (stat(path, buf) != 0) return null;
            return new FileId(BitConverter.ToUInt64(buf, 0), BitConverter.ToUInt64(buf, 8));
        }
    }

    static class Win
    {
        const int ERROR_INVALID_FUNCTION = 1, ERROR_NOT_SAME_DEVICE = 17, ERROR_NOT_SUPPORTED = 50;
        const uint GENERIC_WRITE = 0x40000000, OPEN_EXISTING = 3, FILE_SHARE_ALL = 0x7;
        const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        const uint FSCTL_SET_REPARSE_POINT = 0x000900A4, IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;

        [StructLayout(LayoutKind.Sequential)]
        struct ByHandleFileInformation
        {
            public uint FileAttributes;
            public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation info);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);

        public static bool TryHardLink(string link, string source, out string? whyNot)
        {
            whyNot = null;
            if (CreateHardLinkW(link, source, IntPtr.Zero)) return true;
            int err = Marshal.GetLastPInvokeError();
            if (err is ERROR_NOT_SAME_DEVICE or ERROR_INVALID_FUNCTION or ERROR_NOT_SUPPORTED)
            {
                whyNot = err == ERROR_NOT_SAME_DEVICE ? "the source is on another volume" : $"the volume has no hard links (error {err})";
                return false;
            }
            throw new IOException($"CreateHardLink({link} -> {source}) failed: {new Win32Exception(err).Message}", new Win32Exception(err));
        }

        public static FileId? IdOf(string path)
        {
            // No data access (0): works even while the game holds the file open without sharing reads.
            using var h = CreateFileW(path, 0, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            if (h.IsInvalid) throw new IOException($"Cannot open {path}: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
            if (!GetFileInformationByHandle(h, out var info)) throw new IOException($"Cannot read the identity of {path}.", new Win32Exception(Marshal.GetLastPInvokeError()));
            return new FileId(info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
        }

        /// <summary>mklink /J without cmd: an empty folder with an IO_REPARSE_TAG_MOUNT_POINT reparse point (no admin needed).</summary>
        public static void CreateJunction(string link, string target)
        {
            Directory.CreateDirectory(link);
            try
            {
                byte[] sub = Encoding.Unicode.GetBytes(@"\??\" + target.TrimEnd('\\'));
                byte[] print = Encoding.Unicode.GetBytes(target);
                int pathBuf = sub.Length + 2 + print.Length + 2;
                int dataLen = 8 + pathBuf;
                var buf = new byte[8 + dataLen];
                BitConverter.TryWriteBytes(buf.AsSpan(0), IO_REPARSE_TAG_MOUNT_POINT);
                BitConverter.TryWriteBytes(buf.AsSpan(4), (ushort)dataLen);
                BitConverter.TryWriteBytes(buf.AsSpan(8), (ushort)0); // SubstituteNameOffset
                BitConverter.TryWriteBytes(buf.AsSpan(10), (ushort)sub.Length);
                BitConverter.TryWriteBytes(buf.AsSpan(12), (ushort)(sub.Length + 2)); // PrintNameOffset
                BitConverter.TryWriteBytes(buf.AsSpan(14), (ushort)print.Length);
                sub.CopyTo(buf, 16);
                print.CopyTo(buf, 16 + sub.Length + 2);
                using var h = CreateFileW(link, GENERIC_WRITE, 0, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
                if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
                if (!DeviceIoControl(h, FSCTL_SET_REPARSE_POINT, buf, buf.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            catch (Win32Exception e)
            {
                try { Directory.Delete(link, recursive: false); } catch (IOException) { }
                throw new IOException($"Could not create the junction {link} -> {target}: {e.Message}", e);
            }
        }
    }
}
