using System;

namespace AppRecipes;

/// <summary>Windows shortcut files (.lnk), through the WScript.Shell object of Windows.</summary>
static class Shortcuts
{
    /// <summary>Open a shortcut file for reading or for setting its fields and saving it. The file does not need to exist.</summary>
    public static dynamic Open(string link)
    {
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        return ((dynamic)shell).CreateShortcut(link);
    }
}
