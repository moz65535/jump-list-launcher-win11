using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Launcher.AvaloniaApp;

internal static partial class ShellIcons
{
    internal const int PixelSize = 32;
    private const uint Icon = 0x100, Pidl = 8, IconLocation = 0x1000;
    private const int StockServer = 15, StockServerShare = 51;

    internal static string? FileTarget(string target)
    {
        if (target.Equals("notepad.exe", StringComparison.OrdinalIgnoreCase) ||
            target.Equals("calc.exe", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(Environment.SystemDirectory, target);
        if (Path.IsPathFullyQualified(target)) return target;
        return Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.IsFile &&
            uri.IsWellFormedOriginalString() && Path.IsPathFullyQualified(uri.LocalPath) ? uri.LocalPath : null;
    }

    internal static byte[]? ReadPixels(string target, string? shellParsingName, ItemIcon? customIcon = null, string? appsFolderAumid = null)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (customIcon is not null && ReadCustomPixels(customIcon) is { } pixels) return pixels;
        using var com = new ComApartment(0);
        if (!com.Usable) return null;
        try
        {
            nint icon = AcquireAutomaticIcon(target, shellParsingName, appsFolderAumid, useImageList: false, out _);
            try { return icon == 0 ? null : Render(icon); }
            finally { if (icon != 0) DestroyIcon(icon); }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or COMException or NotSupportedException)
        { return null; }
    }

    private static nint AcquireAutomaticIcon(string target, string? shellParsingName, string? appsFolderAumid,
        bool useImageList, out int? imageIndex)
    {
        imageIndex = null;
        const uint systemIconIndex = 0x4000;
        uint flags = useImageList ? Icon | systemIconIndex : Icon;
        FileInfoNative info;
        nuint result;
        if (shellParsingName is not null || appsFolderAumid is not null)
        {
            if (!ShellFolder.TryResolveTarget(shellParsingName, appsFolderAumid, out nint pidl)) return 0;
            try { result = GetPidlInfo(pidl, 0, out info, InfoSize, flags | Pidl); }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
        else
        {
            if (FileTarget(target) is not { } path) return 0;
            if (NetworkStockIconId(path) is int stockId)
            {
                // The network namespace uses these icons even for unreadable shares.
                var stock = new StockIconInfo { Size = StockInfoSize };
                _ = SHGetStockIconInfo(stockId, Icon, ref stock);
                return stock.Icon;
            }
            if (!ItemLauncher.IsOpticalDriveRoot(path) && !File.Exists(path) && !Directory.Exists(path)) return 0;
            if (Path.GetExtension(path).Equals(".url", StringComparison.OrdinalIgnoreCase) &&
                UrlIcon(path) is { } location)
            {
                nint resource = ExtractResourceIcon(location.Path, location.Index, large: true);
                if (resource != 0) return resource;
            }
            result = GetPathInfo(path, 0, out info, InfoSize, flags);
        }

        if (useImageList && result != 0 && info.Icon != 0) imageIndex = info.IconIndex;
        return info.Icon;
    }

    internal static byte[]? ReadCustomPixels(ItemIcon selection)
    {
        nint icon = ExtractCustomIcon(selection);
        if (icon == 0) return null;
        try
        {
            var pixels = Render(icon);
            return pixels is not null && HasVisiblePixels(pixels) ? pixels : null;
        }
        finally { DestroyIcon(icon); }
    }

    internal static bool HasVisiblePixels(ReadOnlySpan<byte> pixels)
    {
        // Render returns premultiplied BGRA, with alpha in the fourth byte.
        for (int alpha = 3; alpha < pixels.Length; alpha += 4)
        {
            if (pixels[alpha] != 0) return true;
        }
        return false;
    }

    private static nint ExtractCustomIcon(ItemIcon selection)
    {
        string path = selection.Path;
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(path) ||
            path.Length > ShellInterop.Core.JumpLists.JumpListValidator.MaxPathLength ||
            !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.Any(char.IsControl) ||
            path.IndexOfAny(['"', '<', '>', '|', '*', '?']) >= 0 ||
            path.Contains(".." + Path.DirectorySeparatorChar) || path.Contains(".." + Path.AltDirectorySeparatorChar))
            return 0;

        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".ico" or ".exe" or ".dll") || selection.Index < 0 ||
            (extension == ".ico" && selection.Index != 0) || !File.Exists(path))
            return 0;

        return ExtractResourceIcon(path, selection.Index, large: true);
    }

    internal static (string Path, int Index)? JumpListLocation(string target, string? shellParsingName, ItemIcon? customIcon = null, string? appsFolderAumid = null)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (customIcon is not null)
        {
            nint icon = ExtractCustomIcon(customIcon);
            if (icon != 0)
            {
                DestroyIcon(icon);
                return (customIcon.Path, customIcon.Index);
            }
        }
        using var com = new ComApartment(0);
        if (!com.Usable) return null;
        try
        {
            if (shellParsingName is not null || appsFolderAumid is not null)
            {
                if (!ShellFolder.TryResolveTarget(shellParsingName, appsFolderAumid, out nint pidl)) return null;
                try
                {
                    // SHGFI_ICON would put a system image-list index in iIcon.
                    return GetPidlInfo(pidl, 0, out var info, InfoSize, Pidl | IconLocation) != 0
                        ? VerifyLocation(info.DisplayName, info.IconIndex) : null;
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
            if (FileTarget(target) is not { } path) return null;
            if (NetworkStockIconId(path) is int stockId)
            {
                var stock = new StockIconInfo { Size = StockInfoSize };
                const uint stockIconLocation = 0; // SHGSI_ICONLOCATION
                return SHGetStockIconInfo(stockId, stockIconLocation, ref stock) >= 0
                    ? VerifyLocation(stock.Path, stock.ResourceIndex) : null;
            }
            if (!IsLocalDrivePath(path) || (!File.Exists(path) && !Directory.Exists(path))) return null;

            string extension = Path.GetExtension(path);
            if (extension.Equals(".url", StringComparison.OrdinalIgnoreCase) &&
                UrlIcon(path) is { } urlIcon && VerifyLocation(urlIcon.Path, urlIcon.Index) is { } explicitIcon)
                return explicitIcon;
            if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".ico", StringComparison.OrdinalIgnoreCase))
                return VerifyLocation(path, 0);

            // Ask the icon handler for a resource location (e.g. a custom .lnk or folder icon).
            // Some handlers return an opaque token rather than a redisplayable file.
            return GetPathInfo(path, 0, out var fileInfo, InfoSize, IconLocation) != 0
                ? VerifyLocation(fileInfo.DisplayName, fileInfo.IconIndex) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or COMException or NotSupportedException)
        { return null; }
    }

    private static int? NetworkStockIconId(string path)
    {
        if (!ItemLauncher.IsNetworkRoot(path)) return null;
        return ItemLauncher.IsNetworkRoot(path, includeShare: false) ? StockServer : StockServerShare;
    }

    private static (string Path, int Index)? VerifyLocation(string? path, int index)
    {
        if (string.IsNullOrEmpty(path)) return null;
        path = Environment.ExpandEnvironmentVariables(path);
        if (path.Length > ShellInterop.Core.JumpLists.JumpListValidator.MaxPathLength ||
            !IsLocalDrivePath(path) || path.Contains('%') || path.Any(char.IsControl) || path.Contains('"') ||
            Path.GetExtension(path).ToLowerInvariant() is not (".exe" or ".dll" or ".ico") ||
            !File.Exists(path)) return null;
        nint icon = ExtractResourceIcon(path, index);
        if (icon == 0) return null;
        DestroyIcon(icon);
        return (path, index);
    }

    private static bool IsLocalDrivePath(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/' &&
        GetDriveTypeW(path[..2] + "\\") == 3; // DRIVE_FIXED

    private static (string Path, int Index)? UrlIcon(string path)
    {
        var buffer = new StringBuilder(32768);
        uint length = GetPrivateProfileStringW("InternetShortcut", "IconFile", "", buffer, (uint)buffer.Capacity, path);
        if (length == 0 || length >= buffer.Capacity - 1) return null;
        string iconPath = Environment.ExpandEnvironmentVariables(buffer.ToString().Trim().Trim('"'));
        if (iconPath.Length == 0 || iconPath.Any(char.IsControl) || iconPath.Contains('"')) return null;
        if (!Path.IsPathFullyQualified(iconPath))
        {
            if (Path.IsPathRooted(iconPath) || iconPath.Contains(':')) return null;
            iconPath = Path.GetFullPath(iconPath, Path.GetDirectoryName(path)!);
        }
        if (!IsLocalDrivePath(iconPath) || !File.Exists(iconPath)) return null;
        buffer.Clear();
        GetPrivateProfileStringW("InternetShortcut", "IconIndex", "0", buffer, (uint)buffer.Capacity, path);
        return int.TryParse(buffer.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
            ? (iconPath, index) : null;
    }

    private static nint ExtractResourceIcon(string path, int index, bool large = false)
    {
        nint icon;
        uint count = large ? ExtractLargeIcon(path, index, out icon, 0, 1)
            : ExtractIconExW(path, index, 0, out icon, 1);
        if (count == 1 && icon != 0) return icon;
        if (icon != 0) DestroyIcon(icon);
        return 0;
    }

    private static byte[]? Render(nint icon, int size = PixelSize)
    {
        nint dc = CreateCompatibleDC(0);
        if (dc == 0) return null;
        nint bitmap = 0, previous = 0;
        try
        {
            var header = new BitmapHeader { Size = 40, Width = size, Height = -size, Planes = 1, Bits = 32 };
            bitmap = CreateDIBSection(dc, in header, 0, out nint bits, 0, 0);
            if (bitmap == 0 || bits == 0) return null;
            previous = SelectObject(dc, bitmap);
            if (previous == 0 || previous == -1) return null;

            // Draw on black and white to recover premultiplied alpha for both ARGB icons
            // and legacy icons using a monochrome AND/XOR mask.
            int length = size * size * 4;
            var black = new byte[length];
            var white = new byte[length];
            Array.Fill(white, (byte)255);
            if (!Draw(black) || !Draw(white)) return null;
            for (int i = 0; i < length; i += 4)
            {
                int alpha = Math.Clamp(255 - (white[i] - black[i] + white[i + 1] - black[i + 1] + white[i + 2] - black[i + 2]) / 3, 0, 255);
                for (int channel = 0; channel < 3; channel++)
                    black[i + channel] = (byte)Math.Min(black[i + channel], alpha);
                black[i + 3] = (byte)alpha;
            }
            return black;

            bool Draw(byte[] pixels)
            {
                Marshal.Copy(pixels, 0, bits, length);
                if (!DrawIconEx(dc, 0, 0, icon, size, size, 0, 0, 3) || !GdiFlush()) return false;
                Marshal.Copy(bits, pixels, 0, length);
                return true;
            }
        }
        finally
        {
            if (previous != 0 && previous != -1) SelectObject(dc, previous);
            // Delete the DC first even if selecting the original bitmap failed.
            DeleteDC(dc);
            if (bitmap != 0) DeleteObject(bitmap);
        }
    }

    internal readonly struct ComApartment(uint model) : IDisposable
    {
        private readonly int result = CoInitializeEx(0, model);
        internal bool Usable => result >= 0 || result == unchecked((int)0x80010106); // already initialized in another model
        public void Dispose() { if (result >= 0) CoUninitialize(); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoNative
    {
        public nint Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StockIconInfo
    {
        public uint Size;
        public nint Icon;
        public int SystemImageIndex, ResourceIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    private static readonly uint InfoSize = (uint)Marshal.SizeOf<FileInfoNative>();
    private static readonly uint StockInfoSize = (uint)Marshal.SizeOf<StockIconInfo>();

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetStockIconInfo(int id, uint flags, ref StockIconInfo info);

    [DllImport("ole32.dll", ExactSpelling = true)] private static extern int CoInitializeEx(nint reserved, uint mode);
    [DllImport("ole32.dll", ExactSpelling = true)] private static extern void CoUninitialize();
    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nuint GetPathInfo(string path, uint attributes, out FileInfoNative info, uint size, uint flags);
    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", ExactSpelling = true)]
    private static extern nuint GetPidlInfo(nint pidl, uint attributes, out FileInfoNative info, uint size, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ExtractIconExW(string path, int index, nint large, out nint small, uint count);
    [DllImport("shell32.dll", EntryPoint = "ExtractIconExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ExtractLargeIcon(string path, int index, out nint large, nint small, uint count);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetPrivateProfileStringW(string section, string key, string fallback, StringBuilder buffer, uint size, string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetDriveTypeW(string root);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateDIBSection(nint dc, in BitmapHeader header, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern bool GdiFlush();
}
