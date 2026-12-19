using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace AppRecipes;

/// <summary>The kinds of change that an install records, so that uninstall can undo them.</summary>
static class ChangeKinds
{
    /// <summary>Whether the change is a file that the install placed or took over, which the uninstall removes while it is unchanged.</summary>
    public static bool IsOwnFile(this ChangeKind kind) =>
        kind is ChangeKind.FileLinked or ChangeKind.FileCopied or ChangeKind.FileAdopted;
}

enum ChangeKind
{
    /// <summary>A new file placed as a hard link. Identity: Volume and Index.</summary>
    FileLinked,
    /// <summary>A new file placed as a copy. Identity: Hash.</summary>
    FileCopied,
    /// <summary>A file that was already at Path with the same contents as ours. We left it alone. Identity: Hash.</summary>
    FileAdopted,
    /// <summary>A file that we moved to Backup before placing ours at Path.</summary>
    FileReplaced,
    /// <summary>A text file that we edited. Backup holds the original, Hash the edited contents.</summary>
    FileEdited,
    /// <summary>A folder that did not exist before.</summary>
    FolderCreated,
    /// <summary>A real folder that we moved from Target to Path.</summary>
    FolderMoved,
    /// <summary>Files in the folder Path that we made read-only. Backup is the list of those files.</summary>
    FilesMadeReadOnly,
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
    /// <summary>A number unique within one record, so that an undo line can name the change.</summary>
    public int Id { get; set; }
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

    /// <summary>For a registry value in a key we created: the highest key that we created with it, for example a vendor key.</summary>
    public string? CreatedFrom { get; set; }

    public ChangeKind ParsedKind => (ChangeKind)Enum.Parse(typeof(ChangeKind), Kind);
}

/// <summary>
/// The list of changes made by installs of one recipe at one location. A
/// second install adds to the same record.
///
/// The file is a log with one JSON object per line: {"Change": {...}} for a
/// change, and {"Undone": id} when uninstall undid the change with that id.
/// We append one line per change and flush it, so an install that stops
/// halfway still has an exact record, and a large install never rewrites the
/// whole file. Uninstall rewrites the file once, at the end, with only the
/// changes it left in place.
/// </summary>
sealed class InstallRecord
{
    static readonly JavaScriptSerializer Json = new() { MaxJsonLength = int.MaxValue };

    readonly string path;
    readonly List<Change> changes;
    int nextId;

    public string BackupDirectory { get; }
    public IReadOnlyList<Change> Changes => changes;

    InstallRecord(string path, List<Change> changes)
    {
        this.path = path;
        this.changes = changes;
        nextId = changes.Count == 0 ? 1 : changes.Max(c => c.Id) + 1;
        BackupDirectory = System.IO.Path.Combine(StateDirectory, "backups", System.IO.Path.GetFileNameWithoutExtension(path));
    }

    public static string StateDirectory =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppRecipes");

    /// <summary>
    /// Return the record of this recipe at this install location, or an
    /// empty one when there is none yet. We name a record after the recipe's
    /// id and a hash of the id and the location, so other write roots can
    /// change. A record from before, named after all the write roots, moves
    /// to its new name when "migrate" is set, and a plan reads it in place.
    /// </summary>
    public static InstallRecord Open(Recipe recipe, string location, IEnumerable<string> expandedWriteRoots, bool migrate)
    {
        var folder = System.IO.Path.Combine(StateDirectory, "installs");
        var key = recipe.Id + "|" + System.IO.Path.GetFullPath(location).TrimEnd('\\').ToLowerInvariant();
        var file = System.IO.Path.Combine(folder, $"{recipe.Id}-{ShortHash(key)}.jsonl");
        if (!File.Exists(file))
        {
            var earlier = EarlierFile(recipe, expandedWriteRoots);
            if (File.Exists(earlier))
            {
                if (!migrate) return new InstallRecord(earlier, Read(earlier));
                MoveRecord(earlier, file);
            }
        }
        return new InstallRecord(file, File.Exists(file) ? Read(file) : new List<Change>());
    }

    static string ShortHash(string text)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "").Substring(0, 12);
    }

    /// <summary>The name of a record from before records had an id: the recipe name and a hash of the name and all the write roots.</summary>
    static string EarlierFile(Recipe recipe, IEnumerable<string> expandedWriteRoots)
    {
        var key = string.Join("|", expandedWriteRoots.Select(r => r.ToLowerInvariant()).OrderBy(r => r));
        var safeName = new string(recipe.Name.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        return System.IO.Path.Combine(StateDirectory, "installs", $"{safeName}-{ShortHash(recipe.Name + "|" + key)}.jsonl");
    }

    /// <summary>
    /// Move a record and its backup folder to a new name, and correct the
    /// backup paths in it. We write the new record under a temporary name,
    /// move the backup folder and then rename the record, so a run that
    /// stops halfway leaves the earlier record, which the next run moves.
    /// </summary>
    static void MoveRecord(string from, string to)
    {
        var fromBackups = System.IO.Path.Combine(StateDirectory, "backups", System.IO.Path.GetFileNameWithoutExtension(from));
        var toBackups = System.IO.Path.Combine(StateDirectory, "backups", System.IO.Path.GetFileNameWithoutExtension(to));
        string Escaped(string path) => Json.Serialize(path + "\\").Trim('"');
        var text = File.ReadAllText(from).Replace(Escaped(fromBackups), Escaped(toBackups));
        var temporary = to + ".new";
        File.WriteAllText(temporary, text, new UTF8Encoding(false));
        if (Directory.Exists(fromBackups) && !Directory.Exists(toBackups) && !NativeFiles.IsReparsePoint(fromBackups))
            Directory.Move(fromBackups, toBackups);
        File.Move(temporary, to);
        File.Delete(from);
    }

    /// <summary>
    /// Read the log. A last line that is cut off, because the program stopped
    /// while writing it, is ignored. Any other unreadable line is an error,
    /// because then we cannot trust the record.
    /// </summary>
    public static IReadOnlyList<Change> ReadFile(string file) => Read(file);

    static List<Change> Read(string file)
    {
        var lines = File.ReadAllLines(file).Where(l => l.Trim().Length > 0).ToList();
        var byId = new Dictionary<int, Change>();
        var order = new List<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            Dictionary<string, object> entry;
            try
            {
                entry = Json.Deserialize<Dictionary<string, object>>(lines[i]);
            }
            catch (Exception error) when (i == lines.Count - 1 && error is ArgumentException or InvalidOperationException)
            {
                continue;
            }
            if (entry.TryGetValue("Undone", out var undone))
            {
                byId.Remove(Convert.ToInt32(undone));
                continue;
            }
            var change = Json.ConvertToType<Change>(entry["Change"]);
            byId[change.Id] = change;
            order.Add(change.Id);
        }
        return order.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
    }

    public string FilePath => path;

    public void Add(Change change)
    {
        change.Id = nextId++;
        changes.Add(change);
        Append(new Dictionary<string, object> { ["Change"] = change });
    }

    public void MarkUndone(Change change)
    {
        changes.Remove(change);
        Append(new Dictionary<string, object> { ["Undone"] = change.Id });
    }

    /// <summary>Rewrite the log with only the remaining changes, or delete it when none remain.</summary>
    public void Compact()
    {
        if (changes.Count == 0)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        var temporary = path + ".tmp";
        File.WriteAllLines(temporary, changes.Select(c => Json.Serialize(new Dictionary<string, object> { ["Change"] = c })));
        if (File.Exists(path)) File.Replace(temporary, path, null);
        else File.Move(temporary, path);
    }

    void Append(Dictionary<string, object> entry)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.WriteLine(Json.Serialize(entry));
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Return a path inside this record's backup folder for a file at the given path.</summary>
    public string NewBackupPath(string forPath) =>
        System.IO.Path.Combine(BackupDirectory, DateTime.Now.ToString("yyyy-MM-dd_HHmmss_fff"), PathSafety.RelativeBackupName(forPath));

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
