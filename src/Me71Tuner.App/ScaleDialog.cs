using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace Me71Tuner.App;

/// <summary>Asks for a percentage to multiply a whole map by. The number is the user's.</summary>
public sealed class ScaleDialog : Window
{
    private readonly TextBox _box = new() { Text = "0", Width = 80, Margin = new Thickness(8, 0, 0, 0) };

    public double Percent { get; private set; }

    public ScaleDialog(string map)
    {
        Title = "Scale map";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(16), MaxWidth = 420 };
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = $"Change every cell of {map} by this percentage (for example 10 for +10%, -15 for -15%). Linked maps follow if that's switched on.",
        });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        row.Children.Add(new TextBlock { Text = "Change (%):", VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(_box);
        panel.Children.Add(row);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = "Scale", IsDefault = true, Padding = new Thickness(12, 2, 12, 2) };
        ok.Click += (_, _) =>
        {
            if ((double.TryParse(_box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var p)
                 || double.TryParse(_box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out p)) && p > -100 && p != 0)
            {
                Percent = p;
                DialogResult = true;
            }
            else
            {
                MessageBox.Show(this, "Enter a percentage above -100, not 0.", "Scale map", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(12, 2, 12, 2), Margin = new Thickness(8, 0, 0, 0) });
        panel.Children.Add(buttons);
        Content = panel;
    }
}
