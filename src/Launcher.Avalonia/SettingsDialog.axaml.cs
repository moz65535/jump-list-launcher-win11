using Avalonia.Controls;

namespace Launcher.AvaloniaApp;

internal sealed partial class SettingsDialog : Window
{
    internal sealed record State(
        LauncherDisplayMode DisplayMode, string? CategoryText, bool CanEdit, bool HasSelectedGroup,
        bool CanDeleteShell, bool CanStartSync, bool CanStopSync,
        string BuildMode, string GateStatus, string SyncStatus, string EffectiveMode, string? CategorySetName);

    private bool updating;
    private LauncherTheme savedTheme;
    private IReadOnlyList<string> savedPalette = [];

    internal event Action<LauncherDisplayMode>? DisplayModeRequested;
    internal event Action<LauncherTheme>? ThemePreviewRequested;
    internal event Func<LauncherTheme, bool>? SaveThemeRequested;
    internal event Func<Task>? EditCategoryRequested;
    internal event Func<Task>? EditCategorySetsRequested;
    internal event Action? CopyCategoryRequested;
    internal event Func<Task>? DeleteShellRequested;
    internal event Func<List<string>, bool>? SavePaletteRequested;
    internal event Action? StartSyncRequested;
    internal event Action? StopSyncRequested;
    internal event Func<Task>? DetailsRequested;

    public SettingsDialog(LauncherTheme theme)
    {
        InitializeComponent();
        savedTheme = theme;
        themeChoice.ItemsSource = new[] { "システムに従う", "ライト", "ダーク" };
        themeChoice.SelectedIndex = (int)theme;
        themeChoice.SelectionChanged += (_, _) =>
        {
            if (themeChoice.SelectedIndex >= 0)
                ThemePreviewRequested?.Invoke((LauncherTheme)themeChoice.SelectedIndex);
            UpdateThemeSaveButton();
        };
        saveTheme.Click += (_, _) =>
        {
            if (themeChoice.SelectedIndex < 0) return;
            var selected = (LauncherTheme)themeChoice.SelectedIndex;
            if (SaveThemeRequested?.Invoke(selected) == true) savedTheme = selected;
            UpdateThemeSaveButton();
        };
        displayMode.ItemsSource = new[] { "Tasks", "単一カテゴリ", "複数カテゴリ" };
        displayMode.SelectionChanged += (_, _) =>
        {
            if (!updating && displayMode.SelectedIndex >= 0)
                DisplayModeRequested?.Invoke((LauncherDisplayMode)displayMode.SelectedIndex);
        };
        editCategory.Click += async (_, _) => { if (EditCategoryRequested is { } request) await request(); };
        editCategorySets.Click += async (_, _) => { if (EditCategorySetsRequested is { } request) await request(); };
        copyCategory.Click += (_, _) => CopyCategoryRequested?.Invoke();
        deleteShell.Click += async (_, _) => { if (DeleteShellRequested is { } request) await request(); };
        // Edits stay in the text box until saved; closing the dialog discards them.
        paletteText.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
                UpdatePaletteEditStatus(EmojiPalette.Parse(paletteText.Text));
        };
        savePalette.Click += (_, _) =>
        {
            var entries = EmojiPalette.Parse(paletteText.Text);
            if (SavePaletteRequested?.Invoke(entries) == true)
            {
                savedPalette = entries;
                SetPaletteStatus("パレットを保存しました");
            }
            else
            {
                UpdatePaletteEditStatus(entries);
            }
        };
        resetPalette.Click += (_, _) => paletteText.Text = EmojiPalette.Format(EmojiPalette.Defaults);
        startSync.Click += (_, _) => StartSyncRequested?.Invoke();
        stopSync.Click += (_, _) => StopSyncRequested?.Invoke();
        showDetails.Click += async (_, _) => { if (DetailsRequested is { } request) await request(); };
        close.Click += (_, _) => Close();
    }

    internal void Update(State state)
    {
        updating = true;
        try { displayMode.SelectedIndex = (int)state.DisplayMode; }
        finally { updating = false; }
        displayExplanation.Text = state.DisplayMode switch
        {
            LauncherDisplayMode.Tasks => "選択中のグループの項目を Tasks に表示します。",
            LauncherDisplayMode.CustomCategory => "選択中のグループをカテゴリに表示します。区切り線がある場合は Tasks に表示します。",
            LauncherDisplayMode.MultipleCategories => "表示対象の項目があるグループを、グループ名を見出しにして表示します。対象のグループにはそれぞれ異なる名前を付けてください。カテゴリが拒否された場合、選択中のグループの項目が Tasks の候補になります。",
            _ => ""
        };
        displayMode.IsEnabled = state.CanEdit;
        themeChoice.IsEnabled = state.CanEdit;
        UpdateThemeSaveButton();
        SetPaletteEditable(state.CanEdit);
        bool showSets = state.CategorySetName is not null && state.DisplayMode == LauncherDisplayMode.MultipleCategories;
        selectedCategorySet.IsVisible = editCategorySets.IsVisible = showSets;
        selectedCategorySet.Text = $"設定で選択中のセット（JumpList への反映は未対応）: {state.CategorySetName}";
        editCategorySets.IsEnabled = state.CanEdit;
        categoryName.Text = state.CategoryText;
        bool singleCategory = state.DisplayMode == LauncherDisplayMode.CustomCategory;
        categoryName.IsVisible = editCategory.IsVisible = copyCategory.IsVisible = singleCategory;
        editCategory.IsEnabled = copyCategory.IsEnabled = singleCategory && state.CanEdit && state.HasSelectedGroup;
        deleteShell.IsEnabled = state.CanDeleteShell;
        startSync.IsEnabled = state.CanStartSync;
        stopSync.IsEnabled = state.CanStopSync;
        modeStatus.Text = state.BuildMode;
        gateStatus.Text = state.GateStatus;
        syncStatus.Text = state.SyncStatus;
        effectiveMode.Text = state.EffectiveMode;
    }

    private void UpdateThemeSaveButton() =>
        saveTheme.IsEnabled = themeChoice.IsEnabled && themeChoice.SelectedIndex >= 0 &&
            themeChoice.SelectedIndex != (int)savedTheme;

    internal void SetPalette(IReadOnlyList<string> palette)
    {
        savedPalette = palette;
        paletteText.Text = EmojiPalette.Format(palette);
        SetPaletteStatus(null);
    }

    private void UpdatePaletteEditStatus(IReadOnlyList<string> entries) =>
        SetPaletteStatus(entries.SequenceEqual(savedPalette, StringComparer.Ordinal) ? null : "未保存の変更があります");

    private void SetPaletteStatus(string? message)
    {
        paletteStatus.Text = message;
        paletteStatus.IsVisible = message is not null;
    }

    internal void SetPaletteEditable(bool editable) => savePalette.IsEnabled = resetPalette.IsEnabled = paletteText.IsEnabled = editable;

    internal void UpdateFeedback(string? save, string? message)
    {
        saveStatus.Text = save;
        error.Text = message;
        error.IsVisible = !string.IsNullOrEmpty(message);
        ToolTip.SetTip(error, message);
    }

    internal void UpdateShellResult(string? message) => shellResult.Text = message;

    internal static void FitToScreen(Window dialog, Window owner)
    {
        var screen = owner.Screens.ScreenFromWindow(owner) ?? owner.Screens.Primary;
        if (screen is null) return;

        // Leave space for the native frame, including on high-DPI displays.
        double width = screen.WorkingArea.Width / screen.Scaling - 32;
        double height = screen.WorkingArea.Height / screen.Scaling - 64;
        dialog.Width = Math.Min(dialog.Width, width);
        dialog.Height = Math.Min(dialog.Height, height);
        dialog.MinWidth = Math.Min(320, dialog.Width);
        dialog.MinHeight = Math.Min(200, dialog.Height);
    }
}
