using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AppRecipes;

static class Program
{
    static string Usage => ProductInfo.Name + @" - install an app setup from a recipe

Usage:
  AppRecipes [recipe.json] [--payload <folder>] [--set Name=Value]...
              [--option <id>]... [--no-options] [--file <name>=<path>]...
              [--dry-run] [--yes]
  AppRecipes uninstall [recipe.json] [--set Name=Value]... [--dry-run] [--yes]
  AppRecipes backup-saves [recipe.json] [--set Name=Value]... [--to <folder>] [--part <id>]
  AppRecipes pack [recipe.json] [--payload <folder>] --out <setup.exe> [--compact]
  AppRecipes convert <old setup.exe> --out <setup.exe>
  AppRecipes capture --clean <folder> --modded <folder> --out <new folder>
              [--name <name>] [--registry <key>]...
  AppRecipes find-user-folder [<folder or file>]... [--registry <key>]...
  AppRecipes --gui [recipe.json] [--payload <folder>] [--set Name=Value]...
  AppRecipes agent [install|make] [--print]
  AppRecipes apps
  AppRecipes install-hub
  AppRecipes icon <program.exe> --out <icon.png>
  AppRecipes update-tool <recipe.json>
  AppRecipes draft-recording <recording.json> --out <new folder> [--name <name>]
  AppRecipes record --out <new folder> [--name <name>] -- <installer> [arguments]

Without arguments, or with --gui, we open the setup window. Without a
recipe path, we use recipe.json next to this program. When there is
none, we open the window of App Recipes itself: the apps installed with
App Recipes, with backups of their saves, and installing or making a
setup. apps lists the installed apps. install-hub copies this program to
%LOCALAPPDATA%\Programs\App Recipes and adds it to the Start menu.

agent opens a window with a prompt for an AI agent such as Claude Code,
for installing an app or for making a setup. Without a task, the window
asks which one. In a setup file, the task is installing that setup.
With --print, agent prints the prompt instead.

Without --option or --no-options, we use the options that the recipe
ticks by default.

We always show the plan first and ask before changing anything,
unless --yes is given. Uninstall undoes only the changes that the
install recorded, and only those that are still as we left them.

backup-saves copies the save and settings folders that the recipe lists
into a new folder named after the date and time, and checks every copy.
Without --to, we use the recipe's saveBackupFolder.

--file gives a file that you downloaded yourself, for the download step
with that file name. We check its SHA-256, and then do not download it.

pack writes a setup as three files with the same name: setup.exe, this
program; setup.zip, the payload files that the recipe places as links;
and setup.user.zip, the recipe folder and the payload files that the
recipe copies, such as settings and saves. The recipe's private folder
stays out. Packing onto an existing setup updates it: only new and
changed files are written into setup.zip, and when its unused space
passes a quarter, or with --compact, we write it again without that
space. Started without a recipe path, setup.exe uses the recipe in its
archives. setup.exe --extract <new folder> unpacks the recipe and all
files and checks them, without installing anything. Zip tools such as
7-Zip also open both archives.

convert writes a setup of an older version, one file or setup.exe with
setup.zip, as the three files of this version, without unpacking it.

capture drafts a recipe and payload in a new folder from a clean folder,
the same folder with mods, and registry keys. Values that look secret go
to the private folder, not into the recipe.

find-user-folder lists the files and registry values that contain the
folder of the current user, such as C:\Users\Name. Those paths are wrong
on a PC with another user name. It changes nothing.";

    [STAThread]
    static int Main(string[] args)
    {
        var gui = args.Length == 0 || args.Contains("--gui");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteCrashLog(e.ExceptionObject as Exception, gui);
        if (!gui) Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        PackedSetup? packed = null;
        // Folders that a setup left behind when it was killed or crashed.
        using (var cleanupLog = gui ? null : new Log(null, Log.ToConsole)) PackedSetup.RemoveStaleFolders(cleanupLog);
        try
        {
            var tool = InstalledTool.Find();
            if (tool != null)
            {
                if (gui) return SetupWindow.Run(args, null, tool);
                return RunCommandLine(args, null, tool);
            }
            if (args.Length > 0 && args[0].Equals("apps", StringComparison.OrdinalIgnoreCase)) return ListApps();
            if (args.Length > 0 && args[0].Equals("install-hub", StringComparison.OrdinalIgnoreCase)) return InstallHub();
            if (args.Length > 0 && args[0].Equals("icon", StringComparison.OrdinalIgnoreCase)) return SaveIcon(args);
            if (args.Length > 0 && args[0].Equals("update-tool", StringComparison.OrdinalIgnoreCase)) return UpdateTool(args);
            if (args.Length > 0 && args[0].Equals("draft-recording", StringComparison.OrdinalIgnoreCase)) return DraftRecording(args);
            if (args.Length > 0 && args[0].Equals("find-user-folder", StringComparison.OrdinalIgnoreCase)) return FindUserFolder(args);
            if (args.Length > 0 && args[0].Equals("record", StringComparison.OrdinalIgnoreCase)) return Record(args);
            if (args.Length > 0 && args[0].Equals("convert", StringComparison.OrdinalIgnoreCase)) return ConvertSetup(args);
            packed = Pack.OpenSelf();
            if (args.Length > 0 && args[0].Equals("agent", StringComparison.OrdinalIgnoreCase))
            {
                // In a setup file, the agent installs this setup.
                var task = AgentWindow.ParseTask(args.Skip(1).FirstOrDefault(a => !a.StartsWith("--")))
                    ?? (packed != null ? AgentTask.Install : null);
                var source = packed != null ? AgentWindow.SetupFileSource(ThisProgram.FilePath()) : null;
                if (!args.Contains("--print")) return AgentWindow.Run(task, source);
                if (task == null) throw new RecipeException("agent --print needs a task: install or make.");
                Console.Write(AgentWindow.Prompt(task.Value, ThisProgram.FilePath(), source));
                return 0;
            }
            // Started without a recipe, for example by a double-click on the
            // program: we help the person make a setup.
            var recipeBeside = File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "recipe.json"));
            if (gui && packed == null && !recipeBeside && args.All(a => a == "--gui")) return HubWindow.Run();
            if (gui) return SetupWindow.Run(args, packed, null);
            return RunCommandLine(args, packed, null);
        }
        catch (Exception error) when (error is RecipeException or IOException)
        {
            if (gui && Environment.GetEnvironmentVariable("APPRECIPES_MONITOR") != null) WriteCrashLog(error, gui);
            else if (gui) System.Windows.MessageBox.Show(error.Message, ProductInfo.Name, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            else Log.ToConsole(LogLevel.Error, "ERROR: " + error.Message);
            return 1;
        }
        finally
        {
            RemoveUnpackedFolder(packed, gui);
            if (Environment.UserInteractive && args.Contains("--pause-at-end"))
            {
                Console.WriteLine();
                Console.WriteLine("Press any key to close.");
                Console.ReadKey(true);
            }
        }
    }

    /// <summary>
    /// Write an unexpected error to a crash log in
    /// %LOCALAPPDATA%\AppRecipes\logs, and tell the person where it is,
    /// so an error never ends the program without a trace.
    /// </summary>
    public static void WriteCrashLog(Exception? error, bool gui)
    {
        try
        {
            var folder = Path.Combine(InstallRecord.StateDirectory, "logs");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"crash_{DateTime.Now:yyyy-MM-dd_HHmmss_fff}.log");
            File.WriteAllText(file, error?.ToString() ?? "Unknown error");
            var message = $"{ProductInfo.Name} stopped because of an unexpected error. The details are in {file}.";
            // With APPRECIPES_MONITOR set, someone uses the other screens, so we only write the log.
            var quiet = Environment.GetEnvironmentVariable("APPRECIPES_MONITOR") != null;
            if (gui && !quiet) System.Windows.MessageBox.Show(message, ProductInfo.Name, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            else Console.Error.WriteLine(message);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Delete the folder that a packed setup unpacked into. When that fails, we say where it is.</summary>
    static void RemoveUnpackedFolder(PackedSetup? packed, bool gui)
    {
        if (packed == null) return;
        try
        {
            packed.Dispose();
        }
        catch (Exception error) when (error is RecipeException or IOException or UnauthorizedAccessException)
        {
            var message = $"Could not delete the unpacked setup in {packed.Folder}: {error.Message}";
            if (gui) System.Windows.MessageBox.Show(message, ProductInfo.Name, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            else Log.ToConsole(LogLevel.Warning, message);
        }
    }

    /// <summary>Load the recipe named in the arguments, or recipe.json next to this program.</summary>
    /// <summary>The icon command: AppRecipes icon program.exe --out icon.png.</summary>
    static int SaveIcon(string[] args)
    {
        var outIndex = Array.FindIndex(args, a => a.Equals("--out", StringComparison.OrdinalIgnoreCase));
        if (args.Length < 2 || outIndex < 0 || outIndex + 1 >= args.Length || outIndex == 1)
            throw new RecipeException("Usage: AppRecipes icon <program.exe> --out <icon.png>");
        ProgramIcon.Save(args[1], args[outIndex + 1]);
        Console.WriteLine($"Saved the icon of {args[1]} to {args[outIndex + 1]}.");
        return 0;
    }

    /// <summary>The convert command: AppRecipes convert old-setup.exe --out setup.exe.</summary>
    static int ConvertSetup(string[] args)
    {
        var outIndex = Array.FindIndex(args, a => a.Equals("--out", StringComparison.OrdinalIgnoreCase));
        if (args.Length < 2 || outIndex < 0 || outIndex + 1 >= args.Length || outIndex == 1)
            throw new RecipeException("Usage: AppRecipes convert <old setup.exe> --out <setup.exe>");
        if (Pack.OpenSelf() is { } packed)
        {
            packed.Dispose();
            throw new RecipeException("Run convert with the plain AppRecipes.exe, not with a packed setup.");
        }
        using var log = new Log(null, Log.ToConsole);
        Pack.Convert(args[1], args[outIndex + 1], log);
        return 0;
    }

    /// <summary>
    /// The update-tool command: give the maintenance tool of an installed app
    /// the newer recipe with the same id, without installing the app again.
    /// </summary>
    static int UpdateTool(string[] args)
    {
        if (args.Length < 2) throw new RecipeException("Usage: AppRecipes update-tool <recipe.json>");
        var recipe = Recipe.Load(args[1]);
        var apps = InstalledApps.Find().Where(app => app.Recipe.Id == recipe.Id).ToList();
        if (apps.Count == 0) throw new RecipeException($"No install of {recipe.Id} with a maintenance tool is on this PC.");
        if (apps.Count > 1) throw new RecipeException($"{recipe.Id} is installed in {apps.Count} places, and update-tool handles one install.");
        using var log = new Log(Runner.NewLogPath(recipe, "update-tool"), Log.ToConsole);
        Runner.UpdateMaintenanceTool(recipe, apps[0].Tool, log);
        log.Info($"Updated the maintenance tool in {apps[0].Tool.Folder}.");
        return 0;
    }

    /// <summary>The draft-recording command: AppRecipes draft-recording recording.json --out folder [--name name].</summary>
    static int DraftRecording(string[] args)
    {
        string? Option(string name)
        {
            var index = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return index > 0 && index + 1 < args.Length ? args[index + 1] : null;
        }
        var output = Option("--out");
        if (args.Length < 2 || output == null) throw new RecipeException("Usage: AppRecipes draft-recording <recording.json> --out <new folder> [--name <name>]");
        using var log = new Log(null, Log.ToConsole);
        RecordingDraft.Run(args[1], output, Option("--name") ?? "Draft from a recording", log);
        return 0;
    }

    /// <summary>
    /// The record command: AppRecipes record --out folder [--name name] -- installer [arguments].
    /// Everything after -- is the installer and its arguments.
    /// </summary>
    static int Record(string[] args)
    {
        var separator = Array.IndexOf(args, "--");
        var options = separator < 0 ? args : args.Take(separator).ToArray();
        string? Option(string name)
        {
            var index = Array.FindIndex(options, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return index > 0 && index + 1 < options.Length ? options[index + 1] : null;
        }
        var output = Option("--out");
        if (output == null || separator < 0 || separator + 1 >= args.Length)
            throw new RecipeException("Usage: AppRecipes record --out <new folder> [--name <name>] -- <installer> [arguments]");
        using var log = new Log(null, Log.ToConsole);
        Recorder.Run(output, Option("--name") ?? "Draft from a recording", args[separator + 1], args.Skip(separator + 2).ToList(), log);
        return 0;
    }

    /// <summary>Print the apps installed with App Recipes, for the apps command.</summary>
    static int ListApps()
    {
        foreach (var app in InstalledApps.Find())
        {
            Console.WriteLine(app.Recipe.Name);
            foreach (var folder in app.Folders) Console.WriteLine($"  folder: {folder}");
            foreach (var part in app.Parts) Console.WriteLine($"  part: {part.Part.Label}: {part.Folder}");
            Console.WriteLine($"  maintenance tool: {app.ToolProgram}");
        }
        return 0;
    }

    /// <summary>
    /// Install this program as the App Recipes hub for the current user, in
    /// %LOCALAPPDATA%\Programs\App Recipes, with an entry in the Start menu.
    /// Run again from a newer program, it replaces the program file.
    /// </summary>
    static int InstallHub()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", ProductInfo.Name);
        var program = Path.Combine(folder, MaintenanceToolStep.ProgramName);
        Directory.CreateDirectory(folder);
        if (!string.Equals(Path.GetFullPath(ThisProgram.FilePath()), program, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(program)) NativeFiles.DeleteLink(program);
            File.Copy(ThisProgram.FilePath(), program);
        }
        var menuFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), ProductInfo.Name);
        Directory.CreateDirectory(menuFolder);
        var shortcut = Shortcuts.Open(Path.Combine(menuFolder, ProductInfo.Name + ".lnk"));
        shortcut.TargetPath = program;
        shortcut.WorkingDirectory = folder;
        shortcut.Save();
        Console.WriteLine($"{ProductInfo.Name} is in {folder}, with an entry in the Start menu.");
        return 0;
    }

    public static (Recipe Recipe, string RecipePath) LoadRecipe(Arguments arguments)
    {
        var recipePath = Path.GetFullPath(arguments.RecipePath
            ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "recipe.json"));
        if (!File.Exists(recipePath)) throw new RecipeException($"No recipe at {recipePath}.");
        return (Recipe.Load(recipePath), recipePath);
    }

    public static string PayloadFor(Recipe recipe, Arguments arguments) =>
        Path.GetFullPath(arguments.PayloadDirectory ?? Path.Combine(recipe.RecipeDirectory, "payload"));

    static int FindUserFolder(string[] args)
    {
        var lines = new List<string>();
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--registry")
            {
                if (++i == args.Length) throw new RecipeException("--registry needs a value.");
                lines.AddRange(UserFolderSearch.InKey(args[i].TrimEnd('\\')));
            }
            else if (args[i].StartsWith("-", StringComparison.Ordinal)) throw new RecipeException($"Unknown argument {args[i]}.");
            else if (Directory.Exists(args[i])) lines.AddRange(UserFolderSearch.InFolder(Path.GetFullPath(args[i])));
            else if (File.Exists(args[i]))
            {
                if (UserFolderSearch.InFile(args[i]) is { } found) lines.Add($"{args[i]}: {found}");
            }
            else throw new RecipeException($"{args[i]} does not exist.");
        }
        if (args.Length == 1) throw new RecipeException("find-user-folder needs a folder, a file or --registry <key>.");
        foreach (var line in lines) Console.WriteLine(line);
        Console.WriteLine(lines.Count == 0 ? "Your user folder is in none of them." : $"Your user folder is in {lines.Count:N0} files and registry values.");
        return 0;
    }

    static int RunCommandLine(string[] args, PackedSetup? packed, InstalledTool? tool)
    {
        var arguments = Arguments.Parse(args);
        if (tool != null) arguments.UseInstalledTool(tool);
        if (arguments.ExtractFolder != null)
        {
            if (packed == null) throw new RecipeException("--extract only works with a packed setup file.");
            using var extractLog = new Log(null, Log.ToConsole);
            packed.ExtractAllTo(arguments.ExtractFolder, extractLog);
            return 0;
        }
        if (packed != null) arguments.UsePackedSetup(packed);
        if (arguments.ShowHelp)
        {
            Console.WriteLine(Usage);
            return 0;
        }

        if (arguments.Command == Command.Capture)
        {
            if (arguments.Clean == null || arguments.Modded == null || arguments.Output == null)
                throw new RecipeException("capture needs --clean, --modded and --out.");
            using var captureLog = new Log(null, Log.ToConsole);
            Capture.Run(arguments.Clean, arguments.Modded, arguments.Output,
                arguments.Name ?? Path.GetFileName(arguments.Modded.TrimEnd('\\')), arguments.RegistryKeys, captureLog);
            return 0;
        }

        var (recipe, recipePath) = LoadRecipe(arguments);
        switch (arguments.Command)
        {
            case Command.Uninstall: return Uninstall(recipe, recipePath, arguments);
            case Command.Pack:
                if (packed != null) throw new RecipeException("Run pack with the plain AppRecipes.exe, not with a packed setup.");
                if (arguments.Output == null) throw new RecipeException("Give the setup file to write with --out.");
                using (var packLog = new Log(null, Log.ToConsole))
                    Pack.Create(recipe, recipePath, PayloadFor(recipe, arguments), arguments.Output, arguments.Compact, packLog);
                return 0;
            case Command.BackupSaves:
                using (var backupLog = new Log(null, Log.ToConsole))
                    SaveBackup.Run(recipe, arguments.VariablesWithFound(), arguments.BackupFolder, backupLog, arguments.BackupPart);
                return 0;
        }

        if (tool != null)
            throw new RecipeException("This is the maintenance tool of an install. It can back up the saves and uninstall, but not install.");
        var payload = PayloadFor(recipe, arguments);
        var options = ChooseOptions(recipe, arguments);

        Console.WriteLine($"Recipe: {recipe.Name}");
        Console.WriteLine($"Payload: {payload}");
        Console.WriteLine($"Options: {(options.Count == 0 ? "none" : string.Join(", ", options))}");
        var contents = recipe.Contents.Where(c => c.When == null || options.Contains(c.When, StringComparer.OrdinalIgnoreCase)).ToList();
        if (contents.Count > 0)
        {
            Console.WriteLine("Contents:");
            foreach (var content in contents)
            {
                Console.WriteLine($"  - {content.Heading}{(content.Description == null ? "" : ": " + content.Description)}");
                foreach (var (label, value) in content.Facts().Where(f => f.Label is not ("Version" or "Author")))
                    Console.WriteLine($"      {label}: {value}");
                foreach (var change in content.Changes) Console.WriteLine($"      Our change: {change}");
            }
        }
        Console.WriteLine();
        Console.WriteLine("Plan (nothing has been changed yet):");
        using (var planLog = new Log(null, Log.ToConsole))
        {
            packed?.ExtractPayload(planLog, null);
            Runner.Install(recipe, payload, arguments.Variables, options, dryRun: true, planLog, chosenFiles: arguments.ChosenFiles);
            Runner.WriteNotes(recipe, planLog, "Notes for this install:");
        }

        if (arguments.DryRun) return 0;
        if (!arguments.Yes && !Confirm("Install now?")) return 2;

        if (recipe.NeedsAdministrator && !Elevation.IsAdministrator())
        {
            Console.WriteLine();
            Console.WriteLine("This recipe writes machine-wide registry keys, so the install continues with administrator rights in a new window.");
            return Elevation.RunElevated(uninstall: false, recipePath, payload, arguments.Variables, options, arguments.ChosenFiles);
        }

        Console.WriteLine();
        Console.WriteLine("Installing:");
        var logPath = Runner.NewLogPath(recipe, "install");
        using var log = new Log(logPath, Log.ToConsole);
        Runner.Install(recipe, payload, arguments.Variables, options, dryRun: false, log, chosenFiles: arguments.ChosenFiles);
        log.Info("");
        log.Info($"Done. Log: {logPath}");
        Runner.WriteNotes(recipe, log, "Remember:");
        return 0;
    }

    static int Uninstall(Recipe recipe, string recipePath, Arguments arguments)
    {
        Console.WriteLine($"Recipe: {recipe.Name}");
        Console.WriteLine();
        Console.WriteLine("Uninstall plan (nothing has been changed yet):");
        using (var planLog = new Log(null, Log.ToConsole))
            Runner.Uninstall(recipe, arguments.Variables, dryRun: true, planLog, found: arguments.FoundVariables);

        var record = Runner.OpenRecord(recipe, arguments.Variables);
        if (record.Changes.Count == 0 || arguments.DryRun) return 0;
        if (!arguments.Yes && !Confirm("Uninstall now?")) return 2;

        if (Runner.UninstallNeedsAdministrator(record) && !Elevation.IsAdministrator())
        {
            Console.WriteLine();
            Console.WriteLine("This uninstall changes machine-wide registry keys, so it continues with administrator rights in a new window.");
            return Elevation.RunElevated(uninstall: true, recipePath, "", arguments.Variables, Array.Empty<string>());
        }

        Console.WriteLine();
        Console.WriteLine("Uninstalling:");
        var logPath = Runner.NewLogPath(recipe, "uninstall");
        using var log = new Log(logPath, Log.ToConsole);
        var left = Runner.Uninstall(recipe, arguments.Variables, dryRun: false, log, found: arguments.FoundVariables);
        log.Info("");
        log.Info(left == 0
            ? $"Done. Log: {logPath}"
            : $"Done, with {left} changes left in place, listed above. They stay in the install record. Log: {logPath}");
        return left == 0 ? 0 : 3;
    }

    /// <summary>Return the options from the arguments, or the recipe's defaults, with the options they require.</summary>
    static List<string> ChooseOptions(Recipe recipe, Arguments arguments)
    {
        foreach (var id in arguments.Options)
        {
            if (!recipe.Options.Any(o => o.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                throw new RecipeException($"The recipe has no option \"{id}\".");
        }
        var chosen = arguments.Options.Count > 0 || arguments.NoOptions
            ? arguments.Options
            : recipe.Options.Where(o => o.Default).Select(o => o.Id).ToList();
        return OptionRules.Complete(chosen, recipe.Options);
    }

    static bool Confirm(string question)
    {
        Console.WriteLine();
        Console.Write($"{question} Type yes and press Enter: ");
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
    public Command Command { get; private set; } = Command.Install;
    public string? BackupFolder { get; private set; }

    /// <summary>The part to back up with backup-saves, or null for every part.</summary>
    public string? BackupPart { get; private set; }
    public string? Output { get; private set; }
    public string? ExtractFolder { get; private set; }
    public bool Compact { get; private set; }
    public string? Clean { get; private set; }
    public string? Modded { get; private set; }
    public string? Name { get; private set; }
    public List<string> RegistryKeys { get; } = new();
    public Dictionary<string, string> ChosenFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Use the recipe and payload of a packed setup, unless the arguments name others.</summary>
    public void UsePackedSetup(PackedSetup packed)
    {
        RecipePath ??= packed.RecipePath;
        PayloadDirectory ??= packed.PayloadDirectory;
    }

    /// <summary>The variables that steps found during the install, from an installed maintenance tool.</summary>
    public Dictionary<string, string> FoundVariables { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Use the recipe, options and variables of an installed maintenance tool. Variables given with --set win.</summary>
    public void UseInstalledTool(InstalledTool tool)
    {
        RecipePath ??= tool.RecipePath;
        foreach (var pair in tool.Given) if (!Variables.ContainsKey(pair.Key)) Variables[pair.Key] = pair.Value;
        foreach (var pair in tool.Found) FoundVariables[pair.Key] = pair.Value;
        if (Options.Count == 0) Options.AddRange(tool.Options);
    }

    /// <summary>The given variables together with the ones that steps found, for paths such as save folders.</summary>
    public Dictionary<string, string> VariablesWithFound()
    {
        var all = new Dictionary<string, string>(FoundVariables, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in Variables) all[pair.Key] = pair.Value;
        return all;
    }

    public static Arguments Parse(string[] args)
    {
        var result = new Arguments();
        var first = 0;
        if (args.Length > 0 && args[0].Equals("uninstall", StringComparison.OrdinalIgnoreCase))
        {
            result.Command = Command.Uninstall;
            first = 1;
        }
        else if (args.Length > 0 && args[0].Equals("backup-saves", StringComparison.OrdinalIgnoreCase))
        {
            result.Command = Command.BackupSaves;
            first = 1;
        }
        else if (args.Length > 0 && args[0].Equals("pack", StringComparison.OrdinalIgnoreCase))
        {
            result.Command = Command.Pack;
            first = 1;
        }
        else if (args.Length > 0 && args[0].Equals("capture", StringComparison.OrdinalIgnoreCase))
        {
            result.Command = Command.Capture;
            first = 1;
        }
        for (var i = first; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new RecipeException($"{args[i]} needs a value.");
            switch (args[i])
            {
                case "--payload": result.PayloadDirectory = Next(); break;
                case "--to": result.BackupFolder = Next(); break;
                case "--part": result.BackupPart = Next(); break;
                case "--out": result.Output = Next(); break;
                case "--extract": result.ExtractFolder = Next(); break;
                case "--compact": result.Compact = true; break;
                case "--clean": result.Clean = Next(); break;
                case "--modded": result.Modded = Next(); break;
                case "--name": result.Name = Next(); break;
                case "--registry": result.RegistryKeys.Add(Next()); break;
                case "--file":
                    var file = Next();
                    var separator = file.IndexOf('=');
                    if (separator <= 0) throw new RecipeException($"--file needs name=path, not {file}.");
                    result.ChosenFiles[file.Substring(0, separator)] = file.Substring(separator + 1);
                    break;
                case "--option": result.Options.Add(Next()); break;
                case "--no-options": result.NoOptions = true; break;
                case "--dry-run": result.DryRun = true; break;
                case "--yes": result.Yes = true; break;
                case "--pause-at-end" or "--gui": break;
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

enum Command
{
    Install,
    Uninstall,
    BackupSaves,
    Pack,
    Capture,
}
