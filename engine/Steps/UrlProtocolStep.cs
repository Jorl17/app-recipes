using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace AppRecipes;

/// <summary>
/// Register a handler for links of a custom scheme, such as hedgemm:, for
/// the current user: HKCU\Software\Classes\&lt;scheme&gt; with "URL:&lt;description&gt;"
/// and "URL Protocol", and the command in shell\open\command. A recipe may
/// write under Software\Classes only through this step, and only for its
/// own scheme, never for a scheme of Windows or the web.
/// </summary>
sealed class UrlProtocolStep : Step
{
    static readonly Regex SchemeName = new("^[a-z][a-z0-9+.-]{2,}$");

    static readonly string[] ReservedSchemes =
    {
        "http", "https", "ftp", "ftps", "file", "mailto", "javascript", "vbscript", "data", "about", "blob",
        "res", "shell", "search", "tel", "sms", "callto", "news", "nntp", "telnet", "ldap", "irc", "ssh",
        "git", "magnet", "steam", "onenote", "skype", "zoommtg", "slack", "discord", "spotify",
    };

    static readonly string[] ReservedPrefixes = { "ms-", "microsoft", "windows" };

    readonly string description;
    readonly string command;

    public string Scheme { get; }

    public UrlProtocolStep(JsonObject node) : base(StepKind.UrlProtocol, node)
    {
        Scheme = node.RequiredString("scheme");
        description = node.RequiredString("description");
        command = node.RequiredString("command");
        if (!SchemeName.IsMatch(Scheme))
            throw new RecipeException($"The link scheme \"{Scheme}\" must be lower case, start with a letter and have at least three characters.");
        if (ReservedSchemes.Contains(Scheme) || ReservedPrefixes.Any(prefix => Scheme.StartsWith(prefix, StringComparison.Ordinal)))
            throw new RecipeException($"The link scheme \"{Scheme}\" belongs to Windows, the web or another program, so a recipe may not register it.");
    }

    /// <summary>The registry key of a link scheme for the current user.</summary>
    public static string KeyOf(string scheme) => $@"HKCU\Software\Classes\{scheme}";

    public override void Run(InstallContext context)
    {
        var key = context.WritableRegistryKey(KeyOf(Scheme));
        var expanded = context.Expand(command);
        RegistryStep.SetValue(context, key, "", $"URL:{description}", $"URL:{description}", RegistryType.String, secret: false);
        RegistryStep.SetValue(context, key, "URL Protocol", "", "(empty)", RegistryType.String, secret: false);
        RegistryStep.SetValue(context, context.WritableRegistryKey($@"{key}\shell\open\command"), "", expanded, expanded, RegistryType.String, secret: false);
    }
}
