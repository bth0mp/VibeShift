using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VibeShift;

/// <summary>
/// <paramref name="OnPlate"/>: a one-colour logo (a Store app's white glyph). It is drawn on the row's own colour,
/// since on a background of its own colour it would not show at all.
/// </summary>
public sealed record AppIcon(ImageSource Image, bool OnPlate);

/// <summary>
/// An app's own icon, as the Start menu and taskbar show it, for the lists. Null when Windows has none to give
/// (the app is gone, the name is wrong, the exe carries no icon): the row keeps its coloured letter.
/// </summary>
internal static class AppIcons
{
    private const int Pixels = 64; // rows draw it at 22: sharp up to 300% scaling
    private const int IconOnly = 0x4; // SIIGBF_ICONONLY: never a thumbnail of the file's content

    private const long RetryAfterMs = 60_000; // a Store app caught mid-update has no icon for a moment, not for the session

    private static readonly ConcurrentDictionary<string, (AppIcon? Icon, long At)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="shellName"/>: an exe path, or shell:AppsFolder\{AUMID} for a Store app, as
    /// ReopenTarget.IconName and LocalFile hand them out (they turn away anything else). The first call for a name
    /// asks the shell (milliseconds, sometimes more: keep it off the UI thread); later calls answer from memory.
    /// </summary>
    public static AppIcon? For(string? shellName)
    {
        if (shellName is null) return null;
        if (Cache.TryGetValue(shellName, out var known) && (known.Icon is not null || Environment.TickCount64 - known.At < RetryAfterMs))
            return known.Icon;
        if (Cache.Count > 400) Cache.Clear(); // ponytail: a blunt cap; nobody has 400 different apps in these lists
        var icon = Load(shellName);
        Cache[shellName] = (icon, Environment.TickCount64);
        return icon;
    }

    /// <summary>The icon if it has been read already, without asking the shell: safe on the UI thread.</summary>
    public static AppIcon? Cached(string? shellName) => shellName is not null && Cache.TryGetValue(shellName, out var known) ? known.Icon : null;

    private static AppIcon? Load(string shellName)
    {
        try
        {
            // An exe with no icon of its own gets Windows' blank-program picture: the letter says more than that.
            if (!shellName.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                && SystemIcon(shellName, byNameOnly: false) == SystemIcon(".exe", byNameOnly: true)) return null;
            var factory = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(shellName, IntPtr.Zero, ref factory, out var item) != 0) return null;
            try
            {
                if (item.GetImage(new SIZE { Width = Pixels, Height = Pixels }, IconOnly, out IntPtr bitmap) != 0) return null;
                try { return ToImage(bitmap); }
                finally { DeleteObject(bitmap); }
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        catch (Exception)
        {
            // Everything, on purpose: the shell runs other people's icon handlers in this process, and no failure
            // of theirs is a reason to lose the list. The row keeps its letter.
            return null;
        }
    }

    /// <summary>The shell hands back a 32-bit bitmap with the transparency already multiplied in.</summary>
    private static AppIcon? ToImage(IntPtr bitmap)
    {
        // Pixels x Pixels was asked for. Anything else is refused before its size is used to size a buffer.
        if (GetObject(bitmap, Marshal.SizeOf<BITMAP>(), out var size) == 0
            || size.Width is <= 0 or > 4 * Pixels || size.Height is <= 0 or > 4 * Pixels) return null;
        var header = new BITMAPINFO
        {
            Size = Marshal.SizeOf<BITMAPINFOHEADER>(), Width = size.Width, Height = -size.Height, // negative: top row first
            Planes = 1, BitCount = 32,
        };
        var pixels = new byte[size.Width * size.Height * 4];
        IntPtr screen = GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(screen, bitmap, 0, size.Height, pixels, ref header, 0) == 0) return null;
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }

        // Count what shows: an icon without transparency information comes back fully transparent (nothing to
        // draw), and one that is all light or all dark is a one-colour logo.
        int visible = 0, light = 0, dark = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int alpha = pixels[i + 3];
            if (alpha < 32) continue;
            visible++;
            int low = Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2])) * 255 / alpha;
            int high = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) * 255 / alpha;
            if (low >= 200) light++;
            if (high <= 55) dark++;
        }
        if (visible == 0) return null;

        var image = BitmapSource.Create(size.Width, size.Height, 96, 96, PixelFormats.Pbgra32, null, pixels, size.Width * 4);
        image.Freeze(); // made on a worker thread, shown on the UI thread
        return new AppIcon(image, OnPlate: Math.Max(light, dark) >= visible * 0.95);
    }

    /// <summary>Which picture in Windows' own icon list the file gets. <paramref name="byNameOnly"/>: going by the extension alone.</summary>
    private static int SystemIcon(string path, bool byNameOnly)
    {
        const uint SysIconIndex = 0x4000, UseFileAttributes = 0x10, NormalFile = 0x80;
        var info = default(SHFILEINFO);
        return SHGetFileInfo(path, byNameOnly ? NormalFile : 0, ref info, Marshal.SizeOf<SHFILEINFO>(),
            SysIconIndex | (byNameOnly ? UseFileAttributes : 0)) == IntPtr.Zero ? -1 : info.Icon;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int Type, Width, Height, WidthBytes;
        public short Planes, BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    /// <summary>
    /// The header GetDIBits fills in, with room after it for the three colour masks its type allows for. None are
    /// written for plain 32-bit pixels; the room is there so nothing can ever be written past the end.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
        public uint Mask0, Mask1, Mask2;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr IconHandle;
        public int Icon;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, int size, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string name, IntPtr bindContext, ref Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObject(IntPtr handle, int size, out BITMAP bitmap);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, int start, int lines, [Out] byte[] bits, ref BITMAPINFO info, int usage);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);
}
