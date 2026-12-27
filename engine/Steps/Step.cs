using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AppRecipes;

/// <summary>The kinds of step a recipe can contain. The JSON name is the camelCase form.</summary>
enum StepKind
{
    RequireSteamApp,
    Download,
    MoveFolder,
    ReadOnly,
    MaintenanceTool,
    Files,
    Folder,
    Junction,
    EditText,
    Registry,
    EditRegistry,
    UrlProtocol,
    Compatibility,
    Shortcut,
    Run,
}

/// <summary>
/// One step of a recipe. Every step checks the current state first and only
/// changes what differs, so running a recipe a second time changes nothing.
/// </summary>
abstract class Step
{
    public StepKind Kind { get; }

    /// <summary>The option id that must be ticked for this step to run, or null to always run.</summary>
    public string? When { get; }

    /// <summary>A short description for the log, written by the recipe author.</summary>
    public string? Title { get; }

    /// <summary>The names of the variables that this step uses, for example Main for {Main}.</summary>
    public IReadOnlyCollection<string> UsedVariables { get; }

    static readonly Regex VariableToken = new(@"\{(\w+)\}");

    protected Step(StepKind kind, JsonObject node)
    {
        Kind = kind;
        When = node.OptionalString("when");
        Title = node.OptionalString("title");
        UsedVariables = node.AllStrings()
            .SelectMany(text => VariableToken.Matches(text).Cast<Match>().Select(match => match.Groups[1].Value))
            .Distinct().ToList();
    }

    public abstract void Run(InstallContext context);

    public static Step FromJson(JsonObject node)
    {
        var kind = node.RequiredEnum<StepKind>("kind");
        return kind switch
        {
            StepKind.RequireSteamApp => new RequireSteamAppStep(node),
            StepKind.Download => new DownloadStep(node),
            StepKind.MoveFolder => new MoveFolderStep(node),
            StepKind.ReadOnly => new ReadOnlyStep(node),
            StepKind.MaintenanceTool => new MaintenanceToolStep(node),
            StepKind.Files => new FilesStep(node),
            StepKind.Folder => new FolderStep(node),
            StepKind.Junction => new JunctionStep(node),
            StepKind.EditText => new EditTextStep(node),
            StepKind.Registry => new RegistryStep(node),
            StepKind.EditRegistry => new EditRegistryStep(node),
            StepKind.UrlProtocol => new UrlProtocolStep(node),
            StepKind.Compatibility => new CompatibilityStep(node),
            StepKind.Shortcut => new ShortcutStep(node),
            StepKind.Run => new RunStep(node),
            _ => throw new RecipeException($"The step kind {kind} has no implementation."),
        };
    }
}
