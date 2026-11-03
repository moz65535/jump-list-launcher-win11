using System.Windows;

namespace Launcher;

public partial class GroupNameDialog : Window
{
    private readonly Action<string> commit;
    public GroupNameDialog(string title, string name, Action<string> commit)
    {
        this.commit = commit;
        InitializeComponent();
        Title = title;
        NameInput.Text = name;
        Loaded += (_, _) => { NameInput.Focus(); NameInput.SelectAll(); };
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // Existing controller + model validation is the single source of name rules.
            commit(NameInput.Text);
            DialogResult = true;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            ErrorText.Text = "入力を確認してください。空白だけの名前は使えず、名前は最大 " +
                SettingsValidation.MaximumTextLength + " 文字です。" +
                (string.IsNullOrWhiteSpace(NameInput.Text) || NameInput.Text.Length > SettingsValidation.MaximumTextLength
                    ? "" : "\n" + exception.Message);
            NameInput.Focus();
        }
    }
}
