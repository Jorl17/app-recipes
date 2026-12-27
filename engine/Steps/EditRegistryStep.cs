using System;
using Microsoft.Win32;

namespace AppRecipes;

/// <summary>
/// Edit part of a text value in the registry with "find" and "replace". See
/// TextReplacement. This is for a value that an app or its installer writes,
/// such as a list of folders in which only the user folder is wrong. A value
/// that the recipe knows as a whole belongs in a registry step.
/// </summary>
sealed class EditRegistryStep : Step
{
    readonly string key;
    readonly string name;
    readonly TextReplacement replacement;

    public EditRegistryStep(JsonObject node) : base(StepKind.EditRegistry, node)
    {
        key = node.RequiredString("key");
        name = node.OptionalString("name") ?? "";
        replacement = new TextReplacement(node);
    }

    public override void Run(InstallContext context)
    {
        var fullKey = context.WritableRegistryKey(key);
        var label = RegistryPaths.Label(fullKey, name);
        var (hive, subKey) = RegistryPaths.Split(fullKey);
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var opened = baseKey.OpenSubKey(subKey);
        var current = opened?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (current == null)
        {
            if (!context.DryRun) throw new RecipeException($"The registry value {label} does not exist.");
            context.Log.Skip($"registry {label}: created by an earlier step");
            return;
        }
        var type = opened!.GetValueKind(name) switch
        {
            RegistryValueKind.String => RegistryType.String,
            RegistryValueKind.ExpandString => RegistryType.ExpandString,
            var other => throw new RecipeException($"The registry value {label} has the type {other}. We can edit only text."),
        };
        var edited = replacement.Apply((string)current, label, context);
        RegistryStep.SetValue(context, fullKey, name, edited, edited, type, secret: false);
    }
}
