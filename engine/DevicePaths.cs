using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace AppRecipes;

/// <summary>
/// Turn a Windows kernel path such as \Device\HarddiskVolume3\Games\x.dat
/// into a path with a drive letter, such as C:\Games\x.dat.
/// </summary>
static class DevicePaths
{
    static Dictionary<string, string>? drives;

    public static string ToDrivePath(string path)
    {
        drives ??= ReadDrives();
        foreach (var pair in drives)
        {
            if (path.StartsWith(pair.Key + "\\", StringComparison.OrdinalIgnoreCase))
                return pair.Value + path.Substring(pair.Key.Length);
        }
        return path;
    }

    /// <summary>The kernel device name of every drive letter, such as \Device\HarddiskVolume3 for C:.</summary>
    static Dictionary<string, string> ReadDrives()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var buffer = new StringBuilder(1024);
        for (var letter = 'A'; letter <= 'Z'; letter++)
        {
            var drive = letter + ":";
            if (QueryDosDevice(drive, buffer, buffer.Capacity) == 0) continue;
            var device = buffer.ToString();
            if (!result.ContainsKey(device)) result[device] = drive;
        }
        return result;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint QueryDosDevice(string deviceName, StringBuilder targetPath, int max);
}
