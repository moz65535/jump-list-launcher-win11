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
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap };
    internal string NameValue => name.Text?.Trim() ?? "";
    internal string TargetValue => target.Text?.Trim() ?? "";
    internal string ArgumentsValue => arguments.Text ?? "";
    internal string DirectoryValue => directory.Text?.Trim() ?? "";
    internal EditDialog(string title, string initialName, Item? item = null, bool isItem = false)
    {
        Title = title; Width = 560; SizeToContent = SizeToContent.Height; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; name.Text = initialName;
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "表示名" }); panel.Children.Add(name);
        if (isItem)
        {
            target.Text = item?.Target ?? ""; arguments.Text = item?.Arguments ?? ""; directory.Text = item?.WorkingDirectory ?? "";
            panel.Children.Add(new TextBlock { Text = "起動対象（EXE の絶対パス）" });
            var browse = new Button { Content = "参照..." };
            browse.Click += async (_, _) =>
            {
                try
                {
                    var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "EXE を選択", AllowMultiple = false,
                        FileTypeFilter = [new FilePickerFileType("実行ファイル") { Patterns = ["*.exe"] }] });
                    if (files.Count > 0)
                    {
                        string? path = files[0].TryGetLocalPath();
                        if (path is null) error.Text = "ローカルの EXE を選択してください。"; else target.Text = path;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException) { error.Text = "ファイルを選択できません: " + ex.Message; }
            };
            panel.Children.Add(new DockPanel { Children = { browse, target } });
            panel.Children.Add(new TextBlock { Text = "起動引数（任意）" }); panel.Children.Add(arguments);
            panel.Children.Add(new TextBlock { Text = "作業ディレクトリ（任意）" }); panel.Children.Add(directory);
        }
        panel.Children.Add(error);
        var ok = new Button { Content = "保存" }; var cancel = new Button { Content = "キャンセル" };
        ok.Click += (_, _) => { try { if (isItem) { var input = ExecutableInput.Parse(target.Text, arguments.Text); ItemLauncher.Validate(NameValue, input.Target, DirectoryValue); target.Text = input.Target; arguments.Text = input.Arguments; } else if (NameValue.Length == 0) throw new ArgumentException("表示名を入力してください。"); Close(true); } catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { error.Text = e.Message; } };
        cancel.Click += (_, _) => Close(false);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { ok, cancel } }); Content = panel;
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
