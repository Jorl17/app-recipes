using System.IO;
using System.Text;

namespace AppRecipes;

/// <summary>Edit a text file with "find" and "replace". See TextReplacement.</summary>
sealed class EditTextStep : Step
{
    readonly string file;
    readonly TextReplacement replacement;

    public EditTextStep(JsonObject node) : base(StepKind.EditText, node)
    {
        file = node.RequiredString("file");
        replacement = new TextReplacement(node);
    }

    public override void Run(InstallContext context)
    {
        var path = context.WritablePath(file);
        if (!File.Exists(path))
        {
            if (!context.DryRun) throw new RecipeException($"{path} does not exist.");
            context.Log.Skip($"{path}: created by an earlier step");
            return;
        }

        Encoding encoding;
        string original;
        using (var reader = new StreamReader(path, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true))
        {
            original = reader.ReadToEnd();
            encoding = reader.CurrentEncoding;
        }

        var edited = replacement.Apply(original, path, context);
        if (edited == original)
        {
            context.Log.Skip($"edit {path}: already as wanted");
            return;
        }
        context.Log.Change($"edit {path}: {replacement}{(context.DryRun ? " (would edit)" : "")}");
        if (context.DryRun) return;

        // Keep the original for uninstall.
        var record = context.Record!;
        var backup = record.NewBackupPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.Copy(path, backup);

        // A file shared with other hard links, such as a copy in Base, must not
        // change everywhere. Give this path its own file before writing.
        if (NativeFiles.GetIdentity(path).LinkCount > 1) NativeFiles.DeleteLink(path);
        File.WriteAllText(path, edited, encoding);
        context.RecordChange(new Change { Kind = nameof(ChangeKind.FileEdited), Path = path, Backup = backup, Hash = InstallRecord.HashFile(path) });
    }
}
