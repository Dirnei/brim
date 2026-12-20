using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Brim.Usage;

namespace Brim;

/// <summary>Asks before something that cannot be taken back lightly. Cancel is what Enter and Esc choose.</summary>
internal sealed class ConfirmDialog : Window
{
    private ConfirmDialog(string title, string question, string detail, string consequence, string confirm, bool isDangerous)
    {
        Title = title;
        Icon = AppIcon.Load();
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Sheet;
        FontFamily = Palette.Text;

        var cancel = new Button { Content = "Cancel", IsCancel = true, IsDefault = true, Padding = new Thickness(16, 6) };
        var proceed = new Button
        {
            Content = confirm,
            Padding = new Thickness(16, 6),
            Background = isDangerous ? Palette.Failure : Palette.MintDeep,
            Foreground = isDangerous ? Palette.OnBand : Palette.OnAccent,
        };
        proceed.Resources["ButtonBackgroundPointerOver"] = proceed.Background;
        proceed.Resources["ButtonForegroundPointerOver"] = proceed.Foreground;
        cancel.Click += (_, _) => Close(false);
        proceed.Click += (_, _) => Close(true);

        Content = new StackPanel
        {
            Margin = new Thickness(22, 20),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = question, FontFamily = Palette.Figures, FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = Palette.Ink, TextWrapping = TextWrapping.Wrap },
                new SelectableTextBlock { Text = detail, FontSize = 13, Foreground = Palette.Ink, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = consequence, FontSize = 13, Foreground = Palette.Graphite, TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Margin = new Thickness(0, 10, 0, 0),
                    Children = { proceed, cancel },
                },
            },
        };

        Opened += (_, _) => cancel.Focus(NavigationMethod.Tab);
    }

    /// <returns>True only when the user chose to go ahead.</returns>
    public static async Task<bool> AskAsync(Window owner, string title, string question, string detail, string consequence, string confirm, bool isDangerous)
    {
        var dialog = new ConfirmDialog(title, question, detail, consequence, confirm, isDangerous);
        return await dialog.ShowDialog<bool?>(owner) == true;
    }
}
