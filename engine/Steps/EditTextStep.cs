using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AppRecipes;

/// <summary>
/// Replace every match of the regular expression "find" in a text file with
/// "replace", after filling in the variables in "replace". Groups of "find"
/// can be used in "replace" as $1, $2 and so on. "find" should match both the
/// old and the wanted line, such as
/// "^Windowed = \d", so that running the step again changes nothing. No match
/// at all is an error, because then the file is not the one the recipe expects.
/// </summary>
sealed class EditTextStep : Step
{
    readonly string file;
    readonly Regex find;
    readonly string replace;

    public EditTextStep(JsonObject node) : base(StepKind.EditText, node)
    {
        file = node.RequiredString("file");
        find = new Regex(node.RequiredString("find"), RegexOptions.Multiline);
        replace = node.RequiredString("replace");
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

        if (!find.IsMatch(original)) throw new RecipeException($"{path} contains nothing that matches {find}.");
        var edited = find.Replace(original, context.Expand(replace, value => value.Replace("$", "$$")));
        if (edited == original)
        {
            context.Log.Skip($"edit {path}: already as wanted");
            return;
        }
        context.Log.Change($"edit {path}: {find} -> {replace}{(context.DryRun ? " (would edit)" : "")}");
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
