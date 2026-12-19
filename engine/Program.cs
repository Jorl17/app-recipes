using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace AppRecipes;

static class Program
{
    const string Usage = @"AppRecipes - install an app or game setup from a recipe

Usage:
  AppRecipes [recipe.json] [--payload <folder>] [--set Name=Value]...
              [--option <id>]... [--no-options] [--dry-run] [--yes]

Without a recipe path, we use recipe.json next to this program.
We always show the plan first and ask before changing anything,
unless --yes is given.";

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (RecipeException error)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("ERROR: " + error.Message);
            Console.ResetColor();
            return 1;
        }
        finally
        {
            if (Environment.UserInteractive && (args.Length == 0 || args.Contains("--pause-at-end")))
            {
                Console.WriteLine();
                Console.WriteLine("Press any key to close.");
                Console.ReadKey(true);
            }
        }
    }

    static int Run(string[] args)
    {
        var arguments = Arguments.Parse(args);
        if (arguments.ShowHelp)
        {
            Console.WriteLine(Usage);
            return 0;
        }

        var recipePath = arguments.RecipePath
            ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "recipe.json");
        if (!File.Exists(recipePath)) throw new RecipeException($"No recipe at {recipePath}.\n\n{Usage}");

        var recipe = Recipe.Load(recipePath);
        var payload = Path.GetFullPath(arguments.PayloadDirectory ?? Path.Combine(recipe.RecipeDirectory, "payload"));
        var options = ChooseOptions(recipe, arguments);
        if (options == null) return 2;

        Console.WriteLine($"Recipe: {recipe.Name}");
        Console.WriteLine($"Payload: {payload}");
        Console.WriteLine($"Options: {(options.Count == 0 ? "none" : string.Join(", ", options))}");
        Console.WriteLine();
        Console.WriteLine("Plan (nothing has been changed yet):");
        RunSteps(recipe, payload, arguments.Variables, options, dryRun: true, logPath: null);

        PrintNotes(recipe, "Notes for this install:");

        if (arguments.DryRun) return 0;
        if (!arguments.Yes && !Confirm()) return 2;

        if (recipe.NeedsAdministrator && !Elevation.IsAdministrator())
        {
            Console.WriteLine();
            Console.WriteLine("This recipe writes machine-wide registry keys, so the install continues with administrator rights in a new window.");
            return Elevation.RunElevated(Path.GetFullPath(recipePath), payload, arguments.Variables, options);
        }

        Console.WriteLine();
        Console.WriteLine("Installing:");
        var logPath = Path.Combine(recipe.RecipeDirectory, $"install_{DateTime.Now:yyyy-MM-dd_HHmmss}.log");
        RunSteps(recipe, payload, arguments.Variables, options, dryRun: false, logPath);
        Console.WriteLine();
        Console.WriteLine($"Done. Log: {logPath}");
        PrintNotes(recipe, "Remember:");
        return 0;
    }

    static void PrintNotes(Recipe recipe, string heading)
    {
        if (recipe.Notes.Count == 0) return;
        Console.WriteLine();
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine(heading);
        foreach (var note in recipe.Notes) Console.WriteLine("- " + note);
        Console.ResetColor();
    }

    static void RunSteps(Recipe recipe, string payload, IReadOnlyDictionary<string, string> variables,
        IReadOnlyCollection<string> options, bool dryRun, string? logPath)
    {
        using var log = new Log(logPath);
        var context = new InstallContext(recipe, payload, variables, options, dryRun, log);
        for (var i = 0; i < recipe.Steps.Count; i++)
        {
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
    }

    /// <summary>Return the ids of the ticked options, or null when the person cancelled.</summary>
    static List<string>? ChooseOptions(Recipe recipe, Arguments arguments)
    {
        if (arguments.Options.Count > 0 || arguments.NoOptions || recipe.Options.Count == 0 || arguments.Yes)
        {
            foreach (var id in arguments.Options)
            {
                if (!recipe.Options.Any(o => o.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                    throw new RecipeException($"The recipe has no option \"{id}\".");
            }
            return arguments.Options.ToList();
        }
        return OptionsWindow.Show(recipe);
    }

    static bool Confirm()
    {
        Console.WriteLine();
        Console.Write("Install now? Type yes and press Enter: ");
        return string.Equals(Console.ReadLine()?.Trim(), "yes", StringComparison.OrdinalIgnoreCase);
    }
}

sealed class Arguments
{
    public string? RecipePath { get; private set; }
    public string? PayloadDirectory { get; private set; }
    public Dictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Options { get; } = new();
    public bool NoOptions { get; private set; }
    public bool DryRun { get; private set; }
    public bool Yes { get; private set; }
    public bool ShowHelp { get; private set; }

    public static Arguments Parse(string[] args)
    {
        var result = new Arguments();
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new RecipeException($"{args[i]} needs a value.");
            switch (args[i])
            {
                case "--payload": result.PayloadDirectory = Next(); break;
                case "--option": result.Options.Add(Next()); break;
                case "--no-options": result.NoOptions = true; break;
                case "--dry-run": result.DryRun = true; break;
                case "--yes": result.Yes = true; break;
                case "--pause-at-end": break;
                case "--help" or "-h" or "/?": result.ShowHelp = true; break;
                case "--set":
                    var pair = Next();
                    var equals = pair.IndexOf('=');
                    if (equals <= 0) throw new RecipeException($"--set needs Name=Value, not {pair}.");
                    result.Variables[pair.Substring(0, equals)] = pair.Substring(equals + 1);
                    break;
                default:
                    if (args[i].StartsWith("-", StringComparison.Ordinal)) throw new RecipeException($"Unknown argument {args[i]}.");
                    if (result.RecipePath != null) throw new RecipeException("Give only one recipe path.");
                    result.RecipePath = args[i];
                    break;
            }
        }
        return result;
    }
}

/// <summary>The window with one checkbox per recipe option.</summary>
static class OptionsWindow
{
    public static List<string>? Show(Recipe recipe)
    {
        Application.EnableVisualStyles();
        using var form = new Form
        {
            Text = recipe.Name,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12),
        };
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        var boxes = recipe.Options.Select(o => new CheckBox { Text = o.Label, Checked = o.Default, AutoSize = true, Tag = o.Id }).ToList();
        foreach (var box in boxes) layout.Controls.Add(box);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true };
        var next = new Button { Text = "Show plan", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        buttons.Controls.Add(next);
        buttons.Controls.Add(cancel);
        layout.Controls.Add(buttons);
        form.Controls.Add(layout);
        form.AcceptButton = next;
        form.CancelButton = cancel;

        if (form.ShowDialog() != DialogResult.OK) return null;
        return boxes.Where(b => b.Checked).Select(b => (string)b.Tag).ToList();
    }
}
