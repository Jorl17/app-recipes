using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AppRecipes;

/// <summary>
/// Running an install or an uninstall, as a plan or for real. The command
/// line and the setup window both go through here, and only differ in where
/// the log lines go.
/// </summary>
static class Runner
{
    /// <summary>
    /// Run the recipe's steps in order. Throws a RecipeException at the first
    /// step that fails, after the steps before it are complete.
    /// </summary>
    public static void Install(Recipe recipe, string payload, IReadOnlyDictionary<string, string> variables,
        IReadOnlyCollection<string> options, bool dryRun, Log log, Action<int, int>? progress = null)
    {
        var context = new InstallContext(recipe, payload, variables, options, dryRun, log);
        if (!dryRun) log.Info($"Install record: {context.OpenRecord().FilePath}");
        for (var i = 0; i < recipe.Steps.Count; i++)
        {
            progress?.Invoke(i, recipe.Steps.Count);
            var step = recipe.Steps[i];
            var label = $"[{i + 1}/{recipe.Steps.Count}] {step.Kind}{(step.Title == null ? "" : ": " + step.Title)}";
            if (step.When != null && !context.IsEnabled(step.When))
            {
                log.Skip($"{label} (skipped, option \"{step.When}\" is off)");
                continue;
            }
            log.Info(label);
            try
            {
                step.Run(context);
            }
            catch (Exception error) when (error is not RecipeException)
            {
                log.Error(error.Message);
                throw new RecipeException($"Step {i + 1} failed. Steps before it are complete; nothing after it was changed.");
            }
            catch (RecipeException error)
            {
                log.Error(error.Message);
                throw new RecipeException($"Step {i + 1} stopped the install. Steps before it are complete; nothing after it was changed.");
            }
        }
        progress?.Invoke(recipe.Steps.Count, recipe.Steps.Count);
    }

    /// <summary>Undo the recorded changes, or describe the undo in a dry run. Returns the number of changes left in place.</summary>
    public static int Uninstall(Recipe recipe, IReadOnlyDictionary<string, string> variables, bool dryRun, Log log,
        Action<int, int>? progress = null)
    {
        var context = new InstallContext(recipe, "", variables, Array.Empty<string>(), dryRun, log);
        var record = context.OpenRecord();
        log.Info($"Install record: {record.FilePath} ({record.Changes.Count} changes)");
        if (record.Changes.Count == 0)
        {
            log.Info("There is nothing to uninstall for this recipe at this location.");
            return 0;
        }
        return new Uninstaller(context, record) { Progress = progress }.Run();
    }

    /// <summary>Return the install record for the recipe at the location given by the variables.</summary>
    public static InstallRecord OpenRecord(Recipe recipe, IReadOnlyDictionary<string, string> variables)
    {
        using var log = new Log(null, (_, _) => { });
        return new InstallContext(recipe, "", variables, Array.Empty<string>(), dryRun: true, log).OpenRecord();
    }

    /// <summary>True when installing or uninstalling needs administrator rights, for machine-wide registry keys.</summary>
    public static bool NeedsAdministrator(Recipe recipe, InstallRecord record) =>
        recipe.NeedsAdministrator
        || record.Changes.Any(c => c.ParsedKind == ChangeKind.RegistrySet && RegistryPaths.IsMachineKey(c.Path));

    /// <summary>
    /// Return the folder to show as the install location: the recipe's
    /// variable Root when it has one, otherwise its first write root.
    /// </summary>
    public static string InstallLocation(Recipe recipe, IReadOnlyDictionary<string, string> variables)
    {
        using var log = new Log(null, (_, _) => { });
        var context = new InstallContext(recipe, "", variables, Array.Empty<string>(), dryRun: true, log);
        try
        {
            return context.ExpandPath(recipe.Variables.ContainsKey("Root") || variables.ContainsKey("Root") ? "{Root}" : recipe.WriteRoots[0]);
        }
        catch (RecipeException)
        {
            return "";
        }
    }

    public static void WriteNotes(Recipe recipe, Log log, string heading)
    {
        if (recipe.Notes.Count == 0) return;
        log.Note("");
        log.Note(heading);
        foreach (var note in recipe.Notes) log.Note("- " + note);
    }

    public static string NewLogPath(Recipe recipe, string kind) =>
        Path.Combine(recipe.RecipeDirectory, $"{kind}_{DateTime.Now:yyyy-MM-dd_HHmmss}.log");
}
