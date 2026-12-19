using System.Diagnostics;
using System.IO;

namespace AppRecipes;

/// <summary>
/// Run an outside program, such as a runtime installer, and wait for it.
/// "unlessExists" names a file or folder that the program creates, so that
/// a second install skips the program.
/// </summary>
sealed class RunStep : Step
{
    readonly string program;
    readonly string? arguments;
    readonly string unlessExists;

    public RunStep(JsonObject node) : base(StepKind.Run, node)
    {
        program = node.RequiredString("program");
        arguments = node.OptionalString("arguments");
        unlessExists = node.RequiredString("unlessExists");
    }

    public override void Run(InstallContext context)
    {
        var marker = context.ExpandPath(unlessExists);
        var executable = context.ExpandPath(program);
        var args = arguments == null ? "" : context.Expand(arguments);

        if (File.Exists(marker) || Directory.Exists(marker))
        {
            context.Log.Skip($"run {executable}: skipped, {marker} exists");
            return;
        }
        context.Log.Change($"run {executable} {args}{(context.DryRun ? " (would run)" : "")}");
        if (context.DryRun) return;

        if (!File.Exists(executable)) throw new RecipeException($"{executable} does not exist.");
        using var process = Process.Start(new ProcessStartInfo(executable, args) { UseShellExecute = true })!;
        process.WaitForExit();
        context.RecordChange(new Change { Kind = nameof(ChangeKind.ProgramRun), Path = executable });
        if (process.ExitCode != 0) throw new RecipeException($"{executable} exited with code {process.ExitCode}.");
    }
}
