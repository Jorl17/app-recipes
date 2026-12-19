using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AppRecipes;

/// <summary>An app that App Recipes installed, with the maintenance tool that its install placed.</summary>
sealed class InstalledApp
{
    public InstalledApp(InstalledTool tool, Recipe recipe, string recordPath, string location, IReadOnlyList<string> folders,
        IReadOnlyList<(RecipePart Part, string Folder)> parts)
    {
        Parts = parts;
        Tool = tool;
        Recipe = recipe;
        RecordPath = recordPath;
        Location = location;
        Folders = folders.Count > 0 ? folders : new[] { location };
    }

    public InstalledTool Tool { get; }
    public Recipe Recipe { get; }
    public string RecordPath { get; }
    public string Location { get; }

    /// <summary>The folders that the install wrote into, for example one for each copy of a game.</summary>
    public IReadOnlyList<string> Folders { get; }

    /// <summary>The parts of the recipe that this install contains, with their folders.</summary>
    public IReadOnlyList<(RecipePart Part, string Folder)> Parts { get; }
    public string ToolProgram => Path.Combine(Tool.Folder, MaintenanceToolStep.ProgramName);
}

/// <summary>
/// Find the apps that App Recipes installed on this PC. Every install record
/// that contains a maintenance tool is one app: the tool holds the recipe and
/// the variables of the install, so we can back up its saves and uninstall
/// it. An install without a maintenance tool is not listed.
/// </summary>
static class InstalledApps
{
    public static List<InstalledApp> Find()
    {
        var folder = Path.Combine(InstallRecord.StateDirectory, "installs");
        var apps = new List<InstalledApp>();
        if (!Directory.Exists(folder)) return apps;
        foreach (var recordPath in Directory.EnumerateFiles(folder, "*.jsonl"))
        {
            var app = Load(recordPath);
            if (app != null) apps.Add(app);
        }
        return apps.OrderBy(app => app.Recipe.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// Return the app of one record, or null when the record has no
    /// maintenance tool, or the tool belongs to another record.
    /// </summary>
    static InstalledApp? Load(string recordPath)
    {
        try
        {
            var installed = InstallRecord.ReadFile(recordPath).FirstOrDefault(change =>
                change.ParsedKind == ChangeKind.FileCopied
                && Path.GetFileName(change.Path).Equals(MaintenanceToolStep.InstalledName, StringComparison.OrdinalIgnoreCase));
            if (installed == null) return null;
            var tool = InstalledTool.Load(Path.GetDirectoryName(installed.Path)!);
            if (tool == null || !File.Exists(tool.RecipePath)) return null;
            var recipe = Recipe.Load(tool.RecipePath);
            if (!Runner.OpenRecord(recipe, tool.Given).FilePath.Equals(recordPath, StringComparison.OrdinalIgnoreCase)) return null;
            return new InstalledApp(tool, recipe, recordPath, Runner.InstallLocation(recipe, tool.Given),
                Runner.InstallFolders(recipe, tool.AllVariables(), tool.Options), Runner.InstalledParts(recipe, tool.AllVariables(), tool.Options));
        }
        catch (Exception error) when (error is RecipeException or IOException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }
}
