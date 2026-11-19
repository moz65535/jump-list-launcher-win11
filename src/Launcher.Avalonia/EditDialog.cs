using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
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
    internal bool RunAsAdministratorValue => runAsAdministrator.IsChecked == true;
    internal EditDialog(string title, string initialName, Item? item = null, bool isItem = false, bool selectInitialName = false)
    {
        addingItem = isItem && item is null;
        Title = title; Width = 560; SizeToContent = SizeToContent.Height; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; name.Text = initialName;
        if (selectInitialName)
            Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "表示名" }); panel.Children.Add(name);
        if (item?.ShellParsingName is { } shellName)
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
        panel.Children.Add(error);
        var ok = new Button { Content = "保存", IsDefault = true };
        var cancel = new Button { Content = "キャンセル", IsCancel = true };
        ok.Click += (_, _) =>
        {
            try
            {
                if (isItem && item?.ShellParsingName is null)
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
