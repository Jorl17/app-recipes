using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AppRecipes;

/// <summary>
/// Draft a recipe and its payload from a recording of what an installer did:
/// the files it wrote and deleted, and the registry values it set and
/// deleted. The record command makes such a recording with Windows' event
/// tracing, and the recording file can also be written by hand.
///
/// We copy every written file that still exists into the payload, grouped
/// by the highest folders that contain them, with a files step and a write
/// root for each folder. For every value the installer set, we read its
/// value now and add a registry step. We leave out the temporary folders
/// that the recording lists, and areas of the registry that a recipe may
/// not write. recording-report.txt lists everything we left out, and every
/// file and value that the installer deleted, because the draft does not
/// delete anything.
/// </summary>
static class RecordingDraft
{
    public static void Run(string recordingPath, string output, string name, Log log)
    {
        output = Path.GetFullPath(output);
        if (!File.Exists(recordingPath)) throw new RecipeException($"The recording {recordingPath} does not exist.");
        if (Directory.Exists(output) || File.Exists(output)) throw new RecipeException($"{output} already exists. The draft goes only into a new folder.");
        if (PathSafety.IsForbiddenRoot(output)) throw new RecipeException($"{output} is a protected folder.");

        var recording = new JsonObject(new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(File.ReadAllText(recordingPath)), "recording");
        var files = recording.OptionalObject("files");
        var written = files?.OptionalStringArray("written")?.ToList() ?? new List<string>();
        var deletedFiles = files?.OptionalStringArray("deleted")?.ToList() ?? new List<string>();
        var hardLinks = files?.OptionalStringArray("hardLinks")?.ToList() ?? new List<string>();
        var symbolicLinks = files?.OptionalStringArray("symbolicLinks")?.ToList() ?? new List<string>();
        var junctions = files?.OptionalArray("junctions")?.Select(j => (Path: Path.GetFullPath(j.RequiredString("path")), Target: j.RequiredString("target"))).ToList()
            ?? new List<(string Path, string Target)>();
        var registry = recording.OptionalObject("registry");
        var createdKeys = registry?.OptionalStringArray("createdKeys")?.ToList() ?? new List<string>();
        var deletedKeys = registry?.OptionalStringArray("deletedKeys")?.ToList() ?? new List<string>();
        var setValues = registry?.OptionalArray("set")?.Select(v => (Key: v.RequiredString("key"), Name: v.OptionalString("name") ?? "")).ToList()
            ?? new List<(string, string)>();
        var deletedValues = registry?.OptionalArray("deleted")?.Select(v => (Key: v.RequiredString("key"), Name: v.OptionalString("name") ?? "")).ToList()
            ?? new List<(string, string)>();
        // The recording lists the folders that count as temporary, such as
        // %TEMP% and the Windows folder, and the draft leaves them out.
        var leftOutFolders = (recording.OptionalStringArray("temporaryFolders") ?? Enumerable.Empty<string>())
            .Select(f => Path.GetFullPath(f)).ToList();

        Directory.CreateDirectory(output);
        var report = new StringBuilder();
        report.AppendLine($"Draft from the recording {Path.GetFullPath(recordingPath)}");
        var installer = recording.OptionalString("installer");
        if (installer != null) report.AppendLine($"Installer: {installer}");

        // Files: the written files that still exist, outside the folders we leave out.
        var leftOut = new List<string>();
        var kept = new List<string>();
        foreach (var file in written.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (leftOutFolders.Any(folder => PathSafety.IsInside(file, folder))) leftOut.Add(file);
            else if (!File.Exists(file)) leftOut.Add(file + " (gone after the install)");
            else if (NativeFiles.IsReparsePoint(file)) leftOut.Add(file + " (a link)");
            else kept.Add(file);
        }
        junctions = junctions.Where(j => !leftOutFolders.Any(folder => PathSafety.IsInside(j.Path, folder))).ToList();
        var folders = HighestFolders(kept.Select(f => Path.GetDirectoryName(f)!).Concat(junctions.Select(j => Path.GetDirectoryName(j.Path)!)));
        var steps = new List<object>();
        var variables = new List<(string, object)> { ("Secrets", "{RecipeDir}\\private") };
        var writeRoots = new List<object>();
        for (var i = 0; i < folders.Count; i++)
        {
            var folder = folders[i];
            var variable = $"Folder{i + 1}";
            var part = $"{i + 1}-{Path.GetFileName(folder.TrimEnd('\\'))}";
            var payloadFolder = Path.Combine(output, "payload", part);
            var count = 0;
            foreach (var file in kept.Where(f => PathSafety.IsInside(f, folder)))
            {
                var target = Path.Combine(payloadFolder, file.Substring(folder.TrimEnd('\\').Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
                count++;
            }
            variables.Add((variable, folder));
            writeRoots.Add("{" + variable + "}");
            if (count == 0) continue;
            steps.Add(Capture.Obj(("kind", "files"), ("title", $"Files in {folder}"), ("from", "{Payload}\\" + part), ("to", "{" + variable + "}"), ("mode", "copy")));
            log.Change($"{count:N0} files from {folder} copied into payload\\{part}");
        }
        // A path inside one of the folders, written with its variable.
        string InFolder(string path)
        {
            for (var i = 0; i < folders.Count; i++)
                if (PathSafety.IsInside(path, folders[i])) return "{Folder" + (i + 1) + "}" + path.Substring(folders[i].TrimEnd('\\').Length);
            return path;
        }
        foreach (var junction in junctions)
        {
            steps.Add(Capture.Obj(("kind", "junction"), ("path", InFolder(junction.Path)), ("target", InFolder(junction.Target))));
            log.Change($"junction {junction.Path} -> {junction.Target}");
        }

        // Registry: the values as they are now, in areas that a recipe may write.
        var registryRoots = new List<string>();
        var registryKeys = new List<string>();
        var secrets = new List<string>();
        var skipped = new List<string>();
        foreach (var group in setValues.Select(v => (Key: RegistryName(v.Key), v.Name)).GroupBy(v => v.Key, StringComparer.OrdinalIgnoreCase))
        {
            var key = group.Key;
            var area = key == null ? null : AllowedArea(key);
            if (key == null || area == null)
            {
                skipped.AddRange(group.Select(v => $"{key ?? "a key of another user"}\\{v.Name} (outside the areas that a recipe may write)"));
                continue;
            }
            var (hive, subKey) = RegistryPaths.Split(key);
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var opened = root.OpenSubKey(subKey);
            if (opened == null)
            {
                skipped.AddRange(group.Select(v => $"{key}\\{v.Name} (gone after the install)"));
                continue;
            }
            foreach (var valueName in group.Select(v => v.Name).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!opened.GetValueNames().Contains(valueName, StringComparer.OrdinalIgnoreCase))
                {
                    skipped.Add($"{key}\\{valueName} (gone after the install)");
                    continue;
                }
                var step = Capture.ValueStep(key, opened, valueName, output, secrets, skipped, log);
                if (step != null) steps.Add(step);
            }
            if (area.Value.Exact) { if (!registryKeys.Contains(area.Value.Root, StringComparer.OrdinalIgnoreCase)) registryKeys.Add(area.Value.Root); }
            else if (!registryRoots.Contains(area.Value.Root, StringComparer.OrdinalIgnoreCase)) registryRoots.Add(area.Value.Root);
        }

        Capture.AppendList(report, "Written files that the draft leaves out:", leftOut);
        Capture.AppendList(report, "Files that the installer deleted. The draft does not delete them:", deletedFiles);
        Capture.AppendList(report, "Registry values that the installer deleted. The draft does not delete them:",
            deletedValues.Select(v => $"{RegistryName(v.Key) ?? v.Key}\\{v.Name}").ToList());
        Capture.AppendList(report, "Registry values that the draft leaves out:", skipped);
        Capture.AppendList(report, "Registry values written to private\\ instead of the recipe:", secrets);
        Capture.AppendList(report, "Hard links that the installer made. The draft copies them as files:", hardLinks);
        Capture.AppendList(report, "Symbolic links that the installer made. The draft does not make them:", symbolicLinks);
        var setKeys = setValues.Select(v => RegistryName(v.Key)).Where(k => k != null).ToList();
        Capture.AppendList(report, "Empty registry keys that the installer created. The draft does not create them:", createdKeys
            .Select(RegistryName).Where(k => k != null && AllowedArea(k) != null && IsEmptyKey(k)
                && !setKeys.Any(s => s!.Equals(k, StringComparison.OrdinalIgnoreCase) || s!.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase)))
            .Select(k => k!).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        Capture.AppendList(report, "Registry keys that the installer deleted. The draft does not delete them:",
            deletedKeys.Select(k => RegistryName(k) ?? k).Distinct(StringComparer.OrdinalIgnoreCase).ToList());

        var recipe = new List<(string, object)>
        {
            ("name", name),
            ("writeRoots", writeRoots),
        };
        if (registryRoots.Count > 0) recipe.Add(("registryRoots", registryRoots.Cast<object>().ToList()));
        if (registryKeys.Count > 0) recipe.Add(("registryKeys", registryKeys.Cast<object>().ToList()));
        recipe.Add(("variables", Capture.Obj(variables.ToArray())));
        recipe.Add(("notes", new List<object>()));
        recipe.Add(("steps", steps));
        File.WriteAllText(Path.Combine(output, "recipe.json"), JsonText.Write(Capture.Obj(recipe.ToArray())), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(output, "recording-report.txt"), report.ToString(), new UTF8Encoding(false));
        log.Change($"Draft recipe: {Path.Combine(output, "recipe.json")}");
    }

    /// <summary>Whether a key exists and has no values and no subkeys.</summary>
    static bool IsEmptyKey(string key)
    {
        var (hive, subKey) = RegistryPaths.Split(key);
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var opened = root.OpenSubKey(subKey);
        return opened != null && opened.ValueCount == 0 && opened.SubKeyCount == 0;
    }

    /// <summary>The fewest folders that contain all the given folders: a folder inside another counts as the other.</summary>
    static List<string> HighestFolders(IEnumerable<string> folders)
    {
        var sorted = folders.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f.Length).ToList();
        var highest = new List<string>();
        foreach (var folder in sorted)
            if (!highest.Any(h => PathSafety.IsInside(folder, h))) highest.Add(folder);
        return highest;
    }

    /// <summary>
    /// Turn a key name from Windows' event tracing, such as
    /// \REGISTRY\MACHINE\SOFTWARE\Vendor or \REGISTRY\USER\&lt;SID&gt;\Software\Vendor,
    /// into HKLM\... or HKCU\... Returns null for a key of another user.
    /// Names that start with HKLM\ or HKCU\ stay as they are.
    /// </summary>
    public static string? RegistryName(string key)
    {
        key = key.TrimEnd('\\');
        if (key.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase) || key.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase)) return key;
        const string machine = @"\REGISTRY\MACHINE\";
        if (key.StartsWith(machine, StringComparison.OrdinalIgnoreCase)) return @"HKLM\" + key.Substring(machine.Length);
        var user = @"\REGISTRY\USER\" + WindowsIdentity.GetCurrent().User!.Value;
        if (key.StartsWith(user + @"_Classes\", StringComparison.OrdinalIgnoreCase)) return @"HKCU\Software\Classes\" + key.Substring(user.Length + 9);
        if (key.StartsWith(user + @"\", StringComparison.OrdinalIgnoreCase)) return @"HKCU\" + key.Substring(user.Length + 1);
        return null;
    }

    /// <summary>
    /// The registry root that a recipe needs for a key: Software\Vendor\Product
    /// in registryRoots, or the exact key Software\Name in registryKeys. Returns
    /// null for keys that a recipe may not write, such as those of Windows.
    /// </summary>
    static (string Root, bool Exact)? AllowedArea(string key)
    {
        var parts = key.Split('\\');
        var index = 2;
        if (parts.Length > index && parts[index].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase)) index++;
        if (parts.Length <= index) return null;
        try
        {
            if (parts.Length >= index + 2)
            {
                var root = string.Join("\\", parts.Take(index + 2));
                RegistryPaths.ValidateRoot(root);
                return (root, false);
            }
            RegistryPaths.ValidateExactKey(key);
            return (key, true);
        }
        catch (RecipeException)
        {
            return null;
        }
    }
}
