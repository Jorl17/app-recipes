using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace AppRecipes;

/// <summary>
/// The maintenance copy of App Recipes that a maintenanceTool step installs:
/// the program, the recipe and installed.json, which holds the options and
/// the variables of the install. Started from there, the program finds the
/// same install record and can back up the saves and uninstall, but not
/// install, because it has no payload.
///
/// When the tool uninstalls its own install, the uninstall moves the
/// running program file to the record's backup folder, because Windows does
/// not delete the file of a running program.
/// </summary>
sealed class InstalledTool
{
    public string Folder { get; private set; } = "";
    public string RecipePath => Path.Combine(Folder, MaintenanceToolStep.RecipeName);
    public List<string> Options { get; private set; } = new();
    public Dictionary<string, string> Given { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Found { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Return the installed tool that this program belongs to, or null when installed.json is not next to it.</summary>
    public static InstalledTool? Find()
    {
        var folder = Path.GetDirectoryName(ThisProgram.FilePath())!;
        var file = Path.Combine(folder, MaintenanceToolStep.InstalledName);
        if (!File.Exists(file)) return null;
        var data = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(File.ReadAllText(file));
        return new InstalledTool
        {
            Folder = folder,
            Options = ((object[])data["options"]).Cast<string>().ToList(),
            Given = Strings(data["given"]),
            Found = Strings(data["found"]),
        };
    }

    static Dictionary<string, string> Strings(object value) =>
        ((Dictionary<string, object>)value).ToDictionary(p => p.Key, p => (string)p.Value, StringComparer.OrdinalIgnoreCase);
}
