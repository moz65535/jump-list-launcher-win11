using System.IO;
using System.Windows;

namespace Launcher;

public partial class MainWindow : Window
{
    private readonly JumpListService jumpLists;
    public MainWindow(GroupController groups, JumpListService jumpLists)
    {
        this.jumpLists = jumpLists;
        InitializeComponent();
        GroupText.Text = $"現在グループ: {groups.CurrentGroup}";
    }

    public int ChangeGroup(GroupCommand command, CancellationToken cancellation = default)
    {
        int group;
        try { group = jumpLists.ChangeGroup(command, cancellation); }
        catch (Exception exception)
        {
            StatusText.Text = $"JumpList更新に失敗しました: {exception.Message}";
            throw;
        }
        GroupText.Text = $"現在グループ: {group}";
        StatusText.Text = $"{command} を受信 → グループ{group}";
        return group;
    }

    private async void CheckJumpCommand_Click(object sender, RoutedEventArgs e)
    {
        CheckButton.IsEnabled = false;
        try
        {
            StatusText.Text = await JumpCommandClient.GetVersionAsync(
                Path.Combine(AppContext.BaseDirectory, "JumpCommand.exe"));
        }
        catch (Exception exception)
        {
            StatusText.Text = $"動作確認に失敗しました: {exception.Message}";
        }
        finally
        {
            CheckButton.IsEnabled = true;
        }
    }
}
