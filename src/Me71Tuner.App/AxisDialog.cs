using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Me71Tuner.Core.Tuning;

namespace Me71Tuner.App;

/// <summary>
/// Edits a map's X and Y axes. Every map that shares an axis is listed, and by default re-interpolated so it keeps
/// the same values at every operating point inside the old range.
/// </summary>
public sealed class AxisDialog : Window
{
    private readonly TuneSession _session;
    private readonly string _map;
    private readonly CheckBox _reinterpolate = new()
    {
        Content = "Re-interpolate every map that uses the axis, so they keep their values at each rpm/load (recommended)",
        IsChecked = true,
        Margin = new Thickness(0, 10, 0, 0),
    };
    private readonly List<(bool IsX, TextBox Box)> _boxes = [];

    /// <summary>Plain-text summary of what was changed, for the main window.</summary>
    public string Summary { get; private set; } = "";

    public AxisDialog(TuneSession session, string map)
    {
        _session = session;
        _map = map;
        Title = $"Edit axes of {map}";
        Width = 760;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "ME7 stores each axis once and every map that points at it reads the same breakpoints, so changing an axis " +
                   "changes all of the maps listed under it. Values must rise from left to right. Separate values with spaces or commas.",
        });
        foreach (var isX in new[] { true, false })
        {
            if (AxisEditor.Axis(session, map, isX) is not { } axis)
            {
                continue;
            }
            var values = isX ? session.XAxis(map) : session.YAxis(map);
            var users = AxisEditor.Users(session, axis.Data!);
            panel.Children.Add(new TextBlock
            {
                Text = $"{(isX ? "X (columns)" : "Y (rows)")} axis, {Unit(axis.Units)}, {values.Count} points, address 0x{axis.Data!.Address:X}",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 12, 0, 2),
            });
            var box = new TextBox { Text = string.Join("  ", values.Select(v => v.ToString("0.###", CultureInfo.InvariantCulture))), TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(box);
            panel.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Foreground = System.Windows.Media.Brushes.SteelBlue,
                Text = "Used by: " + string.Join(", ", users.Select(u => $"{u.Map} ({(u.IsXAxis ? "columns" : "rows")})")),
            });
            _boxes.Add((isX, box));
        }
        if (_boxes.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = "This map has no stored axes to edit (its breakpoints are fixed labels).", Margin = new Thickness(0, 10, 0, 0) });
        }
        panel.Children.Add(_reinterpolate);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = "Apply", IsDefault = true, Padding = new Thickness(12, 2, 12, 2), IsEnabled = _boxes.Count > 0 };
        ok.Click += (_, _) => Apply();
        buttons.Children.Add(ok);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(12, 2, 12, 2), Margin = new Thickness(8, 0, 0, 0) });
        panel.Children.Add(buttons);
        Content = panel;
    }

    private void Apply()
    {
        var lines = new List<string>();
        try
        {
            // Parse everything first so nothing is half-applied on a typo.
            var parsed = _boxes.Select(b => (b.IsX, Values: Parse(b.Box.Text))).ToList();
            foreach (var (isX, values) in parsed)
            {
                var current = isX ? _session.XAxis(_map) : _session.YAxis(_map);
                if (values.Count == current.Count && values.Zip(current).All(p => Math.Abs(p.First - p.Second) < 1e-9))
                {
                    continue;
                }
                var result = AxisEditor.SetMapAxis(_session, _map, isX, values, _reinterpolate.IsChecked == true);
                lines.Add($"{(isX ? "X" : "Y")} axis changed (used by {string.Join(", ", result.Users.Select(u => u.Map).Distinct())})"
                    + (result.Reinterpolated.Count > 0 ? $"; re-interpolated {string.Join(", ", result.Reinterpolated)}" : "")
                    + (result.Notes.Count > 0 ? ". " + string.Join(" ", result.Notes) : ""));
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, "Edit axes", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Summary = string.Join(". ", lines);
        DialogResult = true;
    }

    private static List<double> Parse(string text)
    {
        var parts = text.Split([' ', ',', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var values = new List<double>();
        foreach (var p in parts)
        {
            if (!double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            {
                throw new ArgumentException($"\"{p}\" isn't a number.");
            }
            values.Add(v);
        }
        return values;
    }

    private static string Unit(string units) => string.IsNullOrWhiteSpace(units) ? "no unit" : units;
}
