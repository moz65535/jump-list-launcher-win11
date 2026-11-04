using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;

namespace Launcher;

public partial class ItemEditorControl : UserControl
{
    public static Array TargetTypes { get; } = Enum.GetValues<TargetType>();
    public static Array WindowStates { get; } = Enum.GetValues<LaunchWindowState>();
    public static Array ShortcutModes { get; } = Enum.GetValues<ShortcutMode>();
    public static Array IconModes { get; } = Enum.GetValues<IconMode>();
    public event EventHandler? ApplyRequested;
    public event EventHandler? RevertRequested;
    public ItemEditorControl()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => SelectionStatus.Text = "";
    }

    private void BrowseFile_Click(object sender, RoutedEventArgs e) => BrowseTarget(false);
    private void BrowseFolder_Click(object sender, RoutedEventArgs e) => BrowseTarget(true);

    private void BrowseTarget(bool folder)
    {
        if (DataContext is not ItemEditDraft draft) return;
        try
        {
            string? path = null;
            if (folder)
            {
                var dialog = new OpenFolderDialog { Title = "起動対象のフォルダーを選択", Multiselect = false,
                    DereferenceLinks = false, AddToRecent = false };
                if (dialog.ShowDialog(Window.GetWindow(this)) == true) path = dialog.FolderName;
            }
            else
            {
                var dialog = new OpenFileDialog { Title = "起動対象のファイルを選択", Multiselect = false,
                    Filter = "対応ファイル (*.exe;*.lnk;*.url)|*.exe;*.lnk;*.url",
                    DereferenceLinks = false, CheckFileExists = true, AddExtension = false, AddToRecent = false };
                if (dialog.ShowDialog(Window.GetWindow(this)) == true) path = dialog.FileName;
            }
            if (draft.TrySelectTarget(path, out var error))
                SelectionStatus.Text = "起動対象を入力しました。下書きに反映後、上部の「保存」で確定します。";
            else if (error.Length != 0) SelectionStatus.Text = error;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or NotSupportedException or ExternalException or SecurityException)
        {
            SelectionStatus.Text = "参照できませんでした。入力内容を保持しています。";
        }
    }
    public void FocusName() => NameBox.Focus();
    private void Apply_Click(object sender, RoutedEventArgs e) => ApplyRequested?.Invoke(this, EventArgs.Empty);
    private void Revert_Click(object sender, RoutedEventArgs e) => RevertRequested?.Invoke(this, EventArgs.Empty);
    private void ClearUnused_Click(object sender, RoutedEventArgs e) => (DataContext as ItemEditDraft)?.ClearUnusedOptions();
}
