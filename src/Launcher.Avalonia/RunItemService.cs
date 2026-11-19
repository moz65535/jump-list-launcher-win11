namespace Launcher.AvaloniaApp;
internal static class RunItemService
{
    internal static Item Resolve(Settings settings, Guid id)
    {
        if (id == Guid.Empty) throw new ArgumentException("アイテム ID が不正です。");
        var matches = settings.Groups.SelectMany(g => g.Items).Where(i => i.Id == id).Take(2).ToArray();
        if (matches.Length != 1) throw new InvalidDataException(matches.Length == 0 ? "登録アイテムが見つかりません。" : "アイテム ID が重複しています。");
        if (matches[0].Kind != "Task") throw new InvalidDataException("実行できないアイテムです。");
        return matches[0];
    }
    internal static string? TryRun(Guid id, SettingsStore store) => TryRun(id, store, ItemLauncher.Start);

    internal static string? TryRun(Guid id, SettingsStore store, Action<Item> start)
    {
        try { start(Resolve(store.LoadExisting(), id)); return null; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        { return "アイテムを起動できません: " + ex.Message; }
    }
    internal static void ReportColdError(string message)
    {
        try { var path = Path.Combine(Path.GetDirectoryName(SettingsStore.DefaultPath)!, "run-item-errors.log"); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.AppendAllText(path, DateTimeOffset.Now.ToString("O") + " " + message + Environment.NewLine); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceError(message); }
    }
}
