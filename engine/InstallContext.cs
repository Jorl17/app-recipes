using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace AppRecipes;

/// <summary>
/// The state shared by all steps of one install: the variables, the chosen
/// options, whether this is a dry run, and the log.
/// </summary>
sealed class InstallContext
{
    static readonly Regex VariablePattern = new(@"\{([A-Za-z][A-Za-z0-9_.]*)\}");

    readonly Dictionary<string, string> variables = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> enabledOptions = new(StringComparer.OrdinalIgnoreCase);
    readonly Recipe recipe;

    public bool DryRun { get; }
    public Log Log { get; }

    /// <summary>Paths that an earlier step of a plan moves away, so later steps of the plan treat them as free.</summary>
    readonly HashSet<string> plannedAway = new(StringComparer.OrdinalIgnoreCase);

    public void PlanMoveAway(string path) => plannedAway.Add(Path.GetFullPath(path).TrimEnd('\\'));

    /// <summary>Return true when a file or folder is at the path, and no earlier step of this plan moves it away.</summary>
    public bool Occupied(string path) =>
        (File.Exists(path) || Directory.Exists(path)) && !(DryRun && plannedAway.Contains(Path.GetFullPath(path).TrimEnd('\\')));

    /// <summary>Files that the person chose for downloads, by the file name in the download step.</summary>
    public Dictionary<string, string> ChosenFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The record of changes, opened for a real run. Null in a dry run, which changes nothing.</summary>
    public InstallRecord? Record { get; private set; }

    public InstallContext(Recipe recipe, string payloadDirectory, IReadOnlyDictionary<string, string> overrides,
        IEnumerable<string> enabledOptions, bool dryRun, Log log)
    {
        this.recipe = recipe;
        DryRun = dryRun;
        Log = log;
        foreach (var option in enabledOptions) this.enabledOptions.Add(option);

        variables["RecipeDir"] = recipe.RecipeDirectory;
        variables["Payload"] = payloadDirectory;
        variables["Documents"] = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        variables["Desktop"] = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        variables["LocalAppData"] = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        variables["AppData"] = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        variables["StartMenu"] = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        foreach (var pair in recipe.Variables) variables[pair.Key] = pair.Value;
        foreach (var pair in overrides)
        {
            variables[pair.Key] = pair.Value;
            givenVariables.Add(pair.Key);
        }
    }

    readonly HashSet<string> givenVariables = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Return true when the person gave this variable, for example with --set.</summary>
    public bool IsGiven(string name) => givenVariables.Contains(name);

    /// <summary>
    /// Open the install record for this recipe at this location. We identify
    /// the location by the write roots that we can expand before any step
    /// runs, so the same recipe installed in two places has two records.
    /// </summary>
    public InstallRecord OpenRecord()
    {
        // Records made before records had an id were named after all the
        // write roots, so we expand them to find such a record.
        var roots = new List<string>();
        foreach (var root in recipe.WriteRoots)
        {
            try { roots.Add(ExpandPath(root)); }
            catch (RecipeException) { }
        }
        Record = InstallRecord.Open(recipe, InstallLocation(), roots, migrate: !DryRun);
        return Record;
    }

    /// <summary>The install location: the variable Root when the recipe or the person sets it, otherwise the first write root.</summary>
    public string InstallLocation() => ExpandPath(variables.ContainsKey("Root") ? "{Root}" : recipe.WriteRoots[0]);

    /// <summary>Add a change to the record. A plan never writes to the record.</summary>
    public void RecordChange(Change change)
    {
        if (!DryRun) Record?.Add(change);
    }

    /// <summary>Return true when the record has a file that we linked or copied to this path and have not undone.</summary>
    public bool PlacedByThisInstall(string path) =>
        Record != null && Record.Changes.Any(c =>
            c.ParsedKind.IsOwnFile() && string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Create a folder and any missing folders above it, and record each one
    /// we create, so that uninstall can remove them again when they are empty.
    ///
    /// We create a missing write root, but never a folder above it. When the
    /// folder that should contain a write root does not exist, we stop.
    /// </summary>
    public void CreateFolders(string folder)
    {
        var root = RootContaining(folder);
        var missing = new Stack<string>();
        for (var current = Path.GetFullPath(folder).TrimEnd('\\'); !Directory.Exists(current); current = Path.GetDirectoryName(current)!)
        {
            if (!PathSafety.IsInside(current, root))
                throw new RecipeException($"{current} does not exist. We only create folders inside the write root {root}, so create {current} first.");
            missing.Push(current);
        }
        while (missing.Count > 0)
        {
            var created = missing.Pop();
            Directory.CreateDirectory(created);
            RecordChange(new Change { Kind = nameof(ChangeKind.FolderCreated), Path = created });
        }
    }

    public bool IsEnabled(string optionId) => enabledOptions.Contains(optionId);

    public IReadOnlyCollection<string> EnabledOptions => enabledOptions;
    public string RecipeName => recipe.Name;

    /// <summary>The contents of the recipe that belong to this install: those without an option, and those of the enabled options.</summary>
    public IReadOnlyList<RecipeContent> InstalledContents() =>
        recipe.Contents.Where(c => c.When == null || EnabledOptions.Contains(c.When, StringComparer.OrdinalIgnoreCase)).ToList();
    public string RecipeFilePath => recipe.FilePath;

    public string? RecipeIconPath => recipe.IconPath;

    public void SetVariable(string name, string value)
    {
        variables[name] = value;
        found[name] = value;
    }

    readonly Dictionary<string, string> found = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The variables that steps found during this run, such as the folder of a Steam game.</summary>
    public IReadOnlyDictionary<string, string> FoundVariables => found;

    /// <summary>The variables that the person gave, with their values.</summary>
    public Dictionary<string, string> GivenVariables() =>
        givenVariables.ToDictionary(name => name, name => variables[name], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Return the full path, after checking that the recipe may write there.
    /// A recipe may only write inside the folders it lists in "writeRoots".
    /// We refuse the root of a drive and the Windows folder even when a
    /// recipe lists them, so a mistake in a recipe cannot damage the system.
    ///
    /// We also refuse a path that goes through a junction or symbolic link,
    /// from the root down to the path itself, because writing or deleting
    /// there would act on the folder the link points to, outside the root.
    /// Only a junction step may have a junction as the last part of its path,
    /// which it then replaces as a link.
    /// </summary>
    /// <summary>Return the expanded write root that contains the path. The path must already be checked with WritablePath.</summary>
    string RootContaining(string path)
    {
        foreach (var root in recipe.WriteRoots)
        {
            var allowed = ExpandPath(root).TrimEnd('\\');
            if (PathSafety.IsInside(path, allowed)) return allowed;
        }
        throw new RecipeException($"{path} is outside the \"writeRoots\".");
    }

    public string WritablePath(string text, bool lastPartMayBeLink = false)
    {
        var path = ExpandPath(text);
        foreach (var root in recipe.WriteRoots)
        {
            var allowed = ExpandPath(root);
            if (PathSafety.IsForbiddenRoot(allowed))
                throw new RecipeException($"\"writeRoots\" contains {allowed}, which is never allowed.");
            if (!PathSafety.IsInside(path, allowed)) continue;
            PathSafety.EnsureNoLinksOnPath(allowed, path, lastPartMayBeLink);
            return path;
        }
        throw new RecipeException($"The recipe tries to write to {path}, which is outside its \"writeRoots\".");
    }

    /// <summary>
    /// Return the expanded key, after checking that the recipe may write it:
    /// a key inside one of its "registryRoots", one of its "registryKeys"
    /// itself, a key of a link scheme that one of its urlProtocol steps
    /// registers, or the key with the compatibility options of programs when
    /// it has a compatibility step.
    /// </summary>
    public string WritableRegistryKey(string text)
    {
        var key = Expand(text).TrimEnd('\\');
        bool Inside(string root) =>
            key.Equals(root, StringComparison.OrdinalIgnoreCase) || key.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        if (recipe.RegistryRoots.Any(root => Inside(Expand(root).TrimEnd('\\')))) return key;
        if (recipe.RegistryKeys.Any(exact => key.Equals(Expand(exact).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) return key;
        if (recipe.UrlSchemes.Any(scheme => Inside(UrlProtocolStep.KeyOf(scheme)))) return key;
        if (recipe.SetsCompatibility && key.Equals(CompatibilityStep.Key, StringComparison.OrdinalIgnoreCase)) return key;
        throw new RecipeException($"The recipe tries to write the registry key {key}, which is outside its \"registryRoots\" and \"registryKeys\".");
    }

    /// <summary>
    /// Move a file out of the way into the record's backup folder, so that
    /// replacing it never loses data and uninstall can put it back. Moving one
    /// name of a hard-linked file keeps it linked to its other names.
    /// </summary>
    public void RemoveForReplacement(string path)
    {
        var record = Record ?? throw new InvalidOperationException("A dry run must not replace files.");
        var backup = record.NewBackupPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        NativeFiles.MoveVerified(path, backup);
        RecordChange(new Change { Kind = nameof(ChangeKind.FileReplaced), Path = path, Backup = backup });
        Log.Info($"  moved the existing {path} to {backup}");
    }

    /// <summary>
    /// Replace every {Name} in the text with the value of that variable.
    /// Variables can refer to other variables. An unknown name is an error,
    /// so a typo in a recipe never turns into a wrong path. With
    /// "escapeValue", each value is passed through it before it goes in,
    /// for example to keep a $ in a path from acting in a regular expression
    /// replacement.
    /// </summary>
    public string Expand(string text, Func<string, string>? escapeValue = null)
    {
        for (var depth = 0; depth < 16; depth++)
        {
            var expanded = VariablePattern.Replace(text, match =>
                variables.TryGetValue(match.Groups[1].Value, out var value)
                    ? escapeValue == null ? value : escapeValue(value)
                    : throw new RecipeException($"Unknown variable {{{match.Groups[1].Value}}} in \"{text}\"."));
            if (expanded == text) return text;
            text = expanded;
        }
        throw new RecipeException($"The variables in \"{text}\" refer to each other in a loop.");
    }

    public string ExpandPath(string text) => Path.GetFullPath(Expand(text));
}
