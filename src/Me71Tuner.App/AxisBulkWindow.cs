using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Me71Tuner.Core.Tuning;

namespace Me71Tuner.App;

/// <summary>
/// Raise the rpm or load range of every map at once: lists every stored rpm or load axis, spreads the breakpoints
/// above a chosen value so the top one lands on the new maximum, and re-interpolates every map that reads each axis.
/// </summary>
public sealed class AxisBulkWindow : Window
{
    private readonly TuneSession _session;
    private readonly ComboBox _kind = new() { Width = 120, ItemsSource = new[] { "Rpm axes", "Load axes" }, SelectedIndex = 0 };
    private readonly TextBox _from = new() { Width = 70 };
    private readonly TextBox _top = new() { Width = 70 };
    private readonly CheckBox _reinterpolate = new() { Content = "Re-interpolate every map that reads a changed axis (keeps the values inside the old range)", IsChecked = true, Margin = new Thickness(0, 6, 0, 0) };
    private readonly StackPanel _axisList = new();
    private readonly TextBox _preview = new()
    {
        IsReadOnly = true,
        FontFamily = new FontFamily("Consolas"),
        FontSize = 11,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private IReadOnlyList<StoredAxis> _axes = [];

    /// <summary>One line per axis changed, for the main window.</summary>
    public List<string> Applied { get; } = [];

    public AxisBulkWindow(TuneSession session)
    {
        _session = session;
        Title = "Change rpm or load axes everywhere";
        Width = 1050;
        Height = 800;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(12) };
        var top = new StackPanel();
        top.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
            Text = "ME7 keeps many separate rpm and load axes, each shared by a few maps. This changes all the ticked ones together: "
                + "breakpoints at or below \"From\" stay where they are, the ones above are spread out so the top one lands on your new maximum. "
                + "With re-interpolation on, every map that reads a changed axis gets its old values back at the same rpm/load, and the new "
                + "points above the old top hold the old top value until you tune them. Limits: rpm axes go to 10200 rpm or more; stock load "
                + "axes are 8-bit and stop at 191.25%, so only KFZW, KFZW2 and KFZWMS (with the 16-bit load axis patch) and a few 16-bit axes can go higher.",
        });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Label("Axes:"));
        row.Children.Add(_kind);
        row.Children.Add(Label("   From:"));
        row.Children.Add(_from);
        row.Children.Add(Label("   New top:"));
        row.Children.Add(_top);
        var refresh = Button("Check axes", (_, _) => Refresh());
        row.Children.Add(refresh);
        top.Children.Add(row);
        top.Children.Add(_reinterpolate);
        if (!_session.LoadAxisInstalled)
        {
            top.Children.Add(new TextBlock
            {
                Text = "The 16-bit load axis patch isn't installed, so KFZW/KFZW2 can't go above 191%. Add it with the Load axis dropdown first.",
                Foreground = (Brush)FindResource("WarningText"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
            });
        }
        root.Children.Add(top.Docked(Dock.Top));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(Button("Apply to the ticked axes", (_, _) => ApplyPlans()));
        var close = Button("Close", (_, _) => Close());
        close.IsCancel = true;
        buttons.Children.Add(close);
        root.Children.Add(buttons.Docked(Dock.Bottom));

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var list = new ScrollViewer { Content = _axisList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 4) };
        grid.Children.Add(list);
        Grid.SetRow(_preview, 1);
        grid.Children.Add(_preview);
        root.Children.Add(grid);
        Content = root;

        _kind.SelectionChanged += (_, _) =>
        {
            Defaults();
            Refresh();
        };
        Defaults();
        Refresh();
    }

    private void Defaults()
    {
        if (_kind.SelectedIndex == 0)
        {
            _from.Text = "5000";
            _top.Text = "";
        }
        else
        {
            _from.Text = "120";
            _top.Text = "";
        }
    }

    private AxisKind Kind => _kind.SelectedIndex == 0 ? AxisKind.Rpm : AxisKind.Load;

    private bool TryNumbers(out double from, out double top)
    {
        top = 0;
        if (!double.TryParse(_from.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out from))
        {
            return false;
        }
        return double.TryParse(_top.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out top) && top > from;
    }

    /// <summary>Lists the axes of the chosen kind, with what the stretch would make of each.</summary>
    private void Refresh()
    {
        _axes = AxisBulk.All(_session).Where(a => a.Kind == Kind).ToList();
        _axisList.Children.Clear();
        var haveNumbers = TryNumbers(out var from, out var top);
        var plans = haveNumbers ? AxisBulk.Plan(_axes, from, top) : null;
        var sb = new StringBuilder();
        sb.AppendLine(haveNumbers
            ? $"Spreading the points above {from:0.#} so the top lands on {top:0.#}:"
            : "Enter From and a New top above it, then press Check axes to see the new breakpoints.");
        for (var i = 0; i < _axes.Count; i++)
        {
            var axis = _axes[i];
            var plan = plans?[i];
            var box = new CheckBox
            {
                Content = axis.Label,
                Tag = axis,
                IsChecked = plan is { Problem: null },
                IsEnabled = plan is null || plan.Problem is null,
                Margin = new Thickness(0, 1, 0, 1),
                ToolTip = plan?.Problem is { } p ? "Can't change: " + p : "Every map listed reads this axis and moves with it.",
            };
            _axisList.Children.Add(box);
            if (plan is not null)
            {
                sb.AppendLine();
                sb.AppendLine(axis.Label);
                sb.AppendLine("  now: " + string.Join(", ", axis.Values.Select(v => v.ToString("0.#", CultureInfo.InvariantCulture))));
                sb.AppendLine(plan.Problem is { } problem
                    ? "  can't change: " + problem
                    : "  new: " + string.Join(", ", plan.NewValues.Select(v => v.ToString("0.#", CultureInfo.InvariantCulture))));
            }
        }
        _preview.Text = sb.ToString();
    }

    private void ApplyPlans()
    {
        if (!TryNumbers(out var from, out var top))
        {
            _preview.Text = "Enter From and a New top above it first.";
            return;
        }
        var ticked = _axisList.Children.OfType<CheckBox>().Where(b => b.IsChecked == true).Select(b => (StoredAxis)b.Tag).ToList();
        if (ticked.Count == 0)
        {
            _preview.Text = "Tick at least one axis.";
            return;
        }
        var confirm = MessageBox.Show(this,
            $"Change {ticked.Count} {(Kind == AxisKind.Rpm ? "rpm" : "load")} axes so they reach {top:0.#}? Every map that reads them moves too. "
            + "You can take it back with Edit > Undo.",
            Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }
        try
        {
            var lines = AxisBulk.Apply(_session, AxisBulk.Plan(ticked, from, top), _reinterpolate.IsChecked == true);
            Applied.AddRange(lines);
            Refresh();
            _preview.Text = "Done:\n" + string.Join("\n", lines) + "\n\n" + _preview.Text;
        }
        catch (ArgumentException ex)
        {
            _preview.Text = "Stopped: " + ex.Message + "\nAxes listed before this one were already changed; use Edit > Undo to take them back.";
        }
    }

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };

    private static Button Button(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0) };
        b.Click += click;
        return b;
    }
}
