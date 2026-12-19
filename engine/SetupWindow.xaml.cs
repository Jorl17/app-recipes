using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AppRecipes;

/// <summary>
/// The setup window: components, a log with the same colours as the
/// console, and Install and Uninstall buttons.
///
/// When the window opens, and whenever the components change, we show the
/// planned changes. Nothing changes until the person clicks Install, or
/// confirms an uninstall. The progress bar only shows during a real install
/// or uninstall. The work runs on a background thread, and we add log lines
/// in batches to a virtualized list, so thousands of lines stay responsive.
/// </summary>
public partial class SetupWindow : Window
{
    /// <summary>What the log shows at the moment.</summary>
    enum Phase
    {
        Preview,
        Installing,
        UninstallPreview,
        Uninstalling,
        BackingUp,
        Unpacking,
    }

    /// <summary>The kinds of notification bar, as in Windows.</summary>
    enum Severity
    {
        Warning,
        Error,
        Success,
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

    static readonly Regex StepHeading = new(@"^\[(\d+)/(\d+)\]");

    readonly Recipe recipe;
    readonly string payload;
    readonly Arguments arguments;
    readonly string[] originalArgs;
    readonly PackedSetup? packed;
    readonly InstalledTool? tool;
    readonly bool canChange;

    readonly List<CheckBox> optionBoxes = new();
    readonly ObservableCollection<LogLine> lines = new();
    readonly ConcurrentQueue<(LogLevel Level, string Text)> pendingLines = new();
    readonly DispatcherTimer flushTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    volatile int progressDone, progressTotal;
    bool busy;
    bool updatingOptions;
    bool previewHasChanges;

    // The downloads of the selected components, and the files the person chose for them.
    readonly Dictionary<string, string> chosenFiles = new(StringComparer.OrdinalIgnoreCase);
    List<DownloadInfo> downloads = new();
    bool onDownloadsPage;
    bool onContentsPage;

    // Counted on the background thread while a run writes to the log.
    int changeLines, warningLines, errorLines, currentStep, skippedSteps;
    readonly HashSet<int> stepsWithChanges = new();

    /// <summary>Open the window. Called from Main when there are no arguments, or with --gui.</summary>
    internal static int Run(string[] args, PackedSetup? packed, InstalledTool? tool)
    {
        // Started by a double-click, Windows gave this console program a
        // console window. The setup window replaces it.
        FreeConsole();
        var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var guiArgs = args.Contains("--gui") ? args : args.Append("--gui").ToArray();

        var arguments = Arguments.Parse(args);
        if (packed != null) arguments.UsePackedSetup(packed);
        if (tool != null) arguments.UseInstalledTool(tool);
        var (recipe, _) = Program.LoadRecipe(arguments);

        // Ask for administrator rights once, when the window opens, so that an
        // install never stops halfway at a prompt.
        var canChange = true;
        if (Runner.NeedsAdministrator(recipe, Runner.OpenRecord(recipe, arguments.Variables)) && !Elevation.IsAdministrator())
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
        this.packed = packed;
        this.tool = tool;
        this.recipe = recipe;
        this.payload = payload;
        this.arguments = arguments;
        this.originalArgs = originalArgs;
        this.canChange = canChange;
        InitializeComponent();

        if (OnRightmostMonitor) ShowActivated = false;
        SourceInitialized += (_, _) => PlaceOnMonitorUnderCursor();

        Title = recipe.Name;
        TitleText.Text = recipe.Name;
        LocationText.Text = Runner.InstallLocation(recipe, arguments.Variables);
        BuildOptions();
        foreach (var pair in arguments.ChosenFiles) chosenFiles[pair.Key] = pair.Value;
        if (!canChange)
        {
            ShowInfo(Severity.Warning, "Preview only. Installing requires administrator rights.",
                "Restart as administrator", RestartAsAdministrator);
        }

        LogList.ItemsSource = lines;
        LogList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) CopySelectedLines();
        };
        InstallButton.Click += (_, _) =>
        {
            if (!onDownloadsPage && NeedsDownloadsPage()) ShowDownloadsPage();
            else Install();
        };
        BackButton.Click += (_, _) => ShowMainPage(preview: onDownloadsPage);
        if (recipe.Contents.Count > 0) ContentsLinkText.Visibility = Visibility.Visible;
        ContentsLink.Click += (_, _) => ShowContentsPage();
        UninstallButton.Click += (_, _) => Uninstall();
        BackupButton.Click += (_, _) => BackUpSaves();
        if (recipe.SaveLocations.Count > 0) BackupButton.Visibility = Visibility.Visible;
        if (tool != null) ComponentsSection.Visibility = Visibility.Collapsed;
        CloseButton.Click += (_, _) => Close();
        flushTimer.Tick += (_, _) => FlushLog();
        flushTimer.Start();
        Loaded += (_, _) =>
        {
            // The maintenance tool has no payload, so there is no plan to show.
            if (tool != null)
            {
                LogHeading.Text = "Log";
                ShowSaveLocations();
                StatusText.Text = Runner.OpenRecord(recipe, arguments.Variables).Changes.Count > 0 ? "Installed" : "Not installed";
                UpdateControls();
            }
            else if (packed == null) ShowPreview();
            else RunInBackground(Phase.Unpacking, log => packed.ExtractPayload(log, ReportProgress), onSuccess: ShowPreview);
        };
        Closing += (_, e) =>
        {
            if (!busy) return;
            e.Cancel = true;
            MessageBox.Show(this, "Wait until the current operation finishes.", Title);
        };
    }

    void RestartAsAdministrator()
    {
        if (Elevation.StartElevated(originalArgs)) Close();
    }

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
        foreach (var option in recipe.Options)
        {
            var box = new CheckBox
            {
                Content = option.Label,
                Tag = option.Id,
                IsChecked = defaults.Contains(option.Id, StringComparer.OrdinalIgnoreCase),
                Margin = new Thickness(0, 0, 28, 6),
            };
            box.Checked += (_, _) => OnOptionChanged(box);
            box.Unchecked += (_, _) => OnOptionChanged(box);
            optionBoxes.Add(box);
            OptionsPanel.Children.Add(box);
        }
    }

    List<string> SelectedOptions() =>
        OptionRules.Complete(optionBoxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag), recipe.Options);

    /// <summary>Ticking an option ticks what it requires. Unticking an option unticks every option that requires it.</summary>
    void OnOptionChanged(CheckBox changed)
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
        ShowPreview();
    }

    void ShowPreview()
    {
        var options = SelectedOptions();
        var chosen = new Dictionary<string, string>(chosenFiles, StringComparer.OrdinalIgnoreCase);
        var found = new List<DownloadInfo>();
        RunInBackground(Phase.Preview, log =>
        {
            Runner.Install(recipe, payload, arguments.Variables, options, dryRun: true, log, chosenFiles: chosen);
            Runner.WriteNotes(recipe, log, "Notes:");
            found = Runner.Downloads(recipe, payload, arguments.Variables, options, chosen);
        }, onSuccess: () =>
        {
            downloads = found;
            previewHasChanges = stepsWithChanges.Count > 0;
            StatusText.Text = previewHasChanges ? "Ready to install" : "Already installed";
            ShowStepCounts();
        });
    }

    void Install()
    {
        if (onDownloadsPage) ShowMainPage(preview: false);
        var options = SelectedOptions();
        var chosen = new Dictionary<string, string>(chosenFiles, StringComparer.OrdinalIgnoreCase);
        var logPath = Runner.NewLogPath(recipe, "install");
        RunInBackground(Phase.Installing, log =>
        {
            Runner.Install(recipe, payload, arguments.Variables, options, dryRun: false, log, ReportProgress, chosen);
            log.Info("");
            log.Info($"Log: {logPath}");
            Runner.WriteNotes(recipe, log, "Notes:");
        }, logPath, onSuccess: () =>
        {
            previewHasChanges = false;
            StatusText.Text = "Installed";
            ShowStepCounts();
            if (recipe.Notes.Count > 0) ShowInfo(Severity.Success, "Installed. See the notes at the end of the log.");
        });
    }

    void Uninstall()
    {
        RunInBackground(Phase.UninstallPreview, log =>
        {
            Runner.Uninstall(recipe, arguments.Variables, dryRun: true, log, found: arguments.FoundVariables);
        }, onSuccess: () =>
        {
            var undoCount = changeLines;
            var keepCount = warningLines;
            StatusText.Text = undoCount == 0 ? "Nothing to uninstall" : "Ready to uninstall";
            ShowChangeCounts("to undo");
            if (undoCount == 0) return;

            var question = $"Uninstall {recipe.Name}?\n\n{undoCount} recorded changes will be undone."
                + (keepCount == 0 ? "" : $"\n{keepCount} changes that were modified after the install will be kept.");
            if (MessageBox.Show(this, question, Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                if (tool == null) ShowPreview();
                return;
            }

            var logPath = Runner.NewLogPath(recipe, "uninstall");
            RunInBackground(Phase.Uninstalling, log =>
            {
                Runner.Uninstall(recipe, arguments.Variables, dryRun: false, log, ReportProgress, arguments.FoundVariables);
                log.Info("");
                log.Info($"Log: {logPath}");
            }, logPath, onSuccess: () =>
            {
                previewHasChanges = false;
                StatusText.Text = "Uninstalled";
                ShowChangeCounts("undone");
                if (warningLines > 0)
                    ShowInfo(Severity.Warning, $"{warningLines} changes were kept because they were modified after the install. They are listed in yellow.");
            });
        });
    }

    /// <summary>Copy the saves and settings to a new backup folder. Needs no administrator rights.</summary>
    void BackUpSaves()
    {
        var variables = arguments.VariablesWithFound();
        var destination = FolderPicker.Choose(this, "Choose where to put the save backup", SaveBackup.DefaultFolder(recipe, variables));
        if (destination == null) return;
        var backup = "";
        RunInBackground(Phase.BackingUp, log =>
        {
            backup = SaveBackup.Run(recipe, variables, destination, log);
        }, onSuccess: () =>
        {
            StatusText.Text = "Saves backed up";
            ShowInfo(Severity.Success, $"Saves backed up to {backup}", "Open folder",
                () => System.Diagnostics.Process.Start("explorer.exe", $"\"{backup}\""));
        });
    }

    /// <summary>Return true when a download still has to happen, so the person can choose how to get it first.</summary>
    bool NeedsDownloadsPage() => downloads.Any(d => d.State != DownloadState.Ready);

    void ShowDownloadsPage()
    {
        onDownloadsPage = true;
        ComponentsSection.Visibility = Visibility.Collapsed;
        LogPanel.Visibility = Visibility.Collapsed;
        DownloadsPage.Visibility = Visibility.Visible;
        BuildDownloadRows();
        UpdateControls();
    }

    void ShowMainPage(bool preview = true)
    {
        if (tool != null && lines.Count == 0)
        {
            onContentsPage = false;
            ContentsPage.Visibility = Visibility.Collapsed;
            if (recipe.Contents.Count > 0) ContentsLinkText.Visibility = Visibility.Visible;
            SavesPage.Visibility = Visibility.Visible;
            UpdateControls();
            return;
        }
        onDownloadsPage = false;
        onContentsPage = false;
        DownloadsPage.Visibility = Visibility.Collapsed;
        ContentsPage.Visibility = Visibility.Collapsed;
        if (recipe.Contents.Count > 0) ContentsLinkText.Visibility = Visibility.Visible;
        LogPanel.Visibility = Visibility.Visible;
        if (recipe.Options.Count > 0) ComponentsSection.Visibility = Visibility.Visible;
        UpdateControls();
        if (preview) ShowPreview();
    }

    /// <summary>Show the folders that a save backup copies, with their paths in this install. The log replaces them when a run starts.</summary>
    void ShowSaveLocations()
    {
        LogPanel.Visibility = Visibility.Collapsed;
        SavesPage.Visibility = Visibility.Visible;
        using var quiet = new Log(null, (_, _) => { });
        var context = new InstallContext(recipe, "", arguments.VariablesWithFound(), Array.Empty<string>(), dryRun: true, quiet);
        foreach (var location in recipe.SaveLocations)
        {
            string path;
            try { path = context.ExpandPath(location.Path); }
            catch (RecipeException) { path = location.Path; }
            var details = new StackPanel();
            details.Children.Add(new TextBlock { Text = location.Label, FontWeight = FontWeights.SemiBold });
            details.Children.Add(new TextBlock
            {
                Text = path + (location.Include.Count == 0 ? "" : "  ·  " + string.Join(", ", location.Include)),
                Foreground = (Brush)FindResource("Subtle"), FontSize = 13, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            SaveRows.Children.Add(new Border
            {
                Child = details,
                Background = Brushes.White,
                BorderBrush = (Brush)FindResource("Border"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 0, 8),
            });
        }
    }

    /// <summary>Show what the install contains with the selected components, one card per part.</summary>
    void ShowContentsPage()
    {
        if (busy) return;
        SavesPage.Visibility = Visibility.Collapsed;
        onContentsPage = true;
        onDownloadsPage = false;
        ComponentsSection.Visibility = Visibility.Collapsed;
        LogPanel.Visibility = Visibility.Collapsed;
        DownloadsPage.Visibility = Visibility.Collapsed;
        ContentsLinkText.Visibility = Visibility.Collapsed;
        ContentsPage.Visibility = Visibility.Visible;

        var selected = SelectedOptions();
        ContentRows.Children.Clear();
        foreach (var content in recipe.Contents.Where(c => c.When == null || selected.Contains(c.When, StringComparer.OrdinalIgnoreCase)))
        {
            var details = new StackPanel();
            details.Children.Add(new TextBlock { Text = content.Heading, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (content.Description != null)
                details.Children.Add(new TextBlock { Text = content.Description, FontSize = 13, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
            if (content.Source != null)
            {
                var source = content.Source;
                var link = new Hyperlink(new Run(source)) { Foreground = (Brush)FindResource("Accent") };
                link.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(source) { UseShellExecute = true });
                details.Children.Add(new TextBlock(link) { FontSize = 13, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            }
            ContentRows.Children.Add(new Border
            {
                Child = details,
                Background = Brushes.White,
                BorderBrush = (Brush)FindResource("Border"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 0, 8),
            });
        }
        UpdateControls();
    }

    /// <summary>One card per download: its name, how it stands, its download page, and the buttons to choose a file.</summary>
    void BuildDownloadRows()
    {
        DownloadRows.Children.Clear();
        foreach (var download in downloads)
        {
            var (text, level) = download.State switch
            {
                DownloadState.Ready => ("Downloaded before", LogLevel.Change),
                DownloadState.Automatic => ("Downloads automatically during the install", LogLevel.Skip),
                DownloadState.Found => ($"{download.ChosenFile} · SHA-256 matches", LogLevel.Change),
                DownloadState.Missing => ("Download it yourself, then choose the file", LogLevel.Warning),
                _ => (File.Exists(download.ChosenFile)
                    ? $"{download.ChosenFile} is a different file. Choose the one from the download page."
                    : $"{download.ChosenFile} no longer exists", LogLevel.Error),
            };

            var details = new StackPanel();
            details.Children.Add(new TextBlock { Text = download.Title ?? download.FileName, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            if (download.Title != null)
                details.Children.Add(new TextBlock { Text = download.FileName, Foreground = (Brush)FindResource("Subtle"), FontSize = 13, Margin = new Thickness(0, 2, 0, 0) });
            details.Children.Add(new TextBlock
            {
                Text = text, Foreground = CountBrushes[level], FontSize = 13, Margin = new Thickness(0, 3, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = text,
            });
            if (download.State != DownloadState.Ready && download.Address != null)
            {
                var address = download.Address;
                var link = new Hyperlink(new Run(download.Page != null ? "Open the download page" : "Open the download address"))
                {
                    ToolTip = address,
                    Foreground = (Brush)FindResource("Accent"),
                };
                link.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true });
                details.Children.Add(new TextBlock(link) { FontSize = 13, Margin = new Thickness(0, 4, 0, 0) });
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (download.ChosenFile != null && !download.ManualOnly && download.Url != null)
                buttons.Children.Add(RowButton("Download automatically", () =>
                {
                    chosenFiles.Remove(download.FileName);
                    RecheckDownloads();
                }));
            if (download.State != DownloadState.Ready)
                buttons.Children.Add(RowButton("Choose file…", () => ChooseFile(download)));

            var row = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            row.Children.Add(details);
            DownloadRows.Children.Add(new Border
            {
                Child = row,
                Background = Brushes.White,
                BorderBrush = (Brush)FindResource("Border"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(16, 12, 12, 12),
                Margin = new Thickness(0, 0, 0, 8),
            });
        }

        var missing = downloads.Count(d => !d.IsReady);
        StatusText.Text = missing == 0 ? "Ready to install" : missing == 1 ? "Choose 1 file" : $"Choose {missing} files";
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
        UpdateControls();
        StatusText.Text = "Checking…";
        var options = SelectedOptions();
        var chosen = new Dictionary<string, string>(chosenFiles, StringComparer.OrdinalIgnoreCase);
        Task.Run(() => Runner.Downloads(recipe, payload, arguments.Variables, options, chosen)).ContinueWith(task =>
        {
            busy = false;
            if (task.Exception != null) ShowInfo(Severity.Error, task.Exception.InnerException?.Message ?? task.Exception.Message);
            else downloads = task.Result;
            BuildDownloadRows();
            UpdateControls();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void ReportProgress(int done, int total)
    {
        progressDone = done;
        progressTotal = total;
    }

    /// <summary>Run work on a background thread with the controls disabled, and show its log.</summary>
    void RunInBackground(Phase phase, Action<Log> work, string? logPath = null, Action? onSuccess = null)
    {
        if (busy) return;
        busy = true;
        UpdateControls();
        if (canChange) HideInfo();
        SavesPage.Visibility = Visibility.Collapsed;
        LogPanel.Visibility = Visibility.Visible;

        while (pendingLines.TryDequeue(out _)) { }
        lines.Clear();
        Counts.Children.Clear();
        changeLines = warningLines = errorLines = currentStep = skippedSteps = 0;
        stepsWithChanges.Clear();
        progressDone = 0;
        progressTotal = 0;

        var real = phase is Phase.Installing or Phase.Uninstalling or Phase.Unpacking;
        LogHeading.Text = phase switch
        {
            Phase.Preview => "Planned changes",
            Phase.Installing => "Installation log",
            Phase.UninstallPreview => "Planned uninstall",
            Phase.BackingUp => "Save backup",
            Phase.Unpacking => "Unpacking",
            _ => "Uninstall log",
        };
        StatusText.Text = phase switch
        {
            Phase.Preview => "Previewing…",
            Phase.Installing => "Installing…",
            Phase.UninstallPreview => "Previewing uninstall…",
            Phase.BackingUp => "Backing up saves…",
            Phase.Unpacking => "Unpacking…",
            _ => "Uninstalling…",
        };
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = !real;
        Progress.Value = 0;

        Task.Run(() =>
        {
            using var log = new Log(logPath, Collect);
            try
            {
                work(log);
                return (Ok: true, Message: "");
            }
            catch (RecipeException error)
            {
                log.Error(error.Message);
                return (Ok: false, Message: error.Message);
            }
            catch (Exception error)
            {
                log.Error(error.ToString());
                return (Ok: false, Message: "Unexpected error. Details are in the log.");
            }
        }).ContinueWith(task =>
        {
            FlushLog();
            busy = false;
            Progress.Visibility = Visibility.Collapsed;
            if (task.Result.Ok) onSuccess?.Invoke();
            else
            {
                previewHasChanges = false;
                StatusText.Text = phase switch
                {
                    Phase.Preview or Phase.UninstallPreview => "Preview failed",
                    Phase.BackingUp => "Backup failed",
                    Phase.Unpacking => "Unpacking failed",
                    _ => "Stopped",
                };
                ShowInfo(Severity.Error, task.Result.Message);
            }
            UpdateControls();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Receive a log line on the background thread: count it, and queue it for the window.</summary>
    void Collect(LogLevel level, string text)
    {
        var heading = StepHeading.Match(text);
        if (heading.Success)
        {
            currentStep = int.Parse(heading.Groups[1].Value);
            if (text.Contains("(skipped, option")) skippedSteps++;
        }
        switch (level)
        {
            case LogLevel.Change:
                changeLines++;
                if (currentStep > 0) lock (stepsWithChanges) stepsWithChanges.Add(currentStep);
                break;
            case LogLevel.Warning: warningLines++; break;
            case LogLevel.Error: errorLines++; break;
        }
        pendingLines.Enqueue((level, text));
    }

    /// <summary>Show how many steps change, are unchanged and are skipped, in the colours of the log.</summary>
    void ShowStepCounts()
    {
        var changed = stepsWithChanges.Count;
        var unchanged = recipe.Steps.Count - changed - skippedSteps;
        AddCount(changed, changed == 1 ? "step to change" : "steps to change", LogLevel.Change);
        AddCount(unchanged, "unchanged", LogLevel.Skip);
        AddCount(skippedSteps, "skipped", LogLevel.Skip);
        AddCount(warningLines, warningLines == 1 ? "warning" : "warnings", LogLevel.Warning);
    }

    /// <summary>Show how many recorded changes the uninstall undoes and keeps.</summary>
    void ShowChangeCounts(string verb)
    {
        AddCount(changeLines, verb, LogLevel.Change);
        AddCount(warningLines, "kept", LogLevel.Warning);
    }

    void AddCount(int count, string label, LogLevel level)
    {
        if (count == 0 && level != LogLevel.Change) return;
        Counts.Children.Add(new TextBlock
        {
            Text = $"{count} {label}",
            Foreground = CountBrushes[level],
            FontSize = 12.5,
            Margin = new Thickness(Counts.Children.Count == 0 ? 0 : 16, 0, 0, 0),
        });
    }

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

    void UpdateControls()
    {
        var hasRecord = Runner.OpenRecord(recipe, arguments.Variables).Changes.Count > 0;
        InstallButton.Content = !onDownloadsPage && NeedsDownloadsPage() ? "Next" : "Install";
        InstallButton.IsEnabled = !busy && canChange && (onDownloadsPage ? downloads.All(d => d.IsReady) : previewHasChanges);
        UninstallButton.IsEnabled = !busy && canChange && hasRecord;
        var main = onDownloadsPage || onContentsPage ? Visibility.Collapsed : Visibility.Visible;
        InstallButton.Visibility = onContentsPage || tool != null ? Visibility.Collapsed : Visibility.Visible;
        UninstallButton.Visibility = main;
        BackupButton.Visibility = recipe.SaveLocations.Count > 0 ? main : Visibility.Collapsed;
        BackButton.Visibility = onDownloadsPage || onContentsPage ? Visibility.Visible : Visibility.Collapsed;
        BackButton.IsEnabled = !busy;
        foreach (var button in DownloadRows.Children.OfType<Border>().SelectMany(b => ((DockPanel)b.Child).Children.OfType<StackPanel>())
                     .SelectMany(p => p.Children.OfType<Button>()))
            button.IsEnabled = !busy;
        CloseButton.IsEnabled = !busy;
        BackupButton.IsEnabled = !busy;
        foreach (var box in optionBoxes) box.IsEnabled = !busy;
    }

    /// <summary>Add the waiting log lines to the list, keep the newest line in view, and update the progress bar.</summary>
    void FlushLog()
    {
        if (progressTotal > 0 && !Progress.IsIndeterminate)
        {
            Progress.Maximum = progressTotal;
            Progress.Value = Math.Min(progressDone, progressTotal);
        }
        if (pendingLines.IsEmpty) return;
        while (pendingLines.TryDequeue(out var line)) lines.Add(new LogLine(line.Text, LogBrushes[line.Level]));
        LogList.ScrollIntoView(lines[lines.Count - 1]);
    }

    void CopySelectedLines()
    {
        var selected = LogList.SelectedItems.Cast<LogLine>().OrderBy(l => lines.IndexOf(l)).Select(l => l.Text);
        Clipboard.SetText(string.Join(Environment.NewLine, selected));
    }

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

    /// <summary>The same colours, darker, for counts on the light window background.</summary>
    static readonly Dictionary<LogLevel, Brush> CountBrushes = new()
    {
        [LogLevel.Change] = Brush("#107C10"),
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

    /// <summary>
    /// Open on the monitor under the mouse pointer, centred in its usable
    /// area, with a size that fits that monitor at its own scaling: at most
    /// 960 by 680 device-independent units, and less on a small monitor.
    /// We place the window twice, because moving it to a monitor with
    /// another scaling makes Windows rescale it once on arrival.
    /// </summary>
    void PlaceOnMonitorUnderCursor()
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        GetCursorPos(out var cursor);
        var monitor = OnRightmostMonitor ? RightmostMonitor() : MonitorFromPoint(cursor, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;
        var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;

        var work = info.Work;
        var workWidth = (work.Right - work.Left) / scale;
        var workHeight = (work.Bottom - work.Top) / scale;
        var width = Math.Max(MinWidth, Math.Min(960, workWidth * 0.9));
        var height = Math.Max(MinHeight, Math.Min(680, workHeight * 0.85));
        var pixelWidth = (int)(width * scale);
        var pixelHeight = (int)(height * scale);
        var left = work.Left + (work.Right - work.Left - pixelWidth) / 2;
        var top = work.Top + (work.Bottom - work.Top - pixelHeight) / 2;
        for (var i = 0; i < 2; i++)
            SetWindowPos(handle, IntPtr.Zero, left, top, pixelWidth, pixelHeight, SwpNoZOrder | SwpNoActivate);
    }

    /// <summary>
    /// True when the environment variable APPRECIPES_MONITOR is "rightmost".
    /// Then the window opens on the rightmost monitor and does not take the
    /// focus, for screenshots while the person uses another screen.
    /// </summary>
    static bool OnRightmostMonitor =>
        string.Equals(Environment.GetEnvironmentVariable("APPRECIPES_MONITOR"), "rightmost", StringComparison.OrdinalIgnoreCase);

    static IntPtr RightmostMonitor()
    {
        var best = IntPtr.Zero;
        var bestLeft = int.MinValue;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref NativeRect bounds, IntPtr __) =>
        {
            if (bounds.Left > bestLeft)
            {
                bestLeft = bounds.Left;
                best = monitor;
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    delegate bool MonitorCallback(IntPtr monitor, IntPtr deviceContext, ref NativeRect bounds, IntPtr data);

    [DllImport("user32.dll")]
    static extern bool EnumDisplayMonitors(IntPtr deviceContext, IntPtr clip, MonitorCallback callback, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    struct NativePoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    const uint MonitorDefaultToNearest = 2;
    const uint SwpNoZOrder = 0x0004;
    const uint SwpNoActivate = 0x0010;

    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll")]
    static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("kernel32.dll")]
    static extern bool FreeConsole();
}
