using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
namespace Launcher.AvaloniaApp;
internal sealed class EditDialog : Window
{
    private readonly TextBox name = new(); private readonly TextBox target = new();
    private readonly TextBox arguments = new(); private readonly TextBox directory = new();
    private readonly CheckBox runAsAdministrator = new() { Content = "管理者として実行" };
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap };
    private readonly bool addingItem;
    private string? suggestedName, suggestedTarget;
    internal string NameValue => name.Text?.Trim() ?? "";
    internal string TargetValue => target.Text?.Trim() ?? "";
    internal string ArgumentsValue => arguments.Text ?? "";
    internal string DirectoryValue => directory.Text?.Trim() ?? "";
    internal ItemIcon? CustomIconValue { get; private set; }
    internal bool RunAsAdministratorValue => runAsAdministrator.IsChecked == true;
    internal EditDialog(string title, string initialName, Item? item = null, bool isItem = false, bool selectInitialName = false,
        IReadOnlyList<string>? palette = null, Func<string, string?>? validateName = null)
    {
        addingItem = isItem && item is null;
        Title = title; Width = 560; SizeToContent = SizeToContent.Height; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; name.Text = initialName;
        if (selectInitialName)
            Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "表示名" });
        if (palette is null) panel.Children.Add(name);
        else
        {
            var nameRow = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6 };
            var paletteButton = EmojiPaletteButton.Create(name, palette);
            Grid.SetColumn(paletteButton, 1);
            nameRow.Children.Add(name);
            nameRow.Children.Add(paletteButton);
            panel.Children.Add(nameRow);
        }
        if ((item?.AppsFolderAumid ?? item?.ShellParsingName) is { } shellName)
        {
            panel.Children.Add(new TextBlock { Text = "Windows Shell: " + shellName, TextWrapping = TextWrapping.Wrap });
        }
        else if (isItem)
        {
            target.Text = item?.Target ?? ""; arguments.Text = item?.Arguments ?? ""; directory.Text = item?.WorkingDirectory ?? "";
            panel.Children.Add(new TextBlock { Text = "起動対象（ファイル・フォルダーの絶対パス、または URI）" });
            panel.Children.Add(target);
            var browseFile = new Button { Content = "ファイルを参照…" };
            var browseFolder = new Button { Content = "フォルダーを参照…" };
            browseFile.Click += async (_, _) => await PickTarget(folder: false);
            browseFolder.Click += async (_, _) => await PickTarget(folder: true);
            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { browseFile, browseFolder } });
            panel.Children.Add(new TextBlock { Text = "起動引数（EXE のみ、任意）" }); panel.Children.Add(arguments);
            panel.Children.Add(new TextBlock { Text = "作業ディレクトリ（EXE のみ、任意）" }); panel.Children.Add(directory);
            panel.Children.Add(runAsAdministrator);
            runAsAdministrator.IsChecked = item?.RunAsAdministrator ?? false;
            UpdateElevationAvailability();
            target.TextChanged += (_, _) => UpdateElevationAvailability();
        }
        if (isItem) AddIconEditor(panel, item?.CustomIcon);
        panel.Children.Add(error);
        var ok = new Button { Content = "保存", IsDefault = true };
        var cancel = new Button { Content = "キャンセル", IsCancel = true };
        ok.Click += (_, _) =>
        {
            try
            {
                if (isItem && iconPath is not null && CustomIconValue is null)
                    throw new ArgumentException("アイコンのインデックスには 0 以上の整数を入力してください。");
                if (isItem && item?.IsShellItem != true)
                {
                    var input = ExecutableInput.Parse(target.Text, arguments.Text);
                    string displayName = NameValue;
                    if (addingItem && CanSuggestName() &&
                        (displayName.Length == 0 || input.Target != suggestedTarget))
                        displayName = ItemRegistration.GetShortcutName(input.Target) ?? "";
                    if (RunAsAdministratorValue)
                        ItemLauncher.CreateElevatedStartInfo(displayName, input.Target, input.Arguments, DirectoryValue);
                    else
                        ItemLauncher.CreateStartInfo(displayName, input.Target, input.Arguments, DirectoryValue);
                    name.Text = displayName;
                    target.Text = input.Target;
                    arguments.Text = input.Arguments;
                }
                else if (NameValue.Length == 0) throw new ArgumentException("表示名を入力してください。");
                if (validateName?.Invoke(NameValue) is { } nameError)
                {
                    error.Text = nameError;
                    name.Focus();
                    return;
                }
                Close(true);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
            {
                error.Text = ex.Message;
            }
        };
        cancel.Click += (_, _) => Close(false);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { ok, cancel } }); Content = panel;
    }

    private string? iconPath;

    private void AddIconEditor(StackPanel panel, ItemIcon? initial)
    {
        iconPath = initial?.Path;
        var pathLabel = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var choose = new Button { Content = "アイコンファイルを選択…" };
        var reset = new Button { Content = "自動取得に戻す" };
        var index = new TextBox { Text = FormatIndex(initial?.Index ?? 0), Width = 100 };
        global::Avalonia.Automation.AutomationProperties.SetName(index, "アイコンのインデックス");
        var indexRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { new TextBlock { Text = "アイコンのインデックス（0 始まり）", VerticalAlignment = VerticalAlignment.Center }, index }
        };
        var preview = new Image { Width = 32, Height = 32 };
        var previewFrame = new Border
        {
            Child = preview,
            Background = new SolidColorBrush(Color.FromRgb(80, 80, 80)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(136, 136, 136)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(2),
            IsVisible = false
        };
        var feedback = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var previewRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { previewFrame, feedback } };
        panel.Children.Add(new TextBlock { Text = "アイコン" });
        panel.Children.Add(pathLabel);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { choose, reset } });
        panel.Children.Add(indexRow);
        panel.Children.Add(previewRow);

        Bitmap? bitmap = null;
        int generation = 0;
        bool closed = false;
        Closed += (_, _) => { closed = true; ClearPreview(); };
        Opened += async (_, _) => await RefreshPreview();
        index.TextChanged += async (_, _) => await RefreshPreview(debounce: true);
        reset.Click += async (_, _) =>
        {
            iconPath = null;
            await RefreshPreview();
        };
        choose.Click += async (_, _) =>
        {
            choose.IsEnabled = false;
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "アイコンファイルを選択",
                    FileTypeFilter = [new FilePickerFileType("アイコンファイル（ICO、EXE、DLL）") { Patterns = ["*.ico", "*.exe", "*.dll"] }]
                });
                using var file = files.FirstOrDefault();
                if (closed || file is null) return;
                string? path = file.TryGetLocalPath();
                if (path is null || Path.GetExtension(path).ToLowerInvariant() is not (".ico" or ".exe" or ".dll"))
                {
                    error.Text = "ファイルシステム上の ICO、EXE、DLL を選択してください。";
                    return;
                }
                // Keep the index when reselecting the same source to refresh its preview.
                bool changed = !string.Equals(iconPath, path, StringComparison.OrdinalIgnoreCase);
                iconPath = path;
                if (changed) index.Text = FormatIndex(0);
                error.Text = "";
                await RefreshPreview();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException
                or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
            {
                error.Text = "アイコンファイルを選択できません: " + ex.Message;
            }
            finally { choose.IsEnabled = true; }
        };

        static string FormatIndex(int value) => value.ToString(CultureInfo.InvariantCulture);

        void ClearPreview()
        {
            previewFrame.IsVisible = false;
            preview.Source = null;
            bitmap?.Dispose();
            bitmap = null;
        }

        async Task RefreshPreview(bool debounce = false)
        {
            if (closed) return;
            int request = ++generation;
            ClearPreview();

            string? path = iconPath;
            pathLabel.Text = path ?? "自動取得";
            ToolTip.SetTip(pathLabel, path);
            reset.IsEnabled = path is not null;
            indexRow.IsVisible = path is not null && !Path.GetExtension(path).Equals(".ico", StringComparison.OrdinalIgnoreCase);
            previewRow.IsVisible = path is not null;
            CustomIconValue = null;
            if (path is null) return;

            int value = 0;
            if (indexRow.IsVisible &&
                (!int.TryParse(index.Text, NumberStyles.None, CultureInfo.InvariantCulture, out value) || value < 0))
            {
                feedback.Text = "0 以上の整数を入力してください。";
                return;
            }

            var selection = new ItemIcon(path, value);
            CustomIconValue = selection;
            feedback.Text = "読み込み中…";
            if (debounce) await Task.Delay(150);
            if (closed || request != generation) return;
            try
            {
                var pixels = await Task.Run(() => ShellIcons.ReadCustomPixels(selection));
                if (closed || request != generation) return;
                if (pixels is not null) bitmap = IconBitmap.Create(pixels);
                preview.Source = bitmap;
                previewFrame.IsVisible = bitmap is not null;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
            {
                System.Diagnostics.Trace.TraceWarning("Icon preview could not be displayed: " + ex.Message);
            }
            if (!closed && request == generation)
                feedback.Text = bitmap is null ? "アイコンを取得できません。自動取得を使用します。" : "プレビュー";
        }
    }

    private void UpdateElevationAvailability()
    {
        bool eligible;
        try { eligible = ItemLauncher.CanRunAsAdministrator(ExecutableInput.Parse(target.Text, null).Target); }
        catch (ArgumentException) { eligible = false; }
        runAsAdministrator.IsEnabled = eligible;
        if (!eligible) runAsAdministrator.IsChecked = false;
    }

    private bool CanSuggestName() => NameValue.Length == 0 || NameValue == suggestedName;

    private async Task PickTarget(bool folder)
    {
        try
        {
            string? path;
            if (!folder)
            {
                path = await WindowsFilePicker.PickAsync(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
                if (path is null) return;
            }
            else
            {
                var selected = (await StorageProvider.OpenFolderPickerAsync(
                    new FolderPickerOpenOptions { Title = "フォルダーを選択" })).FirstOrDefault();
                if (selected is null) return;
                path = selected.TryGetLocalPath();
            }
            if (path is not null)
            {
                target.Text = path;
                if (addingItem && CanSuggestName())
                {
                    suggestedTarget = path;
                    suggestedName = folder ? null : ItemRegistration.GetShortcutName(path);
                    name.Text = suggestedName ?? "";
                }
                error.Text = "";
            }
            else error.Text = "ファイルシステム上のパスを持つ対象を選択してください。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException
            or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            error.Text = "起動対象を選択できません: " + ex.Message;
        }
    }

    internal static async Task<bool> Confirm(Window owner, string message)
    {
        var dialog = new Window { Title = "削除の確認", Width = 440, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var yes = new Button { Content = "削除" }; var no = new Button { Content = "キャンセル" };
        yes.Click += (_, _) => dialog.Close(true); no.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { yes, no } } } };
        return await dialog.ShowDialog<bool>(owner);
    }
}
