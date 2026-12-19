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
}
