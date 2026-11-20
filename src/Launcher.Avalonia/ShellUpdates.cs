using ShellInterop.Core.JumpLists;
using System.Text.Json;
#if LAUNCHER_GENERAL_SHELL_TEST
using DeleteConfirmation = Launcher.AvaloniaApp.GeneralShellOwner;
#elif LAUNCHER_GENERAL
using DeleteConfirmation = Launcher.AvaloniaApp.GeneralDeleteConfirmation;
#endif
namespace Launcher.AvaloniaApp;

internal sealed class ShellUpdates
{
    private readonly Action<string> status;
    private readonly Func<ShellSession> sessionFactory;
    private readonly Settings settings;
    private readonly SettingsStore store;
    private readonly Func<bool> canUseSettings;
    internal ShellUpdates(Settings settings, SettingsStore store, Action<string> status,
        Func<ShellSession>? sessionFactory = null, Func<bool>? canUseSettings = null)
    {
        this.settings = settings;
        this.store = store;
        this.status = status;
        this.sessionFactory = sessionFactory ?? (() => new ShellSession());
        this.canUseSettings = canUseSettings ?? (() => true);
    }

    internal JumpListApplyResult? LastApplyResult { get; private set; }
    internal JumpListDisplayMode EffectiveDisplayMode => LastApplyResult?.EffectiveDisplayMode ?? JumpListDisplayMode.None;
    internal JumpListFallbackReason FallbackReason => LastApplyResult?.FallbackReason ?? JumpListFallbackReason.None;
    internal bool CategoryDeferredForSeparators { get; private set; }
    internal int LastCategoryCount { get; private set; }
    internal bool MultipleCategoriesEmpty { get; private set; }
    internal bool IsBusy => busy;
    private bool busy;
#if !LAUNCHER_GENERAL || LAUNCHER_GENERAL_SHELL_TEST
    private bool blocked;
#endif
    internal enum GateResult { Unchecked, Pass, Blocked }
    internal GateResult GateState { get; private set; } = GateResult.Unchecked;
    internal string? LastCheckDetail { get; private set; }

    internal bool CheckConditions() => CheckConditions(session => session.CheckConditions());

    internal bool CheckDeleteConditions() =>
        CheckConditions(session => session.CheckConditions(delete: true)) || ReportRefusal("削除");

    private bool CheckConditions(Action<ShellSession> check)
    {
        if (busy) return false;
#if !LAUNCHER_GENERAL || LAUNCHER_GENERAL_SHELL_TEST
        if (blocked) return false;
#endif

        try
        {
            if (!Program.ShellMode) throw new ShellRefusedException(ShellRefusal.OperationNotPermitted);
            check(sessionFactory());
            GateState = GateResult.Pass;
            LastCheckDetail = null;
            return true;
        }
        catch (ShellRefusedException ex)
        {
            GateState = GateResult.Blocked;
            LastCheckDetail = ex.Message;
            return false;
        }
    }
#if LAUNCHER_GENERAL && (!LAUNCHER_GENERAL_SHELL_TEST || LAUNCHER_GENERAL_SHELL_TEST_DELETE)
    internal DeleteConfirmation? PrepareDelete()
    {
        DeleteConfirmation? confirmation = null;
        if (!CheckConditions(session => confirmation = session.PrepareDelete()))
            ReportRefusal("削除");
        return confirmation;
    }
#endif
    internal Task<bool> UpdateAsync(Group? group) => UpdateCoreAsync(group, null);

    // Explicit operation for an excluded item in the current group.
    internal Task<bool> RestoreItemAsync(Group group, Guid itemId)
    {
#if LAUNCHER_GENERAL_SHELL_TEST
        status("この試験構成では項目の再表示を実行できません。");
        return Task.FromResult(false);
#else
        if (settings.SelectedGroupId == group.Id) return UpdateCoreAsync(group, itemId);
        status("選択中のグループの項目だけを再表示できます。");
        return Task.FromResult(false);
#endif
    }

    private async Task<bool> UpdateCoreAsync(Group? group, Guid? restoreId)
    {
        if (!CheckConditions()) return ReportRefusal("更新");
        busy = true;
#if LAUNCHER_DEVELOPMENT_VM
        VmGate.Armed = true;
#endif
        try
        {
            ApplyPlan plan;
            try { plan = PrepareApply(group); }
            catch (InvalidDataException ex) { status("JumpList を更新できません: " + ex.Message); return false; }
            if (restoreId is Guid id)
            {
                FindExcludedItem(group!.Id, id);
                if (plan.Definition.RemovedDestinationTracking?.ExcludedDestinationKeys.Contains(Key(id)) != true)
                    throw new InvalidOperationException("保存済みの除外項目だけを再表示できます。");
            }

            var result = await ApplyAsync(plan);
#if !LAUNCHER_GENERAL_SHELL_TEST
            if (ShellSession.IsPending(result))
            {
                PersistNewRemovals(result);
                if (restoreId is not null)
                {
                    status("新たな削除を保存しました。再表示は除外を維持したまま停止しました。");
                    return false;
                }
                plan = PrepareApply(group);
                result = await ApplyAsync(plan);
            }
            else if (restoreId is Guid itemId && IsApplied(result))
            {
                if (settings.SelectedGroupId != group!.Id)
                {
                    status("選択グループが変わったため、除外を維持して再表示を停止しました。");
                    return false;
                }
                // Commit consumed the removed list with the item still excluded. Store the release
                // intent before registering it. Interrupted restores remain excluded in ordinary updates.
                var item = FindExcludedItem(group.Id, itemId);
                PersistVisibility([item], JumpListItemVisibility.RestorePending);
                plan = PrepareApply(group, itemId);
                if (!ContainsItem(plan.Definition, itemId))
                    throw new InvalidOperationException("再表示対象が現在の JumpList 登録範囲にありません。");

                result = await ApplyAsync(plan);
                if (IsApplied(result))
                {
                    if (!ContainsItem(plan.Definition, itemId, result.EffectiveDisplayMode))
                    {
                        status("現在の表示方式に再表示対象がないため、除外を維持しました。");
                        return false;
                    }
                    PersistVisibility([FindExcludedItem(group.Id, itemId)], JumpListItemVisibility.Visible);
                }
            }
#endif

            if (IsApplied(result))
            {
                var details = new List<string> { "画面表示未確認" };
                if (restoreId is not null) details.Add("再表示の設定を保存済み");
                status($"Shell 更新: 成功（{string.Join("、", details)}）");
                return true;
            }
#if !LAUNCHER_GENERAL_SHELL_TEST
            if (!ShellSession.IsPending(result))
#endif
            {
                BlockOperations($"{result.Status} / {result.ShellState}");
            }
            status($"Shell 更新停止: {result.Status} / {result.ShellState}");
            return false;
        }
        catch (Exception ex) { BlockOperations(ex.Message); status("Shell 更新失敗: " + ex.Message); return false; }
        finally
        {
#if LAUNCHER_DEVELOPMENT_VM
            VmGate.Armed = false;
#endif
            busy = false;
        }
    }

    private static bool IsApplied(JumpListApplyResult result) =>
        result.Succeeded && result.ShellState == JumpListShellState.Applied;

    private ApplyPlan PrepareApply(Group? requestedGroup, Guid? restoring = null)
    {
        RequireUsableSettings();
        var group = requestedGroup;
#if LAUNCHER_GENERAL
        var saved = store.LoadForShell();
        if (requestedGroup?.Id != saved.SelectedGroupId)
            throw new InvalidDataException("Shell 更新の前に対象グループの選択を保存してください。");
        group = requestedGroup is null ? null : saved.Groups.SingleOrDefault(g => g.Id == requestedGroup.Id)
            ?? throw new InvalidDataException("選択したグループが保存済み設定にありません。");
        if (restoring is Guid id && !group!.Items.Any(i => i.Id == id && i.JumpListVisibility == JumpListItemVisibility.RestorePending))
            throw new InvalidOperationException("再表示の準備状態が保存されていません。");
#else
        Settings? saved = null;
        if (settings.RemovedDestinationTrackingEnabled)
        {
            // Only persisted visibility can authorize CommitList to consume a removal.
            saved = store.LoadExisting();
            if (!saved.RemovedDestinationTrackingEnabled || saved.DisplayMode != settings.DisplayMode)
                throw new InvalidOperationException("表示方式と削除追跡の設定を先に保存してください。");
            group = requestedGroup is null ? null : saved.Groups.SingleOrDefault(g => g.Id == requestedGroup.Id)
                ?? throw new InvalidOperationException("選択したグループが保存済み設定にありません。");
            if (restoring is Guid id && !group!.Items.Any(i => i.Id == id && i.JumpListVisibility == JumpListItemVisibility.RestorePending))
                throw new InvalidOperationException("再表示の準備状態が保存されていません。");
        }
#endif

        var plan = BuildPlan(group, Environment.ProcessPath!, saved, restoring);
        var errors = JumpListValidator.Validate(plan.Definition);
        if (errors.FirstOrDefault() is { } error)
        {
            string message = error.Code switch
            {
                "Category.NameDuplicate" => "表示対象のグループ名が重複しています（大文字・小文字の違いも含む）。グループ名を変更してください。",
                "Category.NameTooLong" => $"カテゴリ名は {JumpListValidator.MaxCategoryNameLength} 文字以内にしてください。",
                "Category.NameControlChar" => "カテゴリ名に制御文字は使用できません。",
                _ => error.Message
            };
            throw new InvalidDataException(message);
        }
#if LAUNCHER_GENERAL
        return plan with { Revision = store.Revision };
#else
        return plan;
#endif
    }

    private async Task<JumpListApplyResult> ApplyAsync(ApplyPlan plan)
    {
        LastApplyResult = null;
        CategoryDeferredForSeparators = false;
        var definition = plan.IconTargets.Count == 0 ? plan.Definition
            : await Task.Run(() => WithItemIcons(plan.Definition, plan.IconTargets));
        var result = await sessionFactory().ExecuteAsync(definition, canUseSettings(), plan.Revision);
        LastApplyResult = result;
        CategoryDeferredForSeparators = plan.CategoryDeferredForSeparators;
        LastCategoryCount = plan.Definition.Categories.Count;
        MultipleCategoriesEmpty = settings.DisplayMode == LauncherDisplayMode.MultipleCategories && LastCategoryCount == 0;
        return result;
    }

    private void PersistNewRemovals(JumpListApplyResult result)
    {
        var removals = result.RemovedDestinations.Where(r => r.Kind == RemovedDestinationKind.Matched && !r.AlreadyExcluded).ToArray();
        var items = settings.Groups.SelectMany(g => g.Items).Where(i => i.Kind == "Task").ToDictionary(i => Key(i.Id));
        if (removals.Length == 0 || removals.Any(r => r.Confidence != MatchConfidence.Exact || r.Key is null || !items.ContainsKey(r.Key)))
            throw new InvalidDataException("削除項目を設定内で一意に確認できません。");
        PersistVisibility(removals.Select(r => items[r.Key!]).Distinct().ToArray(), JumpListItemVisibility.Excluded);
    }

    private Item FindExcludedItem(Guid groupId, Guid itemId) =>
        settings.Groups.SingleOrDefault(g => g.Id == groupId)?.Items.SingleOrDefault(i =>
            i.Id == itemId && i.Kind == "Task" && i.JumpListVisibility != JumpListItemVisibility.Visible)
        ?? throw new InvalidOperationException("選択グループの除外項目が見つかりません。");

    private void RequireUsableSettings()
    {
        if (!canUseSettings()) throw new InvalidOperationException("設定の読み込みまたは保存が停止しています。");
    }

    private void PersistVisibility(IReadOnlyList<Item> items, JumpListItemVisibility visibility)
    {
        RequireUsableSettings();
        var previous = items.Select(i => i.JumpListVisibility).ToArray();
        foreach (var item in items) item.JumpListVisibility = visibility;
        try { store.Save(settings); }
        catch
        {
            for (int i = 0; i < items.Count; i++) items[i].JumpListVisibility = previous[i];
            throw;
        }
    }

    internal async Task<bool> DeleteAsync(bool confirmed
#if LAUNCHER_GENERAL
        , DeleteConfirmation? confirmation = null
#endif
    )
    {
        if (!confirmed) return false;
        if (!CheckDeleteConditions()) return false;
        busy = true;
#if LAUNCHER_DEVELOPMENT_VM
        VmGate.Armed = true;
#endif
        try
        {
            var result = await sessionFactory().DeleteAsync(confirmed
#if LAUNCHER_GENERAL
                , confirmation
#endif
            );
            if (result.Succeeded && result.ShellState == JumpListShellState.Applied)
            {
                LastApplyResult = null;
                CategoryDeferredForSeparators = false;
                status("カスタム JumpList を削除しました。再登録には明示的な Shell 更新が必要です。"); return true;
            }
            BlockOperations($"{result.Status} / {result.ShellState}");
            status($"Shell 削除失敗: {result.Status} / {result.ShellState}");
            return false;
        }
        catch (Exception ex) { BlockOperations(ex.Message); status("Shell 削除失敗: " + ex.Message); return false; }
        finally
        {
#if LAUNCHER_DEVELOPMENT_VM
            VmGate.Armed = false;
#endif
            busy = false;
        }
    }
    private bool ReportRefusal(string operation)
    {
        string? reason = busy ? "別の Shell 操作が実行中です。" : LastCheckDetail;
        status($"Shell {operation}を中止しました: {reason}");
        return false;
    }

    private void BlockOperations(string reason)
    {
#if !LAUNCHER_GENERAL || LAUNCHER_GENERAL_SHELL_TEST
        blocked = true;
#endif
        GateState = GateResult.Blocked;
        LastCheckDetail = reason;
    }

    private const int MaxGroupItems = JumpListValidator.MaxTasks - 3;
    private sealed record ApplyPlan(JumpListDefinition Definition, bool CategoryDeferredForSeparators,
        Dictionary<string, (string Target, string? ShellName, ItemIcon? CustomIcon)> IconTargets, string? Revision = null);

    private static string Key(Guid id) => id.ToString("N");
    private static string RunArguments(Guid id) => "--run-item " + Key(id);
    private static bool HasSeparator(Group group) => group.Items.Any(i => i.Kind == "Separator");

    private static bool ContainsItem(JumpListDefinition definition, Guid id, JumpListDisplayMode? effective = null) =>
        definition.Tasks.Any(t => t?.Arguments == RunArguments(id)) ||
        (effective switch
        {
            JumpListDisplayMode.TasksFallback => definition.Categories.Any(c => c?.TasksFallback?.Any(e => e?.Key == Key(id)) == true),
            null or JumpListDisplayMode.CategoryAndTasks => definition.Categories.Any(c => c?.Destinations.Any(d => d.Key == Key(id)) == true),
            _ => false
        });

    internal (string Content, Guid? FallbackGroup) SyncKey(Group? group)
    {
        var mode = settings.DisplayMode;
        if (mode != LauncherDisplayMode.MultipleCategories)
            return (JsonSerializer.Serialize(new
            {
                mode, group?.Id, group?.Name,
                Category = mode == LauncherDisplayMode.CustomCategory && group is not null && !HasSeparator(group)
                    ? group.CategoryDisplayName : null,
                Items = group?.Items.OrderBy(i => i.Order).Select(i => new { i.Id, i.Kind, i.Name, i.Target, i.ShellParsingName, i.CustomIcon })
            }), null);

        // Selection only affects the fallback. Keep the primary key stable while browsing groups.
        var groups = settings.Groups.OrderBy(g => g.Order).Select(g => new
        {
            g.Id, g.Name,
            Items = g.Items.Where(i => i.Kind != "Separator").OrderBy(i => i.Order).Select(i => new { i.Id, i.Name, i.Target, i.ShellParsingName, i.CustomIcon })
        });
        return (JsonSerializer.Serialize(new { mode, groups }), group?.Id);
    }

    internal static JumpListDefinition CreateDefinition(Group? group, string executable, Settings? settings = null) =>
        BuildPlan(group, executable, settings, null).Definition;

    private static ApplyPlan BuildPlan(Group? group, string executable, Settings? settings, Guid? restoring)
    {
        if (!Path.IsPathFullyQualified(executable)) throw new ArgumentException("Executable path must be absolute.");
        var mode = settings?.DisplayMode ?? LauncherDisplayMode.Tasks;
        bool multiple = mode == LauncherDisplayMode.MultipleCategories;
        Group[] categoryGroups = mode switch
        {
            LauncherDisplayMode.MultipleCategories => settings!.Groups.OrderBy(g => g.Order).ToArray(),
            LauncherDisplayMode.CustomCategory when group is not null => [group],
            _ => []
        };
        bool deferCategory = mode == LauncherDisplayMode.CustomCategory && group is not null && HasSeparator(group);

        JumpTaskDefinition Link(string title, string arguments) =>
            new() { Title = title, ApplicationPath = executable, Arguments = arguments, IconResourcePath = executable };
        var entries = new List<JumpListEntry>
        {
            JumpListEntry.ForTask(Link(group is not null && !multiple ? "Previous - " + group.Name : "previous", "--previous")),
            JumpListEntry.ForTask(Link("next", "--next")),
            JumpListEntry.ForTask(Link("activate", "--activate"))
        };

        var tracked = settings?.RemovedDestinationTrackingEnabled == true
            ? settings.Groups.SelectMany(g => g.Items).Where(i => i.Kind == "Task").ToArray()
            : [];
        if (tracked.Any(i => i.Id == Guid.Empty) || tracked.Select(i => i.Id).Distinct().Count() != tracked.Length)
            throw new InvalidDataException("削除追跡対象のアイテム ID が不正または重複しています。");
        var excluded = tracked.Where(i => i.JumpListVisibility != JumpListItemVisibility.Visible && i.Id != restoring)
            .Select(i => Key(i.Id)).ToHashSet(StringComparer.Ordinal);

        IEnumerable<Item> Shown(Group g)
        {
            foreach (var item in g.Items.OrderBy(i => i.Order))
            {
                if (item.Id == Guid.Empty || item.Kind is not ("Task" or "Separator"))
                    throw new InvalidDataException("アイテム ID または種類が不正です。");
                if (!excluded.Contains(Key(item.Id))) yield return item;
            }
        }
        var iconTargets = new Dictionary<string, (string Target, string? ShellName, ItemIcon? CustomIcon)>(StringComparer.Ordinal);
        JumpTaskDefinition ItemLink(Item item)
        {
            string arguments = RunArguments(item.Id);
            if (item.CustomIcon is not null || item.ShellParsingName is not null || ShellIcons.FileTarget(item.Target) is not null)
                iconTargets[arguments] = (item.Target, item.ShellParsingName, item.CustomIcon);
            return Link(item.Name, arguments);
        }

        var categories = new List<JumpCategoryDefinition>();
        if (deferCategory || (!multiple && categoryGroups.Length == 0))
        {
            if (group is not null)
                entries.AddRange(Shown(group).Select(i => i.Kind == "Separator"
                    ? JumpListEntry.Separator() : JumpListEntry.ForTask(ItemLink(i))));
        }
        else
        {
            foreach (var categoryGroup in categoryGroups)
            {
                var destinations = Shown(categoryGroup)
                    .Where(i => !multiple || i.Kind != "Separator")
                    .Select(i => new JumpDestinationDefinition { Key = Key(i.Id), Link = ItemLink(i) }).ToArray();
                if (multiple && destinations.Length == 0) continue;
                categories.Add(new()
                {
                    Name = multiple ? categoryGroup.Name : categoryGroup.CategoryDisplayName,
                    Destinations = destinations,
                    TasksFallback = categoryGroup.Id == group?.Id
                        ? destinations.Select(d => JumpListEntry.ForKeyedTask(d.Key, d.Link)).ToArray() : null
                });
            }
        }

        int userTasks = entries.Count(e => !e.IsSeparator) - 3;
        int destinationCount = categories.Sum(c => c.Destinations.Count);
        int fallbackCount = categories.Sum(c => c.TasksFallback?.Count(e => e?.IsSeparator == false) ?? 0);
        if (userTasks + Math.Max(destinationCount, fallbackCount) > MaxGroupItems)
        {
            string reason = deferCategory ? "区切り線を保持するため Tasks を使用しますが、" : "";
            throw new InvalidDataException($"{reason}登録上限の {MaxGroupItems} 項目（固定 Tasks 3 件を除く）を超えています。");
        }

        JumpRemovedDestinationTracking? tracking = null;
        if (settings?.RemovedDestinationTrackingEnabled == true)
        {
            var destinationKeys = categories.SelectMany(c => c.Destinations).Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
            var matchOnly = tracked.Where(i => !destinationKeys.Contains(Key(i.Id)))
                .Select(i => new JumpDestinationMatch(Key(i.Id), RunArguments(i.Id), executable)).ToArray();
            if (matchOnly.Length > JumpListValidator.MaxMatchOnly)
                throw new InvalidDataException("削除追跡対象が ShellInterop の上限を超えています。");
            tracking = new() { ExcludedDestinationKeys = excluded, MatchOnly = matchOnly };
        }

        var definition = multiple
            ? JumpListDefinition.FromEntriesWithCategories(ShellProfile.AppId, entries, categories, tracking)
            : JumpListDefinition.FromEntries(ShellProfile.AppId, entries, categories.SingleOrDefault(), tracking);
        return new(definition, deferCategory, iconTargets);
    }

    internal static JumpListDefinition WithItemIcons(JumpListDefinition definition,
        IReadOnlyDictionary<string, (string Target, string? ShellName, ItemIcon? CustomIcon)> targets)
    {
        var icons = new Dictionary<string, (string Path, int Index)>(StringComparer.Ordinal);
        var resources = new Dictionary<(string Target, string? ShellName, ItemIcon? CustomIcon), (string Path, int Index)?>();
        foreach (var (arguments, target) in targets)
        {
            if (!resources.TryGetValue(target, out var location))
            {
                resources[target] = location = ShellIcons.JumpListLocation(target.Target, target.ShellName, target.CustomIcon);
                if (location is null)
                    System.Diagnostics.Trace.TraceWarning($"JumpList icon resource unavailable for {arguments}; using the launcher icon.");
            }
            if (location is { } icon) icons.Add(arguments, icon);
        }
        if (icons.Count == 0) return definition;

        JumpTaskDefinition UpdateLink(JumpTaskDefinition link) => icons.TryGetValue(link.Arguments, out var icon)
            ? link with { IconResourcePath = icon.Path, IconResourceIndex = icon.Index } : link;

        JumpListEntry? UpdateEntry(JumpListEntry? entry) => entry?.Task is not { } old ? entry :
            entry.Key is { } key ? JumpListEntry.ForKeyedTask(key, UpdateLink(old)) : JumpListEntry.ForTask(UpdateLink(old));

        var updated = JumpListDefinition.FromEntriesWithCategories(definition.AppUserModelId,
            definition.Entries.Select(UpdateEntry), definition.Categories.Select(category => category is null ? null : category with
            {
                Destinations = category.Destinations.Select(d => d with { Link = UpdateLink(d.Link) }).ToArray(),
                TasksFallback = category.TasksFallback?.Select(UpdateEntry).ToArray()
            }), definition.RemovedDestinationTracking);
        // Preserve the already validated list if a resource path isn't accepted by ShellInterop.
        return JumpListValidator.Validate(updated).Count == 0 ? updated : definition;
    }
}
