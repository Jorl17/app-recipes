using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace AppRecipes;

/// <summary>
/// Find where the folder of the current user, such as C:\Users\Name, appears
/// in files and registry values. Such a path is wrong on a PC with another
/// user name. We only read, and list each place for the author of the recipe,
/// because many apps repair their paths themselves.
///
/// We find the path with \, / or \\ between the folders, in any case, as
/// UTF-8, as text in the code page of this PC, and as UTF-16. We never follow
/// a link.
/// </summary>
static class UserFolderSearch
{
    const int BufferSize = 1 << 20;
    const int ShownLength = 120;

    static readonly string UserFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>One way in which the path can be written, as bytes in upper and lower case. The colon is at the same place in both.</summary>
    sealed class Pattern
    {
        public readonly byte[] Upper, Lower;
        public readonly Encoding Encoding;
        public readonly int Colon;

        public Pattern(string text, Encoding encoding)
        {
            Encoding = encoding;
            // Only ASCII letters change, so that both forms have the same length.
            Upper = encoding.GetBytes(new string(text.Select(c => c < 128 ? char.ToUpperInvariant(c) : c).ToArray()));
            Lower = encoding.GetBytes(new string(text.Select(c => c < 128 ? char.ToLowerInvariant(c) : c).ToArray()));
            Colon = Array.IndexOf(Upper, (byte)':');
        }

        public bool Matches(byte[] data, int start, int length)
        {
            if (start < 0 || start + Upper.Length > length) return false;
            for (var i = 0; i < Upper.Length; i++)
                if (data[start + i] != Upper[i] && data[start + i] != Lower[i]) return false;
            // C:\Users\Ann is not in C:\Users\Anna.
            var next = start + Upper.Length;
            return next >= length || !(char.IsLetterOrDigit((char)data[next]) || data[next] is (byte)'_' or (byte)'-');
        }
    }

    static readonly Pattern[] Patterns = new[] { "\\", "/", "\\\\" }
        .Select(separator => UserFolder.Replace("\\", separator))
        .SelectMany(text => new[] { new Pattern(text, new UTF8Encoding(false)), new Pattern(text, Encoding.Default), new Pattern(text, Encoding.Unicode) })
        .GroupBy(pattern => Convert.ToBase64String(pattern.Upper)).Select(same => same.First())
        .ToArray();

    static readonly int LongestPattern = Patterns.Max(pattern => pattern.Upper.Length);

    /// <summary>One line for each file with the path, with its place relative to the folder.</summary>
    public static List<string> InFolder(string folder) =>
        FolderTree.Read(folder).Files
            .Select(relative => (relative, found: InFile(Path.Combine(folder, relative))))
            .Where(file => file.found != null)
            .Select(file => $"{file.relative}: {file.found}").ToList();

    /// <summary>How often the path is in the file, and the first one, or null when it is not there.</summary>
    public static string? InFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        // The end of each part is searched again with the next part, because a path can be across the border.
        var overlap = LongestPattern + ShownLength * 2;
        var buffer = new byte[BufferSize + overlap];
        int kept = 0, count = 0;
        string? first = null;
        var isText = true;
        while (true)
        {
            var read = stream.Read(buffer, kept, buffer.Length - kept);
            if (stream.Position == read) isText = LooksLikeText(buffer, read);
            var length = kept + read;
            var last = read == 0 || stream.Position == stream.Length;
            var end = last ? length : Math.Max(0, length - overlap);
            count += Count(buffer, length, end, ref first);
            if (last) break;
            Buffer.BlockCopy(buffer, end, buffer, 0, length - end);
            kept = length - end;
        }
        return first == null ? null : $"{(isText ? "text" : "binary")}, {count:N0} {(count == 1 ? "time" : "times")}, first {first}";
    }

    /// <summary>One line for each value of the key and its subkeys with the path. The content of a value that looks secret is not in it.</summary>
    public static List<string> InKey(string key)
    {
        var (hive, subKey) = RegistryPaths.Split(key);
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var opened = root.OpenSubKey(subKey);
        var lines = new List<string>();
        if (opened == null) return lines;
        foreach (var name in opened.GetValueNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            var data = opened.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) switch
            {
                string text => Encoding.Unicode.GetBytes(text),
                string[] texts => Encoding.Unicode.GetBytes(string.Join("\n", texts)),
                byte[] bytes => bytes,
                _ => new byte[0],
            };
            string? first = null, inName = null;
            Count(data, data.Length, data.Length, ref first);
            var nameBytes = Encoding.Unicode.GetBytes(name);
            Count(nameBytes, nameBytes.Length, nameBytes.Length, ref inName);
            if (first == null && inName == null) continue;
            var secret = Capture.SecretName.IsMatch(key) || Capture.SecretName.IsMatch(name);
            lines.Add($"{RegistryPaths.Label(key, name)}: {opened.GetValueKind(name)}, {(first == null ? "in its name" : secret ? "not shown" : first)}");
        }
        foreach (var child in opened.GetSubKeyNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            lines.AddRange(InKey(key + "\\" + child));
        return lines;
    }

    /// <summary>Count the paths that start before "end", and keep the first one that we find.</summary>
    static int Count(byte[] data, int length, int end, ref string? first)
    {
        var count = 0;
        for (var colon = 0; (colon = Array.IndexOf(data, (byte)':', colon, length - colon)) >= 0; colon++)
        {
            foreach (var pattern in Patterns)
            {
                var start = colon - pattern.Colon;
                if (start >= end || !pattern.Matches(data, start, length)) continue;
                count++;
                first ??= Shown(data, start, length, pattern.Encoding);
                break;
            }
        }
        return count;
    }

    /// <summary>The whole path, up to a character that cannot be in a path.</summary>
    static string Shown(byte[] data, int start, int length, Encoding encoding)
    {
        var text = encoding.GetString(data, start, Math.Min(ShownLength * 2, length - start));
        var end = text.IndexOfAny("\"<>|*?;\uFFFD".Concat(Enumerable.Range(0, 32).Select(c => (char)c)).ToArray());
        if (end >= 0) text = text.Substring(0, end);
        return text.Length > ShownLength ? text.Substring(0, ShownLength) + "..." : text;
    }

    static bool LooksLikeText(byte[] data, int length)
    {
        var utf16 = length >= 2 && (data[0] == 0xFF && data[1] == 0xFE || data[0] == 0xFE && data[1] == 0xFF);
        return utf16 || Array.IndexOf(data, (byte)0, 0, length) < 0;
    }
}
