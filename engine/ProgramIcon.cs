using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace AppRecipes;

/// <summary>
/// Save the icon of a program file as a PNG file, in the largest size that
/// Windows Explorer shows. We ask the Windows shell for the image, which
/// picks the best size from the icon resources of the program.
/// </summary>
static class ProgramIcon
{
    public static void Save(string program, string pngFile)
    {
        if (!File.Exists(program)) throw new RecipeException($"{program} does not exist.");
        // For an icon that is smaller than the size we ask for, Windows draws
        // it small inside a frame, so we ask for the size that the program has.
        var size = Math.Min(256, LargestIconSize(program) ?? 256);
        var iid = typeof(IShellItemImageFactory).GUID;
        var result = SHCreateItemFromParsingName(Path.GetFullPath(program), IntPtr.Zero, ref iid, out var factory);
        if (result != 0) throw new RecipeException($"Windows could not open {program} to read its icon (error 0x{result:X8}).");
        // SIIGBF_ICONONLY: the icon of the file, never a thumbnail of its contents.
        result = factory.GetImage(new NativeSize { Width = size, Height = size }, 0x04, out var bitmapHandle);
        Marshal.ReleaseComObject(factory);
        if (result != 0) throw new RecipeException($"Windows could not read the icon of {program} (error 0x{result:X8}).");
        try
        {
            using var image = WithAlpha(bitmapHandle);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pngFile))!);
            image.Save(pngFile, ImageFormat.Png);
        }
        finally
        {
            DeleteObject(bitmapHandle);
        }
    }

    /// <summary>Copy a 32-bit bitmap with its transparency, which Image.FromHbitmap loses.</summary>
    static Bitmap WithAlpha(IntPtr bitmapHandle)
    {
        using var source = Image.FromHbitmap(bitmapHandle);
        var bounds = new Rectangle(0, 0, source.Width, source.Height);
        var data = source.LockBits(bounds, ImageLockMode.ReadOnly, source.PixelFormat);
        try
        {
            using var view = new Bitmap(data.Width, data.Height, data.Stride, PixelFormat.Format32bppArgb, data.Scan0);
            return new Bitmap(view);
        }
        finally
        {
            source.UnlockBits(data);
        }
    }

    /// <summary>
    /// Make an icon file (.png or .ico) the icon of a program file, which
    /// Explorer shows for it. We write each image as an icon resource and
    /// replace the first icon group of the program, which Windows uses as its
    /// icon, with a group of these images.
    /// </summary>
    public static void Replace(string program, string iconFile)
    {
        var images = IconImages(iconFile);
        var (group, language) = FirstIconGroup(program) ?? ((object)32512, (ushort)0);
        var update = BeginUpdateResource(program, false);
        if (update == IntPtr.Zero) throw new RecipeException($"Windows could not open {program} to change its icon (error {Marshal.GetLastWin32Error()}).");
        var done = false;
        try
        {
            var directory = new MemoryStream();
            var writer = new BinaryWriter(directory);
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)images.Count);
            for (var i = 0; i < images.Count; i++)
            {
                var image = images[i];
                var id = (ushort)(100 + i);
                if (!UpdateResource(update, IconType, new IntPtr(id), language, image.Data, image.Data.Length))
                    throw new RecipeException($"Windows could not write an icon into {program} (error {Marshal.GetLastWin32Error()}).");
                writer.Write((byte)(image.Width >= 256 ? 0 : image.Width));
                writer.Write((byte)(image.Height >= 256 ? 0 : image.Height));
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write(image.BitCount);
                writer.Write(image.Data.Length);
                writer.Write(id);
            }
            var groupData = directory.ToArray();
            var written = group is string name
                ? UpdateResource(update, IconGroupType, name, language, groupData, groupData.Length)
                : UpdateResource(update, IconGroupType, new IntPtr((int)group), language, groupData, groupData.Length);
            if (!written) throw new RecipeException($"Windows could not write the icon group into {program} (error {Marshal.GetLastWin32Error()}).");
            done = true;
        }
        finally
        {
            if (!EndUpdateResource(update, !done) && done)
                throw new RecipeException($"Windows could not save the new icon of {program} (error {Marshal.GetLastWin32Error()}).");
        }
    }

    sealed class IconImage
    {
        public int Width;
        public int Height;
        public ushort BitCount;
        public byte[] Data = Array.Empty<byte>();
    }

    /// <summary>The images of an icon file: one image for a .png file, every image of an .ico file.</summary>
    static List<IconImage> IconImages(string iconFile)
    {
        var bytes = File.ReadAllBytes(iconFile);
        if (iconFile.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            using var image = Image.FromStream(new MemoryStream(bytes));
            return new List<IconImage> { new() { Width = image.Width, Height = image.Height, BitCount = 32, Data = bytes } };
        }
        // ICONDIR: reserved, type and count, then 16-byte entries with the
        // size and the offset of each image in the file.
        var reader = new BinaryReader(new MemoryStream(bytes));
        reader.ReadUInt16();
        if (reader.ReadUInt16() != 1) throw new RecipeException($"{iconFile} is not an icon file.");
        var count = reader.ReadUInt16();
        var images = new List<IconImage>();
        for (var i = 0; i < count; i++)
        {
            int width = reader.ReadByte(), height = reader.ReadByte();
            reader.ReadByte();
            reader.ReadByte();
            reader.ReadUInt16();
            var bitCount = reader.ReadUInt16();
            var size = reader.ReadInt32();
            var offset = reader.ReadInt32();
            var data = new byte[size];
            Array.Copy(bytes, offset, data, 0, size);
            images.Add(new IconImage { Width = width == 0 ? 256 : width, Height = height == 0 ? 256 : height, BitCount = bitCount, Data = data });
        }
        return images;
    }

    /// <summary>The name, a number or a string, and the language of the first icon group of a program.</summary>
    static (object Name, ushort Language)? FirstIconGroup(string program)
    {
        var module = LoadLibraryEx(program, IntPtr.Zero, 0x02 | 0x20);
        if (module == IntPtr.Zero) return null;
        try
        {
            object? name = null;
            EnumResourceNames(module, IconGroupType, (_, _, found, _) =>
            {
                name = (long)found >> 16 == 0 ? (object)(int)found : Marshal.PtrToStringUni(found)!;
                return false;
            }, IntPtr.Zero);
            if (name == null) return null;
            ushort language = 0;
            EnumResourceLanguagesCallback first = (_, _, _, found, _) => { language = found; return false; };
            if (name is string text) EnumResourceLanguages(module, IconGroupType, text, first, IntPtr.Zero);
            else EnumResourceLanguages(module, IconGroupType, new IntPtr((int)name), first, IntPtr.Zero);
            return (name, language);
        }
        finally
        {
            FreeLibrary(module);
        }
    }

    static readonly IntPtr IconType = new(3);

    delegate bool EnumResourceLanguagesCallback(IntPtr module, IntPtr type, IntPtr name, ushort language, IntPtr parameter);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr BeginUpdateResource(string file, bool deleteExisting);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool UpdateResource(IntPtr update, IntPtr type, IntPtr name, ushort language, byte[] data, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool UpdateResource(IntPtr update, IntPtr type, string name, ushort language, byte[] data, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool EndUpdateResource(IntPtr update, bool discard);

    [DllImport("kernel32.dll")]
    static extern bool EnumResourceLanguages(IntPtr module, IntPtr type, IntPtr name, EnumResourceLanguagesCallback callback, IntPtr parameter);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumResourceLanguages(IntPtr module, IntPtr type, string name, EnumResourceLanguagesCallback callback, IntPtr parameter);

    /// <summary>
    /// Return the width of the largest image in the first icon group of the
    /// program, which Windows uses as the program's icon, or null when the
    /// program has no icon resources.
    /// </summary>
    static int? LargestIconSize(string program)
    {
        const uint AsDataFile = 0x02, AsImageResource = 0x20;
        var module = LoadLibraryEx(program, IntPtr.Zero, AsDataFile | AsImageResource);
        if (module == IntPtr.Zero) return null;
        try
        {
            var group = IntPtr.Zero;
            EnumResourceNames(module, IconGroupType, (_, _, name, _) => { group = name; return false; }, IntPtr.Zero);
            if (group == IntPtr.Zero) return null;
            var resource = FindResource(module, group, IconGroupType);
            var data = LockResource(LoadResource(module, resource));
            if (resource == IntPtr.Zero || data == IntPtr.Zero) return null;
            // GRPICONDIR: reserved, type and count as 16-bit values, then
            // 14-byte entries that start with the width, where 0 means 256.
            int count = Marshal.ReadInt16(data, 4), largest = 0;
            for (var i = 0; i < count; i++)
            {
                var width = Marshal.ReadByte(data, 6 + i * 14);
                largest = Math.Max(largest, width == 0 ? 256 : width);
            }
            return largest == 0 ? null : largest;
        }
        finally
        {
            FreeLibrary(module);
        }
    }

    static readonly IntPtr IconGroupType = new(14);

    delegate bool EnumNameCallback(IntPtr module, IntPtr type, IntPtr name, IntPtr parameter);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);

    [DllImport("kernel32.dll")]
    static extern bool FreeLibrary(IntPtr module);

    [DllImport("kernel32.dll")]
    static extern bool EnumResourceNames(IntPtr module, IntPtr type, EnumNameCallback callback, IntPtr parameter);

    [DllImport("kernel32.dll")]
    static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);

    [DllImport("kernel32.dll")]
    static extern IntPtr LoadResource(IntPtr module, IntPtr resource);

    [DllImport("kernel32.dll")]
    static extern IntPtr LockResource(IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    struct NativeSize
    {
        public int Width;
        public int Height;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr handle);
}
