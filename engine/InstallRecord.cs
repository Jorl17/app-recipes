using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace AppRecipes;

/// <summary>The kinds of change that an install records, so that uninstall can undo them.</summary>
enum ChangeKind
{
    /// <summary>A new file placed as a hard link. Identity: Volume and Index.</summary>
    FileLinked,
    /// <summary>A new file placed as a copy. Identity: Hash.</summary>
    FileCopied,
    /// <summary>A file that we moved to Backup before placing ours at Path.</summary>
    FileReplaced,
    /// <summary>A text file that we edited. Backup holds the original, Hash the edited contents.</summary>
    FileEdited,
    /// <summary>A folder that did not exist before.</summary>
    FolderCreated,
    /// <summary>A junction to Target. PreviousTarget is set when we pointed an existing junction elsewhere.</summary>
    JunctionCreated,
    /// <summary>A registry value. Previous* describe the value before, KeyCreated says whether the key existed.</summary>
    RegistrySet,
    /// <summary>A shortcut to Target. Backup holds the shortcut that was there before, if any.</summary>
    ShortcutCreated,
    /// <summary>An outside program that we ran. Uninstall cannot undo it and only reports it.</summary>
    ProgramRun,
}

/// <summary>One recorded change. Only the fields that belong to its Kind are set.</summary>
sealed class Change
{
    public string Kind { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Target { get; set; }
    public string? PreviousTarget { get; set; }
    public string? Backup { get; set; }
    public string? Hash { get; set; }
    public uint Volume { get; set; }
    public ulong Index { get; set; }
    public string? Name { get; set; }
    public string? Value { get; set; }
    public string? ValueKind { get; set; }
    public bool Secret { get; set; }
    public bool PreviousExists { get; set; }
    public string? PreviousValue { get; set; }
    public string? PreviousValueKind { get; set; }
    public bool KeyCreated { get; set; }

    public ChangeKind ParsedKind => (ChangeKind)Enum.Parse(typeof(ChangeKind), Kind);
}

/// <summary>
/// The list of changes made by installs of one recipe at one location. We
/// save it after every change, so that an install that stops halfway still
/// has an exact record. A second install adds to the same record.
/// </summary>
sealed class InstallRecord
{
    readonly string path;
    readonly List<Change> changes;

    public string BackupDirectory { get; }
    public IReadOnlyList<Change> Changes => changes;

    InstallRecord(string path, List<Change> changes)
    {
        this.path = path;
        this.changes = changes;
        BackupDirectory = System.IO.Path.Combine(StateDirectory, "backups", System.IO.Path.GetFileNameWithoutExtension(path));
    }

    public static string StateDirectory =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppRecipes");

    /// <summary>
    /// Return the record for this recipe at the location given by its
    /// expanded write roots, or an empty one when there is none yet.
    /// </summary>
    public static InstallRecord Open(Recipe recipe, IEnumerable<string> expandedWriteRoots)
    {
        var key = string.Join("|", expandedWriteRoots.Select(r => r.ToLowerInvariant()).OrderBy(r => r));
        using var sha = SHA256.Create();
        var id = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(recipe.Name + "|" + key))).Replace("-", "").Substring(0, 12);
        var safeName = new string(recipe.Name.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        var file = System.IO.Path.Combine(StateDirectory, "installs", $"{safeName}-{id}.json");

        var changes = File.Exists(file)
            ? new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<List<Change>>(File.ReadAllText(file))
            : new List<Change>();
        return new InstallRecord(file, changes);
    }

    public string FilePath => path;

    public void Add(Change change)
    {
        changes.Add(change);
        Save();
    }

    public void RemoveAt(int index)
    {
        changes.RemoveAt(index);
        Save();
    }

    /// <summary>Return a path inside this record's backup folder for a file at the given path.</summary>
    public string NewBackupPath(string forPath) =>
        System.IO.Path.Combine(BackupDirectory, DateTime.Now.ToString("yyyy-MM-dd_HHmmss_fff"), PathSafety.RelativeBackupName(forPath));

    void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        if (changes.Count == 0)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(changes));
        if (File.Exists(path)) File.Replace(temporary, path, null);
        else File.Move(temporary, path);
    }

    public static string HashFile(string file)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(file);
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    public static string HashText(string text)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
    }
}
