using System.IO;
using System.Text;
using System.Windows;

namespace AppRecipes;

/// <summary>
/// The window for making a new setup. An AI agent does the work, so the
/// window shows a prompt for the person to copy into their agent. The
/// prompt starts with what the agent should ask the person, and ends with
/// the guide docs/making-a-setup.md, which we embed in the program.
/// </summary>
public partial class CreateWindow : Window
{
    /// <summary>Open the window. We open it when AppRecipes starts without a recipe, or with "create".</summary>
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
        return application.Run(new CreateWindow());
    }

    CreateWindow()
    {
        InitializeComponent();
        WindowSupport.SetUp(this);
        MadeWithText.Text = ProductInfo.MadeWith(packagedBy: null);
        PromptBox.Text = Prompt(ThisProgram.FilePath());
        CopyButton.Click += (_, _) =>
        {
            Clipboard.SetText(PromptBox.Text);
            StatusText.Text = "Copied. Paste it into your agent.";
        };
        CloseButton.Click += (_, _) => Close();
    }

    /// <summary>The prompt for the agent: what we want, the program to use, what to ask first, and the guide.</summary>
    internal static string Prompt(string program)
    {
        var text = new StringBuilder();
        text.AppendLine("I want to turn an app installed on this PC, with its add-ons and settings, into a setup file made with AppRecipes.");
        text.AppendLine($"The AppRecipes program is \"{program}\". Run it with --help to see its commands.");
        text.AppendLine();
        text.AppendLine("Start by asking me which app it is. Then ask me the other questions in \"What to ask first\" below. Do not run anything that changes this PC until I have answered them, and follow the rules in the guide.");
        text.AppendLine();
        text.AppendLine("----- The guide -----");
        text.AppendLine();
        text.Append(Guide());
        return text.ToString();
    }

    static string Guide()
    {
        using var stream = typeof(CreateWindow).Assembly.GetManifestResourceStream("making-a-setup.md")
            ?? throw new RecipeException("This program is missing its guide for making a setup. Build it again.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
