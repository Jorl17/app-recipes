using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace AppRecipes;

/// <summary>
/// Undo the changes in an install record, newest first.
///
/// We only ever act on recorded changes, and only when the thing is still
/// exactly what we created. Anything else is left in place, or moved to the
/// backup folder, and reported. In detail:
/// - Every path passes the same checks as an install: inside the write
///   roots, and no junction or symbolic link on the path.
/// - We delete a file only when it is still the file we placed: the same
///   file identity for a link, the same SHA-256 for a copy. Otherwise we move
///   it to the backup folder.
/// - We remove a folder only when we created it, it is a real folder and it
///   is empty, with a call that refuses folders that are not empty.
/// - We remove a junction only when it still points where we pointed it, and
///   never touch the folder it points to.
/// - We change a registry value only when it still has the value we set, and
///   remove a key only when we created it and it is completely empty.
/// - We restore a backup only to a path that is free, never over a file.
/// - We remove a change from the record only after we undid it, so an
///   interrupted uninstall can run again.
/// </summary>
sealed class Uninstaller
{
    readonly InstallContext context;
    readonly InstallRecord record;
    int undone, skipped;

    /// <summary>
    /// In a dry run, the paths that earlier undos would have removed. Nothing
    /// is removed in a dry run, so without this the plan would show folders as
    /// not empty and edited files as changed, unlike the real uninstall.
    /// </summary>
    readonly System.Collections.Generic.HashSet<string> plannedRemovals = new(StringComparer.OrdinalIgnoreCase);

    bool Exists(string path) =>
        (File.Exists(path) || Directory.Exists(path)) && !(context.DryRun && plannedRemovals.Contains(path));

    void PlanRemoval(string path)
    {
        if (context.DryRun) plannedRemovals.Add(Path.GetFullPath(path).TrimEnd('\\'));
    }

    public Uninstaller(InstallContext context, InstallRecord record)
    {
        this.context = context;
        this.record = record;
    }

    /// <summary>Undo every recorded change, or describe the undo in a dry run. Returns the number of changes left in place.</summary>
    /// <summary>Called with the number of changes handled so far and the total.</summary>
    public Action<int, int>? Progress { get; set; }

    public int Run()
    {
        var total = record.Changes.Count;
        for (var i = record.Changes.Count - 1; i >= 0; i--)
        {
            Progress?.Invoke(total - 1 - i, total);
            var change = record.Changes[i];
            bool done;
            try
            {
                done = Undo(change, i);
            }
            catch (Exception error) when (error is RecipeException or IOException or UnauthorizedAccessException)
            {
                context.Log.Warning($"{change.Kind} {change.Path}: left in place, because {error.Message}");
                done = false;
            }
            if (done)
            {
                undone++;
                if (!context.DryRun) record.MarkUndone(change);
            }
            else skipped++;
        }
        Progress?.Invoke(total, total);
        if (!context.DryRun)
        {
            record.Compact();
            RemoveEmptyBackupFolders(record.BackupDirectory);
        }
        var verb = context.DryRun ? "would undo" : "undid";
        context.Log.Info($"{verb} {undone} changes, left {skipped} in place");
        return skipped;
    }

    bool Undo(Change change, int index) => change.ParsedKind switch
    {
        ChangeKind.FileLinked => UndoPlacedFile(change, IsSameLink(change)),
        ChangeKind.FileCopied => UndoPlacedFile(change, HasRecordedHash(change)),
        ChangeKind.FileAdopted => UndoPlacedFile(change, HasRecordedHash(change), "delete the file, which was already here and which this install took over"),
        ChangeKind.FileReplaced => RestoreBackup(change),
        ChangeKind.FileEdited => UndoEdit(change, index),
        ChangeKind.FolderCreated => UndoFolder(change),
        ChangeKind.FolderMoved => UndoMove(change),
        ChangeKind.FilesMadeReadOnly => UndoReadOnly(change),
        ChangeKind.JunctionCreated => UndoJunction(change),
        ChangeKind.RegistrySet => UndoRegistry(change),
        ChangeKind.ShortcutCreated => UndoShortcut(change),
        ChangeKind.ProgramRun => Report(change, $"we ran {change.Path} during the install, and cannot undo what it did"),
        _ => Report(change, "this kind of change has no undo"),
    };

    bool UndoPlacedFile(Change change, bool unchanged, string deleteText = "delete the file we placed")
    {
        var path = context.WritablePath(change.Path);
        if (!Exists(path)) return Done(change, "already gone");
        PlanRemoval(path);
        if (unchanged && SamePath(path, ThisProgram.FilePath()))
        {
            // Windows does not delete the file of a running program, but it
            // renames it. This happens when the maintenance tool uninstalls
            // the install that it belongs to.
            var moved = record.NewBackupPath(path);
            Act(change, $"move this running program to {moved}, because Windows does not delete a running program", () => MoveToBackup(path, moved));
            return true;
        }
        if (unchanged)
        {
            Act(change, deleteText, () => NativeFiles.DeleteLink(path));
            return true;
        }
        var backup = record.NewBackupPath(path);
        Act(change, $"move it to {backup}, because it changed since the install", () => MoveToBackup(path, backup));
        return true;
    }

    bool IsSameLink(Change change)
    {
        if (!File.Exists(change.Path)) return false;
        var identity = NativeFiles.GetIdentity(change.Path);
        return identity.Volume == change.Volume && identity.Index == change.Index;
    }

    bool HasRecordedHash(Change change) =>
        File.Exists(change.Path) && InstallRecord.HashFile(change.Path) == change.Hash;

    bool RestoreBackup(Change change)
    {
        var path = context.WritablePath(change.Path);
        if (change.Backup == null || !File.Exists(change.Backup))
            return Report(change, $"its backup {change.Backup} is missing");
        if (File.Exists(path) || Directory.Exists(path))
            return Report(change, $"something is at {path} again, so we do not restore {change.Backup} over it");
        Act(change, $"move the original back from {change.Backup}", () =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            NativeFiles.MoveVerified(change.Backup, path);
        });
        return true;
    }

    bool UndoEdit(Change change, int index)
    {
        var path = context.WritablePath(change.Path);
        if (change.Backup == null || !File.Exists(change.Backup))
            return Report(change, $"its backup {change.Backup} is missing");
        if (!File.Exists(path))
            return Report(change, "the edited file is gone, so we leave the original in the backup folder");
        if (InstallRecord.HashFile(path) != change.Hash)
            return Report(change, $"it changed since the install, so we keep it. The original is in {change.Backup}");

        // When this install also placed the file, putting the original back is
        // pointless: the earlier change removes the file. We delete the edited
        // file, which is exactly as we wrote it, and the earlier change then
        // finds the file already gone. The original stays in the backup folder.
        var placedByThisInstall = record.Changes.Take(index).Any(c =>
            c.ParsedKind.IsOwnFile() && string.Equals(c.Path, change.Path, StringComparison.OrdinalIgnoreCase));
        if (placedByThisInstall)
        {
            PlanRemoval(path);
            Act(change, "delete the edited file, which this install also placed", () =>
            {
                NativeFiles.DeleteLink(path);
                DeleteOwnBackup(change.Backup);
            });
            return true;
        }
        Act(change, $"put back the original from {change.Backup}", () =>
        {
            NativeFiles.DeleteLink(path);
            File.Copy(change.Backup, path);
            DeleteOwnBackup(change.Backup);
        });
        return true;
    }

    bool UndoFolder(Change change)
    {
        var path = context.WritablePath(change.Path);
        if (!Directory.Exists(path) || !Exists(path)) return Done(change, "already gone");
        if (NativeFiles.IsReparsePoint(path)) return Report(change, "it is a link now, not the folder we created");
        if (Directory.GetFileSystemEntries(path).Any(Exists)) return Report(change, "it is not empty");
        PlanRemoval(path);
        Act(change, "remove the empty folder we created", () => NativeFiles.RemoveEmptyFolder(path));
        return true;
    }

    /// <summary>Clear the read-only flag on the files that we made read-only, when they are still in that folder.</summary>
    bool UndoReadOnly(Change change)
    {
        var folder = context.WritablePath(change.Path);
        if (change.Backup == null || !File.Exists(change.Backup)) return Report(change, "the list of files we changed is missing");
        var files = File.ReadAllLines(change.Backup)
            .Where(f => PathSafety.IsInside(f, folder) && File.Exists(f) && !NativeFiles.IsReparsePoint(f))
            .ToList();
        Act(change, $"clear the read-only flag on {files.Count:N0} files", () =>
        {
            foreach (var file in files)
            {
                context.WritablePath(file);
                File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
            }
        });
        return true;
    }

    /// <summary>Move a folder back, when it is still a real folder and its old path is free.</summary>
    bool UndoMove(Change change)
    {
        var path = context.WritablePath(change.Path);
        var original = context.WritablePath(change.Target!, lastPartMayBeLink: true);
        if (!Exists(path)) return Report(change, "it is no longer there");
        if (NativeFiles.IsReparsePoint(path)) return Report(change, "it is a link now");
        if (Exists(original)) return Report(change, $"{original} exists again");
        PlanRemoval(path);
        Act(change, $"move it back to {original}", () => Directory.Move(path, original));
        return true;
    }

    /// <summary>Delete the copy of an original that we made before editing, once the original is back or no longer needed.</summary>
    void DeleteOwnBackup(string backup)
    {
        if (!PathSafety.IsInside(backup, record.BackupDirectory)) return;
        if (File.Exists(backup)) NativeFiles.DeleteLink(backup);
    }

    /// <summary>
    /// Remove the empty folders in the record's backup folder, deepest first,
    /// and the backup folder itself when it is empty. We never delete a file
    /// here: files that the uninstall moved to the backups stay.
    /// </summary>
    static void RemoveEmptyBackupFolders(string root)
    {
        if (!Directory.Exists(root) || NativeFiles.IsReparsePoint(root)) return;
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            if (!NativeFiles.IsReparsePoint(folder)) RemoveEmptyBackupFolders(folder);
        }
        if (!Directory.EnumerateFileSystemEntries(root).Any()) NativeFiles.RemoveEmptyFolder(root);
    }

    bool UndoJunction(Change change)
    {
        var path = context.WritablePath(change.Path, lastPartMayBeLink: true);
        if (!Directory.Exists(path) && !File.Exists(path))
        {
            if (change.PreviousTarget == null) return Done(change, "already gone");
        }
        else
        {
            var target = NativeFiles.ReadJunctionTarget(path);
            if (target == null) return Report(change, "it is no longer a junction");
            if (!SamePath(target, change.Target!)) return Report(change, $"it points to {target} now, not to {change.Target}");
        }

        if (change.PreviousTarget == null) PlanRemoval(path);
        var describe = change.PreviousTarget == null
            ? "remove the junction we created (the folder it points to stays)"
            : $"point the junction back to {change.PreviousTarget}";
        Act(change, describe, () =>
        {
            if (Directory.Exists(path)) NativeFiles.RemoveJunction(path);
            if (change.PreviousTarget != null) NativeFiles.CreateJunction(path, change.PreviousTarget);
        });
        return true;
    }

    bool UndoRegistry(Change change)
    {
        var key = context.WritableRegistryKey(change.Path);
        var (hive, subKey) = RegistryPaths.Split(key);
        var label = string.IsNullOrEmpty(change.Name) ? $"{key} (default)" : $"{key}\\{change.Name}";
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var existing = baseKey.OpenSubKey(subKey, writable: !context.DryRun);
        var current = existing?.GetValue(change.Name ?? "", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (current == null)
        {
            if (!change.PreviousExists) return Done(change, $"{label} is already gone");
            return Report(change, $"{label} is gone, so we do not recreate its previous value");
        }

        var currentText = Convert.ToString(current);
        var ours = change.Secret ? InstallRecord.HashText(currentText) == change.Value : currentText == change.Value;
        if (!ours) return Report(change, $"{label} changed since the install");

        if (change.PreviousExists && change.Secret)
            return Report(change, $"{label} had a secret value before the install, which we did not record, so we leave the current value");

        var describe = change.PreviousExists ? $"set {label} back to {change.PreviousValue}" : $"remove {label}, which did not exist before";
        Act(change, describe, () =>
        {
            if (change.PreviousExists)
            {
                var kind = (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), change.PreviousValueKind!);
                existing!.SetValue(change.Name ?? "", ToRegistryValue(change.PreviousValue!, kind), kind);
            }
            else existing!.DeleteValue(change.Name ?? "");
        });

        existing?.Dispose();
        if (change.KeyCreated) RemoveCreatedKeys(baseKey, key, subKey, change.CreatedFrom);
        return true;
    }

    /// <summary>
    /// Remove the keys that the install created, from the key of the value
    /// up to the highest key it created, while each one is empty. We never
    /// go above that key, nor above a vendor key such as Software\Vendor.
    /// In a plan, a key counts as empty when only the value we remove, or
    /// only the child key we remove, is in it.
    /// </summary>
    void RemoveCreatedKeys(RegistryKey baseKey, string fullKey, string subKey, string? createdFrom)
    {
        var hive = fullKey.Substring(0, fullKey.IndexOf('\\'));
        var top = subKey;
        if (createdFrom != null)
        {
            var candidate = createdFrom.Substring(createdFrom.IndexOf('\\') + 1);
            var inside = subKey.Equals(candidate, StringComparison.OrdinalIgnoreCase)
                || subKey.StartsWith(candidate + "\\", StringComparison.OrdinalIgnoreCase);
            if (inside && candidate.Split('\\').Length >= 2) top = candidate;
        }

        var current = subKey;
        var removedValue = true;
        var removedChild = false;
        while (true)
        {
            using (var key = baseKey.OpenSubKey(current))
            {
                if (key == null) return;
                var values = key.ValueCount - (context.DryRun && removedValue ? 1 : 0);
                var children = key.SubKeyCount - (context.DryRun && removedChild ? 1 : 0);
                if (values > 0 || children > 0) return;
            }
            var remove = current;
            Act(null, $"remove the empty key {hive}\\{remove}, which we created", () => baseKey.DeleteSubKey(remove, throwOnMissingSubKey: false));
            if (current.Equals(top, StringComparison.OrdinalIgnoreCase)) return;
            removedValue = false;
            removedChild = true;
            current = current.Substring(0, current.LastIndexOf('\\'));
        }
    }

    bool UndoShortcut(Change change)
    {
        var path = context.WritablePath(change.Path);
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return Report(change, "it is not a .lnk file");
        if (File.Exists(path))
        {
            var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic shortcut = ((dynamic)shell).CreateShortcut(path);
            if (!SamePath((string)shortcut.TargetPath, change.Target!))
                return Report(change, $"it points to {(string)shortcut.TargetPath} now");
        }
        if (change.Backup == null) PlanRemoval(path);
        Act(change, change.Backup == null ? "delete the shortcut we created" : $"put back the shortcut from {change.Backup}", () =>
        {
            if (File.Exists(path)) NativeFiles.DeleteLink(path);
            if (change.Backup != null && File.Exists(change.Backup))
            {
                File.Copy(change.Backup, path);
                DeleteOwnBackup(change.Backup);
            }
        });
        return true;
    }

    void Act(Change? change, string description, Action action)
    {
        var subject = change == null ? "" : $"{change.Kind} {change.Path}: ";
        context.Log.Change($"{subject}{description}{(context.DryRun ? " (would do)" : "")}");
        if (!context.DryRun) action();
    }

    bool Done(Change change, string reason)
    {
        context.Log.Skip($"{change.Kind} {change.Path}: {reason}");
        return true;
    }

    bool Report(Change change, string reason)
    {
        context.Log.Warning($"{change.Kind} {change.Path}: left in place, because {reason}");
        return false;
    }

    static void MoveToBackup(string path, string backup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        NativeFiles.MoveVerified(path, backup);
    }

    static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Turn a recorded value back into a registry value. We record DWORD and
    /// QWORD values as .NET prints them, which is signed, so we parse them as
    /// signed numbers and accept large unsigned ones too.
    /// </summary>
    static object ToRegistryValue(string text, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.DWord => unchecked((int)long.Parse(text)),
        RegistryValueKind.QWord => long.TryParse(text, out var signed) ? signed : unchecked((long)ulong.Parse(text)),
        _ => text,
    };
}
