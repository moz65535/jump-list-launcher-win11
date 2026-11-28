using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Launcher.AvaloniaApp;

internal sealed class CategorySetsDialog : Window
{
    private readonly CategorySetDraft draft;
    private readonly Group[] groups;
    private readonly IReadOnlyList<string> palette;
    private readonly ListBox sets = new();
    private readonly TextBlock emptySets = new() { Text = "セットがありません。追加してください。", TextWrapping = TextWrapping.Wrap };
    private readonly ListBox members = new();
    private readonly ComboBox available = new();
    private readonly TextBlock feedback = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button rename = new() { Content = "名前変更" };
    private readonly Button delete = new() { Content = "削除" };
    private readonly Button setUp = new() { Content = "上へ" };
    private readonly Button setDown = new() { Content = "下へ" };
    private readonly Button addGroup = new() { Content = "追加" };
    private readonly Button removeGroup = new() { Content = "解除" };
    private readonly Button groupUp = new() { Content = "上へ" };
    private readonly Button groupDown = new() { Content = "下へ" };

    private CategorySet? SelectedSet => sets.SelectedItem as CategorySet;

    internal CategorySetsDialog(CategorySetDraft draft, IEnumerable<Group> groups, Func<bool> save,
        IReadOnlyList<string> palette)
    {
        this.draft = draft;
        this.palette = palette;
        this.groups = groups.OrderBy(group => group.Order).ToArray();
        Title = "カテゴリセットの編集";
        Width = 700;
        Height = 500;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AutomationProperties.SetName(sets, "設定で選択するセット");
        AutomationProperties.SetName(members, "セット内のカテゴリ");
        AutomationProperties.SetName(available, "追加できるカテゴリ");

        var add = new Button { Content = "追加" };
        var accept = new Button { Content = "保存", IsDefault = true };
        var cancel = new Button { Content = "キャンセル", IsCancel = true };
        var columns = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 16 };
        var setList = new Panel { Children = { sets, emptySets } };
        var setColumn = CreateListColumn("設定で選択するセット", setList,
            ButtonRow(add, rename, delete, setUp, setDown));
        var groupColumn = CreateListColumn("セット内のカテゴリ", members,
            new StackPanel
            {
                Spacing = 6,
                Children = { ButtonRow(removeGroup, groupUp, groupDown), ButtonRow(available, addGroup) }
            });
        Grid.SetColumn(groupColumn, 1);
        columns.Children.Add(setColumn);
        columns.Children.Add(groupColumn);
        var footer = new StackPanel { Spacing = 8, Children = { feedback, ButtonRow(accept, cancel) } };
        Grid.SetRow(footer, 1);
        Content = new Grid
        {
            Margin = new Thickness(16), RowDefinitions = new("*,Auto"), RowSpacing = 12,
            Children = { columns, footer }
        };

        sets.SelectionChanged += (_, _) =>
        {
            if (SelectedSet is { } set) draft.SelectedId = set.Id;
            RefreshMembers();
        };
        members.SelectionChanged += (_, _) => UpdateButtons();
        available.SelectionChanged += (_, _) => UpdateButtons();
        add.Click += async (_, _) => await EditName(null);
        rename.Click += async (_, _) => await EditName(SelectedSet);
        delete.Click += async (_, _) =>
        {
            if (SelectedSet is { } set && await EditDialog.Confirm(this, $"セット「{set.Name}」を削除しますか？"))
            {
                draft.Remove(set);
                RefreshSets();
            }
        };
        setUp.Click += (_, _) => MoveSet(-1);
        setDown.Click += (_, _) => MoveSet(1);
        addGroup.Click += (_, _) =>
        {
            if (SelectedSet is not { } set || available.SelectedItem is not Group group ||
                set.GroupIds.Contains(group.Id)) return;
            set.GroupIds.Add(group.Id);
            RefreshMembers(group.Id);
        };
        removeGroup.Click += (_, _) =>
        {
            if (SelectedSet is not { } set || members.SelectedItem is not Group group) return;
            set.GroupIds.Remove(group.Id);
            RefreshMembers();
        };
        groupUp.Click += (_, _) => MoveGroup(-1);
        groupDown.Click += (_, _) => MoveGroup(1);
        accept.Click += (_, _) =>
        {
            var groupNames = this.groups.ToDictionary(group => group.Id, group => group.Name);
            foreach (var set in draft.Sets)
            {
                draft.OriginalMembership.TryGetValue(set.Id, out var originalIds);
                var duplicate = set.GroupIds.GroupBy(id => groupNames[id].Trim(), LauncherNames.Comparer)
                    .FirstOrDefault(ids => ids.Count() > 1 &&
                        (originalIds is null || ids.Any(id => !originalIds.Contains(id))));
                if (duplicate is null) continue;
                feedback.Text = $"セット「{set.Name}」に同名のカテゴリ「{duplicate.Key}」があります。片方を解除してください。\n（大文字と小文字は区別されません）";
                return;
            }
            if (save()) Close(true);
            else feedback.Text = "セットを保存できませんでした。設定画面のエラーをご確認ください。";
        };
        cancel.Click += (_, _) => Close(false);
        RefreshSets();
    }

    private static WrapPanel ButtonRow(params Control[] controls)
    {
        var row = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        foreach (var control in controls) row.Children.Add(control);
        return row;
    }

    private static Grid CreateListColumn(string heading, Control list, Control buttons)
    {
        Grid.SetRow(list, 1);
        Grid.SetRow(buttons, 2);
        return new Grid
        {
            RowDefinitions = new("Auto,*,Auto"), RowSpacing = 6,
            Children = { new TextBlock { Text = heading }, list, buttons }
        };
    }

    private async Task EditName(CategorySet? set)
    {
        var otherNames = draft.Sets.Where(other => other.Id != set?.Id).Select(other => other.Name);
        var initialName = set?.Name ?? LauncherNames.NextAvailable("新しいセット", otherNames);
        var editor = new EditDialog(set is null ? "セットを追加" : "セット名を変更",
            initialName, selectInitialName: true, palette: palette,
            validateName: name => LauncherNames.Conflicts(name, otherNames, set?.Name)
                ? "同じ名前のカテゴリーセットが既に存在します。別の名前を指定してください。\n（大文字と小文字は区別されません）"
                : null);
        if (!await editor.ShowDialog<bool>(this)) return;
        if (set is null)
        {
            set = new CategorySet { Id = Guid.NewGuid() };
            draft.Sets.Add(set);
        }
        set.Name = editor.NameValue;
        draft.SelectedId = set.Id;
        RefreshSets();
    }

    private void RefreshSets()
    {
        var selection = draft.Sets.FirstOrDefault(set => set.Id == draft.SelectedId);
        sets.ItemsSource = draft.Sets.ToArray();
        emptySets.IsVisible = draft.Sets.Count == 0;
        sets.IsVisible = !emptySets.IsVisible;
        sets.SelectedItem = selection;
        RefreshMembers();
    }

    private void RefreshMembers(Guid? selectedId = null)
    {
        var ids = SelectedSet?.GroupIds;
        var byId = groups.ToDictionary(group => group.Id);
        members.ItemsSource = ids is null ? [] : ids.Select(id => byId[id]).ToArray();
        members.SelectedItem = selectedId is Guid id ? byId[id] : null;
        available.ItemsSource = ids is null ? [] : groups.Where(group => !ids.Contains(group.Id)).ToArray();
        available.SelectedIndex = -1;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        delete.IsEnabled = rename.IsEnabled = SelectedSet is not null;
        setUp.IsEnabled = sets.SelectedIndex > 0;
        setDown.IsEnabled = sets.SelectedIndex >= 0 && sets.SelectedIndex < sets.ItemCount - 1;
        removeGroup.IsEnabled = members.SelectedIndex >= 0;
        groupUp.IsEnabled = members.SelectedIndex > 0;
        groupDown.IsEnabled = members.SelectedIndex >= 0 && members.SelectedIndex < members.ItemCount - 1;
        addGroup.IsEnabled = SelectedSet is not null && available.SelectedItem is Group;
    }

    private void MoveSet(int offset)
    {
        int index = sets.SelectedIndex;
        int destination = index + offset;
        if (index < 0 || destination < 0 || destination >= draft.Sets.Count) return;
        (draft.Sets[index], draft.Sets[destination]) = (draft.Sets[destination], draft.Sets[index]);
        RefreshSets();
    }

    private void MoveGroup(int offset)
    {
        if (SelectedSet is not { } set || members.SelectedItem is not Group group) return;
        int index = set.GroupIds.IndexOf(group.Id);
        int destination = index + offset;
        if (index < 0 || destination < 0 || destination >= set.GroupIds.Count) return;
        (set.GroupIds[index], set.GroupIds[destination]) = (set.GroupIds[destination], set.GroupIds[index]);
        RefreshMembers(group.Id);
    }
}
