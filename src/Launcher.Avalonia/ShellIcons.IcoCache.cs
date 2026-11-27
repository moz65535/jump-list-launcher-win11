using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ShellInterop.Core.JumpLists;

namespace Launcher.AvaloniaApp;

internal static partial class ShellIcons
{
    private static readonly int[] IcoSizes = [16, 24, 32, 48, 64, 128, 256];
    private static readonly Guid ImageListInterface = new("46EB5926-582E-4017-9FDF-E8998DAA0950");
    private readonly record struct Frame(int Size, byte[] Pixels);

    internal static (string Path, int Index)? CachedJumpListLocation(string target, string? shellParsingName,
        string? appsFolderAumid, string cacheDirectory)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var com = new ComApartment(0);
            if (!com.Usable) return null;
            nint icon = AcquireAutomaticIcon(target, shellParsingName, appsFolderAumid, useImageList: true, out int? imageIndex);
            if (icon == 0)
                icon = AcquireAutomaticIcon(target, shellParsingName, appsFolderAumid, useImageList: false, out _);
            byte[]? original;
            try { original = icon == 0 ? null : Render(icon); }
            finally { if (icon != 0) DestroyIcon(icon); }
            if (original is null || !HasVisiblePixels(original)) return null;

            string path = StoreIco(cacheDirectory, BuildIco(original, imageIndex));
            return (path, 0);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or COMException or NotSupportedException)
        {
            Trace.TraceWarning($"JumpList ICO fallback failed ({ex.GetType().Name}, 0x{ex.HResult:X8}).");
            return null;
        }
    }

    internal static byte[] BuildIco(byte[] original, int? imageIndex = null)
    {
        var available = new SortedDictionary<int, byte[]> { [PixelSize] = original };
        if (imageIndex is int index)
        {
            var baseline = Bounds(original, PixelSize);
            foreach (int tier in new[] { 1, 2, 4 }) // SHIL_SMALL, SHIL_EXTRALARGE, SHIL_JUMBO
            {
                if (SHGetImageList(tier, in ImageListInterface, out nint list) < 0 || list == 0) continue;
                try
                {
                    if (!ImageList_GetIconSize(list, out int width, out int height) || width != height ||
                        width is < 1 or > 256 || available.ContainsKey(width)) continue;
                    nint icon = ImageList_GetIcon(list, index, 1); // ILD_TRANSPARENT
                    if (icon == 0) continue;
                    byte[]? pixels;
                    try { pixels = Render(icon, width); }
                    finally { DestroyIcon(icon); }
                    if (pixels is null || !HasVisiblePixels(pixels)) continue;

                    // Jumbo lists can contain a much smaller icon in a transparent canvas.
                    var bounds = Bounds(pixels, width);
                    if (bounds.Width > 0 && bounds.Height > 0 &&
                        bounds.Width * PixelSize >= baseline.Width * width * 0.7 &&
                        bounds.Height * PixelSize >= baseline.Height * width * 0.7)
                        available.Add(width, pixels);
                }
                finally { Marshal.Release(list); }
            }
        }
        var frames = new Frame[IcoSizes.Length];
        for (int i = 0; i < frames.Length; i++)
        {
            int size = IcoSizes[i];
            if (!available.TryGetValue(size, out byte[]? pixels))
            {
                int sourceSize = available.Keys.FirstOrDefault(candidate => candidate > size, available.Keys.Last());
                pixels = Resize(available[sourceSize], sourceSize, size);
                if (!HasVisiblePixels(pixels))
                    throw new InvalidDataException($"The resized {size}px JumpList icon is transparent.");
            }
            frames[i] = new(size, pixels);
        }
        return EncodeIco(frames);
    }

    internal static string StoreIco(string cacheDirectory, byte[] ico)
    {
        string hash = Convert.ToHexString(SHA256.HashData(ico));
        string path = Path.Combine(cacheDirectory, hash + ".ico");
        if (!Path.IsPathFullyQualified(path) || !IsLocalDrivePath(path) ||
            path.Length > JumpListValidator.MaxPathLength || path.Any(char.IsControl) ||
            path.IndexOfAny(['"', '<', '>', '|', '*', '?']) >= 0)
            throw new IOException("The JumpList icon cache path cannot be used by ShellLink.");

        if (File.Exists(path))
        {
            VerifyCacheFile(path, ico);
            return path;
        }

        Directory.CreateDirectory(cacheDirectory);
        string temporary = Path.Combine(cacheDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        bool ownsTemporary = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                stream.Write(ico);
            }
            try
            {
                File.Move(temporary, path, overwrite: false);
                ownsTemporary = false;
            }
            catch (IOException) when (File.Exists(path))
            {
                VerifyCacheFile(path, ico);
            }
            return path;
        }
        finally
        {
            if (ownsTemporary)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"JumpList ICO temporary file cleanup failed (0x{ex.HResult:X8}).");
                }
            }
        }
    }

    private static void VerifyCacheFile(string path, ReadOnlySpan<byte> expected)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length != expected.Length)
            throw new InvalidDataException("The cached JumpList icon has an unexpected length.");

        Span<byte> buffer = stackalloc byte[4096];
        while (!expected.IsEmpty)
        {
            var chunk = buffer[..Math.Min(buffer.Length, expected.Length)];
            stream.ReadExactly(chunk);
            if (!chunk.SequenceEqual(expected[..chunk.Length]))
                throw new InvalidDataException("The cached JumpList icon does not match its content hash.");
            expected = expected[chunk.Length..];
        }
    }

    private static (int Width, int Height) Bounds(byte[] pixels, int size)
    {
        int minX = size, minY = size, maxX = -1, maxY = -1;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            if (pixels[(y * size + x) * 4 + 3] < 16) continue;
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }
        return (Math.Max(0, maxX - minX + 1), Math.Max(0, maxY - minY + 1));
    }

    private static byte[] Resize(byte[] pixels, int from, int to)
    {
        // Filter premultiplied BGRA, using a wider kernel for downsampling.
        var horizontal = new double[from * to * 4];
        var output = new byte[to * to * 4];
        for (int i = 0; i < to; i++)
        {
            double center = (i + 0.5) * from / to - 0.5;
            double scale = Math.Max(1, (double)from / to);
            int first = (int)Math.Ceiling(center - 3 * scale);
            int last = (int)Math.Floor(center + 3 * scale);
            double[] weights = Enumerable.Range(first, last - first + 1)
                .Select(j => Sinc((j - center) / scale) * Sinc((j - center) / (3 * scale))).ToArray();
            double total = weights.Sum();
            for (int y = 0; y < from; y++)
            for (int channel = 0; channel < 4; channel++)
            for (int j = first; j <= last; j++)
                horizontal[(y * to + i) * 4 + channel] += pixels[(y * from + Math.Clamp(j, 0, from - 1)) * 4 + channel] * weights[j - first] / total;
        }
        for (int y = 0; y < to; y++)
        {
            double center = (y + 0.5) * from / to - 0.5;
            double scale = Math.Max(1, (double)from / to);
            int first = (int)Math.Ceiling(center - 3 * scale);
            int last = (int)Math.Floor(center + 3 * scale);
            double[] weights = Enumerable.Range(first, last - first + 1)
                .Select(j => Sinc((j - center) / scale) * Sinc((j - center) / (3 * scale))).ToArray();
            double total = weights.Sum();
            for (int x = 0; x < to; x++)
            {
                int offset = (y * to + x) * 4;
                for (int channel = 3; channel >= 0; channel--)
                {
                    double sum = 0;
                    for (int j = first; j <= last; j++)
                        sum += horizontal[(Math.Clamp(j, 0, from - 1) * to + x) * 4 + channel] * weights[j - first];
                    int limit = channel == 3 ? 255 : output[offset + 3];
                    output[offset + channel] = (byte)Math.Clamp((int)Math.Round(sum / total), 0, limit);
                }
            }
        }
        return output;
    }

    private static double Sinc(double x) => Math.Abs(x) < 1e-10 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);

    private static byte[] EncodeIco(Frame[] frames)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)frames.Length);
        int offset = 6 + 16 * frames.Length;
        foreach (Frame frame in frames)
        {
            byte dimension = frame.Size == 256 ? (byte)0 : (byte)frame.Size;
            writer.Write(dimension);
            writer.Write(dimension);
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            int length = FrameLength(frame.Size);
            writer.Write(length);
            writer.Write(offset);
            offset += length;
        }
        foreach (Frame frame in frames) WriteFrame(writer, frame);
        return stream.ToArray();
    }

    private static void WriteFrame(BinaryWriter writer, Frame frame)
    {
        // 32-bit straight BGRA DIB and a 1-bit AND mask, both bottom-up.
        int size = frame.Size;
        byte[] premultiplied = frame.Pixels;
        int xorBytes = size * size * 4;
        int maskStride = MaskStride(size);
        int maskBytes = size * maskStride;
        writer.Write(40);
        writer.Write(size);
        writer.Write(size * 2);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write(xorBytes);
        writer.Write(new byte[16]);

        var mask = new byte[maskBytes];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int offset = ((size - 1 - y) * size + x) * 4;
                int alpha = premultiplied[offset + 3];
                if (alpha == 0)
                    mask[y * maskStride + x / 8] |= (byte)(0x80 >> (x % 8));
                for (int channel = 0; channel < 3; channel++)
                    writer.Write(alpha == 0 ? (byte)0 : (byte)((premultiplied[offset + channel] * 255 + alpha / 2) / alpha));
                writer.Write((byte)alpha);
            }
        }
        writer.Write(mask);
    }

    private static int MaskStride(int size) => ((size + 31) / 32) * 4;
    private static int FrameLength(int size) => 40 + size * (size * 4 + MaskStride(size));

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetImageList(int tier, in Guid iid, out nint list);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool ImageList_GetIconSize(nint list, out int width, out int height);
    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint ImageList_GetIcon(nint list, int index, uint flags);
}
