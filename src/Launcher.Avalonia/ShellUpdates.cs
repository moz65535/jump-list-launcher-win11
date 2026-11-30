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

    internal Guid? RequestedCategorySetId { get; private set; }
    internal Guid? AppliedCategorySetId { get; private set; }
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
                if (plan.Multiple && !SetGroups(settings).Any(candidate => candidate.Id == group!.Id))
                    throw new InvalidDataException("再表示する項目のカテゴリを含むセットを選択してください。");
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
                    if (!ContainsItem(lastPublishedDefinition ?? plan.Definition, itemId, result.EffectiveDisplayMode))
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
        if (saved.DisplayMode != settings.DisplayMode ||
            (saved.DisplayMode == LauncherDisplayMode.MultipleCategories && saved.SelectedCategorySet?.Id != settings.SelectedCategorySet?.Id))
            throw new InvalidDataException("Shell 更新の前に表示方式とセット選択を保存してください。");
        if (saved.DisplayMode != LauncherDisplayMode.MultipleCategories && requestedGroup?.Id != saved.SelectedGroupId)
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
                "Category.NameDuplicate" => "表示対象のグループ名が重複しています。グループ名を変更してください。\n（大文字と小文字は区別されません）",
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

    private JumpListDefinition? lastPublishedDefinition;

    private async Task<JumpListApplyResult> ApplyAsync(ApplyPlan plan)
    {
        LastApplyResult = null;
        CategoryDeferredForSeparators = false;
#if LAUNCHER_GENERAL
        string? iconCache = Path.Combine(store.DirectoryPath, "IconCache");
#else
        string? iconCache = null;
#endif
        var definition = plan.IconTargets.Count == 0 ? plan.Definition
            : await Task.Run(() => WithItemIcons(plan.Definition, plan.IconTargets, iconCache));
        JumpListDefinition? published = null;
        JumpListPlanner? planner = plan.Multiple ? context => published = ProjectSet(definition, context) : null;
        lastPublishedDefinition = null;
        RequestedCategorySetId = plan.SetId;
        var result = await sessionFactory().ExecuteAsync(definition, canUseSettings(), plan.Revision, planner);
        if (IsApplied(result))
        {
            AppliedCategorySetId = plan.SetId;
            lastPublishedDefinition = published ?? definition;
        }
        LastApplyResult = result;
        CategoryDeferredForSeparators = plan.CategoryDeferredForSeparators;
        LastCategoryCount = (published ?? definition).Categories.Count;
        MultipleCategoriesEmpty = plan.Multiple && LastCategoryCount == 0;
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
                AppliedCategorySetId = null;
                RequestedCategorySetId = null;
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
        Dictionary<string, (string Target, string? ShellName, ItemIcon? CustomIcon, string? AppsFolderAumid)> IconTargets, string? Revision = null,
        bool Multiple = false, Guid? SetId = null);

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
                Items = group?.Items.OrderBy(i => i.Order).Select(i => new { i.Id, i.Kind, i.Name, i.Target, i.ShellParsingName, i.AppsFolderAumid, i.CustomIcon })
            }), null);

        var groups = SetGroups(settings).Select(g => new
        {
            g.Id, g.Name,
            Items = g.Items.Where(i => i.Kind == "Task").OrderBy(i => i.Order).Select(i =>
                new { i.Id, i.Name, i.Target, i.ShellParsingName, i.AppsFolderAumid, i.CustomIcon, i.JumpListVisibility })
        });
        var tracked = settings.Groups.SelectMany(g => g.Items).Where(i => i.Kind == "Task")
            .OrderBy(i => i.Id).Select(i => new { i.Id, i.JumpListVisibility });
        return (JsonSerializer.Serialize(new { mode, SetId = settings.SelectedCategorySet?.Id, groups, tracked }), null);
    }

    internal static JumpListDefinition CreateDefinition(Group? group, string executable, Settings? settings = null) =>
        BuildPlan(group, executable, settings, null).Definition;

    private static IEnumerable<Group> SetGroups(Settings settings)
    {
        var byId = settings.Groups.ToDictionary(group => group.Id);
        foreach (var id in settings.SelectedCategorySet?.GroupIds ?? [])
            if (byId.TryGetValue(id, out var group)) yield return group;
    }

    internal static JumpListDefinition ProjectSet(JumpListDefinition candidates, JumpListPlanContext context)
    {
        var excluded = context.ExcludedDestinationKeys.ToHashSet(StringComparer.Ordinal);
        foreach (var removal in context.RemovedDestinations)
            if (removal.Kind == RemovedDestinationKind.Matched && removal.Key is { } key) excluded.Add(key);

        int slots = (int)Math.Min(context.BeginListSlots, (uint)JumpListValidator.MaxDestinations);
        int fallbackBudget = Math.Max(0, Math.Min(slots, JumpListValidator.MaxTasks) - candidates.Tasks.Count);
        string executable = candidates.Tasks[0]!.ApplicationPath;
        var available = candidates.Categories.Select(category => category! with
        {
            Destinations = category!.Destinations.Where(item => !excluded.Contains(item.Key)).ToArray()
        }).Where(category => category.Destinations.Count > 0).ToArray();

        // Reserve one destination per category in set order, then fill in that same order.
        var selected = available.Take(slots).ToArray();
        int extraDestinations = slots - selected.Length;
        int fallbackCategories = Math.Min(selected.Length, fallbackBudget / 2);
        int extraFallback = fallbackBudget - 2 * fallbackCategories;
        var projected = new List<JumpCategoryDefinition>(selected.Length);
        for (int categoryIndex = 0; categoryIndex < selected.Length; categoryIndex++)
        {
            var category = selected[categoryIndex];
            int extra = Math.Min(category.Destinations.Count - 1, extraDestinations);
            extraDestinations -= extra;
            var children = category.Destinations.Take(1 + extra).ToArray();

            // The retry uses category definitions only as carriers for the TasksFallback blocks.
            int count = 0;
            if (categoryIndex < fallbackCategories)
            {
                int extraChildren = Math.Min(children.Length - 1, extraFallback);
                count = 1 + extraChildren;
                extraFallback -= extraChildren;
            }
            if (context.Phase == JumpListPlanPhase.PrivacyFallbackRetry && count == 0) break;
            var fallback = new List<JumpListEntry>();
            if (count > 0)
            {
                fallback.Add(JumpListEntry.ForTask(new()
                {
                    Title = category.Name, ApplicationPath = executable, Arguments = "--no-op", IconResourcePath = executable
                }));
                for (int index = 0; index < count; index++)
                {
                    var item = children[index];
                    string prefix = index == count - 1 ? "  └─ " : "  ├─ ";
                    int length = Math.Min(item.Link.Title.Length, JumpListValidator.MaxTitleLength - prefix.Length);
                    if (length < item.Link.Title.Length && char.IsHighSurrogate(item.Link.Title[length - 1])) length--;
                    fallback.Add(JumpListEntry.ForKeyedTask(item.Key,
                        item.Link with { Title = prefix + item.Link.Title[..length] }));
                }
            }
            projected.Add(category with { Destinations = children, TasksFallback = fallback.ToArray() });
        }

        // Removed-destination matching uses the full candidates, independently of the projection.
        var tracking = candidates.RemovedDestinationTracking is null ? null : new JumpRemovedDestinationTracking
        {
            ExcludedDestinationKeys = excluded.ToArray()
        };
        return JumpListDefinition.FromEntriesWithCategories(candidates.AppUserModelId, candidates.Entries, projected, tracking)
            .WithAutoSeparateTasksFallback(false);
    }

    private static ApplyPlan BuildPlan(Group? group, string executable, Settings? settings, Guid? restoring)
    {
        if (!Path.IsPathFullyQualified(executable)) throw new ArgumentException("Executable path must be absolute.");
        var mode = settings?.DisplayMode ?? LauncherDisplayMode.Tasks;
        bool multiple = mode == LauncherDisplayMode.MultipleCategories;
        Group[] categoryGroups = mode switch
        {
            LauncherDisplayMode.MultipleCategories => SetGroups(settings!).ToArray(),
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
        var iconTargets = new Dictionary<string, (string Target, string? ShellName, ItemIcon? CustomIcon, string? AppsFolderAumid)>(StringComparer.Ordinal);
        JumpTaskDefinition ItemLink(Item item)
        {
            string arguments = RunArguments(item.Id);
            if (item.CustomIcon is not null || item.IsShellItem || ShellIcons.FileTarget(item.Target) is not null)
                iconTargets[arguments] = (item.Target, item.ShellParsingName, item.CustomIcon, item.AppsFolderAumid);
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
                var shown = Shown(categoryGroup).Where(i => !multiple || i.Kind != "Separator");
                // The same cap applies to a category and to the entire display budget.
                // Its tail is never selected and remains eligible for removal matching via MatchOnly.
                if (multiple) shown = shown.Take(JumpListValidator.MaxDestinations);
                var destinations = shown.Select(i => new JumpDestinationDefinition { Key = Key(i.Id), Link = ItemLink(i) }).ToArray();
                if (multiple && destinations.Length == 0) continue;
                categories.Add(new()
                {
                    Name = multiple ? categoryGroup.Name.Trim() : categoryGroup.CategoryDisplayName,
                    Destinations = destinations,
                    TasksFallback = !multiple && categoryGroup.Id == group?.Id
                        ? destinations.Select(d => JumpListEntry.ForKeyedTask(d.Key, d.Link)).ToArray() : null
                });
            }
        }

        int userTasks = entries.Count(e => !e.IsSeparator) - 3;
        int destinationCount = categories.Sum(c => c.Destinations.Count);
        int fallbackCount = categories.Sum(c => c.TasksFallback?.Count(e => e?.IsSeparator == false) ?? 0);
        if (!multiple && userTasks + Math.Max(destinationCount, fallbackCount) > MaxGroupItems)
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
        return new(definition, deferCategory, iconTargets, Multiple: multiple, SetId: multiple ? settings!.SelectedCategorySet?.Id : null);
    }

    internal static JumpListDefinition WithItemIcons(JumpListDefinition definition,
        IReadOnlyDictionary<string, (string Target, string? ShellName, ItemIcon? CustomIcon, string? AppsFolderAumid)> targets, string? iconCache = null)
    {
        var icons = new Dictionary<string, (string Path, int Index)>(StringComparer.Ordinal);
        var resources = new Dictionary<(string Target, string? ShellName, ItemIcon? CustomIcon, string? AppsFolderAumid), (string Path, int Index)?>();
        foreach (var (arguments, target) in targets)
        {
            if (!resources.TryGetValue(target, out var location))
            {
                location = ShellIcons.JumpListLocation(target.Target, target.ShellName, target.CustomIcon, target.AppsFolderAumid);
                // An unavailable explicit selection keeps its existing resource-or-launcher behavior.
                if (location is null && iconCache is not null && target.CustomIcon is null)
                    location = ShellIcons.CachedJumpListLocation(target.Target, target.ShellName, target.AppsFolderAumid, iconCache);
                resources[target] = location;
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
            }), definition.RemovedDestinationTracking)
            .WithAutoSeparateTasksFallback(definition.AutoSeparateTasksFallback)
            .WithPrivacyFallbackEntries(definition.PrivacyFallbackEntries?.Select(UpdateEntry));
        // Preserve the already validated list if a resource path isn't accepted by ShellInterop.
        return JumpListValidator.Validate(updated).Count == 0 ? updated : definition;
    }
}
