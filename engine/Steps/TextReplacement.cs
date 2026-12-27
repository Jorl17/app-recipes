using System.Text.RegularExpressions;

namespace AppRecipes;

/// <summary>
/// The "find" and "replace" of a step that edits text. We replace every match
/// of the regular expression "find" with "replace", after filling in the
/// variables in "replace". Groups of "find" can be used in "replace" as $1,
/// $2 and so on. "find" should match both the old and the wanted text, such
/// as "^Windowed = \d", so that running the step again changes nothing. No
/// match at all is an error, because then the text is not the one the recipe
/// expects.
/// </summary>
sealed class TextReplacement
{
    readonly Regex find;
    readonly string replace;

    public TextReplacement(JsonObject node)
    {
        find = new Regex(node.RequiredString("find"), RegexOptions.Multiline);
        replace = node.RequiredString("replace");
    }

    /// <summary>Return the edited text. "place" is where the text is from, for the error message.</summary>
    public string Apply(string original, string place, InstallContext context)
    {
        if (!find.IsMatch(original)) throw new RecipeException($"{place} contains nothing that matches {find}.");
        return find.Replace(original, context.Expand(replace, value => value.Replace("$", "$$")));
    }

    public override string ToString() => $"{find} -> {replace}";
}
