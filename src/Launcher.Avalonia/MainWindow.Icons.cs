using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;

namespace Launcher.AvaloniaApp;

public sealed partial class MainWindow
{
    private const int IconSlotSize = 32;

    private Control BuildItemIcon(string target, string? shellParsingName, ItemIcon? customIcon, string? appsFolderAumid)
    {
        var fallback = new PathIcon
        {
            Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Data = Geometry.Parse("M2,1 L9,1 L13,5 V15 H2 Z M3.5,2.5 V13.5 H11.5 V6 H8 V2.5 Z")
        };
        var image = new Image { IsVisible = false, Stretch = Stretch.Uniform };
        var slot = new Grid
        {
            Width = IconSlotSize, Height = IconSlotSize, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false, Children = { fallback, image }
        };
        CancellationTokenSource? request = null;
        Bitmap? bitmap = null;

        void Release(object? sender, EventArgs e)
        {
            Closed -= Release;
            request?.Cancel();
            request?.Dispose();
            request = null;
            image.Source = null;
            bitmap?.Dispose();
            bitmap = null;
            image.IsVisible = false;
            fallback.IsVisible = true;
        }

        slot.DetachedFromVisualTree += Release;
        slot.AttachedToVisualTree += async (_, _) =>
        {
            if (closing || request is not null) return;
            if (customIcon is null && shellParsingName is null && appsFolderAumid is null && ShellIcons.FileTarget(target) is null) return;
            request = new();
            Closed += Release;
            var token = request.Token;
            try
            {
                await iconWorker.WaitAsync(token);
                byte[]? pixels;
                try { pixels = await Task.Run(() => ShellIcons.ReadPixels(target, shellParsingName, customIcon, appsFolderAumid), token); }
                finally { iconWorker.Release(); }

                if (pixels is null || token.IsCancellationRequested) return;
                bitmap = IconBitmap.Create(pixels);
                image.Source = bitmap;
                image.IsVisible = true;
                fallback.IsVisible = false;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
            {
                System.Diagnostics.Trace.TraceWarning("Item icon could not be displayed: " + ex.Message);
            }
        };
        return slot;
    }
}

internal static class IconBitmap
{
    internal static Bitmap Create(byte[] pixels)
    {
        const int size = ShellIcons.PixelSize;
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            return new Bitmap(PixelFormats.Bgra8888, AlphaFormat.Premul, pin.AddrOfPinnedObject(),
                new PixelSize(size, size), new Vector(96, 96), size * 4);
        }
        finally { pin.Free(); }
    }
}
