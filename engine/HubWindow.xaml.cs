using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AppRecipes;

/// <summary>
/// The window of App Recipes itself, when it starts without a recipe. The
/// home screen has two choices: the apps installed with App Recipes, whose
/// saves and settings the person can back up to a folder they choose, and
/// installing or making a setup. Everything else is under "More options".
/// </summary>
public partial class HubWindow : Window
{
    enum Page { Home, Apps, Backup, Setup }

    readonly HubSettings settings = HubSettings.Load();
    Page current;
    InstalledApp? backupApp;
    RecipePart? backupPart;
    string backupFolder = "";
    bool busy;

    internal static int Run()
    {
        WindowSupport.DetachConsole();
        var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        application.DispatcherUnhandledException += (_, e) =>
        {
            Program.WriteCrashLog(e.Exception, gui: true);
            e.Handled = true;
            application.Shutdown(1);
        };
        return application.Run(new HubWindow());
    }

    HubWindow()
    {
        InitializeComponent();
        WindowSupport.SetUp(this);
        Title = ProductInfo.Name;
        MadeWithText.Text = ProductInfo.MadeWith(packagedBy: null);

        OpenAppsButton.Click += (_, _) => Show(Page.Apps);
        OpenSetupButton.Click += (_, _) => Show(Page.Setup);
        MoreOptionsLink.Click += (_, _) =>
            MoreOptionsPanel.Visibility = MoreOptionsPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        AgentInstallLink.Click += (_, _) => AgentWindow.Open(this, AgentTask.Install, installSource: null);
        LogsLink.Click += (_, _) => OpenFolder(Path.Combine(InstallRecord.StateDirectory, "logs"));
        ChooseSetupButton.Click += (_, _) => ChooseSetup();
        MakeSetupButton.Click += (_, _) => AgentWindow.Open(this, AgentTask.Make, installSource: null);
        BrowseBackupButton.Click += (_, _) => ChooseBackupFolder();
        StartBackupButton.Click += (_, _) => StartBackup();
        BackButton.Click += (_, _) => Show(current == Page.Backup ? Page.Apps : Page.Home);
        CloseButton.Click += (_, _) => Close();
        Closing += (_, e) => e.Cancel = busy;
        Show(Page.Home);
    }

    void Show(Page page)
    {
        current = page;
        HomePage.Visibility = page == Page.Home ? Visibility.Visible : Visibility.Collapsed;
        AppsPage.Visibility = page == Page.Apps ? Visibility.Visible : Visibility.Collapsed;
        BackupPage.Visibility = page == Page.Backup ? Visibility.Visible : Visibility.Collapsed;
        SetupPage.Visibility = page == Page.Setup ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = page == Page.Home ? Visibility.Collapsed : Visibility.Visible;
        StartBackupButton.Visibility = page == Page.Backup ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = "";
        (TitleText.Text, SubtitleText.Text) = page switch
        {
            Page.Apps => ("My apps", "The apps installed with App Recipes on this PC."),
            Page.Backup => ($"Back up {backupApp?.Recipe.Name}{(backupPart == null ? "" : ": " + backupPart.Label)}", "The backup is a new folder inside the folder below, with a checked copy of every file."),
            Page.Setup => ("Install or make a setup", ""),
            _ => (ProductInfo.Name, "Install apps with their mods and settings, and keep backups of their saves."),
        };
        SubtitleText.Visibility = SubtitleText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (page == Page.Apps) BuildAppRows();
    }

    // ----- My apps -----

    /// <summary>Find the installed apps in the background, because reading a large install record takes a moment.</summary>
    void BuildAppRows()
    {
        AppRows.Children.Clear();
        NoAppsText.Text = "Looking for installed apps";
        NoAppsText.Visibility = Visibility.Visible;
        Task.Run(InstalledApps.Find).ContinueWith(task =>
        {
            if (current != Page.Apps) return;
            var apps = task.Exception == null ? task.Result : new System.Collections.Generic.List<InstalledApp>();
            NoAppsText.Text = "No apps are installed with App Recipes on this PC yet. An app appears here after it is installed from a setup file.";
            NoAppsText.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var app in apps) AppRows.Children.Add(AppRow(app));
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    UIElement AppRow(InstalledApp app)
    {
        var hasParts = app.Parts.Count > 0;
        var backup = new Button
        {
            Content = hasParts ? "Back up all saves" : "Back up saves",
            Style = (Style)FindResource("PrimaryButton"), VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = app.Recipe.SaveLocations.Count > 0,
        };
        backup.Click += (_, _) => ShowBackup(app, null);

        var more = new Button { Content = "More", Style = (Style)FindResource("BaseButton"), VerticalAlignment = VerticalAlignment.Center };
        var menu = new ContextMenu();
        var openFolder = new MenuItem { Header = "Open the install folder" };
        openFolder.Click += (_, _) => OpenFolder(app.Folders[0]);
        // CONTENTS.md tells how to use the add-ons and lists each with its version and source. Notepad
        // opens it on every Windows, where .md files often have no program.
        var contentsFile = Path.Combine(app.Tool.Folder, MaintenanceToolStep.ContentsName);
        if (File.Exists(contentsFile))
        {
            var contents = new MenuItem { Header = "Guide and contents" };
            contents.Click += (_, _) => Process.Start(new ProcessStartInfo("notepad.exe", $"\"{contentsFile}\"") { UseShellExecute = false });
            menu.Items.Add(contents);
        }
        var uninstall = new MenuItem { Header = "Uninstall" };
        uninstall.Click += (_, _) => StartProgram(app.ToolProgram);
        menu.Items.Add(openFolder);
        menu.Items.Add(uninstall);
        more.ContextMenu = menu;
        more.Click += (_, _) => { menu.PlacementTarget = more; menu.IsOpen = true; };

        var text = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
        text.Children.Add(new TextBlock { Text = app.Recipe.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (!hasParts) text.Children.Add(Subtle(string.Join("  ·  ", app.Folders)));
        text.Children.Add(Subtle(LastBackupText(settings.LastBackupOf(app))));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        buttons.Children.Add(backup);
        buttons.Children.Add(more);
        var head = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        head.Children.Add(buttons);
        var icon = RecipeIcons.Load(app.Recipe);
        if (icon != null)
        {
            var image = new Image { Source = icon, Width = 40, Height = 40, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(image, Dock.Left);
            head.Children.Add(image);
        }
        head.Children.Add(text);

        var card = new StackPanel();
        card.Children.Add(head);
        foreach (var (part, folder) in app.Parts) card.Children.Add(PartRow(app, part, folder, indent: icon != null ? 56 : 0));
        return new Border { Style = (Style)FindResource("CardBorder"), Padding = new Thickness(20, 14, 20, 14), Child = card };
    }

    /// <summary>A part of an app, under the app: its label, its folder, its last backup and its own backup.</summary>
    UIElement PartRow(InstalledApp app, RecipePart part, string folder, double indent)
    {
        var backup = new Button
        {
            Content = "Back up", Style = (Style)FindResource("BaseButton"), VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = app.Recipe.SaveLocations.Count > 0,
        };
        backup.Click += (_, _) => ShowBackup(app, part);
        var text = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
        text.Children.Add(new TextBlock { Text = part.Label, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(Subtle(folder));
        text.Children.Add(Subtle(LastBackupText(settings.LastBackupOf(app, part.Id))));
        var row = new DockPanel();
        DockPanel.SetDock(backup, Dock.Right);
        row.Children.Add(backup);
        row.Children.Add(text);
        return new Border
        {
            BorderBrush = (Brush)FindResource("Stroke"), BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(indent, 12, 0, 0), Padding = new Thickness(0, 12, 0, 0), Child = row,
        };
    }

    static string LastBackupText(LastBackup? last) =>
        last == null ? "Not backed up with App Recipes yet" : $"Last backed up on {last.Time}, to {last.Folder}";

    TextBlock Subtle(string text) => new()
    {
        Text = text, FontSize = 13, Foreground = (Brush)FindResource("Subtle"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0),
    };

    // ----- Backing up -----

    void ShowBackup(InstalledApp app, RecipePart? part)
    {
        backupApp = app;
        backupPart = part;
        backupFolder = settings.BackupFolder
            ?? SaveBackup.DefaultFolder(app.Recipe, app.Tool.AllVariables())
            ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        BackupFolderText.Text = backupFolder;
        var locations = app.Recipe.SaveLocations.Where(location => part == null || location.Part == null || location.Part.Equals(part.Id, StringComparison.OrdinalIgnoreCase));
        BackupHint.Text = "This backs up: " + string.Join(", ", locations.Select(location => location.Label)) + ".";
        BackupResult.Visibility = Visibility.Collapsed;
        BackupLogBorder.Visibility = Visibility.Collapsed;
        BackupLog.Clear();
        Show(Page.Backup);
        StartBackupButton.IsEnabled = true;
    }

    void ChooseBackupFolder()
    {
        var chosen = FolderPicker.Choose(this, "Choose the folder for the backups", Directory.Exists(backupFolder) ? backupFolder : null);
        if (chosen == null) return;
        backupFolder = chosen;
        BackupFolderText.Text = chosen;
    }

    void StartBackup()
    {
        if (backupApp == null || busy) return;
        var app = backupApp;
        var part = backupPart;
        var folder = backupFolder;
        SetBusy(true);
        BackupLog.Clear();
        BackupLogBorder.Visibility = Visibility.Visible;
        BackupResult.Visibility = Visibility.Collapsed;
        StatusText.Text = "Backing up";
        void Append(LogLevel level, string message) =>
            Dispatcher.BeginInvoke(new Action(() => { BackupLog.AppendText(message + Environment.NewLine); BackupLog.ScrollToEnd(); }));
        Task.Run(() =>
        {
            using var log = new Log(null, Append);
            return SaveBackup.Run(app.Recipe, app.Tool.AllVariables(), folder, log, part?.Id);
        }).ContinueWith(task =>
        {
            SetBusy(false);
            BackupResult.Visibility = Visibility.Visible;
            if (task.Exception != null)
            {
                var error = task.Exception.GetBaseException();
                StatusText.Text = "Backup failed";
                BackupResult.Text = error.Message;
                BackupResult.Foreground = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C));
                if (error is not (RecipeException or IOException or UnauthorizedAccessException)) Program.WriteCrashLog(error, gui: true);
                return;
            }
            settings.BackupFolder = folder;
            settings.RememberBackup(app, task.Result, part?.Id);
            settings.Save();
            StatusText.Text = "Backed up";
            BackupResult.Text = $"The backup is in {task.Result}.";
            BackupResult.Foreground = (Brush)FindResource("Accent");
            StartBackupButton.IsEnabled = false;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void SetBusy(bool value)
    {
        busy = value;
        BackButton.IsEnabled = CloseButton.IsEnabled = BrowseBackupButton.IsEnabled = StartBackupButton.IsEnabled = !value;
    }

    // ----- Install or make a setup -----

    void ChooseSetup()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a setup file",
            Filter = "Setup files (*.exe)|*.exe",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true) StartProgram(dialog.FileName);
    }

    // ----- Helpers -----

    static void StartProgram(string program) =>
        Process.Start(new ProcessStartInfo(program) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(program)! });

    static void OpenFolder(string folder)
    {
        if (Directory.Exists(folder)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
}
