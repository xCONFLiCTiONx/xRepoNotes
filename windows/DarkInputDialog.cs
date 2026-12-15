using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using xRepoNotes.Services;

namespace xRepoNotes;

public sealed class DarkInputDialog : Window
{
    private readonly TextBox _inputBox;

    private DarkInputDialog(string title, string prompt, string defaultValue)
    {
        Title = title;
        Background = (Brush)Application.Current.FindResource("Bg0");
        Foreground = (Brush)Application.Current.FindResource("Text");
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 520; MinWidth = 380;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Native.Attach(this);

        _inputBox = new TextBox
        {
            Text = defaultValue,
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(8, 6, 8, 6),
            FontSize = 13
        };
        _inputBox.SelectAll();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancelBtn = new Button { Content = "Cancel", MinWidth = 84, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        cancelBtn.Click += (_, _) => DialogResult = false;

        var okBtn = new Button { Content = "OK", Style = (Style)FindResource("PrimaryButton"), MinWidth = 84, IsDefault = true };
        okBtn.Click += (_, _) => DialogResult = true;

        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(okBtn);

        Content = new StackPanel
        {
            Margin = new Thickness(24),
            Children =
            {
                new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) },
                new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextDim") },
                _inputBox,
                buttons
            }
        };

        Loaded += (_, _) => _inputBox.Focus();
    }

    public static string? Show(Window? owner, string title, string prompt, string defaultValue = "")
    {
        var dialog = new DarkInputDialog(title, prompt, defaultValue);
        if (owner is { IsLoaded: true })
        {
            dialog.Owner = owner;
            if (owner.Icon != null) dialog.Icon = owner.Icon;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (dialog.ShowDialog() == true)
        {
            var result = dialog._inputBox.Text.Trim();
            return string.IsNullOrEmpty(result) ? null : result;
        }

        return null;
    }
}
