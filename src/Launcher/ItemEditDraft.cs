using System.ComponentModel;
using System.Globalization;
using System.IO;

namespace Launcher;

// A field buffer inside the shared settings draft. No persistence or launch side effects.
public sealed class ItemEditDraft : INotifyPropertyChanged, IDataErrorInfo
{
    private readonly LauncherItem original;
    public LauncherItem Value { get; private set; }
    public bool IsNew { get; }
    public string EditorTitle => IsNew ? "アイテムの追加" : "アイテムの編集";
    private bool showErrors;
    private string indexText;
    public ItemEditDraft(LauncherItem item, bool isNew = false)
    { original = Value = item; IsNew = isNew; indexText = item.Icon.ResourceIndex.ToString(CultureInfo.InvariantCulture); }
    public static ItemEditDraft Create(Guid groupId, int order) => new(new LauncherItem
    { Id = Guid.NewGuid(), GroupId = groupId, Order = order, Name = "", TargetType = TargetType.Executable, Target = "" }, true);
    // Explicit selection only; typing in Target never changes Name or TargetType.
    public void SelectTarget(ItemTargetSelection selection) => Set(Value with
    { Name = IsNew ? selection.Name : Name, TargetType = selection.TargetType, Target = selection.Target });

    // A cancelled dialog returns null and leaves the entire field buffer untouched.
    public bool TrySelectTarget(string? path, out string error)
    {
        error = "";
        if (path is null) return false;
        if (!ItemTargetSelection.TryCreate([path], out var selection, out error)) return false;
        SelectTarget(selection!);
        return true;
    }

    public bool HasChanges => IsNew || Value != original || indexText != original.Icon.ResourceIndex.ToString(CultureInfo.InvariantCulture);
    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? Changed;
    private void Set(LauncherItem value)
    {
        if (Value == value) return;
        Value = value;
        Notify();
    }
    private void Notify()
    { PropertyChanged?.Invoke(this, new(null)); Changed?.Invoke(this, EventArgs.Empty); }
    public string Name { get => Value.Name; set => Set(Value with { Name = value }); }
    public string Target { get => Value.Target; set => Set(Value with { Target = value }); }
    public TargetType TargetType { get => Value.TargetType; set => Set(Value with { TargetType = value }); }
    public string? Description { get => Value.Description; set => Set(Value with { Description = value }); }
    public string Arguments { get => Value.Arguments; set => Set(Value with { Arguments = value }); }
    public string? WorkingDirectory { get => Value.WorkingDirectory; set => Set(Value with { WorkingDirectory = value }); }
    public bool Enabled { get => Value.Enabled; set => Set(Value with { Enabled = value }); }
    public bool RunAsAdministrator { get => Value.RunAsAdministrator; set => Set(Value with { RunAsAdministrator = value }); }
    public LaunchWindowState WindowState { get => Value.WindowState; set => Set(Value with { WindowState = value }); }
    public ShortcutMode ShortcutMode { get => Value.ShortcutMode; set => Set(Value with { ShortcutMode = value }); }
    public string? SourceShortcutPath { get => Value.SourceShortcutPath; set => Set(Value with { SourceShortcutPath = value }); }
    public IconMode IconMode { get => Value.Icon.Mode; set => Set(Value with { Icon = Value.Icon with { Mode = value } }); }
    public string? IconPath { get => Value.Icon.Path; set => Set(Value with { Icon = Value.Icon with { Path = value } }); }
    public string ResourceIndexText
    {
        get => indexText;
        set
        {
            if (value == indexText) return;
            indexText = value;
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
                Value = Value with { Icon = Value.Icon with { ResourceIndex = index } };
            Notify();
        }
    }
    public bool IsExecutable => TargetType == TargetType.Executable;
    public bool IsShortcut => TargetType == TargetType.Shortcut;
    public bool AllowsAdministrator => IsExecutable || IsShortcut;
    public string TargetHint => TargetType switch
    {
        TargetType.Executable => "絶対パスの .exe（存在は起動時に確認）",
        TargetType.Shortcut => "絶対パスの .lnk。Reference のみ実行対応。",
        TargetType.InternetShortcut => "絶対パスの .url（存在は起動時に確認）",
        TargetType.Uri => "絶対 URI（https:、mailto: など）",
        TargetType.Folder => "フォルダーの絶対パス（存在は起動時に確認）",
        TargetType.KnownFolder => "KnownFolder の空ではない GUID（D / B 形式）",
        _ => "Shell 名前空間（shell:Downloads、::{GUID} など）"
    };

    public IReadOnlyList<SettingsError> Validate()
    {
        // Reuse the schema validator; target syntax is checked without probing the filesystem.
        var settings = new LauncherSettings { SchemaVersion = 1, Groups = [new LauncherGroup
            { Id = Value.GroupId, Name = "validation", Order = 0 }], Items = [Value], ActiveGroupId = Value.GroupId, AppSettings = new() };
        var errors = SettingsValidation.Validate(settings).Select(e => e with { Path = e.Path.Replace("$.items[0].", "") }).ToList();
        void Error(string field, string message) => errors.Add(new(field, "InvalidInput", message));
        if (string.IsNullOrWhiteSpace(Name)) Error("name", "名前を入力してください。");
        if (Name.Length > SettingsValidation.MaximumTextLength) Error("name", $"名前は {SettingsValidation.MaximumTextLength} 文字以内です。");
        var target = Target;
        bool Absolute(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl) && Path.IsPathFullyQualified(value);
        if (TargetType is TargetType.Executable or TargetType.Shortcut or TargetType.InternetShortcut or TargetType.Folder)
        {
            var extension = TargetType switch { TargetType.Executable => ".exe", TargetType.Shortcut => ".lnk", TargetType.InternetShortcut => ".url", _ => null };
            if (!Absolute(target) || extension is not null && !string.Equals(Path.GetExtension(target), extension, StringComparison.OrdinalIgnoreCase))
                Error("target", "絶対パス" + (extension is null ? "" : $"の {extension}") + " を入力してください。");
        }
        if (TargetType == TargetType.Uri && !ItemLaunchService.IsUriSyntaxValid(target)) Error("target", "正しい絶対 URI を入力してください。");
        if (TargetType == TargetType.KnownFolder && (target.Any(char.IsWhiteSpace) || target.Any(char.IsControl) ||
            !(Guid.TryParseExact(target, "D", out var id) || Guid.TryParseExact(target, "B", out id)) || id == Guid.Empty))
            Error("target", "空ではない KnownFolder GUID（D / B 形式）を入力してください。");
        if (TargetType == TargetType.ShellItem && !ShellParsingName.IsValid(target)) Error("target", "shell:名前 または ::{GUID} の形式で指定してください。");
        if (Arguments.Contains('\0')) Error("arguments", "引数に NUL 文字は使用できません。");
        if (IsExecutable && target.Length + Arguments.Length + 4 > 32767) Error("arguments", "起動コマンドが長すぎます。");
        if (IsExecutable && !string.IsNullOrEmpty(WorkingDirectory) && !Absolute(WorkingDirectory)) Error("workingDirectory", "作業ディレクトリは絶対パスで指定してください。");
        if (!IsExecutable && (Arguments != "" || !string.IsNullOrEmpty(WorkingDirectory) || WindowState != LaunchWindowState.Normal))
            Error("targetType", "この種類では引数・作業ディレクトリ・起動状態の上書きは使えません。「使わない設定を解除」で明示的に取り消せます。");
        if (!AllowsAdministrator && RunAsAdministrator) Error("runAsAdministrator", "管理者実行は Executable / Shortcut のみ対応しています。");
        if (ShortcutMode != ShortcutMode.Reference) Error("shortcutMode", "Import は実行未対応です。Reference を指定してください。");
        if (!string.IsNullOrEmpty(SourceShortcutPath) && (!IsShortcut || !string.Equals(SourceShortcutPath, target, StringComparison.OrdinalIgnoreCase)))
            Error("sourceShortcutPath", "元リンクのパスは Shortcut の起動対象と同じ値、または空にしてください。");
        if (!int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) Error("icon.resourceIndex", "アイコン番号は整数で指定してください（負数も可）。");
        return errors;
    }
    public bool TryAccept(out LauncherItem item)
    { showErrors = true; Notify(); item = Value; return Validate().Count == 0; }
    public void ClearUnusedOptions()
    {
        Set(Value with { Arguments = IsExecutable ? Arguments : "", WorkingDirectory = IsExecutable ? WorkingDirectory : null,
            WindowState = IsExecutable ? WindowState : LaunchWindowState.Normal,
            RunAsAdministrator = AllowsAdministrator && RunAsAdministrator, SourceShortcutPath = null,
            ShortcutMode = ShortcutMode.Reference });
    }
    public string ErrorSummary => showErrors ? string.Join("\n", Validate().Select(e => $"{e.Path}: {e.Message}").Distinct()) : "";
    public string NameError => this[nameof(Name)];
    public string TargetError => this[nameof(Target)];
    public string TargetTypeError => this[nameof(TargetType)];
    public string DescriptionError => this[nameof(Description)];
    public string ArgumentsError => this[nameof(Arguments)];
    public string WorkingDirectoryError => this[nameof(WorkingDirectory)];
    public string IconPathError => this[nameof(IconPath)];
    public string ResourceIndexTextError => this[nameof(ResourceIndexText)];
    public string SourceShortcutPathError => this[nameof(SourceShortcutPath)];
    public string Error => ErrorSummary;
    public string this[string columnName] => !showErrors ? "" : string.Join("\n", Validate().Where(e =>
        e.Path.Equals(columnName switch { nameof(IconPath) => "icon.path", nameof(IconMode) => "icon.mode",
            nameof(ResourceIndexText) => "icon.resourceIndex", _ => char.ToLowerInvariant(columnName[0]) + columnName[1..] }, StringComparison.Ordinal)).Select(e => e.Message).Distinct());
}
