using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace AppRecipes;

/// <summary>
/// The setup window. It opens on a home screen that does nothing by itself.
/// From there, an install goes through four steps, which the person can go
/// back to: Options (location and components), Check (unpack, check, and
/// compare with this PC), Review (what the install would change) and
/// Install. Save backups and uninstall have separate screens. Only the
/// buttons Install, Back up and Uninstall change anything.
///
/// There is a separate log for each screen, which the person can show, select, copy
/// and save. Work runs on a background thread, and we add log lines in
/// batches to a virtualized list, so thousands of lines stay responsive.
/// </summary>
public partial class SetupWindow : Window
{
    enum Screen
    {
        Home,
        Options,
        Check,
        Review,
        Install,
        Backup,
        Uninstall,
        Contents,
    }

    /// <summary>The kinds of notification bar, as in Windows.</summary>
    enum Severity
    {
        Warning,
        Error,
        Success,
    }

    enum PartState
    {
        Waiting,
        Running,
        Done,
        Failed,
    }

    public sealed class LogLine
    {
        public LogLine(string text, Brush brush)
        {
            Text = text;
            Brush = brush;
        }

        public string Text { get; }
        public Brush Brush { get; }
    }

    /// <summary>The log of one screen, kept when the person moves to another screen.</summary>
    sealed class ScreenLog
    {
        public ObservableCollection<LogLine> Lines { get; } = new();
        public List<(int Count, string Label, LogLevel Level)> Counts { get; } = new();
        public string Heading = "Log";
        public string? FilePath;
        public bool Shown = true;
    }

    /// <summary>One step of the recipe as a check or an install reported it.</summary>
    sealed class StepResult
    {
        public string Label = "";
        public bool Skipped;
        public List<string> Changes { get; } = new();
        public List<string> Warnings { get; } = new();
    }

    /// <summary>One part of the check, shown as a row with its state.</summary>
    /// <summary>One part of the check, with what it says before, while and after it runs.</summary>
    sealed class CheckPart
    {
        public CheckPart(string waiting, string running, string done) => (Waiting, Running, Done) = (waiting, running, done);
        public string Waiting { get; }
        public string Running { get; }
        public string Done { get; }

        public string LabelFor(PartState state) => state switch
        {
            PartState.Done => Done,
            PartState.Running or PartState.Failed => Running,
            _ => Waiting,
        };
    }

    /// <summary>The controls of one part of the check, which we update in place so that the turning icon keeps turning.</summary>
    sealed class PartRow
    {
        public TextBlock Icon = null!;
        public RotateTransform Turn = null!;
        public TextBlock Label = null!;
        public TextBlock Detail = null!;
        public PartState? Shown;
    }

    readonly List<PartRow> partRows = new();

    static readonly Regex StepHeading = new(@"^\[(\d+)/(\d+)\] (.*)$");

    readonly Recipe recipe;
    readonly string payload;
    readonly Arguments arguments;
    readonly string[] originalArgs;
    readonly PackedSetup? packed;
    readonly InstalledTool? tool;
    readonly bool canChange;

    readonly List<ToggleButton> optionBoxes = new();
    readonly Dictionary<OptionGroup, TextBlock> groupProblems = new();
    readonly Dictionary<Screen, ScreenLog> logs = Enum.GetValues(typeof(Screen)).Cast<Screen>().ToDictionary(s => s, _ => new ScreenLog());
    readonly ConcurrentQueue<(LogLevel Level, string Text)> pendingLines = new();
    readonly DispatcherTimer flushTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    // The downloads of the selected components, and the files the person chose for them.
    readonly Dictionary<string, string> chosenFiles = new(StringComparer.OrdinalIgnoreCase);
    List<DownloadInfo> downloads = new();

    Screen current = Screen.Home;
    Screen beforeContents = Screen.Home;
    bool busy;
    bool updatingOptions;
    bool closeWhenDone;
    CancellationTokenSource? cancel;
    ScreenLog? runLog;

    // What the check found, and how far the install got.
    bool checkValid;
    bool installDone;
    bool installFailed;
    List<StepResult> checkResults = new();
    readonly List<CheckPart> checkParts = new();
    volatile int runningPart = -1;
    long? payloadBytes;
    string backupDestination = "";
    int uninstallUndo, uninstallKeep;
    bool uninstallPlanned, uninstallDone;

    // Filled on the background thread while a run writes to the log.
    readonly List<StepResult> collecting = new();
    int changeLines, warningLines;
    volatile int progressDone, progressTotal;
    volatile string currentStepLabel = "";

    /// <summary>Open the window. Called from Main when there are no arguments, or with --gui.</summary>
    internal static int Run(string[] args, PackedSetup? packed, InstalledTool? tool)
    {
        // Started by a double-click, Windows gave this console program a
        // console window. The setup window replaces it.
        WindowSupport.DetachConsole();
        var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        application.DispatcherUnhandledException += (_, e) =>
        {
            Program.WriteCrashLog(e.Exception, gui: true);
            e.Handled = true;
            application.Shutdown(1);
        };
        var guiArgs = args.Contains("--gui") ? args : args.Append("--gui").ToArray();

        var arguments = Arguments.Parse(args);
        if (packed != null) arguments.UsePackedSetup(packed);
        if (tool != null) arguments.UseInstalledTool(tool);
        var (recipe, _) = Program.LoadRecipe(arguments);

        // Ask for administrator rights once, when the window opens, so that an
        // install never stops halfway at a prompt.
        var canChange = true;
        // The maintenance tool cannot install, so there only the uninstall counts.
        var needsAdministrator = (tool == null && recipe.NeedsAdministrator)
            || Runner.UninstallNeedsAdministrator(Runner.OpenRecord(recipe, arguments.Variables));
        if (needsAdministrator && !Elevation.IsAdministrator())
        {
            if (Elevation.StartElevated(guiArgs)) return 0;
            canChange = false;
        }

        var window = new SetupWindow(recipe, Program.PayloadFor(recipe, arguments), arguments, guiArgs, canChange, packed, tool);
        return application.Run(window);
    }

    SetupWindow(Recipe recipe, string payload, Arguments arguments, string[] originalArgs, bool canChange, PackedSetup? packed,
        InstalledTool? tool)
    {
        this.recipe = recipe;
        this.payload = payload;
        this.arguments = arguments;
        this.originalArgs = originalArgs;
        this.canChange = canChange;
        this.packed = packed;
        this.tool = tool;
        InitializeComponent();

        WindowSupport.SetUp(this);

        Title = recipe.Name;
        TitleText.Text = recipe.Name;
        MadeWithText.Text = ProductInfo.MadeWith(recipe.PackagedBy);
        var icon = RecipeIcons.Load(recipe);
        if (icon != null)
        {
            AppIcon.Source = icon;
            AppIcon.Visibility = Visibility.Visible;
            Icon = icon;
        }
        BuildOptions();
        foreach (var pair in arguments.ChosenFiles) chosenFiles[pair.Key] = pair.Value;
        if (recipe.Contents.Count > 0) ContentsLinkText.Visibility = Visibility.Visible;
        if (!canChange)
        {
            ShowInfo(Severity.Warning, "Preview only. Installing and uninstalling require administrator rights.",
                "Restart as administrator", RestartAsAdministrator);
        }

        PrimaryButton.Click += (_, _) => OnPrimary();
        BackButton.Click += (_, _) => OnBack();
        CancelButton.Click += (_, _) => cancel?.Cancel();
        CloseButton.Click += (_, _) => Close();
        ContentsLink.Click += (_, _) => ShowContents();
        HomeBackupButton.Click += (_, _) => ShowBackup();
        AgentLinkText.Visibility = tool == null ? Visibility.Visible : Visibility.Collapsed;
        AgentLink.Click += (_, _) => AgentWindow.Open(this, AgentTask.Install, InstallSource());
        HomeUninstallButton.Click += (_, _) => ShowUninstall();
        BrowseLocationButton.Click += (_, _) => ChooseLocation();
        BrowseBackupButton.Click += (_, _) => ChooseBackupFolder();
        ShowLogLink.Click += (_, _) => ToggleLog();
        HideLogLink.Click += (_, _) => ToggleLog();
        SizeChanged += (_, _) => UpdateLogVisibility();
        SetUpLogList();

        flushTimer.Tick += (_, _) => FlushLog();
        flushTimer.Start();
        Loaded += (_, _) =>
        {
            Show(Screen.Home);
            MeasurePayload();
        };
        Closing += (_, e) =>
        {
            if (!busy) return;
            e.Cancel = true;
            if (cancel == null)
            {
                MessageBox.Show(this, "Wait until the install or uninstall finishes. Stopping it halfway would leave it incomplete.", Title);
                return;
            }
            if (MessageBox.Show(this, "Stop the check and close?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            closeWhenDone = true;
            cancel.Cancel();
        };
    }

    void RestartAsAdministrator()
    {
        if (Elevation.StartElevated(originalArgs)) Close();
    }

    // ----- Screens and buttons -----

    /// <summary>Show one screen, with its log, its step in the step bar and its buttons.</summary>
    void Show(Screen screen)
    {
        if (screen != Screen.Contents) ContentsLinkText.Visibility = recipe.Contents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        current = screen;
        var pages = new Dictionary<Screen, FrameworkElement>
        {
            [Screen.Home] = HomePage, [Screen.Options] = OptionsPage, [Screen.Check] = CheckPage, [Screen.Review] = ReviewPage,
            [Screen.Install] = InstallPage, [Screen.Backup] = BackupPage, [Screen.Uninstall] = UninstallPage, [Screen.Contents] = ContentsPage,
        };
        foreach (var pair in pages) pair.Value.Visibility = pair.Key == screen ? Visibility.Visible : Visibility.Collapsed;
        if (screen == Screen.Home) UpdateHome();
        if (screen == Screen.Options) UpdateLocation();

        var log = logs[screen];
        LogList.ItemsSource = log.Lines;
        LogHeading.Text = log.Heading;
        RenderCounts(log);
        UpdateLogVisibility();
        UpdateStepBar();
        UpdateButtons();
    }

    /// <summary>What the main button does on each screen.</summary>
    void OnPrimary()
    {
        switch (current)
        {
            case Screen.Home: Show(Screen.Options); break;
            case Screen.Options:
                if (checkValid) Show(Screen.Review);
                else StartCheck();
                break;
            case Screen.Check:
                if (checkValid) Show(Screen.Review);
                else StartCheck();
                break;
            case Screen.Review: StartInstall(); break;
            case Screen.Backup: StartBackup(); break;
            case Screen.Uninstall: StartUninstall(); break;
        }
    }

    void OnBack()
    {
        switch (current)
        {
            case Screen.Options: Show(Screen.Home); break;
            case Screen.Check: Show(Screen.Options); break;
            case Screen.Review: Show(Screen.Options); break;
            case Screen.Install: Show(installDone ? Screen.Home : Screen.Review); break;
            case Screen.Contents: Show(beforeContents); break;
            default: Show(Screen.Home); break;
        }
    }

    void UpdateButtons()
    {
        BackButton.Visibility = current == Screen.Home ? Visibility.Collapsed : Visibility.Visible;
        BackButton.IsEnabled = !busy;
        CancelButton.Visibility = busy && cancel != null ? Visibility.Visible : Visibility.Collapsed;

        string? label = current switch
        {
            Screen.Home => tool == null ? "Install" : null,
            Screen.Options => "Next",
            Screen.Check => busy ? null : checkValid ? "Next" : "Try again",
            Screen.Review => "Install",
            Screen.Backup => "Back up",
            Screen.Uninstall => uninstallPlanned && !uninstallDone && uninstallUndo > 0 ? "Uninstall" : null,
            _ => null,
        };
        PrimaryButton.Visibility = label == null ? Visibility.Collapsed : Visibility.Visible;
        PrimaryButton.Content = label;
        PrimaryButton.IsEnabled = !busy && current switch
        {
            Screen.Review => canChange && checkValid && checkResults.Any(r => r.Changes.Count > 0) && downloads.All(d => d.IsReady),
            Screen.Uninstall => canChange,
            Screen.Backup => backupDestination.Length > 0,
            Screen.Options => OptionsProblemText() == null,
            _ => true,
        };

        HomeBackupButton.IsEnabled = !busy;
        HomeUninstallButton.IsEnabled = !busy;
        BrowseLocationButton.IsEnabled = !busy;
        BrowseBackupButton.IsEnabled = !busy;
        foreach (var box in optionBoxes) box.IsEnabled = !busy;
    }

    /// <summary>The steps of an install. The person can click a step that already ran.</summary>
    void UpdateStepBar()
    {
        var inInstall = current is Screen.Options or Screen.Check or Screen.Review or Screen.Install;
        StepBar.Visibility = inInstall ? Visibility.Visible : Visibility.Collapsed;
        if (!inInstall) return;
        StepBar.Children.Clear();
        var steps = new (string Label, Screen Screen, bool Reached)[]
        {
            ("Options", Screen.Options, true),
            ("Check", Screen.Check, logs[Screen.Check].Lines.Count > 0),
            ("Review", Screen.Review, checkValid),
            ("Install", Screen.Install, installDone || installFailed || logs[Screen.Install].Lines.Count > 0),
        };
        foreach (var (label, screen, reached) in steps)
        {
            if (StepBar.Children.Count > 0)
                StepBar.Children.Add(new TextBlock { Text = "›", Margin = new Thickness(10, 0, 10, 0), Foreground = Brush("#8A8A8A") });
            if (screen == current)
            {
                StepBar.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Accent") });
            }
            else if (reached)
            {
                var link = new Hyperlink(new Run(label)) { Foreground = Brush("#1A1A1A"), TextDecorations = null };
                link.Click += (_, _) => Show(screen);
                StepBar.Children.Add(new TextBlock(link));
            }
            else
            {
                StepBar.Children.Add(new TextBlock { Text = label, Foreground = Brush("#A0A0A0") });
            }
        }
    }

    // ----- Home -----

    void UpdateHome()
    {
        var location = Runner.InstallLocation(recipe, arguments.Variables);
        UpdateFolders();
        var installed = Runner.OpenRecord(recipe, arguments.Variables).Changes.Count > 0;
        InstalledCard.Visibility = installed || tool != null ? Visibility.Visible : Visibility.Collapsed;
        InstalledText.Text = location;
        HomeBackupButton.Visibility = recipe.SaveLocations.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeUninstallButton.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        HomeText.Text = tool != null
            ? "Use this maintenance tool to back up the saves and settings of this install, or to uninstall."
            : installed
                ? "Install again to choose other components or to repair the install. Nothing changes on this PC until you press Install at the end of the review."
                : "There are four steps: choose the location and the components, check the files, review what would change, and install. Nothing changes on this PC until you press Install at the end of the review.";
        StatusText.Text = installed ? "Installed" : tool != null ? "Not installed" : "";
    }

    // ----- Options -----

    /// <summary>
    /// Show the options: first each group under its label, with radio buttons
    /// when the person must tick exactly one, then the options outside groups.
    /// </summary>
    void BuildOptions()
    {
        if (recipe.Options.Count == 0)
        {
            ComponentsSection.Visibility = Visibility.Collapsed;
            return;
        }
        var defaults = OptionRules.Complete(
            arguments.Options.Count > 0 ? arguments.Options : recipe.Options.Where(o => o.Default).Select(o => o.Id),
            recipe.Options);
        RecipeOption OptionById(string id) => recipe.Options.First(o => o.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        foreach (var group in recipe.OptionGroups)
        {
            var rule = group.Choose == GroupRule.ExactlyOne ? "choose one" : "choose at least one";
            OptionsPanel.Children.Add(new TextBlock { Text = $"{group.Label} ({rule})", FontSize = 13, Foreground = (Brush)FindResource("Subtle"), Margin = new Thickness(0, 4, 0, 8) });
            foreach (var id in group.Options)
            {
                ToggleButton box = group.Choose == GroupRule.ExactlyOne ? new RadioButton { GroupName = group.Label } : new CheckBox();
                AddOptionBox(box, OptionById(id), defaults, indent: 12);
            }
            var problem = new TextBlock { FontSize = 13, Foreground = Brush("#C42B1C"), Margin = new Thickness(12, -4, 0, 10), Visibility = Visibility.Collapsed };
            groupProblems[group] = problem;
            OptionsPanel.Children.Add(problem);
        }
        var grouped = recipe.OptionGroups.SelectMany(g => g.Options).ToList();
        var others = recipe.Options.Where(o => !grouped.Contains(o.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        if (others.Count > 0 && recipe.OptionGroups.Count > 0)
            OptionsPanel.Children.Add(new TextBlock { Text = "Other components", FontSize = 13, Foreground = (Brush)FindResource("Subtle"), Margin = new Thickness(0, 8, 0, 8) });
        foreach (var option in others) AddOptionBox(new CheckBox(), option, defaults, indent: recipe.OptionGroups.Count > 0 ? 12 : 0);
        UpdateOptionsProblem();
    }

    void AddOptionBox(ToggleButton box, RecipeOption option, IReadOnlyCollection<string> defaults, double indent)
    {
        box.Content = option.Label;
        box.Tag = option.Id;
        box.IsChecked = defaults.Contains(option.Id, StringComparer.OrdinalIgnoreCase);
        box.Margin = new Thickness(indent, 0, 0, 10);
        box.Checked += (_, _) => OnOptionChanged(box);
        box.Unchecked += (_, _) => OnOptionChanged(box);
        optionBoxes.Add(box);
        OptionsPanel.Children.Add(box);
    }

    /// <summary>What the person must change in the options before the check, or null.</summary>
    string? OptionsProblemText() => OptionRules.Broken(recipe.OptionGroups, recipe.Options, SelectedOptions());

    /// <summary>Show, under each group that the ticked options break, what the person must change.</summary>
    void UpdateOptionsProblem()
    {
        var selected = SelectedOptions();
        foreach (var pair in groupProblems)
        {
            var broken = OptionRules.Broken(new[] { pair.Key }, recipe.Options, selected) != null;
            pair.Value.Text = !broken ? "" : pair.Key.Choose == GroupRule.ExactlyOne ? "Choose one of these." : "Choose at least one of these.";
            pair.Value.Visibility = broken ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    List<string> SelectedOptions() =>
        OptionRules.Complete(optionBoxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag), recipe.Options);

    /// <summary>
    /// Ticking an option ticks what it requires. Unticking an option unticks
    /// every option that requires it. A change only marks the earlier check as
    /// out of date. Nothing runs until the person presses Next.
    /// </summary>
    void OnOptionChanged(ToggleButton changed)
    {
        if (updatingOptions) return;
        updatingOptions = true;
        var id = (string)changed.Tag;
        var isChecked = changed.IsChecked == true;
        foreach (var other in optionBoxes)
        {
            var otherId = (string)other.Tag;
            if (isChecked && OptionRules.WithRequirements(new[] { id }, recipe.Options).Contains(otherId, StringComparer.OrdinalIgnoreCase))
                other.IsChecked = true;
            if (!isChecked && OptionRules.WithRequirements(new[] { otherId }, recipe.Options).Skip(1).Contains(id, StringComparer.OrdinalIgnoreCase))
                other.IsChecked = false;
        }
        updatingOptions = false;
        UpdateFolders();
        UpdateOptionsProblem();
        InvalidateCheck();
    }

    void InvalidateCheck()
    {
        checkValid = false;
        UpdateStepBar();
        UpdateButtons();
    }

    /// <summary>The install location is the recipe's variable Root, when it has one.</summary>
    bool HasLocation => recipe.Variables.ContainsKey("Root") || arguments.Variables.ContainsKey("Root");

    void UpdateLocation()
    {
        LocationSection.Visibility = HasLocation ? Visibility.Visible : Visibility.Collapsed;
        var location = Runner.InstallLocation(recipe, arguments.Variables);
        LocationPath.Text = location;
        UpdateFolders();
        UpdateSpace();
    }

    /// <summary>
    /// Show the folders that the install writes into, below the header and
    /// under the location, because the location is often only their parent
    /// folder, for example C:\Games.
    /// </summary>
    void UpdateFolders()
    {
        var location = Runner.InstallLocation(recipe, arguments.Variables);
        var folders = Runner.InstallFolders(recipe, arguments.Variables, SelectedOptions());
        FoldersPanel.Children.Clear();
        foreach (var folder in folders)
            FoldersPanel.Children.Add(new TextBlock { Text = folder, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        FoldersHeading.Visibility = folders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LocationText.Text = folders.Count == 0 ? location
            : $"In {location}: " + string.Join(", ", folders.Select(folder => folder.Substring(location.TrimEnd('\\').Length + 1)));
    }

    void ChooseLocation()
    {
        var chosen = FolderPicker.Choose(this, "Choose where to install", Runner.InstallLocation(recipe, arguments.Variables));
        if (chosen == null) return;
        arguments.Variables["Root"] = chosen;
        UpdateLocation();
        InvalidateCheck();
    }

    /// <summary>Read the size of the payload in the background, from the setup archive or the payload folder.</summary>
    void MeasurePayload()
    {
        Task.Run(() =>
        {
            if (packed != null) return packed.PayloadBytes();
            if (!Directory.Exists(payload)) return (long?)null;
            return PathSafety.FilesWithoutFollowingLinks(payload).Sum(f => new FileInfo(f).Length);
        }).ContinueWith(task =>
        {
            payloadBytes = task.Exception == null ? task.Result : null;
            UpdateSpace();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void UpdateSpace()
    {
        var location = Runner.InstallLocation(recipe, arguments.Variables);
        string free;
        long freeBytes = -1;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(location))!);
            freeBytes = drive.AvailableFreeSpace;
            free = $"{Gb(freeBytes)} free on {drive.Name.TrimEnd('\\')}";
        }
        catch (Exception error) when (error is ArgumentException or IOException)
        {
            free = "free space unknown";
        }
        var needs = payloadBytes == null ? "Measuring the size" : $"About {Gb(payloadBytes.Value)} needed";
        SpaceText.Text = $"{needs} · {free}";
        SpaceText.Foreground = payloadBytes != null && freeBytes >= 0 && payloadBytes > freeBytes
            ? CountBrushes[LogLevel.Error] : (Brush)FindResource("Subtle");
        if (packed != null && !NativeFiles.OnSameVolume(location, InstallRecord.StateDirectory))
            SpaceText.Text += $". From a setup file, you can only install on drive {Path.GetPathRoot(InstallRecord.StateDirectory)!.TrimEnd('\\')} for now.";
    }

    /// <summary>What an AI agent should install: this setup file, or the recipe and its payload folder.</summary>
    string InstallSource() => packed != null
        ? AgentWindow.SetupFileSource(ThisProgram.FilePath())
        : AgentWindow.RecipeSource(recipe.FilePath, payload, ThisProgram.FilePath());

    static string Gb(long bytes) => bytes >= 1073741824 ? $"{bytes / 1073741824.0:N1} GB" : $"{Math.Max(1, bytes / 1048576):N0} MB";

    /// <summary>
    /// Make a log line easier to read in the review: paths inside the install
    /// location become relative to it, and paths in the payload become "the
    /// payload" or "the setup".
    /// </summary>
    string Readable(string line)
    {
        var location = Runner.InstallLocation(recipe, arguments.Variables).TrimEnd('\\');
        line = packed != null
            ? ReplaceIgnoringCase(line, packed.PayloadDirectory + "\\", "the setup, folder ")
            : ReplaceIgnoringCase(line, payload.TrimEnd('\\') + "\\", "the payload, folder ");
        if (location.Length > 3) line = ReplaceIgnoringCase(line, location + "\\", "");
        return line;
    }

    static string ReplaceIgnoringCase(string text, string find, string replacement) =>
        Regex.Replace(text, Regex.Escape(find), replacement.Replace("$", "$$"), RegexOptions.IgnoreCase);

    // ----- Check -----

    /// <summary>Unpack and check the files, when this is a setup file, then plan the install against this PC.</summary>
    void StartCheck()
    {
        checkValid = false;
        checkParts.Clear();
        partRows.Clear();
        PartRows.Children.Clear();
        var unpack = packed != null && !packed.PayloadReady;
        if (unpack)
            checkParts.Add(new CheckPart("Unpack the files and check them against their checksums",
                "Unpacking the files and checking them against their checksums", "Unpacked the files and checked them against their checksums"));
        checkParts.Add(new CheckPart("Compare the recipe with what is on this PC",
            "Comparing the recipe with what is on this PC", "Compared the recipe with what is on this PC"));
        CheckText.Text = "Nothing on this PC changes in this step.";
        Show(Screen.Check);

        var options = SelectedOptions();
        var chosen = new Dictionary<string, string>(chosenFiles, StringComparer.OrdinalIgnoreCase);
        RunTask(Screen.Check, "Check log", cancellable: unpack, determinate: unpack, (log, token) =>
        {
            var part = 0;
            if (unpack)
            {
                runningPart = part;
                packed!.ExtractPayload(log, ReportProgress, token);
                part++;
            }
            runningPart = part;
            progressTotal = 0;
            lock (collecting) collecting.Clear();
            Runner.Install(recipe, payload, arguments.Variables, options, dryRun: true, log, chosenFiles: chosen);
            token.ThrowIfCancellationRequested();
            var found = Runner.Downloads(recipe, payload, arguments.Variables, options, chosen);
            runningPart = part + 1;
            return found;
        }, (ok, message, result) =>
        {
            RenderParts(ok ? null : message);
            if (!ok)
            {
                StatusText.Text = message == "Cancelled" ? "Check cancelled" : "Check failed";
                if (message != "Cancelled") ShowInfo(Severity.Error, message!);
                return;
            }
            downloads = (List<DownloadInfo>)result!;
            lock (collecting) checkResults = collecting.ToList();
            checkValid = true;
            var log = logs[Screen.Check];
            var changed = checkResults.Count(r => r.Changes.Count > 0);
            AddCount(log, changed, changed == 1 ? "step to change" : "steps to change", LogLevel.Change);
            AddCount(log, checkResults.Count(r => r.Changes.Count == 0 && !r.Skipped), "unchanged", LogLevel.Skip);
            AddCount(log, warningLines, warningLines == 1 ? "warning" : "warnings", LogLevel.Warning);
            BuildReview();
            Show(Screen.Review);
        });
    }

    /// <summary>Show each part of the check with its state. Called by the timer while the check runs.</summary>
    void RenderParts(string? failure = null)
    {
        if (partRows.Count != checkParts.Count) BuildPartRows();
        for (var i = 0; i < checkParts.Count; i++)
        {
            var state = failure != null && i == runningPart ? PartState.Failed
                : i < runningPart ? PartState.Done
                : i == runningPart && busy ? PartState.Running
                : runningPart >= checkParts.Count ? PartState.Done
                : PartState.Waiting;
            var row = partRows[i];
            if (row.Shown != state)
            {
                var (glyph, color) = state switch
                {
                    PartState.Done => ("\uE73E", CountBrushes[LogLevel.Change]),
                    PartState.Failed => ("\uE711", CountBrushes[LogLevel.Error]),
                    PartState.Running => ("\uE895", (Brush)FindResource("Accent")),
                    _ => ("\uE91F", Brush("#A0A0A0")),
                };
                row.Icon.Text = glyph;
                row.Icon.Foreground = color;
                row.Label.Text = checkParts[i].LabelFor(state);
                row.Label.Foreground = state == PartState.Waiting ? Brush("#8A8A8A") : Brush("#1A1A1A");
                row.Turn.BeginAnimation(RotateTransform.AngleProperty, state == PartState.Running
                    ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.5)) { RepeatBehavior = RepeatBehavior.Forever }
                    : null);
                row.Shown = state;
            }
            row.Detail.Text = state == PartState.Running ? RunningDetail() : "";
            row.Detail.Visibility = row.Detail.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>What the running part is doing: the step of the recipe, when there are steps, and how far it is.</summary>
    string RunningDetail()
    {
        var percent = progressTotal > 0 ? $"{progressDone * 100 / progressTotal}%" : "";
        var step = currentStepLabel;
        return step.Length > 0 && percent.Length > 0 ? $"{step} · {percent}" : step + percent;
    }

    void BuildPartRows()
    {
        PartRows.Children.Clear();
        partRows.Clear();
        foreach (var part in checkParts)
        {
            var row = new PartRow { Turn = new RotateTransform() };
            row.Icon = new TextBlock
            {
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 16,
                Width = 16, Height = 16, TextAlignment = TextAlignment.Center, LineHeight = 16,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = row.Turn,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0),
            };
            row.Label = new TextBlock { Text = part.Waiting, TextWrapping = TextWrapping.Wrap };
            row.Detail = new TextBlock
            {
                FontSize = 13, Foreground = (Brush)FindResource("Subtle"), Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed,
            };
            var text = new StackPanel();
            text.Children.Add(row.Label);
            text.Children.Add(row.Detail);
            var line = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            line.Children.Add(row.Icon);
            line.Children.Add(text);
            PartRows.Children.Add(line);
            partRows.Add(row);
        }
    }

    // ----- Review -----

    /// <summary>Show what the install would change, what is already in place, warnings, downloads and the notes.</summary>
    void BuildReview()
    {
        ReviewPanel.Children.Clear();
        var changing = checkResults.Where(r => r.Changes.Count > 0).ToList();
        var inPlace = checkResults.Where(r => r.Changes.Count == 0 && !r.Skipped).ToList();
        var skipped = checkResults.Where(r => r.Skipped).ToList();
        var warnings = checkResults.SelectMany(r => r.Warnings).ToList();

        if (changing.Count == 0)
        {
            ReviewPanel.Children.Add(Card(Text("Everything is already in place. There is nothing to install.", bold: true)));
        }
        else
        {
            ReviewPanel.Children.Add(Heading("Will be added or changed"));
            foreach (var step in changing)
            {
                var details = new StackPanel();
                details.Children.Add(Text(step.Label, bold: true));
                foreach (var line in step.Changes.Take(3)) details.Children.Add(Text(Readable(line), subtle: true, small: true));
                if (step.Changes.Count > 3) details.Children.Add(Text($"and {step.Changes.Count - 3} more", subtle: true, small: true));
                ReviewPanel.Children.Add(Card(details));
            }
        }

        if (warnings.Count > 0)
        {
            ReviewPanel.Children.Add(Heading("Warnings", top: 16));
            var list = new StackPanel();
            foreach (var warning in warnings) list.Children.Add(new TextBlock { Text = warning, Foreground = CountBrushes[LogLevel.Warning], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
            ReviewPanel.Children.Add(Card(list));
        }

        if (downloads.Any(d => d.State != DownloadState.Ready))
        {
            ReviewPanel.Children.Add(Heading("Downloads", top: 16));
            var rows = new StackPanel();
            BuildDownloadRows(rows);
            ReviewPanel.Children.Add(rows);
        }

        if (inPlace.Count > 0) ReviewPanel.Children.Add(Expandable($"Already in place: {inPlace.Count} of {checkResults.Count} steps", inPlace.Select(r => r.Label)));
        if (skipped.Count > 0) ReviewPanel.Children.Add(Expandable($"Left out, because their component is off: {skipped.Count}", skipped.Select(r => r.Label)));

        if (recipe.Notes.Count > 0)
        {
            ReviewPanel.Children.Add(Heading("To do by hand after the install", top: 16));
            var notes = new StackPanel();
            foreach (var note in recipe.Notes) notes.Children.Add(new TextBlock { Text = "• " + note, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
            ReviewPanel.Children.Add(Card(notes));
        }

        var missing = downloads.Count(d => !d.IsReady);
        StatusText.Text = !canChange ? "Preview only"
            : changing.Count == 0 ? "Nothing to install"
            : missing > 0 ? (missing == 1 ? "Choose 1 file" : $"Choose {missing} files")
            : "Ready to install";
    }

    // ----- Install -----

    void StartInstall()
    {
        installFailed = false;
        InstallPanel.Children.Clear();
        InstallPanel.Children.Add(Text("Installing. Keep this window open until it finishes.", bold: true));
        var stepText = Text("", subtle: true);
        stepText.Name = "InstallStep";
        InstallPanel.Children.Add(stepText);
        Show(Screen.Install);

        var options = SelectedOptions();
        var chosen = new Dictionary<string, string>(chosenFiles, StringComparer.OrdinalIgnoreCase);
        var logPath = Runner.NewLogPath(recipe, "install");
        RunTask(Screen.Install, "Install log", cancellable: false, determinate: true, (log, _) =>
        {
            Runner.Install(recipe, payload, arguments.Variables, options, dryRun: false, log, ReportProgress, chosen);
            log.Info("");
            log.Info($"Log: {logPath}");
            return null;
        }, (ok, message, _) =>
        {
            InstallPanel.Children.Clear();
            checkValid = false;
            if (ok)
            {
                installDone = true;
                StatusText.Text = "Installed";
                InstallPanel.Children.Add(Card(Text("Installed", bold: true)));
                if (recipe.Notes.Count > 0)
                {
                    InstallPanel.Children.Add(Heading("Still to do by hand", top: 8));
                    var notes = new StackPanel();
                    foreach (var note in recipe.Notes) notes.Children.Add(new TextBlock { Text = "• " + note, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
                    InstallPanel.Children.Add(Card(notes));
                }
                InstallPanel.Children.Add(Link("Open the install location", () => OpenFolder(Runner.InstallLocation(recipe, arguments.Variables))));
            }
            else
            {
                installFailed = true;
                StatusText.Text = "Install stopped";
                InstallPanel.Children.Add(Card(Text(message ?? "The install stopped.", bold: true)));
                InstallPanel.Children.Add(Text("The steps before this one are complete, and nothing after it changed. See the log for the details.", subtle: true));
                logs[Screen.Install].Shown = true;
                UpdateLogVisibility();
            }
            UpdateStepBar();
        }, logPath);
    }

    // ----- Backup -----

    void ShowBackup()
    {
        SaveRows.Children.Clear();
        using var quiet = new Log(null, (_, _) => { });
        var context = new InstallContext(recipe, "", arguments.VariablesWithFound(), Array.Empty<string>(), dryRun: true, quiet);
        foreach (var location in recipe.SaveLocations)
        {
            string path;
            try { path = context.ExpandPath(location.Path); }
            catch (RecipeException) { path = location.Path; }
            var details = new StackPanel();
            details.Children.Add(Text(location.Label, bold: true));
            details.Children.Add(Text(path + (location.Include.Count == 0 ? "" : "  ·  " + string.Join(", ", location.Include)), subtle: true, small: true));
            SaveRows.Children.Add(Card(details));
        }
        if (backupDestination.Length == 0)
            backupDestination = SaveBackup.DefaultFolder(recipe, arguments.VariablesWithFound()) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        BackupPath.Text = backupDestination;
        BackupResult.Children.Clear();
        StatusText.Text = "";
        Show(Screen.Backup);
    }

    void ChooseBackupFolder()
    {
        var chosen = FolderPicker.Choose(this, "Choose where to put the save backup", backupDestination);
        if (chosen == null) return;
        backupDestination = chosen;
        BackupPath.Text = chosen;
        UpdateButtons();
    }

    void StartBackup()
    {
        var variables = arguments.VariablesWithFound();
        var destination = backupDestination;
        BackupResult.Children.Clear();
        RunTask(Screen.Backup, "Backup log", cancellable: false, determinate: false,
            (log, _) => SaveBackup.Run(recipe, variables, destination, log), (ok, message, result) =>
            {
                if (!ok)
                {
                    StatusText.Text = "Backup failed";
                    ShowInfo(Severity.Error, message!);
                    return;
                }
                var folder = (string)result!;
                StatusText.Text = "Saves backed up";
                var details = new StackPanel();
                details.Children.Add(Text("Saves backed up", bold: true));
                details.Children.Add(Text(folder, subtle: true, small: true));
                details.Children.Add(Link("Open the backup folder", () => OpenFolder(folder)));
                BackupResult.Children.Add(Card(details));
            });
    }

    // ----- Uninstall -----

    /// <summary>Show what the uninstall would undo. Nothing changes until the person presses Uninstall.</summary>
    void ShowUninstall()
    {
        uninstallPlanned = false;
        uninstallDone = false;
        UninstallPanel.Children.Clear();
        UninstallPanel.Children.Add(Text("Checking which changes can be undone. Nothing is removed yet.", bold: true));
        Show(Screen.Uninstall);
        RunTask(Screen.Uninstall, "Uninstall log", cancellable: false, determinate: false, (log, _) =>
        {
            log.Info("Plan:");
            Runner.Uninstall(recipe, arguments.Variables, dryRun: true, log, found: arguments.FoundVariables);
            return null;
        }, (ok, message, _) =>
        {
            UninstallPanel.Children.Clear();
            if (!ok)
            {
                StatusText.Text = "Check failed";
                ShowInfo(Severity.Error, message!);
                return;
            }
            uninstallPlanned = true;
            uninstallUndo = changeLines;
            uninstallKeep = warningLines;
            var details = new StackPanel();
            details.Children.Add(Text(uninstallUndo == 0 ? "There is nothing to uninstall." : $"{uninstallUndo:N0} changes from the install will be undone.", bold: true));
            if (uninstallKeep > 0)
                details.Children.Add(Text($"{uninstallKeep:N0} changes were modified after the install. We leave them in place, or move them to the backups, and list them in the log.", subtle: true));
            UninstallPanel.Children.Add(Card(details));
            StatusText.Text = uninstallUndo == 0 ? "Nothing to uninstall" : "Ready to uninstall";
        });
    }

    void StartUninstall()
    {
        var logPath = Runner.NewLogPath(recipe, "uninstall");
        RunTask(Screen.Uninstall, "Uninstall log", cancellable: false, determinate: true, (log, _) =>
        {
            log.Info("");
            log.Info("Uninstall:");
            Runner.Uninstall(recipe, arguments.Variables, dryRun: false, log, ReportProgress, arguments.FoundVariables);
            log.Info("");
            log.Info($"Log: {logPath}");
            return null;
        }, (ok, message, _) =>
        {
            uninstallDone = true;
            UninstallPanel.Children.Clear();
            if (!ok)
            {
                StatusText.Text = "Uninstall stopped";
                ShowInfo(Severity.Error, message!);
                logs[Screen.Uninstall].Shown = true;
                UpdateLogVisibility();
                return;
            }
            var details = new StackPanel();
            details.Children.Add(Text("Uninstalled", bold: true));
            if (warningLines > 0) details.Children.Add(Text($"{warningLines:N0} changes were kept, because they were modified after the install. They are listed in the log.", subtle: true));
            UninstallPanel.Children.Add(Card(details));
            StatusText.Text = "Uninstalled";
        }, logPath, clear: false);
    }

    // ----- What's included -----

    void ShowContents()
    {
        if (current != Screen.Contents) beforeContents = current;
        ContentsLinkText.Visibility = Visibility.Collapsed;
        var selected = SelectedOptions();
        ContentRows.Children.Clear();
        foreach (var content in recipe.Contents.Where(c => c.When == null || selected.Contains(c.When, StringComparer.OrdinalIgnoreCase)))
        {
            var details = new StackPanel();
            details.Children.Add(new TextBlock { Text = content.Heading, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (content.Description != null) details.Children.Add(Text(content.Description, small: true));
            foreach (var (label, value) in content.Facts().Where(f => f.Label is not ("Version" or "Author")))
            {
                if (label is "Page" or "Download") details.Children.Add(Link($"{label}: {value}", () => OpenAddress(value)));
                else details.Children.Add(Text($"{label}: {value}", small: true));
            }
            if (content.Usage.Count > 0)
            {
                details.Children.Add(Text("How to use:", small: true));
                foreach (var line in content.Usage) details.Children.Add(Text("• " + line, small: true));
            }
            if (content.Changes.Count > 0)
            {
                details.Children.Add(Text("Our changes:", small: true));
                foreach (var change in content.Changes) details.Children.Add(Text("• " + change, small: true));
            }
            ContentRows.Children.Add(Card(details));
        }
        Show(Screen.Contents);
    }

    // ----- Downloads -----

    /// <summary>One card per download: its name, how it stands, its download page, and the buttons to choose a file.</summary>
    void BuildDownloadRows(Panel target)
    {
        foreach (var download in downloads.Where(d => d.State != DownloadState.Ready))
        {
            var (text, level) = download.State switch
            {
                DownloadState.Automatic => ("Downloads automatically during the install", LogLevel.Skip),
                DownloadState.Found => ($"{download.ChosenFile} · SHA-256 matches", LogLevel.Change),
                DownloadState.Missing => ("Download it yourself, then choose the file", LogLevel.Warning),
                _ => (File.Exists(download.ChosenFile)
                    ? $"{download.ChosenFile} is a different file. Choose the one from the download page."
                    : $"{download.ChosenFile} no longer exists", LogLevel.Error),
            };

            var details = new StackPanel();
            details.Children.Add(Text(download.Title ?? download.FileName, bold: true));
            if (download.Title != null) details.Children.Add(Text(download.FileName, subtle: true, small: true));
            details.Children.Add(new TextBlock { Text = text, Foreground = CountBrushes[level], FontSize = 13, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = text });
            if (download.Address != null)
            {
                var address = download.Address;
                details.Children.Add(Link(download.Page != null ? "Open the download page" : "Open the download address", () => OpenAddress(address)));
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (download.ChosenFile != null && !download.ManualOnly && download.Url != null)
                buttons.Children.Add(RowButton("Download automatically", () =>
                {
                    chosenFiles.Remove(download.FileName);
                    RecheckDownloads();
                }));
            buttons.Children.Add(RowButton("Choose file", () => ChooseFile(download)));

            var row = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            row.Children.Add(details);
            target.Children.Add(Card(row));
        }
    }

    Button RowButton(string label, Action action)
    {
        var button = new Button { Content = label, Style = (Style)FindResource("BaseButton"), IsEnabled = !busy };
        button.Click += (_, _) => action();
        return button;
    }

    void ChooseFile(DownloadInfo download)
    {
        var extension = Path.GetExtension(download.FileName);
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"Choose {download.FileName}",
            Filter = extension.Length > 0 ? $"{extension} files|*{extension}|All files|*.*" : "All files|*.*",
            FileName = download.FileName,
        };
        if (dialog.ShowDialog(this) != true) return;
        chosenFiles[download.FileName] = dialog.FileName;
        RecheckDownloads();
    }

    /// <summary>Check the downloads again on a background thread, because checking a large file takes a while.</summary>
    void RecheckDownloads()
    {
        busy = true;
        UpdateButtons();
        StatusText.Text = "Checking the file";
        var options = SelectedOptions();
        var chosen = new Dictionary<string, string>(chosenFiles, StringComparer.OrdinalIgnoreCase);
        Task.Run(() => Runner.Downloads(recipe, payload, arguments.Variables, options, chosen)).ContinueWith(task =>
        {
            busy = false;
            if (task.Exception != null) ShowInfo(Severity.Error, task.Exception.InnerException?.Message ?? task.Exception.Message);
            else downloads = task.Result;
            BuildReview();
            UpdateButtons();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ----- Running work -----

    void ReportProgress(int done, int total)
    {
        progressDone = done;
        progressTotal = total;
    }

    /// <summary>
    /// Run work on a background thread with the buttons disabled, and write
    /// its log to the screen's log. When it ends, done gets whether it
    /// worked, the error message, and what the work returned.
    /// </summary>
    void RunTask(Screen screen, string heading, bool cancellable, bool determinate, Func<Log, CancellationToken, object?> work,
        Action<bool, string?, object?> done, string? logPath = null, bool clear = true)
    {
        if (busy) return;
        busy = true;
        cancel = cancellable ? new CancellationTokenSource() : null;
        var token = cancel?.Token ?? CancellationToken.None;
        if (canChange) HideInfo();

        var log = logs[screen];
        log.Heading = heading;
        log.FilePath = logPath;
        if (clear)
        {
            log.Lines.Clear();
            log.Counts.Clear();
        }
        runLog = log;
        while (pendingLines.TryDequeue(out _)) { }
        lock (collecting) collecting.Clear();
        changeLines = warningLines = 0;
        progressDone = progressTotal = 0;
        runningPart = -1;
        currentStepLabel = "";

        StatusText.Text = screen switch
        {
            Screen.Check => "Checking",
            Screen.Install => "Installing",
            Screen.Backup => "Backing up",
            Screen.Uninstall => uninstallPlanned ? "Uninstalling" : "Checking",
            _ => "Working",
        };
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = !determinate;
        Progress.Value = 0;
        if (current == screen)
        {
            LogHeading.Text = heading;
            RenderCounts(log);
        }
        UpdateButtons();
        UpdateLogVisibility();

        Task.Run(() =>
        {
            using var writer = new Log(logPath, Collect);
            try
            {
                return (Ok: true, Message: (string?)null, Result: work(writer, token));
            }
            catch (OperationCanceledException)
            {
                writer.Warning("Cancelled.");
                return (Ok: false, Message: "Cancelled", Result: (object?)null);
            }
            catch (RecipeException error)
            {
                writer.Error(error.Message);
                return (Ok: false, Message: error.Message, Result: (object?)null);
            }
            catch (Exception error)
            {
                writer.Error(error.ToString());
                return (Ok: false, Message: "Unexpected error. See the log for the details.", Result: (object?)null);
            }
        }).ContinueWith(task =>
        {
            FlushLog();
            busy = false;
            cancel = null;
            Progress.Visibility = Visibility.Collapsed;
            done(task.Result.Ok, task.Result.Message, task.Result.Result);
            if (current == screen) RenderCounts(log);
            UpdateStepBar();
            UpdateButtons();
            UpdateLogVisibility();
            if (closeWhenDone) Close();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Receive a log line on the background thread: note which step it belongs to, count it, and queue it.</summary>
    void Collect(LogLevel level, string text)
    {
        var heading = StepHeading.Match(text);
        lock (collecting)
        {
            if (heading.Success)
            {
                var label = heading.Groups[3].Value;
                var skipped = label.Contains("(skipped, option");
                if (skipped) label = label.Substring(0, label.IndexOf(" (skipped, option", StringComparison.Ordinal));
                collecting.Add(new StepResult { Label = StepLabel(label), Skipped = skipped });
                currentStepLabel = $"Step {heading.Groups[1].Value} of {heading.Groups[2].Value}: {StepLabel(label)}";
            }
            else if (collecting.Count > 0)
            {
                if (level == LogLevel.Change) collecting[collecting.Count - 1].Changes.Add(text);
                if (level == LogLevel.Warning) collecting[collecting.Count - 1].Warnings.Add(text);
            }
        }
        if (level == LogLevel.Change) Interlocked.Increment(ref changeLines);
        if (level == LogLevel.Warning) Interlocked.Increment(ref warningLines);
        pendingLines.Enqueue((level, text));
    }

    /// <summary>Turn "Files: Main copy: its own files" into "Main copy: its own files", and keep "Files" when the step has no title.</summary>
    static string StepLabel(string label)
    {
        var colon = label.IndexOf(": ", StringComparison.Ordinal);
        return colon > 0 ? label.Substring(colon + 2) : label;
    }

    /// <summary>Add the waiting log lines to the running screen's log, and update the progress shown.</summary>
    void FlushLog()
    {
        if (busy && progressTotal > 0 && !Progress.IsIndeterminate)
        {
            Progress.Maximum = progressTotal;
            Progress.Value = Math.Min(progressDone, progressTotal);
        }
        if (busy && current == Screen.Check) RenderParts();
        if (busy && current == Screen.Install)
        {
            var step = InstallPanel.Children.OfType<TextBlock>().FirstOrDefault(t => t.Name == "InstallStep");
            if (step != null) step.Text = currentStepLabel;
        }
        if (pendingLines.IsEmpty || runLog == null) return;
        while (pendingLines.TryDequeue(out var line)) runLog.Lines.Add(new LogLine(line.Text, LogBrushes[line.Level]));
        if (LogList.ItemsSource == runLog.Lines && runLog.Shown && LogList.SelectedItems.Count == 0)
            LogList.ScrollIntoView(runLog.Lines[runLog.Lines.Count - 1]);
        UpdateLogVisibility();
    }

    // ----- The log panel -----

    void ToggleLog()
    {
        var log = logs[current];
        log.Shown = !log.Shown;
        UpdateLogVisibility();
        if (log.Shown && log.Lines.Count > 0) LogList.ScrollIntoView(log.Lines[log.Lines.Count - 1]);
    }

    void UpdateLogVisibility()
    {
        var log = logs[current];
        var hasLog = log.Lines.Count > 0 || (busy && runLog == log);
        ShowLogText.Visibility = hasLog && !log.Shown ? Visibility.Visible : Visibility.Collapsed;
        var shown = hasLog && log.Shown;
        LogPanel.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        // With the log shown, the screen takes the height it needs, up to
        // about half of the window, and the log fills the rest.
        PagesRow.Height = shown ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        LogRow.Height = shown ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PagesArea.MaxHeight = shown ? Math.Max(160, ActualHeight * 0.45) : double.PositiveInfinity;
    }

    void AddCount(ScreenLog log, int count, string label, LogLevel level)
    {
        if (count == 0 && level != LogLevel.Change) return;
        log.Counts.Add((count, label, level));
        if (logs[current] == log) RenderCounts(log);
    }

    void RenderCounts(ScreenLog log)
    {
        Counts.Children.Clear();
        foreach (var (count, label, level) in log.Counts)
        {
            Counts.Children.Add(new TextBlock
            {
                Text = $"{count} {label}",
                Foreground = CountBrushes[level],
                FontSize = 12.5,
                Margin = new Thickness(Counts.Children.Count == 0 ? 0 : 16, 0, 0, 0),
            });
        }
    }

    /// <summary>
    /// Make the log selectable like a terminal: drag over lines to select
    /// them, Ctrl+A and Ctrl+C, a context menu, and links to copy or save the
    /// whole log.
    /// </summary>
    void SetUpLogList()
    {
        var anchor = -1;
        LogList.PreviewMouseLeftButtonDown += (_, e) =>
        {
            anchor = IndexAt(e.GetPosition(LogList));
            if (anchor >= 0 && Keyboard.Modifiers == ModifierKeys.None) LogList.CaptureMouse();
        };
        LogList.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || anchor < 0) return;
            var index = IndexAt(e.GetPosition(LogList));
            if (index < 0) return;
            var lines = (ObservableCollection<LogLine>)LogList.ItemsSource;
            LogList.SelectedItems.Clear();
            for (var i = Math.Min(anchor, index); i <= Math.Max(anchor, index); i++) LogList.SelectedItems.Add(lines[i]);
        };
        LogList.PreviewMouseLeftButtonUp += (_, _) =>
        {
            anchor = -1;
            LogList.ReleaseMouseCapture();
        };
        LogList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) CopyLines(selectedOnly: true);
        };
        CopySelectedMenu.Click += (_, _) => CopyLines(selectedOnly: true);
        SelectAllMenu.Click += (_, _) => LogList.SelectAll();
        CopyAllMenu.Click += (_, _) => CopyLines(selectedOnly: false);
        SaveLogMenu.Click += (_, _) => SaveLog();
        CopyLogLink.Click += (_, _) => CopyLines(selectedOnly: false);
        SaveLogLink.Click += (_, _) => SaveLog();
    }

    /// <summary>Return the index of the log line at a point of the list, or -1.</summary>
    int IndexAt(Point point)
    {
        var element = LogList.InputHitTest(point) as DependencyObject;
        while (element != null && element is not ListBoxItem) element = VisualTreeHelper.GetParent(element);
        return element is ListBoxItem item ? LogList.ItemContainerGenerator.IndexFromContainer(item) : -1;
    }

    void CopyLines(bool selectedOnly)
    {
        var lines = (ObservableCollection<LogLine>)LogList.ItemsSource;
        var chosen = selectedOnly ? LogList.SelectedItems.Cast<LogLine>().OrderBy(l => lines.IndexOf(l)) : lines.AsEnumerable();
        var text = string.Join(Environment.NewLine, chosen.Select(l => l.Text));
        if (text.Length > 0) Clipboard.SetText(text);
    }

    void SaveLog()
    {
        var log = logs[current];
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save the log",
            FileName = $"{Regex.Replace(recipe.Name, "[^A-Za-z0-9]+", "-").Trim('-')}_{log.Heading.Replace(' ', '-').ToLowerInvariant()}.log",
            Filter = "Log files|*.log|Text files|*.txt|All files|*.*",
        };
        if (dialog.ShowDialog(this) != true) return;
        File.WriteAllLines(dialog.FileName, log.Lines.Select(l => l.Text));
    }

    // ----- Small helpers for the screens -----

    TextBlock Text(string text, bool bold = false, bool subtle = false, bool small = false) => new()
    {
        Text = text,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = subtle ? (Brush)FindResource("Subtle") : Brush("#1A1A1A"),
        FontSize = small ? 13 : 14,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, small ? 2 : 0, 0, 2),
    };

    TextBlock Heading(string text, double top = 0) => new()
    {
        Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 8),
    };

    Border Card(UIElement child) => new() { Child = child, Style = (Style)FindResource("CardBorder") };

    TextBlock Link(string text, Action action)
    {
        var link = new Hyperlink(new Run(text)) { Foreground = (Brush)FindResource("Accent") };
        link.Click += (_, _) => action();
        return new TextBlock(link) { FontSize = 13, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    }

    /// <summary>A line with a count and Show, which shows or hides the list below it.</summary>
    StackPanel Expandable(string summary, IEnumerable<string> items)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var list = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(16, 6, 0, 0) };
        foreach (var item in items) list.Children.Add(Text(item, subtle: true, small: true));
        var run = new Run("Show");
        var link = new Hyperlink(run) { Foreground = (Brush)FindResource("Accent") };
        link.Click += (_, _) =>
        {
            list.Visibility = list.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            run.Text = list.Visibility == Visibility.Visible ? "Hide" : "Show";
        };
        var line = new TextBlock();
        line.Inlines.Add(new Run(summary + " · "));
        line.Inlines.Add(link);
        panel.Children.Add(line);
        panel.Children.Add(list);
        return panel;
    }

    static void OpenFolder(string folder) => System.Diagnostics.Process.Start("explorer.exe", $"\"{folder}\"");

    static void OpenAddress(string address) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true });

    void ShowInfo(Severity severity, string text, string? actionLabel = null, Action? action = null)
    {
        var (background, border, icon, iconBrush) = severity switch
        {
            Severity.Error => ("#FDE7E9", "#F1BBBC", "", "#C42B1C"),
            Severity.Success => ("#DFF6DD", "#B7E3B3", "", "#107C10"),
            _ => ("#FFF4CE", "#F2DE9C", "", "#9D5D00"),
        };
        InfoBar.Background = Brush(background);
        InfoBar.BorderBrush = Brush(border);
        InfoIcon.Text = icon;
        InfoIcon.Foreground = Brush(iconBrush);
        InfoText.Text = text;
        InfoAction.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        if (action != null)
        {
            InfoAction.Content = actionLabel;
            InfoAction.Click -= OnInfoAction;
            infoAction = action;
            InfoAction.Click += OnInfoAction;
        }
        InfoBar.Visibility = Visibility.Visible;
    }

    Action? infoAction;

    void OnInfoAction(object sender, RoutedEventArgs e) => infoAction?.Invoke();

    void HideInfo() => InfoBar.Visibility = Visibility.Collapsed;

    /// <summary>Colours of log lines on the dark log background, as in the console.</summary>
    static readonly Dictionary<LogLevel, Brush> LogBrushes = new()
    {
        [LogLevel.Info] = Brush("#D8D8D8"),
        [LogLevel.Change] = Brush("#16C60C"),
        [LogLevel.Skip] = Brush("#8A8A8A"),
        [LogLevel.Warning] = Brush("#F9F1A5"),
        [LogLevel.Error] = Brush("#E74856"),
        [LogLevel.Note] = Brush("#61D6D6"),
    };

    /// <summary>The same colours, darker, for counts and states on the light window background.</summary>
    static readonly Dictionary<LogLevel, Brush> CountBrushes = new()
    {
        [LogLevel.Change] = Brush("#0F7B0F"),
        [LogLevel.Skip] = Brush("#6E6E6E"),
        [LogLevel.Warning] = Brush("#9D5D00"),
        [LogLevel.Error] = Brush("#C42B1C"),
    };

    static Brush Brush(string hex)
    {
        var brush = (Brush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
