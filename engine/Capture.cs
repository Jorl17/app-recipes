using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AppRecipes;

/// <summary>
/// Draft a recipe and its payload from a clean folder, the same folder with
/// mods, and registry keys. The draft is a starting point for a person or
/// an agent, who then names the steps, adds options and saves, and checks
/// it with a dry run against the modded folder.
///
/// We only read from the clean folder, the modded folder and the registry,
/// and never follow a link while reading. We only write inside the output
/// folder, which must not exist yet. A file that differs from the clean
/// folder goes to payload\mods as a hard link when the output is on the
/// same drive, and as a copy otherwise. Registry values that look secret,
/// such as a CD key, go to private\ and never into the recipe or the log.
/// </summary>
static class Capture
{
    static readonly Regex SecretName = new(@"ergc|key|serial|password|token|licen[cs]e", RegexOptions.IgnoreCase);

    public static void Run(string clean, string modded, string output, string name, IReadOnlyList<string> registryKeys, Log log)
    {
        clean = Path.GetFullPath(clean);
        modded = Path.GetFullPath(modded);
        output = Path.GetFullPath(output);
        if (!Directory.Exists(clean)) throw new RecipeException($"The clean folder {clean} does not exist.");
        if (!Directory.Exists(modded)) throw new RecipeException($"The modded folder {modded} does not exist.");
        if (Directory.Exists(output) || File.Exists(output)) throw new RecipeException($"{output} already exists. Capture writes only into a new folder.");
        foreach (var source in new[] { clean, modded })
        {
            if (PathSafety.IsInside(output, source) || PathSafety.IsInside(source, output))
                throw new RecipeException($"The output folder and {source} must not be inside each other.");
        }
        if (PathSafety.IsInside(clean, modded) || PathSafety.IsInside(modded, clean))
            throw new RecipeException("The clean and the modded folder must not be inside each other.");
        if (PathSafety.IsForbiddenRoot(output)) throw new RecipeException($"{output} is a protected folder.");
        if (PathSafety.HasLinkInAncestors(Path.GetDirectoryName(output)!))
            throw new RecipeException($"{output} is inside a junction or symbolic link.");
        foreach (var key in registryKeys) RegistryPaths.ValidateRoot(key);

        log.Info($"Reading {clean}");
        var cleanTree = Tree.Read(clean);
        log.Info($"Reading {modded}");
        var moddedTree = Tree.Read(modded);

        var payloadMods = Path.Combine(output, "payload", "mods");
        var link = NativeFiles.OnSameVolume(modded, Path.GetDirectoryName(output)!);
        Directory.CreateDirectory(output);
        int changed = 0, unchanged = 0;
        foreach (var relative in moddedTree.Files)
        {
            var moddedFile = Path.Combine(modded, relative);
            var cleanFile = Path.Combine(clean, relative);
            if (cleanTree.FileSet.Contains(relative) && AreIdentical(cleanFile, moddedFile))
            {
                unchanged++;
                continue;
            }
            var target = Path.Combine(payloadMods, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (link) NativeFiles.CreateHardLink(target, moddedFile);
            else File.Copy(moddedFile, target);
            changed++;
        }
        var removed = cleanTree.Files.Where(f => !moddedTree.FileSet.Contains(f)).ToList();
        log.Change($"{changed:N0} added or changed files {(link ? "hard-linked" : "copied")} into {payloadMods}");
        log.Info($"{unchanged:N0} files are the same as in the clean folder");
        if (removed.Count > 0) log.Warning($"{removed.Count:N0} files of the clean folder are missing in the modded folder. See capture-report.txt.");

        var steps = new List<object>();
        if (changed > 0)
            steps.Add(Obj(("kind", "files"), ("title", "Mod files"), ("from", "{Payload}\\mods"), ("to", "{Target}"), ("mode", "link")));
        steps.Add(Obj(("kind", "files"), ("title", "Files of the clean game"), ("from", "{Clean}"), ("to", "{Target}"), ("mode", "link"), ("existing", "keep")));

        var report = new StringBuilder();
        report.AppendLine($"Capture of {modded}");
        report.AppendLine($"Clean folder: {clean}");
        report.AppendLine($"{changed} added or changed files, {unchanged} unchanged files.");
        foreach (var junction in moddedTree.Junctions)
        {
            var path = Path.Combine(modded, junction);
            var targetPath = NativeFiles.ReadJunctionTarget(path);
            if (targetPath == null) continue;
            var target = PathSafety.IsInside(targetPath, modded)
                ? "{Target}" + targetPath.Substring(modded.TrimEnd('\\').Length)
                : targetPath;
            steps.Add(Obj(("kind", "junction"), ("path", "{Target}\\" + junction), ("target", target)));
            log.Change($"junction {junction} -> {target}");
        }
        AppendList(report, "Files of the clean folder that are missing in the modded folder. The draft does not remove them:", removed);
        AppendList(report, "Symbolic links in the modded folder, not captured:", moddedTree.SymbolicLinks);
        AppendList(report, "Links in the clean folder, not followed:", cleanTree.Junctions.Concat(cleanTree.SymbolicLinks).ToList());

        var secrets = new List<string>();
        var skippedValues = new List<string>();
        foreach (var key in registryKeys) CaptureKey(key, output, steps, secrets, skippedValues, log);
        AppendList(report, "Registry values written to private\\ instead of the recipe:", secrets);
        AppendList(report, "Registry values of a type that the registry step does not support, not captured:", skippedValues);

        var variables = Obj(("Clean", clean), ("Target", modded), ("Secrets", "{RecipeDir}\\private"));
        var recipe = Obj(
            ("name", name),
            ("writeRoots", new List<object> { "{Target}" }),
            ("registryRoots", registryKeys.Cast<object>().ToList()),
            ("variables", variables),
            ("notes", new List<object>()),
            ("steps", steps));
        File.WriteAllText(Path.Combine(output, "recipe.json"), JsonText.Write(recipe), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(output, "capture-report.txt"), report.ToString(), new UTF8Encoding(false));
        log.Change($"Draft recipe: {Path.Combine(output, "recipe.json")}");
    }

    static void CaptureKey(string key, string output, List<object> steps, List<string> secrets, List<string> skipped, Log log)
    {
        var (hive, subKey) = RegistryPaths.Split(key);
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var opened = root.OpenSubKey(subKey);
        if (opened == null)
        {
            log.Warning($"{key} does not exist");
            return;
        }
        foreach (var valueName in opened.GetValueNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            var step = ValueStep(key, opened, valueName, output, secrets, skipped, log);
            if (step != null) steps.Add(step);
        }
        foreach (var child in opened.GetSubKeyNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            CaptureKey(key + "\\" + child, output, steps, secrets, skipped, log);
    }

    /// <summary>
    /// Return a registry step that sets one value as it is now, or null when
    /// the value has a type that the registry step does not support. A value
    /// that looks secret, such as a CD key, goes to private\ in the output
    /// folder, and the step reads it from there. We never log a secret.
    /// </summary>
    public static object? ValueStep(string key, RegistryKey opened, string valueName, string output, List<string> secrets, List<string> skipped, Log log)
    {
        var label = valueName.Length == 0 ? $"{key} (default)" : $"{key}\\{valueName}";
        var kind = opened.GetValueKind(valueName);
        var raw = opened.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        string? type = kind switch
        {
            RegistryValueKind.String => null,
            RegistryValueKind.ExpandString => "expandString",
            RegistryValueKind.DWord => "dWord",
            RegistryValueKind.QWord => "qWord",
            _ => "unsupported",
        };
        if (type == "unsupported" || raw == null)
        {
            skipped.Add($"{label} ({kind})");
            return null;
        }
        var text = kind switch
        {
            RegistryValueKind.DWord => unchecked((uint)(int)raw).ToString(),
            RegistryValueKind.QWord => unchecked((ulong)(long)raw).ToString(),
            _ => (string)raw,
        };
        var fields = new List<(string, object)> { ("kind", "registry"), ("key", key) };
        if (valueName.Length > 0) fields.Add(("name", valueName));
        if (SecretName.IsMatch(key) || SecretName.IsMatch(valueName))
        {
            var fileName = Regex.Replace(Path.GetFileName(key) + (valueName.Length > 0 ? "-" + valueName : ""), "[^A-Za-z0-9]+", "-").Trim('-') + ".txt";
            var privateFolder = Path.Combine(output, "private");
            Directory.CreateDirectory(privateFolder);
            File.WriteAllText(Path.Combine(privateFolder, fileName), text + Environment.NewLine, new UTF8Encoding(false));
            fields.Add(("valueFromFile", "{Secrets}\\" + fileName));
            secrets.Add($"{label} -> private\\{fileName}");
            log.Change($"registry {label} = (written to private\\{fileName}, not shown)");
        }
        else
        {
            fields.Add(("value", text));
            log.Change($"registry {label} = {text}");
        }
        if (type != null) fields.Add(("type", type));
        return Obj(fields.ToArray());
    }

    static bool AreIdentical(string a, string b)
    {
        if (NativeFiles.IsSameFile(a, b)) return true;
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        return InstallRecord.HashFile(a) == InstallRecord.HashFile(b);
    }

    public static void AppendList(StringBuilder report, string heading, IReadOnlyCollection<string> items)
    {
        if (items.Count == 0) return;
        report.AppendLine();
        report.AppendLine(heading);
        foreach (var item in items) report.AppendLine("  " + item);
    }

    public static List<KeyValuePair<string, object>> Obj(params (string Key, object Value)[] fields) =>
        fields.Select(f => new KeyValuePair<string, object>(f.Key, f.Value)).ToList();

    /// <summary>The files and links under a folder, as paths relative to it. We never follow a link.</summary>
    sealed class Tree
    {
        public List<string> Files { get; } = new();
        public HashSet<string> FileSet { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Junctions { get; } = new();
        public List<string> SymbolicLinks { get; } = new();

        public static Tree Read(string root)
        {
            var tree = new Tree();
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                foreach (var entry in Directory.EnumerateFileSystemEntries(current))
                {
                    var relative = entry.Substring(root.TrimEnd('\\').Length + 1);
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        if (NativeFiles.ReadJunctionTarget(entry) != null) tree.Junctions.Add(relative);
                        else tree.SymbolicLinks.Add(relative);
                    }
                    else if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                    else
                    {
                        tree.Files.Add(relative);
                        tree.FileSet.Add(relative);
                    }
                }
            }
            tree.Files.Sort(StringComparer.OrdinalIgnoreCase);
            return tree;
        }
    }
}

/// <summary>
/// Write JSON for recipes that people read and edit: one field per line at
/// the top level, and each object inside an array on one line.
/// </summary>
static class JsonText
{
    public static string Write(List<KeyValuePair<string, object>> root)
    {
        var text = new StringBuilder("{\n");
        for (var i = 0; i < root.Count; i++)
        {
            text.Append("  ").Append(Quote(root[i].Key)).Append(": ");
            if (root[i].Value is List<object> list && list.Count > 0 && list[0] is List<KeyValuePair<string, object>>)
            {
                text.Append("[\n");
                for (var j = 0; j < list.Count; j++)
                    text.Append("    ").Append(Inline(list[j])).Append(j < list.Count - 1 ? ",\n" : "\n");
                text.Append("  ]");
            }
            else text.Append(Inline(root[i].Value));
            text.Append(i < root.Count - 1 ? ",\n" : "\n");
        }
        return text.Append("}\n").ToString();
    }

    static string Inline(object value) => value switch
    {
        string s => Quote(s),
        bool b => b ? "true" : "false",
        List<KeyValuePair<string, object>> fields => "{ " + string.Join(", ", fields.Select(f => Quote(f.Key) + ": " + Inline(f.Value))) + " }",
        List<object> items => "[" + string.Join(", ", items.Select(Inline)) + "]",
        _ => throw new ArgumentException($"Cannot write {value.GetType().Name} as JSON."),
    };

    static string Quote(string text)
    {
        var result = new StringBuilder("\"");
        foreach (var c in text)
        {
            switch (c)
            {
                case '"': result.Append("\\\""); break;
                case '\\': result.Append("\\\\"); break;
                case '\n': result.Append("\\n"); break;
                case '\r': result.Append("\\r"); break;
                case '\t': result.Append("\\t"); break;
                default:
                    if (c < 0x20) result.Append($"\\u{(int)c:x4}");
                    else result.Append(c);
                    break;
            }
        }
        return result.Append('"').ToString();
    }
}
