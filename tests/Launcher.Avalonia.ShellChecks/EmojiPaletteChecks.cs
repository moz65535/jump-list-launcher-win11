#if LAUNCHER_GENERAL && !LAUNCHER_GENERAL_SHELL_TEST
using Launcher.AvaloniaApp;
using System.Text.Json.Nodes;

internal static class EmojiPaletteChecks
{
    private static readonly string[] Tricky = ["📁", "🛠️", "👨‍💻", "👍🏽", "🇯🇵", "◆", "【】"];

    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("jll-emoji-palette-");
        try
        {
            string path = Path.Combine(root.FullName, "settings.json");
            var store = new SettingsStore(path);
            var settings = store.Load();
            var group = settings.Groups[0];

            // Defaults: exactly the 60 specified entries in order (VS16 entries written as escapes on purpose).
            string[] expected =
            [
                "📁", "📂", "🗂️", "📄", "📌", "📚", "📝", "📦", "📅", "📋",
                "💻", "🖥️", "🌐", "📧", "⚙️", "🛠️", "🔧", "💡", "🔍", "🔒", "🔑", "💾", "🖨️", "☁️", "📱",
                "🏠", "💼", "🎮", "🎵", "🎬", "📷", "🚗", "🛒", "🎨", "🎧", "💰", "🚀",
                "🔴", "🟠", "🟡", "🟢", "🔵", "🟣", "🟤", "⚪", "⚫",
                "⭐", "★", "☆", "◆", "◇", "■", "□", "●", "○", "◎", "▶", "▷", "※", "【】"
            ];
            Check(expected.Length == 60 && EmojiPalette.Defaults.SequenceEqual(expected, StringComparer.Ordinal),
                "defaults are the 60 specified entries in order");

            // A: missing property -> 60 defaults; no property is written for an untouched palette.
            Check(settings.EmojiPalette is null && settings.EffectiveEmojiPalette.Count == 60 &&
                settings.EffectiveEmojiPalette.SequenceEqual(EmojiPalette.Defaults), "missing palette uses the 60 defaults");

            // An explicitly saved legacy 30-entry list is a user setting and stays untouched.
            var legacy = EmojiPalette.Defaults.Take(30).ToList();
            settings.EmojiPalette = legacy;
            store.Save(settings);
            Check(store.Load().EmojiPalette!.SequenceEqual(legacy), "saved 30-entry list is kept as is");
            settings.EmojiPalette = null;
            store.Save(settings);
            Check(!JsonNode.Parse(File.ReadAllText(path))!.AsObject().ContainsKey("EmojiPalette"),
                "untouched palette is not written");

            // B/A2/A3: multi-code-point strings, order and duplicates survive save and reload.
            settings.EmojiPalette = EmojiPalette.Parse(" 👨‍💻\n\n👍🏽  🇯🇵 ◆\t【】 🛠️ 📁 ◆ ");
            Check(settings.EmojiPalette.SequenceEqual(["👨‍💻", "👍🏽", "🇯🇵", "◆", "【】", "🛠️", "📁", "◆"]),
                "parse splits only on whitespace and keeps order, duplicates and code points");
            store.Save(settings);
            var reloaded = store.Load();
            Check(reloaded.EmojiPalette!.SequenceEqual(settings.EmojiPalette), "palette round trips exactly");
            Check(Tricky.All(item => EmojiPalette.Parse(item)[0] == item), "tricky strings are not split");
            Check(EmojiPalette.Parse(EmojiPalette.Format(Tricky)).SequenceEqual(Tricky), "format and parse round trip");

            // A4: an explicit empty list stays empty.
            reloaded.EmojiPalette = [];
            store.Save(reloaded);
            reloaded = store.Load();
            Check(reloaded.EmojiPalette is { Count: 0 } && reloaded.EffectiveEmojiPalette.Count == 0,
                "empty palette is kept and defaults are not restored");

            // A5/D1: palette changes leave other settings alone.
            Check(reloaded.Groups.Count == settings.Groups.Count && reloaded.Groups[0].Id == group.Id &&
                reloaded.Groups[0].Items.Single().Name == group.Items.Single().Name, "other settings are unchanged");

            // A6: an unsaved draft changes nothing on disk.
            string before = File.ReadAllText(path);
            _ = EmojiPalette.Parse("x y z");
            Check(File.ReadAllText(path) == before, "parsing a draft does not write");

            // C: insertion at start, middle, end, replacement of a selection and reversed selection.
            Check(EmojiPalette.Insert("", 0, 0, "🛠️") is ("🛠️", 3), "insert into empty");
            Check(EmojiPalette.Insert("abc", 0, 0, "★") is ("★abc", 1), "insert at start");
            Check(EmojiPalette.Insert("abc", 1, 1, "★") is ("a★bc", 2), "insert in middle");
            Check(EmojiPalette.Insert("abc", 3, 3, "★") is ("abc★", 4), "insert at end");
            Check(EmojiPalette.Insert("a📁c", 1, 3, "◆") is ("a◆c", 2), "selection replaced across a surrogate pair");
            Check(EmojiPalette.Insert("abc", 2, 0, "★") is ("★c", 1), "reversed selection replaced");
            Check(EmojiPalette.Insert("ab", 9, 9, "👨‍💻") is ("ab👨‍💻", 7), "out of range index is clamped");

            Console.WriteLine("PASS: emoji palette settings, Unicode strings and insertion");
        }
        finally { root.Delete(recursive: true); }
    }

    private static void Check(bool passed, string scenario)
    {
        if (!passed) throw new Exception(scenario);
    }
}
#endif
