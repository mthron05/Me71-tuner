using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Me71Tuner.Core.Tuning;

namespace Me71Tuner.App;

/// <summary>Asks for the stock and new throttle bore diameters.</summary>
public sealed class BoreDialog : Window
{
    private readonly TextBox _stock = new() { Width = 80, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBox _new = new() { Width = 80, Margin = new Thickness(8, 0, 0, 0) };

    public double StockBoreMm { get; private set; }

    public double NewBoreMm { get; private set; }

    public BoreDialog()
    {
        Title = "Throttle body resize";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            Text = $"Stock B5 S4 2.7T throttle body: {ThrottleRescaler.TypicalStockBoreMm:0} mm bore (as owners report it; some say 65 mm on some years).\n"
                + "If yours measures differently, change the stock bore. Then enter the new throttle body's bore.\n"
                + "Airflow at each angle is scaled by the ratio of bore areas.",
            Margin = new Thickness(0, 0, 0, 12),
        });
        _stock.Text = ThrottleRescaler.TypicalStockBoreMm.ToString("0", CultureInfo.CurrentCulture);
        panel.Children.Add(Row("Stock bore (mm):", _stock));
        panel.Children.Add(Row("New bore (mm):", _new));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = "Rescale", IsDefault = true, Padding = new Thickness(12, 2, 12, 2) };
        ok.Click += (_, _) => Accept();
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(12, 2, 12, 2), Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => _new.Focus();
    }

    private static StackPanel Row(string label, TextBox box)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        row.Children.Add(new TextBlock { Text = label, Width = 120, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(box);
        return row;
    }

    private void Accept()
    {
        if (!double.TryParse(_stock.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var stock)
            || !double.TryParse(_new.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var bigger)
            || stock is < 30 or > 120 || bigger is < 30 or > 120)
        {
            MessageBox.Show(this, "Enter both bores in millimetres, between 30 and 120.", "Check the numbers", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        StockBoreMm = stock;
        NewBoreMm = bigger;
        DialogResult = true;
    }
}
