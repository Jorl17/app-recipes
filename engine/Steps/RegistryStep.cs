using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace AppRecipes;

/// <summary>What a registry step does when the value is already there with another content.</summary>
enum ExistingValue
{
    Replace,
    Keep,
}

enum RegistryType
{
    String,
    ExpandString,
    DWord,
    QWord,
}

/// <summary>
/// Set one registry value inside the recipe's "registryRoots". Keys start
/// with HKCU\ or HKLM\ and are used exactly as written, in the 64-bit view,
/// so a 32-bit game's key is written as HKLM\SOFTWARE\WOW6432Node\....
/// The value comes from "value", or from the first line of the private file
/// in "valueFromFile", such as a CD key that must not be in the recipe. We
/// never write a value from a file to the log. With "existing": "keep", a
/// value that is already there stays as it is, for a value that the program
/// itself writes, such as the last folder it opened.
/// </summary>
sealed class RegistryStep : Step
{
    readonly string key;
    readonly string name;
    readonly string? value;
    readonly string? valueFromFile;
    readonly RegistryType type;
    readonly ExistingValue existing;

    public RegistryStep(JsonObject node) : base(StepKind.Registry, node)
    {
        key = node.RequiredString("key");
        name = node.OptionalString("name") ?? "";
        value = node.OptionalString("value");
        valueFromFile = node.OptionalString("valueFromFile");
        type = node.OptionalEnum<RegistryType>("type") ?? RegistryType.String;
        existing = node.OptionalEnum<ExistingValue>("existing") ?? ExistingValue.Replace;
        if ((value == null) == (valueFromFile == null))
            throw new RecipeException($"A registry step for {key} needs exactly one of \"value\" and \"valueFromFile\".");
    }

    public override void Run(InstallContext context)
    {
        var fullKey = context.WritableRegistryKey(key);
        var label = RegistryPaths.Label(fullKey, name);

        string text;
        string shown;
        if (valueFromFile != null)
        {
            var file = context.ExpandPath(valueFromFile);
            if (!File.Exists(file))
            {
                if (!context.DryRun) throw new RecipeException($"The private value file {file} does not exist.");
                context.Log.Warning($"{file} does not exist. The install needs it for {label}.");
                return;
            }
            using var reader = new StreamReader(file);
            text = (reader.ReadLine() ?? "").Trim();
            shown = $"(the value in {file})";
        }
        else
        {
            text = context.Expand(value!);
            shown = text;
        }
        SetValue(context, fullKey, name, text, shown, type, secret: valueFromFile != null, keepExisting: existing == ExistingValue.Keep);
    }

    /// <summary>
    /// Set one value and record it, unless it already has this value, or has
    /// any value and "keepExisting" is set. When the value is secret, the log
    /// shows only "shown" and the record only a hash.
    /// </summary>
    public static void SetValue(InstallContext context, string fullKey, string name, string text, string shown, RegistryType type, bool secret,
        bool keepExisting = false)
    {
        var (hive, subKey) = RegistryPaths.Split(fullKey);
        var label = RegistryPaths.Label(fullKey, name);
        var wanted = ToRegistryValue(text, type);

        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        object? previous;
        RegistryValueKind previousKind = RegistryValueKind.Unknown;
        bool keyExisted;
        using (var existing = baseKey.OpenSubKey(subKey))
        {
            keyExisted = existing != null;
            previous = existing?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (previous != null) previousKind = existing!.GetValueKind(name);
            if (previous != null && Convert.ToString(previous) == Convert.ToString(wanted))
            {
                context.Log.Skip($"registry {label}: already {shown}");
                return;
            }
            if (previous != null && keepExisting)
            {
                context.Log.Skip($"registry {label}: kept as {(secret ? "it is" : Convert.ToString(previous))}");
                return;
            }
        }

        context.Log.Change($"registry {label} = {shown}{(context.DryRun ? " (would set)" : "")}");
        if (context.DryRun) return;

        // Creating a key also creates its missing parent keys, so we note the
        // highest key that did not exist, for the uninstall to remove.
        string? createdFrom = null;
        if (!keyExisted)
        {
            var parts = subKey.Split('\\');
            for (var i = 1; i <= parts.Length && createdFrom == null; i++)
            {
                var prefix = string.Join("\\", parts.Take(i));
                using var probe = baseKey.OpenSubKey(prefix);
                if (probe == null) createdFrom = fullKey.Substring(0, fullKey.IndexOf('\\') + 1) + prefix;
            }
        }
        using var writable = baseKey.CreateSubKey(subKey)
            ?? throw new RecipeException($"Could not open {fullKey} for writing.");
        writable.SetValue(name, wanted, ValueKind(type));

        // For a secret, we record only a hash of the new value and nothing of
        // the previous one, so that the record never contains the secret.
        context.RecordChange(new Change
        {
            Kind = nameof(ChangeKind.RegistrySet),
            Path = fullKey,
            Name = name,
            Secret = secret,
            Value = secret ? InstallRecord.HashText(Convert.ToString(wanted)) : Convert.ToString(wanted),
            ValueKind = ValueKind(type).ToString(),
            PreviousExists = previous != null,
            PreviousValue = previous == null || secret ? null : Convert.ToString(previous),
            PreviousValueKind = previous == null ? null : previousKind.ToString(),
            KeyCreated = !keyExisted,
            CreatedFrom = createdFrom,
        });
    }

    static object ToRegistryValue(string text, RegistryType type) => type switch
    {
        RegistryType.DWord => unchecked((int)uint.Parse(text)),
        RegistryType.QWord => unchecked((long)ulong.Parse(text)),
        _ => text,
    };

    static RegistryValueKind ValueKind(RegistryType type) => type switch
    {
        RegistryType.String => RegistryValueKind.String,
        RegistryType.ExpandString => RegistryValueKind.ExpandString,
        RegistryType.DWord => RegistryValueKind.DWord,
        RegistryType.QWord => RegistryValueKind.QWord,
        _ => throw new InvalidOperationException(),
    };
}

/// <summary>
/// The registry keys a recipe may list in "registryRoots". A root must be
/// one product's own key: HKCU\Software\Vendor\Product or
/// HKLM\SOFTWARE\Vendor\Product, optionally with WOW6432Node after SOFTWARE.
/// Keys of Windows itself are never allowed.
/// </summary>
static class RegistryPaths
{
    static readonly string[] ForbiddenVendors = { "Microsoft", "Classes", "Policies", "Clients", "RegisteredApplications", "Wow6432Node" };

    public static void ValidateRoot(string root)
    {
        var parts = root.TrimEnd('\\').Split('\\');
        var hive = parts[0].ToUpperInvariant();
        if (hive != "HKCU" && hive != "HKLM")
            throw new RecipeException($"\"registryRoots\" contains {root}. Only HKCU\\ and HKLM\\ keys are allowed.");
        if (parts.Length < 2 || !parts[1].Equals("Software", StringComparison.OrdinalIgnoreCase))
            throw new RecipeException($"\"registryRoots\" contains {root}. Only keys under Software are allowed.");

        var index = 2;
        if (parts.Length > index && parts[index].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase)) index++;
        if (parts.Length < index + 2)
            throw new RecipeException($"\"registryRoots\" contains {root}. A root must name a vendor and a product, such as Software\\Vendor\\Product.");
        foreach (var forbidden in ForbiddenVendors)
        {
            if (parts[index].Equals(forbidden, StringComparison.OrdinalIgnoreCase))
                throw new RecipeException($"\"registryRoots\" contains {root}. Keys under {forbidden} are never allowed.");
        }
    }

    /// <summary>
    /// Check a key that a recipe lists in "registryKeys": the key of one
    /// program under Software, such as HKCU\Software\HEDGEMM. The recipe may
    /// set values in it, but create no subkeys.
    /// </summary>
    public static void ValidateExactKey(string key)
    {
        var parts = key.TrimEnd('\\').Split('\\');
        var hive = parts[0].ToUpperInvariant();
        if (hive != "HKCU" && hive != "HKLM")
            throw new RecipeException($"\"registryKeys\" contains {key}. Only HKCU\\ and HKLM\\ keys are allowed.");
        if (parts.Length < 2 || !parts[1].Equals("Software", StringComparison.OrdinalIgnoreCase))
            throw new RecipeException($"\"registryKeys\" contains {key}. Only keys under Software are allowed.");
        var index = 2;
        if (parts.Length > index && parts[index].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase)) index++;
        if (parts.Length < index + 1)
            throw new RecipeException($"\"registryKeys\" contains {key}. A key must name a program, such as Software\\Name.");
        foreach (var forbidden in ForbiddenVendors)
        {
            if (parts[index].Equals(forbidden, StringComparison.OrdinalIgnoreCase))
                throw new RecipeException($"\"registryKeys\" contains {key}. Keys under {forbidden} are never allowed.");
        }
    }

    /// <summary>How we write a value in the log.</summary>
    public static string Label(string key, string name) => name.Length == 0 ? $"{key} (default)" : $"{key}\\{name}";

    public static bool IsMachineKey(string key) => key.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase);

    public static (RegistryHive Hive, string SubKey) Split(string key)
    {
        var separator = key.IndexOf('\\');
        var hive = key.Substring(0, separator).ToUpperInvariant() switch
        {
            "HKCU" => RegistryHive.CurrentUser,
            "HKLM" => RegistryHive.LocalMachine,
            _ => throw new RecipeException($"{key} must start with HKCU\\ or HKLM\\."),
        };
        return (hive, key.Substring(separator + 1));
    }
}
