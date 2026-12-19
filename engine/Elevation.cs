using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;

namespace AppRecipes;

/// <summary>Running the install again with administrator rights, for machine-wide registry keys.</summary>
static class Elevation
{
    public static bool IsAdministrator() =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>
    /// Start this program again with administrator rights and the same recipe,
    /// payload, variables and options, already confirmed. Returns its exit code,
    /// or 2 when the person declines the Windows prompt.
    /// </summary>
    public static int RunElevated(bool uninstall, string recipePath, string payload, IReadOnlyDictionary<string, string> variables,
        IReadOnlyCollection<string> options, IReadOnlyDictionary<string, string>? chosenFiles = null)
    {
        var arguments = new List<string>();
        if (uninstall) arguments.Add("uninstall");
        arguments.AddRange(new[] { recipePath, "--yes", "--pause-at-end" });
        if (!uninstall) arguments.AddRange(new[] { "--payload", payload });
        foreach (var pair in variables) arguments.AddRange(new[] { "--set", $"{pair.Key}={pair.Value}" });
        if (options.Count == 0) arguments.Add("--no-options");
        foreach (var option in options) arguments.AddRange(new[] { "--option", option });
        foreach (var pair in chosenFiles ?? new Dictionary<string, string>())
            arguments.AddRange(new[] { "--file", $"{pair.Key}={Path.GetFullPath(pair.Value)}" });

        var start = new ProcessStartInfo(Process.GetCurrentProcess().MainModule!.FileName,
            string.Join(" ", arguments.Select(Quote)))
        {
            UseShellExecute = true,
            Verb = "runas",
        };
        try
        {
            using var process = Process.Start(start)!;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception)
        {
            return 2;
        }
    }

    /// <summary>
    /// Start this program again with administrator rights and the given
    /// arguments, without waiting. Returns false when the person declines the
    /// Windows prompt.
    /// </summary>
    public static bool StartElevated(string[] arguments)
    {
        var start = new ProcessStartInfo(Process.GetCurrentProcess().MainModule!.FileName,
            string.Join(" ", arguments.Select(Quote)))
        {
            UseShellExecute = true,
            Verb = "runas",
        };
        try
        {
            Process.Start(start);
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <summary>Quote one argument for the Windows command line, following the rules of CommandLineToArgvW.</summary>
    public static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return argument;
        var result = new System.Text.StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\') { backslashes++; continue; }
            if (c == '"') result.Append('\\', backslashes * 2 + 1);
            else result.Append('\\', backslashes);
            backslashes = 0;
            result.Append(c);
        }
        result.Append('\\', backslashes * 2).Append('"');
        return result.ToString();
    }
}
