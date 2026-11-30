using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace Launcher.AvaloniaApp;

internal static class DropRegistration
{
    private static readonly DataFormat<byte[]> ShellIdListFormat =
        DataFormat.CreateBytesPlatformFormat("Shell IDList Array");

    internal static bool Accepts(DragEventArgs e) =>
        ((e.DragEffects & DragDropEffects.Copy) != 0 && e.DataTransfer.Formats.Contains(DataFormat.File)) ||
        ((e.DragEffects & (DragDropEffects.Copy | DragDropEffects.Link)) != 0 &&
         e.DataTransfer.Formats.Contains(ShellIdListFormat));

    internal static DragDropEffects Effect(DragDropEffects offered) =>
        (offered & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.Link;

    internal static Item[] Read(IDataTransfer transfer, DragDropEffects effect)
    {
        bool hasFiles = transfer.Formats.Contains(DataFormat.File);
        if (transfer.Formats.Contains(ShellIdListFormat) && transfer.TryGetValue(ShellIdListFormat) is { } data)
        {
            // Preserve native order when virtual Shell items are mixed with file paths.
            var paths = (hasFiles ? transfer.TryGetFiles() : null)?.Select(file => file.TryGetLocalPath()).ToArray();
            return ShellFolder.ReadDrop(data, paths is { Length: > 0 } && paths.All(path => path is not null)
                ? () => ItemRegistration.FromDroppedPaths(paths) : null, allowFileOnly: effect == DragDropEffects.Copy);
        }
        if (effect == DragDropEffects.Copy && hasFiles && transfer.TryGetFiles() is { Length: > 0 } files)
            return ItemRegistration.FromDroppedPaths(files.Select(file => file.TryGetLocalPath()));
        throw new ArgumentException("ファイルのパスまたは Shell の識別情報を取得できません。");
    }
}
