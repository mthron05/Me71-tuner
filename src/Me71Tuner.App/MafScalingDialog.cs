using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Me71Tuner.Core.Tuning;
using Microsoft.Win32;

namespace Me71Tuner.App;

/// <summary>
/// MAF tools: rescale MLHFM for a new housing size, and switch the sensor type between Hitachi and Bosch
/// (MLOFS plus, optionally, a curve loaded from another file or pasted in). Every change keeps MLOFS in mind.
/// </summary>
public sealed class MafScalingDialog : Window
{
    private readonly TuneSession _session;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBox _oldDiameter = new() { Width = 70 };
    private readonly TextBox _newDiameter = new() { Width = 70 };
    private readonly TextBox _percent = new() { Width = 70 };
    private readonly ComboBox _type = new() { Width = 120, ItemsSource = new[] { "Hitachi", "Bosch" } };
    private readonly TextBox _offset = new() { Width = 70 };
    private readonly CheckBox _keepAirflow = new()
    {
        Content = "Keep the same airflow (move every MLHFM point by the offset change)",
        IsChecked = true,
        Margin = new Thickness(0, 6, 0, 0),
    };
    private readonly TextBlock _curveInfo = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBox _curveFactor = new() { Width = 70, Text = "1" };
    private MafCurve? _curve;

    /// <summary>What was changed, for the main window's status line.</summary>
    public List<string> Changes { get; } = [];

    public MafScalingDialog(TuneSession session)
    {
        _session = session;
        Title = "MAF scaling";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(_status);

        // Housing size.
        var housing = new StackPanel();
        housing.Children.Add(Note("Airflow scales with the housing's cross-section area, (new ÷ old diameter)². Use the inside diameters of the "
            + "old and new housings, or type a percentage instead. Only the airflow part (MLHFM − MLOFS) is scaled."));
        housing.Children.Add(Row("Old housing diameter (mm)", _oldDiameter));
        housing.Children.Add(Row("New housing diameter (mm)", _newDiameter));
        housing.Children.Add(Row("…or change airflow by (%)", _percent));
        housing.Children.Add(Button("Scale MLHFM", Scale_Click));
        panel.Children.Add(new GroupBox { Header = "Housing size", Content = housing, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 8) });

        // Sensor type.
        var sensor = new StackPanel();
        sensor.Children.Add(Note("The ECU subtracts MLOFS from the MLHFM output. S4wiki: Bosch MAFs use 200 kg/h, Hitachi 0. A different sensor "
            + "also needs that sensor's own voltage curve: load it from a file that runs that sensor, or paste it as \"volts airflow\" lines."));
        _type.SelectionChanged += (_, _) => _offset.Text = MafScaling.TypicalOffset(SelectedType).ToString("0", CultureInfo.InvariantCulture);
        sensor.Children.Add(Row("Sensor type", _type));
        sensor.Children.Add(Row("MLOFS (kg/h)", _offset));
        sensor.Children.Add(_keepAirflow);
        sensor.Children.Add(Button("Set sensor type / MLOFS", Offset_Click));
        var curveButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        curveButtons.Children.Add(Button("Load curve from .bin + .xdf…", LoadCurve_Click));
        curveButtons.Children.Add(Button("Paste curve…", PasteCurve_Click));
        sensor.Children.Add(curveButtons);
        sensor.Children.Add(_curveInfo);
        sensor.Children.Add(Row("Scale that curve's airflow by", _curveFactor));
        sensor.Children.Add(Button("Use this curve with the MLOFS above", ApplyCurve_Click));
        panel.Children.Add(new GroupBox { Header = "Sensor type (Hitachi or Bosch)", Content = sensor, Padding = new Thickness(6) });

        var close = new Button { Content = "Close", IsCancel = true, Padding = new Thickness(12, 2, 12, 2), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        close.Click += (_, _) => DialogResult = Changes.Count > 0;
        panel.Children.Add(close);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Refresh();
        _type.SelectedIndex = MafScaling.GuessType(session) == MafSensorType.Bosch ? 1 : 0;
        _offset.Text = MafScaling.Offset(session).ToString("0.#", CultureInfo.InvariantCulture);
    }

    private MafSensorType SelectedType => _type.SelectedIndex == 1 ? MafSensorType.Bosch : MafSensorType.Hitachi;

    private void Refresh()
    {
        var points = MafScaling.Points(_session);
        var volts = MafScaling.Volts(_session);
        _status.Text = $"Now: MLOFS {MafScaling.Offset(_session):0.#} kg/h (looks like a {MafScaling.GuessType(_session)} setup); "
            + $"MLHFM {points.Count} points, {points[^1]:0.#} kg/h at {volts[^1]:0.00} V."
            + (Changes.Count > 0 ? "\nDone: " + string.Join(" ", Changes) : "");
    }

    private void Scale_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            double factor;
            if (Number(_percent, allowEmpty: true) is { } pct)
            {
                factor = 1 + (pct / 100);
            }
            else
            {
                factor = MafScaling.HousingFactor(
                    Number(_oldDiameter) ?? throw new ArgumentException("Enter the old housing diameter."),
                    Number(_newDiameter) ?? throw new ArgumentException("Enter the new housing diameter."));
            }
            if (Confirm($"Scale MLHFM's airflow by {factor:0.####} ({(factor - 1):+0.0%;-0.0%})?"))
            {
                Changes.AddRange(MafScaling.Scale(_session, factor).Notes);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Warn(ex.Message);
        }
        Refresh();
    }

    private void Offset_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var offset = Number(_offset) ?? throw new ArgumentException("Enter MLOFS in kg/h.");
            Changes.AddRange(MafScaling.SetOffset(_session, offset, _keepAirflow.IsChecked == true).Notes);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Warn(ex.Message);
        }
        Refresh();
    }

    private void LoadCurve_Click(object sender, RoutedEventArgs e)
    {
        var bin = new OpenFileDialog { Title = "ECU file that runs the sensor you want", Filter = "ECU files (*.bin)|*.bin|All files|*.*" };
        if (bin.ShowDialog(this) != true)
        {
            return;
        }
        var xdf = new OpenFileDialog { Title = "XDF for that file", Filter = "TunerPro XDF (*.xdf)|*.xdf|All files|*.*" };
        if (xdf.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            SetCurve(MafScaling.ReadCurve(bin.FileName, xdf.FileName));
        }
        catch (Exception ex)
        {
            Warn("Couldn't read MLHFM from that file: " + ex.Message);
        }
    }

    private void PasteCurve_Click(object sender, RoutedEventArgs e)
    {
        var box = new TextBox { AcceptsReturn = true, Height = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas") };
        var window = new Window
        {
            Title = "Paste MAF curve",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(Note($"One \"volts airflow(kg/h)\" pair per line, or exactly {MafScaling.Volts(_session).Count} airflow values."));
        panel.Children.Add(box);
        var ok = new Button { Content = "Use", IsDefault = true, Padding = new Thickness(12, 2, 12, 2), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        ok.Click += (_, _) =>
        {
            try
            {
                SetCurve(MafScaling.ParseCurve(box.Text, _session));
                window.DialogResult = true;
            }
            catch (ArgumentException ex)
            {
                MessageBox.Show(window, ex.Message, "Paste MAF curve", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        panel.Children.Add(ok);
        window.Content = panel;
        window.ShowDialog();
    }

    private void SetCurve(MafCurve curve)
    {
        _curve = curve;
        _curveInfo.Text = $"Curve from {curve.Source}: {curve.Volts.Count} points, {curve.Volts[0]:0.00}-{curve.Volts[^1]:0.00} V, "
            + $"up to {curve.Airflow.Max():0.#} kg/h" + (curve.Offset is { } o ? $", its MLOFS {o:0.#} kg/h (put in the MLOFS box)." : ".");
        if (curve.Offset is { } offset)
        {
            _offset.Text = offset.ToString("0.#", CultureInfo.InvariantCulture);
        }
    }

    private void ApplyCurve_Click(object sender, RoutedEventArgs e)
    {
        if (_curve is null)
        {
            Warn("Load or paste a curve first.");
            return;
        }
        try
        {
            var offset = Number(_offset) ?? throw new ArgumentException("Enter MLOFS in kg/h.");
            var factor = Number(_curveFactor) ?? 1;
            if (Confirm($"Replace MLHFM with the curve from {_curve.Source} and set MLOFS to {offset:0.#} kg/h?"))
            {
                Changes.AddRange(MafScaling.ApplyCurve(_session, _curve, offset, factor).Notes);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Warn(ex.Message);
        }
        Refresh();
    }

    private static double? Number(TextBox box, bool allowEmpty = false)
    {
        if (string.IsNullOrWhiteSpace(box.Text))
        {
            return null;
        }
        return double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v
            : throw new ArgumentException($"\"{box.Text}\" isn't a number.");
    }

    private bool Confirm(string text) =>
        MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private void Warn(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.OK, MessageBoxImage.Warning);

    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };

    private static DockPanel Row(string label, FrameworkElement input)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        row.Children.Add(new TextBlock { Text = label, Width = 230, VerticalAlignment = VerticalAlignment.Center });
        input.HorizontalAlignment = HorizontalAlignment.Left;
        row.Children.Add(input);
        return row;
    }

    private static Button Button(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 6, 8, 0), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += click;
        return b;
    }
}
