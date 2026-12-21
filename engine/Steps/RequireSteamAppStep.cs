using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AppRecipes;

/// <summary>
/// Check that Steam has a game installed, optionally at one build, and save
/// its install folder in a variable. When the game is missing, we open its
/// install page in Steam and stop, because only Steam can download it.
/// When the person gives the variable themselves, for example with --set,
/// we use that folder and do not look in Steam, for a copy of the game
/// outside Steam or a test.
/// </summary>
sealed class RequireSteamAppStep : Step
{
    static readonly Regex QuotedPair = new("\"([^\"]+)\"\\s+\"([^\"]*)\"");

    readonly string appId;
    readonly string saveAs;
    readonly string? buildId;

    public RequireSteamAppStep(JsonObject node) : base(StepKind.RequireSteamApp, node)
    {
        appId = node.RequiredString("appId");
        saveAs = node.RequiredString("saveAs");
        buildId = node.OptionalString("buildId");
        if (!appId.All(char.IsDigit)) throw new RecipeException($"\"appId\" must be a number: {appId}");
    }

    public override void Run(InstallContext context)
    {
        if (context.IsGiven(saveAs))
        {
            context.Log.Skip($"{saveAs} is given as {context.ExpandPath("{" + saveAs + "}")}, so we do not look in Steam");
            return;
        }
        var steamRoot = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string
            ?? throw new RecipeException("Steam is not installed for this user.");

        foreach (var library in LibraryFolders(steamRoot.Replace('/', '\\')))
        {
            var manifest = Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf");
            if (!File.Exists(manifest)) continue;

            var fields = QuotedPair.Matches(File.ReadAllText(manifest)).Cast<Match>()
                .GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First().Groups[2].Value);
            var installDir = OnDiskCase(Path.Combine(library, "steamapps", "common", fields["installdir"]));
            var installedBuild = fields.TryGetValue("buildid", out var build) ? build : "unknown";

            if (buildId != null && installedBuild != buildId)
                throw new RecipeException($"Steam app {appId} is at build {installedBuild}, but the recipe was made for build {buildId}.");

            context.SetVariable(saveAs, installDir);
            context.Log.Skip($"Steam app {appId} found at {installDir} (build {installedBuild})");
            return;
        }

        if (!context.DryRun) Process.Start(new ProcessStartInfo($"steam://install/{appId}") { UseShellExecute = true });
        throw new RecipeException($"Steam app {appId} is not installed. Install it in Steam, then run this again.");
    }

    /// <summary>
    /// Return the path with each folder name in the letter case it has on
    /// disk, and the drive letter in upper case. Steam stores its own folder
    /// in lower case, and a path we write into a settings file must not
    /// differ from the one already there only in case.
    /// </summary>
    static string OnDiskCase(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        if (root.Length >= 2 && root[1] == ':') root = char.ToUpperInvariant(root[0]) + root.Substring(1);
        var current = root;
        foreach (var name in full.Substring(root.Length).Split(new[] { '\\' }, System.StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = Directory.Exists(current)
                ? new DirectoryInfo(current).EnumerateFileSystemInfos(name).FirstOrDefault(e => e.Name.Equals(name, System.StringComparison.OrdinalIgnoreCase))
                : null;
            current = Path.Combine(current, entry?.Name ?? name);
        }
        return current;
    }

    static string[] LibraryFolders(string steamRoot)
    {
        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) return new[] { steamRoot };
        var paths = QuotedPair.Matches(File.ReadAllText(vdf)).Cast<Match>()
            .Where(m => m.Groups[1].Value == "path")
            .Select(m => m.Groups[2].Value.Replace(@"\\", @"\"));
        return paths.Prepend(steamRoot).Distinct(System.StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
