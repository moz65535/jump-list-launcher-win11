using System.Collections.Immutable;
using System.Text.Json.Serialization;
using ShellInterop.Core.JumpLists;

namespace Launcher.AvaloniaApp;

internal sealed record DirectJumpListSettings(
    [property: JsonRequired] ImmutableArray<OwnedJumpList> JumpLists,
    [property: JsonConverter(typeof(JsonStringEnumConverter<LauncherTheme>))]
    LauncherTheme Theme = LauncherTheme.System,
    ImmutableArray<string>? EmojiPalette = null,
    bool AutoShellSync = false)
{
    internal static DirectJumpListSettings Initial() => new([OwnedJumpList.Create("JumpList 1")]);

    // The caller must establish eligibility against the durable Shell success record.
    internal DirectJumpListSettings RemoveAfterShellEligibilityConfirmed(Guid id)
    {
        if (JumpLists.Length <= 1)
            throw new InvalidDataException("最後の JumpList は削除できません。");

        var remaining = JumpLists.RemoveAll(list => list.Id == id);
        if (remaining.Length == JumpLists.Length)
            throw new InvalidDataException("削除対象の JumpList がありません。");

        return this with { JumpLists = remaining };
    }

    internal DirectJumpListSettings RenameJumpList(Guid id, string name)
    {
        var list = JumpLists.FirstOrDefault(list => list.Id == id)
            ?? throw new InvalidDataException("名称変更対象の JumpList がありません。");
        var updated = this with { JumpLists = JumpLists.Replace(list, list with { Name = NormalizeName(name) }) };
        updated.Validate();
        return updated;
    }

    internal void Validate()
    {
        if (JumpLists.IsDefaultOrEmpty || !Enum.IsDefined(Theme) ||
            (EmojiPalette is { } palette && (palette.IsDefault ||
                palette.Any(entry => string.IsNullOrWhiteSpace(entry) || entry.Any(char.IsWhiteSpace)))))
            throw new InvalidDataException("アプリ設定または JumpList の構造が不正です。");

        var listIds = new HashSet<Guid>();
        var categoryIds = new HashSet<Guid>();
        var entryIds = new HashSet<Guid>();
        var listNames = new HashSet<string>(LauncherNames.Comparer);
        foreach (var list in JumpLists)
        {
            if (list is null || list.Id == Guid.Empty || !listIds.Add(list.Id) ||
                !ValidName(list.Name) || !listNames.Add(list.Name) ||
                list.Categories.IsDefault || list.Tasks is null)
                throw new InvalidDataException("JumpList の ID、名称、または所有構造が不正です。");

            var categoryNames = new HashSet<string>(LauncherNames.Comparer);
            foreach (var category in list.Categories)
            {
                if (category is null || category.Id == Guid.Empty || !categoryIds.Add(category.Id) ||
                    !ValidName(category.Name) || category.Name.Length > JumpListValidator.MaxCategoryNameLength ||
                    !categoryNames.Add(category.Name))
                    throw new InvalidDataException("カスタムカテゴリの ID または名称が不正です。");

                ValidateEntries(category.Items, entryIds, allowSeparators: false);
            }
            ValidateEntries(list.Tasks.Items, entryIds, allowSeparators: true);
        }
    }

    private static bool ValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name == name.Trim() && !name.Any(char.IsControl);

    internal static string NormalizeName(string? name, int maxLength = int.MaxValue)
    {
        string? trimmed = name?.Trim();
        if (!ValidName(trimmed) || trimmed!.Length > maxLength)
            throw new InvalidDataException("名称が空、長すぎる、または制御文字を含んでいます。");
        return trimmed;
    }

    private static void ValidateEntries(ImmutableArray<OwnedEntry> entries, HashSet<Guid> ids, bool allowSeparators)
    {
        if (entries.IsDefault)
            throw new InvalidDataException("アイテム配列がありません。");

        foreach (var entry in entries)
        {
            if (entry is null || entry.Id == Guid.Empty || !ids.Add(entry.Id))
                throw new InvalidDataException("アイテムまたは区切り線の ID が不正です。");

            switch (entry)
            {
                case OwnedSeparator when allowSeparators:
                    break;
                case OwnedLink link when link.HasValidLaunchAttributes():
                    break;
                default:
                    throw new InvalidDataException("アイテムの種別、配置先、または起動属性が不正です。");
            }
        }
    }
}

internal sealed record OwnedJumpList(Guid Id, string Name,
    [property: JsonRequired] ImmutableArray<OwnedCategory> Categories,
    [property: JsonRequired] OwnedTasks Tasks)
{
    internal static OwnedJumpList Create(string name) =>
        new(Guid.NewGuid(), DirectJumpListSettings.NormalizeName(name), [], new([]));

    internal OwnedJumpList Duplicate(string name) => new(Guid.NewGuid(), DirectJumpListSettings.NormalizeName(name),
        [.. Categories.Select(category => category.Duplicate(category.Name))],
        new([.. Tasks.Items.Select(item => item.Duplicate())]));

    internal OwnedJumpList RenameCategory(Guid id, string name)
    {
        var category = Categories.FirstOrDefault(category => category.Id == id)
            ?? throw new InvalidDataException("名称変更対象のカテゴリがありません。");
        name = DirectJumpListSettings.NormalizeName(name, JumpListValidator.MaxCategoryNameLength);
        if (Categories.Any(other => other.Id != id && LauncherNames.Comparer.Equals(other.Name, name)))
            throw new InvalidDataException("同じ JumpList 内に同名のカテゴリがあります。");
        return this with { Categories = Categories.Replace(category, category with { Name = name }) };
    }
}

internal sealed record OwnedCategory(Guid Id, string Name,
    [property: JsonRequired] ImmutableArray<OwnedEntry> Items)
{
    internal static OwnedCategory Create(string name) =>
        new(Guid.NewGuid(), DirectJumpListSettings.NormalizeName(name, JumpListValidator.MaxCategoryNameLength), []);

    internal OwnedCategory Duplicate(string name) =>
        Create(name) with { Items = [.. Items.Select(item => item.Duplicate())] };
}

internal sealed record OwnedTasks([property: JsonRequired] ImmutableArray<OwnedEntry> Items);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "Kind")]
[JsonDerivedType(typeof(OwnedLink), "Link")]
[JsonDerivedType(typeof(OwnedSeparator), "Separator")]
internal abstract record OwnedEntry(Guid Id)
{
    internal OwnedEntry Duplicate() => this with { Id = Guid.NewGuid() };
}

internal sealed record OwnedSeparator(Guid Id) : OwnedEntry(Id)
{
    internal static OwnedSeparator Create() => new(Guid.NewGuid());
}

internal sealed record OwnedLink(Guid Id, string Name, string Target, string Arguments = "",
    string WorkingDirectory = "", bool RunAsAdministrator = false, ItemIcon? CustomIcon = null,
    string? ShellParsingName = null, string? AppsFolderAumid = null) : OwnedEntry(Id)
{
    internal static OwnedLink Create(string name, string target) => new(Guid.NewGuid(), name, target);

    internal static OwnedLink FromRegistration(Item item) =>
        new(Guid.NewGuid(), item.Name, item.Target, item.Arguments, item.WorkingDirectory,
            item.RunAsAdministrator, item.CustomIcon, item.ShellParsingName, item.AppsFolderAumid);

    internal bool HasValidLaunchAttributes()
    {
        if (string.IsNullOrWhiteSpace(Name) || Target is null || Arguments is null || WorkingDirectory is null ||
            (CustomIcon is not null && string.IsNullOrWhiteSpace(CustomIcon.Path)))
            return false;

        if (ShellParsingName is null && AppsFolderAumid is null)
            return !string.IsNullOrWhiteSpace(Target);

        if (Target.Length != 0 || Arguments.Length != 0 || WorkingDirectory.Length != 0 || RunAsAdministrator)
            return false;

        return AppsFolderAumid is null
            ? ShellFolder.IsSupported(ShellParsingName)
            : ShellParsingName is null && ShellFolder.IsValidAppId(AppsFolderAumid);
    }
}
