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
    public ItemEditorControl() => InitializeComponent();
    public void FocusName() => NameBox.Focus();
    private void Apply_Click(object sender, RoutedEventArgs e) => ApplyRequested?.Invoke(this, EventArgs.Empty);
    private void Revert_Click(object sender, RoutedEventArgs e) => RevertRequested?.Invoke(this, EventArgs.Empty);
    private void ClearUnused_Click(object sender, RoutedEventArgs e) => (DataContext as ItemEditDraft)?.ClearUnusedOptions();
}
