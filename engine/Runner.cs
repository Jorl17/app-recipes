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
        IReadOnlyCollection<string> options, bool dryRun, Log log, Action<int, int>? progress = null,
        IReadOnlyDictionary<string, string>? chosenFiles = null)
    {
        var broken = OptionRules.Broken(recipe.OptionGroups, recipe.Options, options);
        if (broken != null) throw new RecipeException(broken);
        var context = new InstallContext(recipe, payload, variables, options, dryRun, log);
        foreach (var pair in chosenFiles ?? new Dictionary<string, string>()) context.ChosenFiles[pair.Key] = pair.Value;
        // A plan reads the record too, so that it knows which files an
        // earlier install placed.
        var record = context.OpenRecord();
        if (!dryRun)
        {
            // Every file that the person must provide has to be there before
            // we change anything, so an install never stops halfway for it.
            var notReady = Downloads(recipe, payload, variables, options, chosenFiles).Where(d => !d.IsReady).ToList();
            if (notReady.Count > 0)
                throw new RecipeException("Choose these files before installing: "
                    + string.Join("; ", notReady.Select(d => $"{d.FileName} from {d.Address}")));
            log.Info($"Install record: {record.FilePath}");
        }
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

    /// <summary>Return the downloads of the steps that run with these options, and how each stands.</summary>
    public static List<DownloadInfo> Downloads(Recipe recipe, string payload, IReadOnlyDictionary<string, string> variables,
        IReadOnlyCollection<string> options, IReadOnlyDictionary<string, string>? chosenFiles)
    {
        using var quiet = new Log(null, (_, _) => { });
        var context = new InstallContext(recipe, payload, variables, options, dryRun: true, quiet);
        foreach (var pair in chosenFiles ?? new Dictionary<string, string>()) context.ChosenFiles[pair.Key] = pair.Value;
        return recipe.Steps.OfType<DownloadStep>()
            .Where(step => step.When == null || context.IsEnabled(step.When))
            .Select(step => step.Check(context))
            .ToList();
    }

    /// <summary>Undo the recorded changes, or describe the undo in a dry run. Returns the number of changes left in place.</summary>
    public static int Uninstall(Recipe recipe, IReadOnlyDictionary<string, string> variables, bool dryRun, Log log,
        Action<int, int>? progress = null, IReadOnlyDictionary<string, string>? found = null)
    {
        var context = new InstallContext(recipe, "", variables, Array.Empty<string>(), dryRun, log);
        var record = context.OpenRecord();
        // Folders that steps found during the install, such as a Steam game
        // folder, are write roots of the uninstall too. We set them after we
        // open the record, because the record belongs to the install location
        // as it was known before the steps ran.
        foreach (var pair in found ?? new Dictionary<string, string>()) context.SetVariable(pair.Key, pair.Value);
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

    /// <summary>
    /// True when the uninstall needs administrator rights, for machine-wide
    /// registry values that it still has to undo. Only the record counts: the
    /// recipe can list machine-wide keys that this install never changed.
    /// </summary>
    public static bool UninstallNeedsAdministrator(InstallRecord record) =>
        record.Changes.Any(c => c.ParsedKind == ChangeKind.RegistrySet && RegistryPaths.IsMachineKey(c.Path));

    /// <summary>
    /// Return the folders below the install location that an install with
    /// these options writes into, for example one folder for each copy of a
    /// game. These are the write roots of the recipe below the location that
    /// a step with these options uses.
    /// </summary>
    public static IReadOnlyList<string> InstallFolders(Recipe recipe, IReadOnlyDictionary<string, string> variables,
        IReadOnlyCollection<string> options)
    {
        var location = InstallLocation(recipe, variables);
        if (location.Length == 0) return Array.Empty<string>();
        using var log = new Log(null, (_, _) => { });
        var context = new InstallContext(recipe, "", variables, options, dryRun: true, log);
        string? PathOf(string text)
        {
            try
            {
                var expanded = context.Expand(text);
                return Path.IsPathRooted(expanded) ? Path.GetFullPath(expanded) : null;
            }
            catch (Exception error) when (error is RecipeException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }
        var roots = recipe.WriteRoots.Select(PathOf).OfType<string>()
            .Where(root => PathSafety.IsInside(root, location) && !PathSafety.IsInside(location, root))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var used = recipe.Steps
            .Where(step => step.When == null || options.Contains(step.When, StringComparer.OrdinalIgnoreCase))
            .SelectMany(step => step.UsedVariables).Distinct()
            .Select(name => PathOf("{" + name + "}")).OfType<string>().ToList();
        return roots.Where(root => used.Any(path => PathSafety.IsInside(path, root))).ToList();
    }

    /// <summary>The parts of the recipe that an install with these options contains, with their expanded folders.</summary>
    public static IReadOnlyList<(RecipePart Part, string Folder)> InstalledParts(Recipe recipe, IReadOnlyDictionary<string, string> variables,
        IReadOnlyCollection<string> options)
    {
        using var log = new Log(null, (_, _) => { });
        var context = new InstallContext(recipe, "", variables, options, dryRun: true, log);
        var parts = new List<(RecipePart, string)>();
        foreach (var part in recipe.Parts.Where(p => p.When == null || options.Contains(p.When, StringComparer.OrdinalIgnoreCase)))
        {
            try { parts.Add((part, context.ExpandPath(part.Folder))); }
            catch (RecipeException) { parts.Add((part, part.Folder)); }
        }
        return parts;
    }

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
            return context.InstallLocation();
        }
        catch (RecipeException)
        {
            return "";
        }
    }

    /// <summary>
    /// Refresh the maintenance tool of an install from a newer recipe: only the
    /// recipe's maintenanceTool steps run, with the variables and options of
    /// the install, so the tool gets the newer recipe, its icon and this
    /// program. The rest of the install stays as it is.
    /// </summary>
    public static void UpdateMaintenanceTool(Recipe recipe, InstalledTool tool, Log log)
    {
        var context = new InstallContext(recipe, "", tool.Given, tool.Options, dryRun: false, log);
        foreach (var pair in tool.Found) context.SetVariable(pair.Key, pair.Value);
        log.Info($"Install record: {context.OpenRecord().FilePath}");
        var steps = recipe.Steps.OfType<MaintenanceToolStep>().Where(step => step.When == null || context.IsEnabled(step.When)).ToList();
        if (steps.Count == 0) throw new RecipeException("The recipe has no maintenanceTool step.");
        foreach (var step in steps) step.Run(context);
    }

    public static void WriteNotes(Recipe recipe, Log log, string heading)
    {
        if (recipe.Notes.Count == 0) return;
        log.Note("");
        log.Note(heading);
        foreach (var note in recipe.Notes) log.Note("- " + note);
    }

    /// <summary>
    /// Return a new log path in %LOCALAPPDATA%\AppRecipes\logs, named after
    /// the recipe, the kind of run and the time. Logs never go into the
    /// recipe folder, which can be part of an install.
    /// </summary>
    public static string NewLogPath(Recipe recipe, string kind)
    {
        var folder = Path.Combine(InstallRecord.StateDirectory, "logs");
        Directory.CreateDirectory(folder);
        var name = System.Text.RegularExpressions.Regex.Replace(recipe.Name, "[^A-Za-z0-9]+", "-").Trim('-');
        return Path.Combine(folder, $"{name}_{kind}_{DateTime.Now:yyyy-MM-dd_HHmmss_fff}.log");
    }
}
