using System;
using System.IO;

namespace AppRecipes;

/// <summary>Create or update a Windows shortcut (.lnk file).</summary>
sealed class ShortcutStep : Step
{
    readonly string path;
    readonly string target;
    readonly string? arguments;
    readonly string? workingDirectory;
    readonly string? icon;

    public ShortcutStep(JsonObject node) : base(StepKind.Shortcut, node)
    {
        path = node.RequiredString("path");
        target = node.RequiredString("target");
        arguments = node.OptionalString("arguments");
        workingDirectory = node.OptionalString("workingDirectory");
        icon = node.OptionalString("icon");
    }

    public override void Run(InstallContext context)
    {
        var link = context.WritablePath(path);
        if (!link.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            throw new RecipeException($"A shortcut path must end in .lnk: {link}");

        var wantedTarget = context.Expand(target);
        var wantedArguments = arguments == null ? "" : context.Expand(arguments);
        var wantedDirectory = workingDirectory == null ? "" : context.Expand(workingDirectory);
        var wantedIcon = icon == null ? "" : context.Expand(icon);

        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic shortcut = ((dynamic)shell).CreateShortcut(link);
        if (File.Exists(link)
            && string.Equals((string)shortcut.TargetPath, wantedTarget, StringComparison.OrdinalIgnoreCase)
            && (string)shortcut.Arguments == wantedArguments
            && string.Equals((string)shortcut.WorkingDirectory, wantedDirectory, StringComparison.OrdinalIgnoreCase)
            && (icon == null || ((string)shortcut.IconLocation).StartsWith(wantedIcon, StringComparison.OrdinalIgnoreCase)))
        {
            context.Log.Skip($"shortcut {link}: already in place");
            return;
        }

        context.Log.Change($"shortcut {link} -> {wantedTarget} {wantedArguments}{(context.DryRun ? (File.Exists(link) ? " (would replace)" : " (would create)") : "")}");
        if (context.DryRun) return;

        string? backup = null;
        if (File.Exists(link))
        {
            backup = context.Record!.NewBackupPath(link);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.Copy(link, backup);
        }
        context.CreateFolders(Path.GetDirectoryName(link)!);
        context.RecordChange(new Change { Kind = nameof(ChangeKind.ShortcutCreated), Path = link, Target = wantedTarget, Backup = backup });
        shortcut.TargetPath = wantedTarget;
        shortcut.Arguments = wantedArguments;
        shortcut.WorkingDirectory = wantedDirectory;
        if (icon != null) shortcut.IconLocation = wantedIcon;
        shortcut.Save();
    }
}
