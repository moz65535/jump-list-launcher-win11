using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Launcher.AvaloniaApp;

internal sealed class AboutWindow : Window
{
    internal AboutWindow(AboutInfo info, Func<Window, Task> openRepository,
        Func<Window, Task> openLicense, Func<Window, Task> openNotices)
    {
        Title = "バージョン情報";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 16,
            Children =
            {
                new Image { Source = info.Icon, Width = 64, Height = 64 },
                new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = info.ProductName, FontSize = 22, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = info.Version },
                        new TextBlock { Text = info.Platform }
                    }
                }
            }
        };

        var repository = new Button { Content = info.Repository.AbsoluteUri };
        repository.Click += async (_, _) => await openRepository(this);
        var license = new Button { Content = "ライセンス" };
        license.Click += async (_, _) => await openLicense(this);
        var notices = new Button { Content = "第三者ライセンス通知" };
        notices.Click += async (_, _) => await openNotices(this);
        var close = new Button { Content = "閉じる", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();

        Content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 12,
            Children =
            {
                header,
                new TextBlock { Text = info.Copyright },
                new TextBlock { Text = info.License },
                repository,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { license, notices } },
                close
            }
        };
    }
}
