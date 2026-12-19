using System;
using System.IO;

namespace AppRecipes;

enum PlaceMode
{
    /// <summary>Hard-link each file. Takes no extra disk space, but every link shares the same contents.</summary>
    Link,
    /// <summary>Copy each file, for files that the game or the player edits.</summary>
    Copy,
}

/// <summary>What to do when a different file is already at the target path.</summary>
enum ExistingFiles
{
    /// <summary>Stop the install, because the target is not in the expected state.</summary>
    Error,
    /// <summary>Leave it, for files that a later step replaces or edits.</summary>
    Keep,
    /// <summary>Replace it. A file that exists nowhere else goes to the backup folder first.</summary>
    Replace,
}

/// <summary>
/// Place every file under "from" at the same relative path under "to".
/// Files that are already in place are skipped. "existing" decides what
/// happens to a different file at the target.
/// </summary>
sealed class FilesStep : Step
{
    readonly string from;
    readonly string to;
    readonly PlaceMode mode;
    readonly bool readOnly;
    readonly ExistingFiles existing;

    public FilesStep(JsonObject node) : base(StepKind.Files, node)
    {
        from = node.RequiredString("from");
        to = node.RequiredString("to");
        mode = node.RequiredEnum<PlaceMode>("mode");
        readOnly = node.OptionalBool("readOnly") ?? false;
        existing = node.OptionalEnum<ExistingFiles>("existing") ?? ExistingFiles.Error;
    }

    public override void Run(InstallContext context)
    {
        var source = context.ExpandPath(from);
        var target = context.WritablePath(to);
        if (!Directory.Exists(source))
        {
            if (!context.DryRun) throw new RecipeException($"The source folder {source} does not exist.");
            context.Log.Warning($"{source} does not exist yet. The plan assumes an earlier step creates it.");
            return;
        }

        int placed = 0, skipped = 0, replaced = 0, kept = 0, relinked = 0;
        foreach (var sourceFile in PathSafety.FilesWithoutFollowingLinks(source))
        {
            var relative = sourceFile.Substring(source.Length).TrimStart(Path.DirectorySeparatorChar);
            var targetFile = context.WritablePath(Path.Combine(target, relative));

            if (File.Exists(targetFile))
            {
                if (IsAlreadyPlaced(sourceFile, targetFile))
                {
                    skipped++;
                    continue;
                }
                // A separate copy with the same contents loses nothing when we
                // replace it with a link, and the link saves its disk space.
                if (mode == PlaceMode.Link && HaveSameContents(sourceFile, targetFile))
                {
                    relinked++;
                    if (context.DryRun) continue;
                    NativeFiles.DeleteLink(targetFile);
                    NativeFiles.CreateHardLink(targetFile, sourceFile);
                    continue;
                }
                if (existing == ExistingFiles.Keep)
                {
                    kept++;
                    continue;
                }
                if (existing == ExistingFiles.Error)
                    throw new RecipeException($"{targetFile} already exists and differs from {sourceFile}. Set \"existing\" to \"keep\" or \"replace\".");
                if (!context.DryRun) context.RemoveForReplacement(targetFile);
                replaced++;
            }
            else
            {
                placed++;
            }

            if (context.DryRun) continue;
            context.CreateFolders(Path.GetDirectoryName(targetFile)!);
            if (mode == PlaceMode.Link)
            {
                NativeFiles.CreateHardLink(targetFile, sourceFile);
                var identity = NativeFiles.GetIdentity(targetFile);
                context.RecordChange(new Change { Kind = nameof(ChangeKind.FileLinked), Path = targetFile, Volume = identity.Volume, Index = identity.Index });
            }
            else
            {
                File.Copy(sourceFile, targetFile);
                context.RecordChange(new Change { Kind = nameof(ChangeKind.FileCopied), Path = targetFile, Hash = InstallRecord.HashFile(targetFile) });
            }
            if (readOnly) File.SetAttributes(targetFile, File.GetAttributes(targetFile) | FileAttributes.ReadOnly);
        }

        var verb = context.DryRun ? "would place" : "placed";
        var summary = $"{source} -> {target} ({mode.ToString().ToLowerInvariant()}): {verb} {placed}, replaced {replaced}, identical copies turned into links {relinked}, already in place {skipped}, kept as changed by later steps {kept}";
        if (placed + replaced + relinked > 0) context.Log.Change(summary);
        else context.Log.Skip(summary);
    }

    bool IsAlreadyPlaced(string sourceFile, string targetFile) => mode switch
    {
        PlaceMode.Link => NativeFiles.IsSameFile(sourceFile, targetFile),
        PlaceMode.Copy => HaveSameContents(sourceFile, targetFile),
        _ => throw new InvalidOperationException(),
    };

    static bool HaveSameContents(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var first = File.OpenRead(a);
        using var second = File.OpenRead(b);
        var bufferA = new byte[1 << 16];
        var bufferB = new byte[1 << 16];
        while (true)
        {
            var readA = first.Read(bufferA, 0, bufferA.Length);
            var readB = second.Read(bufferB, 0, bufferB.Length);
            if (readA != readB) return false;
            if (readA == 0) return true;
            for (var i = 0; i < readA; i++)
                if (bufferA[i] != bufferB[i]) return false;
        }
    }
}
