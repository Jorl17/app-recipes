using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace AppRecipes;

/// <summary>The icon of a recipe as an image for our windows.</summary>
static class RecipeIcons
{
    /// <summary>
    /// Return the recipe's icon, or null when it has none or the file cannot
    /// be read. We read the whole file at once, so the image does not keep the
    /// file open, for example in an unpack folder that we delete later.
    /// </summary>
    public static BitmapSource? Load(Recipe recipe)
    {
        if (recipe.IconPath == null || !File.Exists(recipe.IconPath)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(recipe.IconPath);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or UriFormatException)
        {
            return null;
        }
    }
}
