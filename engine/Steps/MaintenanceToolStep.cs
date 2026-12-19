using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace AppRecipes;

/// <summary>
/// Install a small copy of App Recipes for later maintenance: the program
/// itself without any payload, the recipe, and installed.json with the
/// options and the variables of this install. Started from there, the
/// program only offers to back up the saves and to uninstall. An optional
/// shortcut, for example in the Start menu, opens it.
///
/// When the install runs from a packed setup, we copy only the program
/// part of the setup file, never its archive.
/// </summary>
sealed class MaintenanceToolStep : Step
{
    public const string ProgramName = "AppRecipes.exe";
    public const string RecipeName = "recipe.json";
    public const string ContentsName = "CONTENTS.md";
    public const string InstalledName = "installed.json";

    readonly string folder;
    readonly string? shortcut;

    public MaintenanceToolStep(JsonObject node) : base(StepKind.MaintenanceTool, node)
    {
        folder = node.RequiredString("folder");
        shortcut = node.OptionalString("shortcut");
    }

    /// <summary>
    /// Return the program with the recipe's icon, so the tool and its Start
    /// menu entry show the icon of the app. A packed setup has the icon
    /// already, and then the result is the same program.
    /// </summary>
    static byte[] WithIcon(byte[] program, string iconPath)
    {
        var temporary = Path.Combine(Path.GetTempPath(), $"AppRecipes-tool-{Guid.NewGuid():N}.exe");
        try
        {
            File.WriteAllBytes(temporary, program);
            ProgramIcon.Replace(temporary, iconPath);
            return File.ReadAllBytes(temporary);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public override void Run(InstallContext context)
    {
        var target = context.WritablePath(folder);
        var program = ThisProgram.FilePath();
        var programBytes = new byte[Pack.ProgramLength(program)];
        using (var stream = File.OpenRead(program)) ReadExactly(stream, programBytes);
        if (context.RecipeIconPath != null) programBytes = WithIcon(programBytes, context.RecipeIconPath);

        var installed = new Dictionary<string, object>
        {
            ["recipe"] = context.RecipeName,
            ["options"] = context.EnabledOptions.OrderBy(o => o).ToList(),
            ["given"] = context.GivenVariables(),
            ["found"] = context.FoundVariables.ToDictionary(p => p.Key, p => p.Value),
        };
        var files = new List<(string Name, byte[] Contents)>
        {
            (ProgramName, programBytes),
            (RecipeName, File.ReadAllBytes(context.RecipeFilePath)),
            (InstalledName, new UTF8Encoding(false).GetBytes(new JavaScriptSerializer().Serialize(installed))),
        };
        var installedContents = context.InstalledContents();
        if (installedContents.Count > 0) files.Add((ContentsName, new UTF8Encoding(false).GetBytes(RecipeContent.Markdown(context.RecipeName, installedContents))));
        // The recipe in the tool names its icon, so the icon goes along.
        if (context.RecipeIconPath != null) files.Add((Path.GetFileName(context.RecipeIconPath), File.ReadAllBytes(context.RecipeIconPath)));

        var changed = 0;
        foreach (var (name, contents) in files)
        {
            var path = context.WritablePath(Path.Combine(target, name));
            if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(contents)) continue;
            changed++;
            if (context.DryRun) continue;
            if (File.Exists(path))
            {
                if (context.PlacedByThisInstall(path)) NativeFiles.DeleteLink(path);
                else context.RemoveForReplacement(path);
            }
            context.CreateFolders(target);
            File.WriteAllBytes(path, contents);
            context.RecordChange(new Change { Kind = nameof(ChangeKind.FileCopied), Path = path, Hash = InstallRecord.HashFile(path) });
        }
        if (changed == 0) context.Log.Skip($"maintenance tool {target}: already in place");
        else context.Log.Change($"maintenance tool {target}: {changed} files{(context.DryRun ? " to place" : " placed")} ({programBytes.Length / 1024:N0} KB program)");

        if (shortcut == null) return;
        var node = new Dictionary<string, object>
        {
            ["kind"] = "shortcut",
            ["path"] = shortcut,
            ["target"] = Path.Combine(target, ProgramName),
            ["workingDirectory"] = target,
        };
        new ShortcutStep(new JsonObject(node, "maintenance shortcut")).Run(context);
    }

    static void ReadExactly(Stream stream, byte[] buffer)
    {
        var done = 0;
        while (done < buffer.Length)
        {
            var read = stream.Read(buffer, done, buffer.Length - done);
            if (read == 0) throw new IOException("The program file ended early.");
            done += read;
        }
    }
}
