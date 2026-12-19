using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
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
    public static void DeleteLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
            throw new IOException($"{path} is a folder. We only ever delete single files.");
        using var handle = Open(path, Delete, FileFlagOpenReparsePoint);
        var info = new FileDispositionInfoEx
        {
            Flags = FileDispositionFlagDelete | FileDispositionFlagPosixSemantics | FileDispositionFlagIgnoreReadonlyAttribute,
        };
        if (!SetFileInformationByHandle(handle, FileDispositionInfoExClass, ref info, (uint)Marshal.SizeOf<FileDispositionInfoEx>()))
            throw new IOException($"Could not delete {path}: {LastError()}");
    }

    public static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    /// <summary>Return the folder that a junction or symbolic link resolves to.</summary>
    public static string ResolveFinalPath(string path)
    {
        using var handle = Open(path, access: 0, FileFlagBackupSemantics);
        var buffer = new StringBuilder(1024);
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0) throw new IOException($"Could not resolve {path}: {LastError()}");
        var result = buffer.ToString();
        if (result.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + result.Substring(8);
        return result.StartsWith(@"\\?\", StringComparison.Ordinal) ? result.Substring(4) : result;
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

    /// <summary>Remove a junction without touching the folder it points to.</summary>
    public static void RemoveJunction(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) == 0 || (attributes & FileAttributes.Directory) == 0)
            throw new IOException($"{path} is not a junction. We only ever remove junctions, never real folders.");
        if (!RemoveDirectoryW(path)) throw new IOException($"Could not remove the junction {path}: {LastError()}");
    }

    static SafeFileHandle Open(string path, uint access, uint flags)
    {
        var handle = CreateFileW(path, access, FileShareAll, IntPtr.Zero, OpenExisting, flags, IntPtr.Zero);
        if (handle.IsInvalid) throw new IOException($"Could not open {path}: {LastError()}");
        return handle;
    }

    static string LastError() => new Win32Exception(Marshal.GetLastWin32Error()).Message;

    const uint Delete = 0x00010000;
    const uint FileShareAll = 0x7;
    const uint OpenExisting = 3;
    const uint FileFlagBackupSemantics = 0x02000000;
    const uint FileFlagOpenReparsePoint = 0x00200000 | FileFlagBackupSemantics;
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string newFileName, string existingFileName, IntPtr securityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, ref FileDispositionInfoEx information, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool RemoveDirectoryW(string path);
}
