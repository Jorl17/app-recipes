using System.Linq;
using System.Reflection;

namespace AppRecipes;

/// <summary>
/// The name, version and author of this program. The project file sets
/// them (Product, Version and Company), and we read them from the program
/// file, so no other code contains them.
/// </summary>
static class ProductInfo
{
    static readonly Assembly Program = typeof(ProductInfo).Assembly;

    public static string Name =>
        Program.GetCustomAttributes(typeof(AssemblyProductAttribute), false).OfType<AssemblyProductAttribute>().FirstOrDefault()?.Product
        ?? Program.GetName().Name;

    public static string Version => $"{Program.GetName().Version.Major}.{Program.GetName().Version.Minor}";

    public static string? Author =>
        Program.GetCustomAttributes(typeof(AssemblyCompanyAttribute), false).OfType<AssemblyCompanyAttribute>().FirstOrDefault()?.Company;

    /// <summary>
    /// The line at the bottom of our windows: who packaged the setup, then the
    /// program, its version and its author. We leave out the packager when it
    /// is the author.
    /// </summary>
    public static string MadeWith(string? packagedBy) =>
        (packagedBy == null || packagedBy == Author ? "" : $"Packaged by {packagedBy} · ")
        + $"{Name} {Version}"
        + (string.IsNullOrEmpty(Author) ? "" : $" · {Author}");
}
