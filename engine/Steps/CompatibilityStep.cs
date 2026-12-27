using System;
using System.Linq;
using Microsoft.Win32;

namespace AppRecipes;

/// <summary>Who scales the window of a program on a screen with display scaling.</summary>
enum DpiScaling
{
    Application,
    System,
    SystemEnhanced,
}

/// <summary>
/// Set "Override high DPI scaling behavior" of a program for the current
/// user, as in its Properties under Compatibility. An old game that does not
/// know about display scaling sees only the scaled size of the screen, and
/// with "application" it sees the full resolution. Windows keeps this in one
/// value per program, together with its other compatibility options, so we
/// change only the part for scaling. A recipe may write that key only
/// through this step, and only for a program in its write roots.
/// </summary>
sealed class CompatibilityStep : Step
{
    public const string Key = @"HKCU\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";

    /// <summary>
    /// The value begins with who set the options: "~" for a person or an
    /// installer, "$" for Windows itself, for example after a crash, and
    /// "$~" for both.
    /// </summary>
    const string SetByUser = "~", SetByWindows = "$", SetByBoth = "$~";

    readonly string program;
    readonly DpiScaling scaling;

    public CompatibilityStep(JsonObject node) : base(StepKind.Compatibility, node)
    {
        program = node.RequiredString("program");
        scaling = node.RequiredEnum<DpiScaling>("dpiScaling");
    }

    public override void Run(InstallContext context)
    {
        var path = context.WritablePath(program);
        var key = context.WritableRegistryKey(Key);
        var options = WithScaling(CurrentOptions(key, path), scaling);
        RegistryStep.SetValue(context, key, path, options, options, RegistryType.String, secret: false);
    }

    static string CurrentOptions(string key, string path)
    {
        var (hive, subKey) = RegistryPaths.Split(key);
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var existing = baseKey.OpenSubKey(subKey);
        return existing?.GetValue(path) as string ?? "";
    }

    static string WithScaling(string options, DpiScaling scaling)
    {
        var ours = Enum.GetValues(typeof(DpiScaling)).Cast<DpiScaling>().SelectMany(Tokens).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tokens = options.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var marks = new[] { SetByUser, SetByWindows, SetByBoth };
        var mark = tokens.Any(token => token is SetByWindows or SetByBoth) ? SetByBoth : SetByUser;
        var others = tokens.Where(token => !marks.Contains(token) && !ours.Contains(token));
        return string.Join(" ", new[] { mark }.Concat(others).Concat(Tokens(scaling)));
    }

    static string[] Tokens(DpiScaling scaling) => scaling switch
    {
        DpiScaling.Application => new[] { "HIGHDPIAWARE" },
        DpiScaling.System => new[] { "DPIUNAWARE" },
        DpiScaling.SystemEnhanced => new[] { "GDIDPISCALING", "DPIUNAWARE" },
        _ => throw new InvalidOperationException(),
    };
}
