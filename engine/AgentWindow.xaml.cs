using System;
using System.IO;
using System.Text;
using System.Windows;

namespace AppRecipes;

/// <summary>What the person wants an AI agent to do with App Recipes.</summary>
public enum AgentTask { Install, Make }

/// <summary>
/// The window with a prompt for an AI agent such as Claude Code. Without a
/// task, it first lets the person choose between installing an app and
/// making a setup. The prompt starts with what the agent should ask the
/// person, followed by docs/agent-rules.md and the guide for the task, which
/// we embed in the program.
/// </summary>
public partial class AgentWindow : Window
{
    readonly string? installSource;
    readonly bool choseHere;

    /// <summary>Open the window as the only window of the program, from the command line or a double-click.</summary>
    internal static int Run(AgentTask? task, string? installSource)
    {
        WindowSupport.DetachConsole();
        var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        application.DispatcherUnhandledException += (_, e) =>
        {
            Program.WriteCrashLog(e.Exception, gui: true);
            e.Handled = true;
            application.Shutdown(1);
        };
        return application.Run(new AgentWindow(task, installSource));
    }

    /// <summary>Open the window over another window, for one task.</summary>
    internal static void Open(Window owner, AgentTask task, string? installSource) =>
        new AgentWindow(task, installSource) { Owner = owner }.Show();

    AgentWindow(AgentTask? task, string? installSource)
    {
        InitializeComponent();
        WindowSupport.SetUp(this);
        this.installSource = installSource;
        choseHere = task == null;
        MadeWithText.Text = ProductInfo.MadeWith(packagedBy: null);
        ChooseInstall.Click += (_, _) => ShowPrompt(AgentTask.Install);
        ChooseMake.Click += (_, _) => ShowPrompt(AgentTask.Make);
        BackButton.Click += (_, _) => ShowChoice();
        CopyButton.Click += (_, _) =>
        {
            Clipboard.SetText(PromptBox.Text);
            StatusText.Text = "Copied. Paste it into your agent.";
        };
        CloseButton.Click += (_, _) => Close();
        if (task == null) ShowChoice();
        else ShowPrompt(task.Value);
    }

    void ShowChoice()
    {
        Title = TitleText.Text = ProductInfo.Name;
        IntroText.Text = $"An AI agent, for example Claude Code, can install an app for you or make a setup file from an app on this PC. {ProductInfo.Name} gives the agent a prompt with the steps and the rules to follow.";
        HowText.Text = "What do you want the agent to do?";
        ChoicePage.Visibility = Visibility.Visible;
        PromptPage.Visibility = Visibility.Collapsed;
        BackButton.Visibility = CopyButton.Visibility = Visibility.Collapsed;
        StatusText.Text = "";
    }

    void ShowPrompt(AgentTask task)
    {
        Title = TitleText.Text = task == AgentTask.Install ? "Install an app" : "Make a setup";
        IntroText.Text = task == AgentTask.Install
            ? "An AI agent, for example Claude Code, can install an app from a setup file or a recipe, and explain what the install changes."
            : "An AI agent, for example Claude Code, can turn an app installed on this PC into a setup file that installs it again, with its add-ons and settings.";
        HowText.Text = "Copy the prompt below and paste it into your agent. " + (task, installSource) switch
        {
            (AgentTask.Install, null) => "The agent first asks you which setup file or recipe it is, where to install it and which options you want.",
            (AgentTask.Install, _) => "The agent first explains this setup, then asks you where to install it and which options you want.",
            _ => "The agent first asks you which app it is, where it is installed and where to save the setup.",
        } + " It asks you again before it changes anything on this PC.";
        PromptBox.Text = Prompt(task, ThisProgram.FilePath(), installSource);
        PromptBox.ScrollToHome();
        ChoicePage.Visibility = Visibility.Collapsed;
        PromptPage.Visibility = Visibility.Visible;
        CopyButton.Visibility = Visibility.Visible;
        BackButton.Visibility = choseHere ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = "";
    }

    /// <summary>
    /// The prompt for the agent: what we want, what to ask first, the rules
    /// and the guide. <paramref name="installSource"/> describes the setup to
    /// install when we already know it.
    /// </summary>
    internal static string Prompt(AgentTask task, string program, string? installSource)
    {
        var text = new StringBuilder();
        if (task == AgentTask.Install)
        {
            text.AppendLine($"I want to install an app with {ProductInfo.Name}.");
            if (installSource != null)
            {
                text.AppendLine($"I want to install {installSource}.");
                text.AppendLine("Start by reading its recipe and explaining to me what it installs. Then ask me the other questions in \"What to ask first\" below.");
            }
            else
            {
                text.AppendLine($"The {ProductInfo.Name} program is \"{program}\".");
                text.AppendLine("Start by asking me which setup file or recipe I want to install. Then ask me the other questions in \"What to ask first\" below.");
            }
        }
        else
        {
            text.AppendLine($"I want to turn an app installed on this PC, with its add-ons and settings, into a setup file made with {ProductInfo.Name}.");
            text.AppendLine($"The {ProductInfo.Name} program is \"{program}\". Run it with --help to see its commands.");
            text.AppendLine("Start by asking me which app it is. Then ask me the other questions in \"What to ask first\" below.");
        }
        text.AppendLine("Do not run anything that changes this PC until I have answered them, and follow the rules below.");
        text.AppendLine();
        text.AppendLine("----- The rules (agent-rules.md) -----");
        text.AppendLine();
        text.AppendLine(Document("agent-rules.md").TrimEnd());
        text.AppendLine();
        var guide = task == AgentTask.Install ? "installing-a-setup.md" : "making-a-setup.md";
        text.AppendLine($"----- The guide ({guide}) -----");
        text.AppendLine();
        text.Append(Document(guide));
        return text.ToString();
    }

    /// <summary>One of the documents in the docs folder that we embed in the program.</summary>
    static string Document(string name)
    {
        using var stream = typeof(AgentWindow).Assembly.GetManifestResourceStream(name)
            ?? throw new RecipeException($"This program is missing its document {name}. Build it again.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>The words for a setup file in the prompt.</summary>
    internal static string SetupFileSource(string setupFile) => $"the setup file \"{setupFile}\"";

    /// <summary>The words for a recipe and its payload in the prompt.</summary>
    internal static string RecipeSource(string recipeFile, string payload, string program) =>
        $"the recipe \"{recipeFile}\" with the payload folder \"{payload}\", using the {ProductInfo.Name} program \"{program}\"";

    /// <summary>Read the task from the command line: "install", "make" or none.</summary>
    internal static AgentTask? ParseTask(string? word) => word?.ToLowerInvariant() switch
    {
        null => null,
        "install" => AgentTask.Install,
        "make" => AgentTask.Make,
        _ => throw new RecipeException($"Unknown agent task \"{word}\". Use install or make."),
    };
}
