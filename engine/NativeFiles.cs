using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AppRecipes;

/// <summary>
/// File system operations that .NET Framework does not offer: hard links,
/// file identity, junctions, and deleting one hard link of a read-only file
/// without clearing the read-only flag of the other links.
/// </summary>
static class NativeFiles
{
    /// <summary>The volume and file index, which are equal for all hard links of one file.</summary>
    public readonly struct FileIdentity : IEquatable<FileIdentity>
    {
        public readonly uint Volume;
        public readonly ulong Index;
        public readonly uint LinkCount;

        public FileIdentity(uint volume, ulong index, uint linkCount)
        {
            Volume = volume;
            Index = index;
            LinkCount = linkCount;
        }

        public bool Equals(FileIdentity other) => Volume == other.Volume && Index == other.Index;
        public override bool Equals(object? obj) => obj is FileIdentity other && Equals(other);
        public override int GetHashCode() => (int)Volume ^ Index.GetHashCode();
    }

    public static void CreateHardLink(string linkPath, string existingPath)
    {
        if (!CreateHardLinkW(linkPath, existingPath, IntPtr.Zero))
            throw new IOException($"Could not create the hard link {linkPath} -> {existingPath}: {LastError()}");
    }

    /// <summary>Return true when both paths are on the same volume. The paths do not need to exist.</summary>
    public static bool OnSameVolume(string a, string b) =>
        string.Equals(VolumeOf(a), VolumeOf(b), StringComparison.OrdinalIgnoreCase);

    static string VolumeOf(string path)
    {
        var buffer = new System.Text.StringBuilder(1024);
        if (!GetVolumePathNameW(Path.GetFullPath(path), buffer, buffer.Capacity))
            throw new IOException($"Could not find the volume of {path}: {LastError()}");
        return buffer.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumePathNameW(string fileName, System.Text.StringBuilder volumePath, int length);

    public static FileIdentity GetIdentity(string path)
    {
        using var handle = Open(path, access: 0, FileFlagBackupSemantics);
        if (!GetFileInformationByHandle(handle, out var info))
            throw new IOException($"Could not read the file identity of {path}: {LastError()}");
        return new FileIdentity(info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow, info.NumberOfLinks);
    }

    public static bool IsSameFile(string a, string b) => GetIdentity(a).Equals(GetIdentity(b));

    /// <summary>
    /// Delete this path only. The read-only flag belongs to the file, so
    /// clearing it to delete one hard link would also clear it on every other
    /// link, such as the copy in a read-only Base folder. We delete with
    /// FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE instead, which leaves
    /// the flag unchanged on the remaining links.
    /// </summary>
    public static void DeleteLink(string path) => DeleteVerified(path, DeleteTarget.File);

    /// <summary>The only three kinds of thing we ever delete.</summary>
    enum DeleteTarget
    {
        /// <summary>One file name. Other hard links of the file stay.</summary>
        File,
        /// <summary>An empty real folder. Windows refuses a folder that is not empty.</summary>
        EmptyFolder,
        /// <summary>A junction entry. The folder it points to stays untouched.</summary>
        Junction,
    }

    /// <summary>
    /// Every delete in this program goes through here. We open the item
    /// itself, without following a junction or symbolic link, check through
    /// that handle that it is the kind we expect, and ask Windows for the real
    /// location of that handle. When the real location is not exactly the path
    /// we were given, a link somewhere on the path led elsewhere, and we refuse.
    /// Then we delete through the same handle, so nothing can be swapped in
    /// between the check and the delete.
    /// </summary>
    static void DeleteVerified(string path, DeleteTarget expected)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\');
        if (PathSafety.IsForbiddenRoot(full)) throw new IOException($"{full} is a protected folder. We never delete it.");

        using var handle = Open(full, Delete | ReadAttributes, FileFlagOpenReparsePoint);
        var real = FinalPath(handle).TrimEnd('\\');
        if (!string.Equals(real, full, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"{full} leads to {real}. A link on the path points elsewhere, so we refuse to delete it.");

        if (!GetFileInformationByHandle(handle, out var info))
            throw new IOException($"Could not read the attributes of {full}: {LastError()}");
        var attributes = (FileAttributes)info.FileAttributes;
        var isFolder = (attributes & FileAttributes.Directory) != 0;
        var isLink = (attributes & FileAttributes.ReparsePoint) != 0;
        var matches = expected switch
        {
            DeleteTarget.File => !isFolder,
            DeleteTarget.EmptyFolder => isFolder && !isLink,
            DeleteTarget.Junction => isFolder && isLink,
            _ => false,
        };
        if (!matches) throw new IOException($"{full} is not the expected {expected}, so we refuse to delete it.");

        var disposition = new FileDispositionInfoEx
        {
            Flags = FileDispositionFlagDelete | FileDispositionFlagPosixSemantics | FileDispositionFlagIgnoreReadonlyAttribute,
        };
        if (SetFileInformationByHandle(handle, FileDispositionInfoExClass, ref disposition, (uint)Marshal.SizeOf<FileDispositionInfoEx>()))
            return;
        // Only NTFS accepts these flags. Other file systems and network shares,
        // of file servers, refuse them as an invalid parameter or
        // as not supported. There we delete through the same handle with the
        // plain delete flag, which Windows refuses for a read-only file.
        var error = Marshal.GetLastWin32Error();
        if (error != ErrorInvalidParameter && error != ErrorNotSupported)
            throw new IOException($"Could not delete {full}: {ErrorMessage(error)}");
        var plain = new FileDispositionInfo { DeleteFile = 1 };
        if (!SetFileInformationByHandle(handle, FileDispositionInfoClass, ref plain, (uint)Marshal.SizeOf<FileDispositionInfo>()))
            throw new IOException($"Could not delete {full}: {LastError()}");
    }

    /// <summary>
    /// Move a file, after checking through a handle opened without following
    /// links that the source is a file at exactly this location.
    /// </summary>
    public static void MoveVerified(string source, string destination)
    {
        var full = Path.GetFullPath(source).TrimEnd('\\');
        using (var handle = Open(full, ReadAttributes, FileFlagOpenReparsePoint))
        {
            var real = FinalPath(handle).TrimEnd('\\');
            if (!string.Equals(real, full, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"{full} leads to {real}. A link on the path points elsewhere, so we refuse to move it.");
        }
        if ((File.GetAttributes(full) & FileAttributes.Directory) != 0)
            throw new IOException($"{full} is a folder. We only ever move single files.");
        File.Move(full, destination);
    }

    static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(1024);
        if (GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0) == 0)
            throw new IOException($"Could not read the real location of an open item: {LastError()}");
        var result = buffer.ToString();
        if (result.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + result.Substring(8);
        return result.StartsWith(@"\\?\", StringComparison.Ordinal) ? result.Substring(4) : result;
    }

    public static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    /// <summary>Return the folder that a junction or symbolic link resolves to.</summary>
    public static string ResolveFinalPath(string path)
    {
        using var handle = Open(path, access: 0, FileFlagBackupSemantics);
        return FinalPath(handle);
    }

    public static void CreateJunction(string path, string target)
    {
        // mklink /J writes the reparse data for us. Junctions need no administrator rights.
        var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new IOException($"Could not create the junction {path} -> {target}: {error.Trim()}");
    }

    /// <summary>
    /// Return the folder a junction points to, as stored in the junction, or
    /// null when it is not a junction. This works for a junction whose target
    /// no longer exists, unlike ResolveFinalPath.
    /// </summary>
    public static string? ReadJunctionTarget(string path)
    {
        using var handle = Open(path, access: 0, FileFlagOpenReparsePoint);
        var buffer = new byte[16 * 1024];
        if (!DeviceIoControl(handle, FsctlGetReparsePoint, IntPtr.Zero, 0, buffer, buffer.Length, out _, IntPtr.Zero))
            return null;
        const uint MountPointTag = 0xA0000003;
        if (BitConverter.ToUInt32(buffer, 0) != MountPointTag) return null;
        // REPARSE_DATA_BUFFER for a mount point: the substitute name offset and
        // length are the first two fields after the 8-byte header, and the
        // path buffer starts 16 bytes into the structure.
        var offset = BitConverter.ToUInt16(buffer, 8);
        var length = BitConverter.ToUInt16(buffer, 10);
        var target = Encoding.Unicode.GetString(buffer, 16 + offset, length);
        return target.StartsWith(@"\??\", StringComparison.Ordinal) ? target.Substring(4) : target;
    }

    /// <summary>
    /// Remove an empty real folder. Windows refuses to remove a folder that is
    /// not empty, so this can never remove anything inside a folder.
    /// </summary>
    public static void RemoveEmptyFolder(string path) => DeleteVerified(path, DeleteTarget.EmptyFolder);

    /// <summary>
    /// Delete a folder that only our own code created and filled, such as an
    /// unpacked setup or an unfinished download, one file and one empty
    /// folder at a time. We never expect a link there, so a link stops the
    /// delete and leaves the rest in place.
    /// </summary>
    public static void DeleteOwnFolder(string root)
    {
        if (!Directory.Exists(root)) return;
        var folders = new List<string> { root };
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new RecipeException($"{entry} is a link. We did not create it, so we leave {root} in place.");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    folders.Add(entry);
                    pending.Push(entry);
                }
                else DeleteLink(entry);
            }
        }
        foreach (var folder in folders.OrderByDescending(f => f.Length)) RemoveEmptyFolder(folder);
    }

    /// <summary>Remove a junction without touching the folder it points to.</summary>
    public static void RemoveJunction(string path) => DeleteVerified(path, DeleteTarget.Junction);

    static SafeFileHandle Open(string path, uint access, uint flags)
    {
        var handle = CreateFileW(path, access, FileShareAll, IntPtr.Zero, OpenExisting, flags, IntPtr.Zero);
        if (handle.IsInvalid) throw new IOException($"Could not open {path}: {LastError()}");
        return handle;
    }

    static string LastError() => ErrorMessage(Marshal.GetLastWin32Error());
    static string ErrorMessage(int error) => new Win32Exception(error).Message;

    const uint Delete = 0x00010000;
    const uint ReadAttributes = 0x00000080;
    const uint FileShareAll = 0x7;
    const uint OpenExisting = 3;
    const uint FileFlagBackupSemantics = 0x02000000;
    const uint FileFlagOpenReparsePoint = 0x00200000 | FileFlagBackupSemantics;
    const int ErrorNotSupported = 50;
    const int ErrorInvalidParameter = 87;
    const int FileDispositionInfoClass = 4;
    const int FileDispositionInfoExClass = 21;
    const uint FileDispositionFlagDelete = 0x1;
    const uint FileDispositionFlagPosixSemantics = 0x2;
    const uint FileDispositionFlagIgnoreReadonlyAttribute = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileDispositionInfoEx
    {
        public uint Flags;
    }

    /// <summary>FILE_DISPOSITION_INFO, whose only field is a one-byte BOOLEAN.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct FileDispositionInfo
    {
        public byte DeleteFile;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string newFileName, string existingFileName, IntPtr securityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref FileDispositionInfoEx information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref FileDispositionInfo information, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);

    const uint FsctlGetReparsePoint = 0x000900A8;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint controlCode, IntPtr inBuffer, int inBufferSize,
        byte[] outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);
}
