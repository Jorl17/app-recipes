using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace AppRecipes;

/// <summary>
/// A recipe: the ordered steps that turn a clean game install into a modded
/// one. We read it from a recipe.json file. The folder that contains the file
/// is the recipe folder, and the payload folder defaults to "payload" in it.
/// </summary>
sealed class Recipe
{
    public string Name { get; }
    public string RecipeDirectory { get; }

    /// <summary>The full path of the recipe file.</summary>
    public string FilePath { get; private set; } = "";
    public IReadOnlyDictionary<string, string> Variables { get; }
    public IReadOnlyList<RecipeOption> Options { get; }
    public IReadOnlyList<Step> Steps { get; }

    /// <summary>The only folders the recipe may write to. Paths may contain variables.</summary>
    public IReadOnlyList<string> WriteRoots { get; }

    /// <summary>The only registry keys the recipe may write to. See RegistryPaths.ValidateRoot.</summary>
    public IReadOnlyList<string> RegistryRoots { get; }

    /// <summary>Reminders for the person installing, printed with the plan and after the install.</summary>
    public IReadOnlyList<string> Notes { get; }

    /// <summary>What the install contains, written by the recipe author, for the person who installs it.</summary>
    public IReadOnlyList<RecipeContent> Contents { get; private set; } = Array.Empty<RecipeContent>();

    /// <summary>The folders that hold the saves and settings of the app, for backups.</summary>
    public IReadOnlyList<SaveLocation> SaveLocations { get; private set; } = Array.Empty<SaveLocation>();

    /// <summary>The parts of an install, such as two builds of a game, each with its folder.</summary>
    public IReadOnlyList<RecipePart> Parts { get; private set; } = Array.Empty<RecipePart>();

    /// <summary>Options that belong together, such as the builds of a game, with how many of them the person must tick.</summary>
    public IReadOnlyList<OptionGroup> OptionGroups { get; private set; } = Array.Empty<OptionGroup>();

    /// <summary>The name of the person who packaged this recipe, shown in the setup window when it is set.</summary>
    public string? PackagedBy { get; private set; }

    /// <summary>The folder in which backups of the saves go, unless the person chooses another. May contain variables.</summary>
    public string? SaveBackupFolder { get; private set; }

    /// <summary>True when the recipe writes machine-wide registry keys, which needs administrator rights.</summary>
    /// <summary>
    /// A short name of the recipe that does not change, such as "gtaiv".
    /// Together with the install location, it identifies the install record.
    /// Without "id" in the recipe, it is the name in lower case, with a dash
    /// for every other character.
    /// </summary>
    public string Id { get; private set; } = "";

    /// <summary>The file name of the recipe's icon in the recipe folder, such as icon.png, or null.</summary>
    public string? Icon { get; private set; }

    /// <summary>The full path of the icon, or null when the recipe has none.</summary>
    public string? IconPath => Icon == null ? null : Path.Combine(RecipeDirectory, Icon);

    /// <summary>Exact registry keys in which the recipe may set values, but create no subkeys, for a program that keeps its settings in Software\Name.</summary>
    public IReadOnlyList<string> RegistryKeys { get; private set; } = Array.Empty<string>();

    /// <summary>The link schemes that the recipe registers with urlProtocol steps.</summary>
    public IEnumerable<string> UrlSchemes => Steps.OfType<UrlProtocolStep>().Select(step => step.Scheme);

    /// <summary>Whether a step sets compatibility options of a program.</summary>
    public bool SetsCompatibility => Steps.OfType<CompatibilityStep>().Any();

    public bool NeedsAdministrator => RegistryRoots.Concat(RegistryKeys).Any(RegistryPaths.IsMachineKey);

    Recipe(string name, string recipeDirectory, IReadOnlyDictionary<string, string> variables,
        IReadOnlyList<RecipeOption> options, IReadOnlyList<Step> steps,
        IReadOnlyList<string> writeRoots, IReadOnlyList<string> registryRoots, IReadOnlyList<string> notes)
    {
        Notes = notes;
        Name = name;
        RecipeDirectory = recipeDirectory;
        Variables = variables;
        Options = options;
        Steps = steps;
        WriteRoots = writeRoots;
        RegistryRoots = registryRoots;
    }

    /// <summary>Check that the icon is a .png or .ico file directly in the recipe folder, and that it is there.</summary>
    static string? RecipeIcon(string? icon, string recipeDirectory)
    {
        if (icon == null) return null;
        if (icon != Path.GetFileName(icon) || !(icon.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || icon.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)))
            throw new RecipeException($"The icon \"{icon}\" must be a .png or .ico file directly in the recipe folder.");
        if (!File.Exists(Path.Combine(recipeDirectory, icon)))
            throw new RecipeException($"The icon {icon} is not in the recipe folder {recipeDirectory}.");
        return icon;
    }

    static string RecipeId(string? id, string name)
    {
        if (id != null)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z0-9]+(-[a-z0-9]+)*$"))
                throw new RecipeException($"The recipe id \"{id}\" may only contain lower case letters, digits and single dashes.");
            return id;
        }
        var slug = new string(name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) && c < 128 ? c : '-').ToArray());
        while (slug.Contains("--")) slug = slug.Replace("--", "-");
        return slug.Trim('-');
    }

    public static Recipe Load(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var json = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(fullPath));
        var root = new JsonObject(json, "recipe");

        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var variablesNode = root.OptionalObject("variables");
        if (variablesNode != null)
        {
            foreach (var name in variablesNode.Keys)
                variables[name] = variablesNode.RequiredString(name);
        }

        var options = root.OptionalArray("options")?.Select(RecipeOption.FromJson).ToList()
            ?? new List<RecipeOption>();
        OptionRules.Validate(options);
        var groups = root.OptionalArray("optionGroups")?.Select(OptionGroup.FromJson).ToList() ?? new List<OptionGroup>();
        OptionRules.ValidateGroups(groups, options);
        var optionIds = new HashSet<string>(options.Select(o => o.Id), StringComparer.OrdinalIgnoreCase);

        var steps = root.RequiredArray("steps").Select(Step.FromJson).ToList();
        foreach (var step in steps)
        {
            if (step.When != null && !optionIds.Contains(step.When))
                throw new RecipeException($"A {step.Kind} step uses \"when\": \"{step.When}\", but the recipe has no option with that id.");
        }

        var writeRoots = root.RequiredStringArray("writeRoots").ToList();
        if (writeRoots.Count == 0) throw new RecipeException("\"writeRoots\" must list at least one folder.");
        var registryRoots = root.OptionalStringArray("registryRoots")?.ToList() ?? new List<string>();
        foreach (var key in registryRoots) RegistryPaths.ValidateRoot(key);
        var registryKeys = root.OptionalStringArray("registryKeys")?.ToList() ?? new List<string>();
        foreach (var key in registryKeys) RegistryPaths.ValidateExactKey(key);
        var notes = root.OptionalStringArray("notes")?.ToList() ?? new List<string>();

        var contents = root.OptionalArray("contents")?.Select(RecipeContent.FromJson).ToList() ?? new List<RecipeContent>();
        foreach (var content in contents.Where(c => c.When != null && !options.Any(o => o.Id.Equals(c.When, StringComparison.OrdinalIgnoreCase))))
            throw new RecipeException($"The content \"{content.Name}\" belongs to the unknown option \"{content.When}\".");
        var parts = root.OptionalArray("parts")?.Select(RecipePart.FromJson).ToList() ?? new List<RecipePart>();
        var twice = parts.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (twice != null) throw new RecipeException($"Two parts have the id \"{twice.Key}\".");
        foreach (var part in parts.Where(p => p.When != null && !optionIds.Contains(p.When)))
            throw new RecipeException($"The part \"{part.Id}\" belongs to the unknown option \"{part.When}\".");
        var saves = root.OptionalArray("saves")?.Select(SaveLocation.FromJson).ToList() ?? new List<SaveLocation>();
        foreach (var save in saves.Where(s => s.Part != null && !parts.Any(p => p.Id.Equals(s.Part, StringComparison.OrdinalIgnoreCase))))
            throw new RecipeException($"The save location \"{save.Id}\" belongs to the unknown part \"{save.Part}\".");
        var duplicate = saves.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate != null) throw new RecipeException($"Two save locations have the id \"{duplicate.Key}\".");

        return new Recipe(root.RequiredString("name"), Path.GetDirectoryName(fullPath)!, variables, options, steps,
            writeRoots, registryRoots, notes)
        {
            FilePath = fullPath,
            SaveLocations = saves,
            Contents = contents,
            SaveBackupFolder = root.OptionalString("saveBackupFolder"),
            PackagedBy = root.OptionalString("packagedBy"),
            OptionGroups = groups,
            Parts = parts,
            RegistryKeys = registryKeys,
            Id = RecipeId(root.OptionalString("id"), root.RequiredString("name")),
            Icon = RecipeIcon(root.OptionalString("icon"), Path.GetDirectoryName(fullPath)!),
        };
    }
}

/// <summary>
/// A checkbox in the install window, such as "RTX copy" or "Restore my saves".
/// Steps belong to an option through "when". An option can require other
/// options: ticking it ticks them, and unticking them unticks it.
/// </summary>
sealed class RecipeOption
{
    public string Id { get; }
    public string Label { get; }
    public bool Default { get; }
    public IReadOnlyList<string> Requires { get; }

    RecipeOption(string id, string label, bool @default, IReadOnlyList<string> requires)
    {
        Id = id;
        Label = label;
        Default = @default;
        Requires = requires;
    }

    public static RecipeOption FromJson(JsonObject node) =>
        new(node.RequiredString("id"), node.RequiredString("label"), node.OptionalBool("default") ?? false,
            node.OptionalStringArray("requires")?.ToList() ?? new List<string>());
}

/// <summary>
/// One folder with saves or settings, such as a game's save folder in
/// Documents or the folder with its mod settings. "include" lists file
/// patterns relative to the folder, such as "plugins\*.ini". Without it,
/// every file in the folder belongs to the backup.
/// </summary>
sealed class SaveLocation
{
    public string Id { get; }
    public string Label { get; }
    public string Path { get; }
    public IReadOnlyList<string> Include { get; }

    /// <summary>The id of the part that these saves belong to, or null when every part shares them.</summary>
    public string? Part { get; }

    SaveLocation(string id, string label, string path, IReadOnlyList<string> include, string? part)
    {
        Id = id;
        Label = label;
        Path = path;
        Include = include;
        Part = part;
    }

    public static SaveLocation FromJson(JsonObject node)
    {
        var id = node.RequiredString("id");
        if (id.Any(c => !char.IsLetterOrDigit(c) && c != '-' && c != '_'))
            throw new RecipeException($"The save location id \"{id}\" may only contain letters, digits, - and _.");
        return new SaveLocation(id, node.RequiredString("label"), node.RequiredString("path"),
            node.OptionalStringArray("include")?.ToList() ?? new List<string>(), node.OptionalString("part"));
    }
}

/// <summary>
/// One part of an install, such as one build of a game, with the folder it
/// lives in. A part with "when" is only installed when its option is
/// ticked. Save locations can belong to a part.
/// </summary>
sealed class RecipePart
{
    public string Id { get; }
    public string Label { get; }
    public string Folder { get; }
    public string? When { get; }

    RecipePart(string id, string label, string folder, string? when)
    {
        Id = id;
        Label = label;
        Folder = folder;
        When = when;
    }

    public static RecipePart FromJson(JsonObject node) =>
        new(node.RequiredString("id"), node.RequiredString("label"), node.RequiredString("folder"), node.OptionalString("when"));
}

/// <summary>
/// One part of what an install contains, such as a mod: its name, and
/// optionally its version, author, source address, a sentence on what it
/// does, and the option that it belongs to.
/// </summary>
sealed class RecipeContent
{
    public string Name { get; private set; } = "";
    public string? Version { get; private set; }
    /// <summary>The release date of this version, as the author gives it.</summary>
    public string? Date { get; private set; }
    public string? Author { get; private set; }
    /// <summary>The page about the add-on.</summary>
    public string? Source { get; private set; }
    /// <summary>The address the file was downloaded from.</summary>
    public string? Download { get; private set; }
    /// <summary>The name of the downloaded file.</summary>
    public string? File { get; private set; }
    /// <summary>The SHA-256 of the downloaded file, in lowercase.</summary>
    public string? Sha256 { get; private set; }
    public string? License { get; private set; }
    public string? Description { get; private set; }
    /// <summary>What we changed in the add-on ourselves, such as a patched file or edited settings.</summary>
    public IReadOnlyList<string> Changes { get; private set; } = Array.Empty<string>();
    /// <summary>How to use or set up the add-on: its keys, menus and settings files.</summary>
    public IReadOnlyList<string> Usage { get; private set; } = Array.Empty<string>();
    public string? When { get; private set; }

    /// <summary>
    /// Read one entry of "contents". An entry that names a downloaded file
    /// needs a version, so that we always know which release is installed.
    /// </summary>
    public static RecipeContent FromJson(JsonObject node)
    {
        var content = new RecipeContent
        {
            Name = node.RequiredString("name"),
            Version = node.OptionalString("version"),
            Date = node.OptionalString("date"),
            Author = node.OptionalString("author"),
            Source = node.OptionalString("source"),
            Download = node.OptionalString("download"),
            File = node.OptionalString("file"),
            Sha256 = node.OptionalString("sha256")?.ToLowerInvariant(),
            License = node.OptionalString("license"),
            Description = node.OptionalString("description"),
            Changes = node.OptionalStringArray("changes")?.ToList() ?? new List<string>(),
            Usage = node.OptionalStringArray("usage")?.ToList() ?? new List<string>(),
            When = node.OptionalString("when"),
        };
        if (content.Sha256 != null && !System.Text.RegularExpressions.Regex.IsMatch(content.Sha256, "^[0-9a-f]{64}$"))
            throw new RecipeException($"The content \"{content.Name}\" has a SHA-256 that is not 64 hexadecimal digits.");
        if (content.Version == null && (content.Download ?? content.File ?? content.Sha256) != null)
            throw new RecipeException($"The content \"{content.Name}\" names a downloaded file, so it needs a \"version\".");
        return content;
    }

    /// <summary>Return the name with the version and author, for example "Native PS5 0.3.1, by X".</summary>
    public string Heading => Name + (Version == null ? "" : " " + Version) + (Author == null ? "" : ", by " + Author);

    /// <summary>The facts about the release and the file, one label and value each, without the name and description.</summary>
    public IEnumerable<(string Label, string Value)> Facts()
    {
        if (Version != null) yield return ("Version", Version);
        if (Date != null) yield return ("Date", Date);
        if (Author != null) yield return ("Author", Author);
        if (License != null) yield return ("License", License);
        if (Source != null) yield return ("Page", Source);
        if (Download != null) yield return ("Download", Download);
        if (File != null) yield return ("File", File);
        if (Sha256 != null) yield return ("SHA-256", Sha256);
    }

    /// <summary>
    /// The guide as Markdown, for CONTENTS.md next to the maintenance tool: first how to use every add-on,
    /// then each add-on with its release, source and our changes.
    /// </summary>
    public static string Markdown(string recipeName, IEnumerable<RecipeContent> contents)
    {
        var list = contents.ToList();
        var text = new System.Text.StringBuilder();
        text.AppendLine($"# {recipeName}: guide and contents").AppendLine();
        if (list.Any(c => c.Usage.Count > 0))
        {
            text.AppendLine("## How to use").AppendLine();
            foreach (var content in list.Where(c => c.Usage.Count > 0))
            {
                text.AppendLine($"**{content.Name}**").AppendLine();
                foreach (var line in content.Usage) text.AppendLine($"- {line}");
                text.AppendLine();
            }
            text.AppendLine("## What it contains").AppendLine();
        }
        foreach (var content in list)
        {
            text.AppendLine($"### {content.Name}").AppendLine();
            if (content.Description != null) text.AppendLine(content.Description).AppendLine();
            foreach (var (label, value) in content.Facts()) text.AppendLine($"- {label}: {value}");
            if (content.Changes.Count > 0)
            {
                text.AppendLine().AppendLine("Our changes:").AppendLine();
                foreach (var change in content.Changes) text.AppendLine($"- {change}");
            }
            text.AppendLine();
        }
        return text.ToString();
    }
}

/// <summary>The rules for which options go together.</summary>
/// <summary>How many options of a group the person must tick.</summary>
enum GroupRule
{
    AtLeastOne,
    ExactlyOne,
}

/// <summary>
/// Options that belong together, such as the builds of a game. The person
/// must tick at least one or exactly one of them. The setup window shows
/// a group under its label, with radio buttons for exactly one.
/// </summary>
sealed class OptionGroup
{
    public string Label { get; }
    public IReadOnlyList<string> Options { get; }
    public GroupRule Choose { get; }

    OptionGroup(string label, IReadOnlyList<string> options, GroupRule choose)
    {
        Label = label;
        Options = options;
        Choose = choose;
    }

    public static OptionGroup FromJson(JsonObject node) =>
        new(node.RequiredString("label"), node.RequiredStringArray("options").ToList(), node.RequiredEnum<GroupRule>("choose"));
}

static class OptionRules
{
    /// <summary>
    /// Throw when a group names an unknown option, an option is in two
    /// groups, an option requires another option of its exactly-one group,
    /// or the default options already break a group.
    /// </summary>
    public static void ValidateGroups(IReadOnlyList<OptionGroup> groups, IReadOnlyList<RecipeOption> options)
    {
        var grouped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            if (group.Options.Count < 2) throw new RecipeException($"The option group \"{group.Label}\" needs at least two options.");
            foreach (var id in group.Options)
            {
                if (!options.Any(o => o.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                    throw new RecipeException($"The option group \"{group.Label}\" lists \"{id}\", but the recipe has no option with that id.");
                if (!grouped.Add(id)) throw new RecipeException($"The option \"{id}\" is in two option groups.");
                if (group.Choose == GroupRule.ExactlyOne
                    && WithRequirements(new[] { id }, options).Skip(1).Any(other => group.Options.Contains(other, StringComparer.OrdinalIgnoreCase)))
                    throw new RecipeException($"The option \"{id}\" requires another option of the group \"{group.Label}\", which allows only one.");
            }
        }
        var problem = Broken(groups, options, Complete(options.Where(o => o.Default).Select(o => o.Id), options));
        if (problem != null) throw new RecipeException($"The default options break an option group. {problem}");
    }

    /// <summary>Return what the person must change so that the chosen options satisfy every group, or null when they do.</summary>
    public static string? Broken(IReadOnlyList<OptionGroup> groups, IReadOnlyList<RecipeOption> options, IEnumerable<string> chosen)
    {
        var ticked = new HashSet<string>(chosen, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var count = group.Options.Count(ticked.Contains);
            var labels = string.Join(", ", group.Options.Select(id => options.First(o => o.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Label));
            if (group.Choose == GroupRule.AtLeastOne && count == 0) return $"Choose at least one of {labels}.";
            if (group.Choose == GroupRule.ExactlyOne && count != 1) return $"Choose exactly one of {labels}.";
        }
        return null;
    }

    /// <summary>Throw when an option requires an unknown option or, directly or through others, itself.</summary>
    public static void Validate(IReadOnlyList<RecipeOption> options)
    {
        var byId = options.ToDictionary(o => o.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var option in options)
        {
            foreach (var required in option.Requires)
            {
                if (!byId.ContainsKey(required))
                    throw new RecipeException($"The option \"{option.Id}\" requires \"{required}\", but the recipe has no option with that id.");
            }
            if (WithRequirements(new[] { option.Id }, options).Skip(1).Contains(option.Id, StringComparer.OrdinalIgnoreCase))
                throw new RecipeException($"The option \"{option.Id}\" requires itself through other options.");
        }
    }

    /// <summary>Return the chosen options followed by every option they require, directly or through others.</summary>
    public static List<string> WithRequirements(IEnumerable<string> chosen, IReadOnlyList<RecipeOption> options)
    {
        var byId = options.ToDictionary(o => o.Id, StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        var pending = new Queue<string>(chosen);
        var seenFirst = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.Count > 0)
        {
            var id = pending.Dequeue();
            result.Add(id);
            if (!seenFirst.Add(id) || !byId.TryGetValue(id, out var option)) continue;
            foreach (var required in option.Requires) pending.Enqueue(required);
        }
        return result;
    }

    /// <summary>Return the option ids with requirements added and duplicates removed.</summary>
    public static List<string> Complete(IEnumerable<string> chosen, IReadOnlyList<RecipeOption> options) =>
        WithRequirements(chosen, options).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>A mistake in a recipe, reported with a message for the person who wrote it.</summary>
sealed class RecipeException : Exception
{
    public RecipeException(string message) : base(message) { }
}

/// <summary>
/// Typed access to one JSON object from JavaScriptSerializer, with error
/// messages that name the field and where it is.
/// </summary>
sealed class JsonObject
{
    readonly Dictionary<string, object> values;
    readonly string where;

    public JsonObject(object? value, string where)
    {
        this.where = where;
        values = value as Dictionary<string, object>
            ?? throw new RecipeException($"{where} must be a JSON object.");
    }

    public IEnumerable<string> Keys => values.Keys;

    /// <summary>Every text value in this object, at any depth.</summary>
    public IEnumerable<string> AllStrings() => StringsIn(values);

    static IEnumerable<string> StringsIn(object? value) => value switch
    {
        string text => new[] { text },
        Dictionary<string, object> map => map.Values.SelectMany(StringsIn),
        object[] items => items.SelectMany(StringsIn),
        _ => Enumerable.Empty<string>(),
    };

    public bool Has(string key) => values.ContainsKey(key);

    public string RequiredString(string key) =>
        OptionalString(key) ?? throw new RecipeException($"{where} is missing \"{key}\".");

    public string? OptionalString(string key)
    {
        if (!values.TryGetValue(key, out var value) || value == null) return null;
        return value switch
        {
            string text => text,
            int or long or decimal or double => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
            _ => throw new RecipeException($"{where}: \"{key}\" must be text."),
        };
    }

    public bool? OptionalBool(string key)
    {
        if (!values.TryGetValue(key, out var value) || value == null) return null;
        return value as bool? ?? throw new RecipeException($"{where}: \"{key}\" must be true or false.");
    }

    public JsonObject? OptionalObject(string key) =>
        values.TryGetValue(key, out var value) && value != null ? new JsonObject(value, $"{where}.{key}") : null;

    public IEnumerable<JsonObject> RequiredArray(string key) =>
        OptionalArray(key) ?? throw new RecipeException($"{where} is missing \"{key}\".");

    public IEnumerable<JsonObject>? OptionalArray(string key)
    {
        if (!values.TryGetValue(key, out var value) || value == null) return null;
        if (value is not object[] items) throw new RecipeException($"{where}: \"{key}\" must be a list.");
        return items.Select((item, index) => new JsonObject(item, $"{where}.{key}[{index}]"));
    }

    public IEnumerable<string> RequiredStringArray(string key) =>
        OptionalStringArray(key) ?? throw new RecipeException($"{where} is missing \"{key}\".");

    public IEnumerable<string>? OptionalStringArray(string key)
    {
        if (!values.TryGetValue(key, out var value) || value == null) return null;
        if (value is not object[] items || items.Any(item => item is not string))
            throw new RecipeException($"{where}: \"{key}\" must be a list of text.");
        return items.Cast<string>();
    }

    public TEnum RequiredEnum<TEnum>(string key) where TEnum : struct =>
        OptionalEnum<TEnum>(key) ?? throw new RecipeException($"{where} is missing \"{key}\".");

    public TEnum? OptionalEnum<TEnum>(string key) where TEnum : struct
    {
        var text = OptionalString(key);
        if (text == null) return null;
        if (Enum.TryParse<TEnum>(text, ignoreCase: true, out var parsed) && Enum.IsDefined(typeof(TEnum), parsed))
            return parsed;
        var allowed = string.Join(", ", Enum.GetNames(typeof(TEnum)).Select(n => char.ToLowerInvariant(n[0]) + n.Substring(1)));
        throw new RecipeException($"{where}: \"{key}\" is \"{text}\", but it must be one of: {allowed}.");
    }
}
