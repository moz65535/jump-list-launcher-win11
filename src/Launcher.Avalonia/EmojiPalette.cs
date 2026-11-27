namespace Launcher.AvaloniaApp;

// Ordered list of user-editable symbol strings. Entries are kept verbatim: no normalization,
// splitting or emoji validation, so surrogate pairs, variation selectors and ZWJ sequences survive.
internal static class EmojiPalette
{
    internal static readonly IReadOnlyList<string> Defaults =
    [
        // Files and documents
        "📁", "📂", "🗂️", "📄", "📌", "📚", "📝", "📦", "📅", "📋",
        // PC and system
        "💻", "🖥️", "🌐", "📧", "⚙️", "🛠️", "🔧", "💡", "🔍", "🔒", "🔑", "💾", "🖨️", "☁️", "📱",
        // Life and hobbies
        "🏠", "💼", "🎮", "🎵", "🎬", "📷", "🚗", "🛒", "🎨", "🎧", "💰", "🚀",
        // Color labels
        "🔴", "🟠", "🟡", "🟢", "🔵", "🟣", "🟤", "⚪", "⚫",
        // General symbols
        "⭐", "★", "☆", "◆", "◇", "■", "□", "●", "○", "◎", "▶", "▷", "※", "【】"
    ];

    // Entries are separated by any whitespace; order and duplicates are preserved.
    internal static List<string> Parse(string? text) =>
        (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();

    internal static string Format(IEnumerable<string> items) =>
        string.Join("\n", items.Chunk(10).Select(row => string.Join(' ', row)));

    // Indices are UTF-16 offsets, the same unit TextBox uses for caret and selection.
    internal static (string Text, int Caret) Insert(string? text, int selectionStart, int selectionEnd, string insert)
    {
        text ??= "";
        int start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, text.Length);
        return (string.Concat(text.AsSpan(0, start), insert, text.AsSpan(end)), start + insert.Length);
    }
}
