using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Me71Tuner.Core.Tuning;

namespace Me71Tuner.App;

/// <summary>Works out KRKTE from injector data the user enters. It suggests nothing on its own.</summary>
public sealed class InjectorDialog : Window
{
    private readonly TextBox _flow = Box("");
    private readonly TextBox _rated = Box("");
    private readonly TextBox _fuel = Box("");
    private readonly TextBox _multiplier = Box("1.00");
    private readonly CheckBox _e85 = new() { Content = "E85 / ethanol blend", Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBox _ethanol = Box("85");
    private readonly TextBlock _result = new() { Margin = new Thickness(0, 12, 0, 0), FontWeight = FontWeights.SemiBold };
    private readonly Button _apply = new() { Content = "Write KRKTE", IsDefault = true, IsEnabled = false, Padding = new Thickness(12, 2, 12, 2) };

    public double Krkte { get; private set; }

    public InjectorDialog(double currentKrkte)
    {
        Title = "Injector calculator";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = new StackPanel { Margin = new Thickness(16), MaxWidth = 460 };
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "KRKTE = 32.9 / (injector flow at your fuel pressure), the S4wiki formula for the 2.7T (74 x 2.671 l / 6). " +
                   "Flow is scaled from its rated pressure by the square root of the pressure ratio. The multiplier is yours to set; 1.00 applies the formula as-is.",
        });
        panel.Children.Add(Row("Injector flow (cc/min):", _flow));
        panel.Children.Add(Row("Rated at (bar):", _rated));
        panel.Children.Add(Row("Your fuel pressure (bar):", _fuel));
        panel.Children.Add(Row("Multiplier:", _multiplier));
        panel.Children.Add(_e85);
        panel.Children.Add(Row("Ethanol content (%):", _ethanol));
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
            Text = "Ethanol needs more fuel for the same air. The blend's stoichiometric AFR is worked out from its ethanol content "
                + $"(pure ethanol {InjectorMath.EthanolStoich}, gasoline {InjectorMath.GasolineStoich}, mixed by mass), and KRKTE is multiplied "
                + $"by {InjectorMath.GasolineStoich} ÷ that (E85: about {InjectorMath.BlendStoich(85):0.0}, x{InjectorMath.FuelFactor(InjectorMath.BlendStoich(85)):0.##}). "
                + "Pump E85 is often 51-83% ethanol, so test yours and check fueling with a wideband.",
        });
        _ethanol.IsEnabled = false;
        _e85.Click += (_, _) =>
        {
            _ethanol.IsEnabled = _e85.IsChecked == true;
            Recalculate();
        };
        panel.Children.Add(new TextBlock { Text = $"Current KRKTE: {currentKrkte:0.#####} ms/%", Margin = new Thickness(0, 8, 0, 0) });
        panel.Children.Add(_result);

        foreach (var box in new[] { _flow, _rated, _fuel, _multiplier, _ethanol })
        {
            box.TextChanged += (_, _) => Recalculate();
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        _apply.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(_apply);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(12, 2, 12, 2), Margin = new Thickness(8, 0, 0, 0) });
        panel.Children.Add(buttons);
        Content = panel;
    }

    private void Recalculate()
    {
        _apply.IsEnabled = false;
        if (!Read(_flow, out var flow) || !Read(_rated, out var rated) || !Read(_fuel, out var fuel) || !Read(_multiplier, out var multiplier)
            || flow <= 0 || rated <= 0 || fuel <= 0 || multiplier <= 0)
        {
            _result.Text = "Enter all four values.";
            return;
        }
        var fuelFactor = 1.0;
        var stoich = InjectorMath.GasolineStoich;
        if (_e85.IsChecked == true)
        {
            if (!Read(_ethanol, out var ethanol) || ethanol < 0 || ethanol > 100)
            {
                _result.Text = "Enter the ethanol content, 0 to 100%.";
                return;
            }
            stoich = InjectorMath.BlendStoich(ethanol);
            fuelFactor = InjectorMath.FuelFactor(stoich);
        }
        Krkte = InjectorMath.Krkte(flow, rated, fuel, multiplier, fuelFactor);
        var effective = InjectorMath.FlowAtPressure(flow, rated, fuel);
        _result.Text = $"Flow at {fuel:0.##} bar: {effective:0} cc/min.  KRKTE: {Krkte:0.#####} ms/%"
            + (_e85.IsChecked == true ? $"\nBlend stoich {stoich:0.00}:1, fuel factor x{fuelFactor:0.###}" : "");
        _apply.IsEnabled = true;
    }

    private static bool Read(TextBox box, out double value) =>
        double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);

    private static TextBox Box(string text) => new() { Width = 90, Text = text, Margin = new Thickness(8, 0, 0, 0) };

    private static StackPanel Row(string label, TextBox box)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(new TextBlock { Text = label, Width = 170, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(box);
        return row;
    }
}
