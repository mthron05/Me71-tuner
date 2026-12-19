using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Me71Tuner.Core.Tuning;

namespace Me71Tuner.App;

/// <summary>
/// Auto-tune: you type the targets (max load, boost ceiling, timing, WOT lambda, rev limit) and the app builds the
/// maps from them, interpolated onto each map's own axes. Preview first, then apply; every apply is one undo step.
/// Nothing here picks a target for you.
/// </summary>
public sealed class AutoTuneWindow : Window
{
    private readonly TuneSession _session;
    private readonly Action<string, string> _onApplied;
    private readonly Dictionary<string, TextBox> _boxes = [];
    private readonly TextBox _preview = new()
    {
        IsReadOnly = true,
        FontFamily = new FontFamily("Consolas"),
        FontSize = 11,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        TextWrapping = TextWrapping.NoWrap,
    };

    private readonly CheckBox _alsoKnock = new() { Content = "Also write LDRXNZK (the load limit used while knock control is pulling timing)", Margin = new Thickness(0, 4, 0, 0) };
    private readonly ComboBox _boostUnit = new() { Width = 90, ItemsSource = new[] { "psi", "bar", "kPa" }, SelectedIndex = 0 };
    private readonly CheckBox _kfzw = new() { Content = "KFZW", IsChecked = true, Margin = new Thickness(0, 0, 10, 0) };
    private readonly CheckBox _kfzw2 = new() { Content = "KFZW2", IsChecked = true };
    private readonly ComboBox _timingMode = new() { Width = 260, ItemsSource = new[] { "My numbers are the advance (°)", "My numbers are added to the map (°, negative = retard)" }, SelectedIndex = 0 };
    private readonly CheckBox _capTiming = new() { Content = "Never advance past what the map has now (only remove timing)", Margin = new Thickness(0, 4, 0, 0) };

    private TargetPlan? _plan;

    /// <summary>"map: what was done" for each apply, for the main window's status line.</summary>
    public List<string> Applied { get; } = [];

    /// <summary>What's typed in the boxes, to keep with the project.</summary>
    public Dictionary<string, string> Inputs => _boxes.ToDictionary(b => b.Key, b => b.Value.Text);

    public AutoTuneWindow(TuneSession session, IReadOnlyDictionary<string, string> inputs, Action<string, string> onApplied)
    {
        _session = session;
        _onApplied = onApplied;
        Title = "Auto-tune from your targets";
        Width = 1000;
        Height = 780;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(Note(
            "Type your targets and the app builds the maps from them: each value is interpolated between your points onto the map's own " +
            "rpm and load breakpoints. Cells outside the range you entered are left as they are. Press Preview to see every cell that " +
            "would change, then Apply. Each apply is one Undo step, and linked maps (KFMIOP, NMAXF) follow when \"Update linked maps\" is on. " +
            "You choose every number; the app doesn't suggest targets.").Docked(Dock.Top));

        var close = new Button { Content = "Close", IsCancel = true, Padding = new Thickness(12, 2, 12, 2), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        close.Click += (_, _) => Close();
        root.Children.Add(close.Docked(Dock.Bottom));

        var previewPanel = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Height = 230 };
        previewPanel.Children.Add(new TextBlock { Text = "Preview", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) }.Docked(Dock.Top));
        previewPanel.Children.Add(_preview);
        root.Children.Add(previewPanel.Docked(Dock.Bottom));

        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Load and boost", Content = Scroll(LoadTab()) });
        tabs.Items.Add(new TabItem { Header = "Timing", Content = Scroll(TimingTab()) });
        tabs.Items.Add(new TabItem { Header = "WOT lambda", Content = Scroll(LambdaTab()) });
        tabs.Items.Add(new TabItem { Header = "Rev limit", Content = Scroll(RevTab()) });
        tabs.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource == tabs)
            {
                _plan = null;
                _preview.Text = "";
            }
        };
        root.Children.Add(tabs);
        Content = root;

        foreach (var (key, box) in _boxes)
        {
            if (inputs.TryGetValue(key, out var text))
            {
                box.Text = text;
            }
        }
    }

    // ---------- Tabs ----------

    private StackPanel LoadTab()
    {
        var p = new StackPanel { Margin = new Thickness(6) };
        p.Children.Add(Header("Max load by rpm (LDRXN)"));
        p.Children.Add(Note("One \"rpm  load %\" pair per line, for example \"3000 180\". This is the load ceiling the boost controller aims for at full throttle."));
        p.Children.Add(Box("load", 120));
        p.Children.Add(_alsoKnock);
        p.Children.Add(Buttons(
            ("Preview", () => Plan(() => TargetBuilder.PlanMaxLoad(_session, Curve("load"), _alsoKnock.IsChecked == true))),
            ("Apply", ApplyPlan)));

        p.Children.Add(Header("Let KFMIRL reach the load targets"));
        p.Children.Add(Note("Uses the same load targets. In each rpm row below your target, KFMIRL's upper columns are raised so the last one equals " +
            "your target, blending from no change at the torque % you choose. Rows already at or above the target are left alone."));
        var from = Box("kfmirlFrom", 0, 70);
        p.Children.Add(Row("Start blending at torque %:", from));
        p.Children.Add(Buttons(
            ("Preview", () => Plan(() => TargetBuilder.PlanKfmirlReach(_session, Curve("load"), Number("kfmirlFrom", "the starting torque %")))),
            ("Apply", ApplyPlan)));

        p.Children.Add(Header("Boost ceiling by rpm (KFLDHBN)"));
        p.Children.Add(Note("One \"rpm  boost\" pair per line (gauge, above atmosphere). The app turns each into a pressure ratio with the ambient " +
            "pressure you enter (1013 hPa is sea level) and writes it to every intake-temperature column."));
        p.Children.Add(Box("boost", 120));
        var ambient = Box("ambient", 0, 70);
        if (ambient.Text.Length == 0)
        {
            ambient.Text = TargetBuilder.SeaLevelHpa.ToString("0", CultureInfo.InvariantCulture);
        }
        var unitRow = Row("Units:", _boostUnit);
        unitRow.Children.Add(new TextBlock { Text = "   Ambient pressure (hPa):", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        unitRow.Children.Add(ambient);
        p.Children.Add(unitRow);
        p.Children.Add(Buttons(
            ("Preview", () => Plan(() => TargetBuilder.PlanBoostCeiling(_session, Curve("boost"), (BoostUnit)_boostUnit.SelectedIndex, Number("ambient", "the ambient pressure")))),
            ("Apply", ApplyPlan)));
        return p;
    }

    private StackPanel TimingTab()
    {
        var p = new StackPanel { Margin = new Thickness(6) };
        p.Children.Add(Header("Timing grid (KFZW / KFZW2)"));
        p.Children.Add(Note("Paste or type a grid: the first line is load % points, then one line per rpm with a value for each load point. " +
            "Tabs from Excel work. Example:\n  rpm   100   150   180\n  3000  18    12    9\n  6000  22    16    13\n" +
            "Values in between are interpolated; loads and rpm outside your grid aren't touched."));
        p.Children.Add(Box("timing", 170));
        var maps = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        maps.Children.Add(new TextBlock { Text = "Write to: ", VerticalAlignment = VerticalAlignment.Center });
        maps.Children.Add(_kfzw);
        maps.Children.Add(_kfzw2);
        p.Children.Add(maps);
        p.Children.Add(Row("Mode:", _timingMode));
        p.Children.Add(_capTiming);
        p.Children.Add(Buttons(
            ("Preview", () => Plan(() =>
            {
                var (cols, rows) = TargetBuilder.ParseGrid(Text("timing"));
                var targets = new List<string>();
                if (_kfzw.IsChecked == true)
                {
                    targets.Add("KFZW");
                }
                if (_kfzw2.IsChecked == true)
                {
                    targets.Add("KFZW2");
                }
                if (targets.Count == 0)
                {
                    throw new ArgumentException("Tick KFZW, KFZW2 or both.");
                }
                return TargetBuilder.PlanTiming(_session, cols, rows, targets,
                    _timingMode.SelectedIndex == 1 ? TimingMode.Offset : TimingMode.Absolute, _capTiming.IsChecked == true);
            })),
            ("Apply", ApplyPlan)));
        return p;
    }

    private StackPanel LambdaTab()
    {
        var p = new StackPanel { Margin = new Thickness(6) };
        p.Children.Add(Header("Lambda at full throttle by rpm (LAMFA)"));
        p.Children.Add(Note("One \"rpm  lambda\" pair per line, for example \"4000 0.80\". Written to the LAMFA columns at or above the torque request " +
            "you choose (1.0 = only the full-request column)."));
        p.Children.Add(Box("lambda", 120));
        var from = Box("lambdaFrom", 0, 70);
        if (from.Text.Length == 0)
        {
            from.Text = _session.TryGetTable(TargetBuilder.LambdaMap, out _) ? _session.XAxis(TargetBuilder.LambdaMap)[^1].ToString("0.##", CultureInfo.InvariantCulture) : "";
        }
        p.Children.Add(Row("From torque request column:", from));
        if (_session.TryGetTable(TargetBuilder.LambdaMap, out _))
        {
            p.Children.Add(Note("Your XDF's LAMFA columns: " + string.Join(", ", _session.XAxis(TargetBuilder.LambdaMap).Select(v => v.ToString("0.##", CultureInfo.InvariantCulture)))));
        }
        p.Children.Add(Buttons(
            ("Preview", () => Plan(() => TargetBuilder.PlanLambda(_session, Curve("lambda"), Number("lambdaFrom", "the torque request column")))),
            ("Apply", ApplyPlan)));
        return p;
    }

    private StackPanel RevTab()
    {
        var p = new StackPanel { Margin = new Thickness(6) };
        p.Children.Add(Header("Rev limit (NMAX)"));
        p.Children.Add(Note("The normal rev limit. For a launch limiter use Car setup > Soft launch limiter instead."));
        p.Children.Add(Row("Rev limit (rpm):", Box("rev", 0, 90)));
        p.Children.Add(Buttons(
            ("Preview", () => Plan(() => TargetBuilder.PlanRevLimit(_session, Number("rev", "the rev limit")))),
            ("Apply", ApplyPlan)));
        return p;
    }

    // ---------- Plan, preview, apply ----------

    private void Plan(Func<TargetPlan> build)
    {
        try
        {
            _plan = build();
            _preview.Text = Describe(_plan);
        }
        catch (ArgumentException ex)
        {
            _plan = null;
            _preview.Text = "Can't build this yet: " + ex.Message;
        }
    }

    private void ApplyPlan()
    {
        if (_plan is null)
        {
            _preview.Text = "Press Preview first, check the changes, then Apply.";
            return;
        }
        if (_plan.CellCount == 0)
        {
            _preview.Text = "Nothing to change: the maps already match your targets (or your rpm range misses every breakpoint).";
            return;
        }
        var (maps, clipped) = TargetBuilder.Apply(_session, _plan);
        foreach (var map in maps)
        {
            var cells = _plan.Maps.First(m => m.Map == map).Changes.Count;
            _onApplied(map, $"Auto-tune {_plan.Title} on {map} ({cells} cells)");
            Applied.Add($"{map} built from your targets ({cells} cells)");
        }
        _preview.Text = $"Applied {_plan.Title}: {_plan.CellCount} cells in {string.Join(", ", maps)}."
            + (clipped > 0 ? $"\n{clipped} cells were cut off at the map's storage limit, so they hold less than you asked for." : "")
            + "\nUse Edit > Undo in the main window to take it back.";
        _plan = null;
    }

    private string Describe(TargetPlan plan)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{plan.Title}: {plan.CellCount} cells would change.");
        foreach (var note in plan.Notes)
        {
            sb.AppendLine("Note: " + note);
        }
        foreach (var map in plan.Maps)
        {
            sb.AppendLine();
            if (map.Changes.Count == 0)
            {
                sb.AppendLine($"{map.Map}: no change.");
                continue;
            }
            var deltas = map.Changes.Select(c => c.New - c.Old).ToList();
            sb.AppendLine($"{map.Map}: {map.Changes.Count} cells, change {deltas.Min():+0.##;-0.##;0} to {deltas.Max():+0.##;-0.##;0}");
            var x = _session.XAxis(map.Map);
            var y = _session.YAxis(map.Map);
            foreach (var c in map.Changes.Take(400))
            {
                var at = (y.Count > c.Row && !double.IsNaN(y[c.Row]) ? $"{y[c.Row],7:0.##}" : "       ")
                    + (x.Count > c.Col && !double.IsNaN(x[c.Col]) ? $" x {x[c.Col],7:0.##}" : "");
                sb.AppendLine($"  {at}:  {c.Old,9:0.###}  ->  {c.New,9:0.###}");
            }
            if (map.Changes.Count > 400)
            {
                sb.AppendLine($"  ... and {map.Changes.Count - 400} more");
            }
        }
        return sb.ToString();
    }

    // ---------- Inputs ----------

    private IReadOnlyList<(double X, double Y)> Curve(string key) => TargetBuilder.ParseCurve(Text(key));

    private string Text(string key) => _boxes[key].Text;

    private double Number(string key, string what) =>
        double.TryParse(Text(key).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v
            : throw new ArgumentException($"Enter {what} as a number.");

    private TextBox Box(string key, double height, double width = double.NaN)
    {
        var box = new TextBox
        {
            AcceptsReturn = height > 0,
            AcceptsTab = height > 0,
            Height = height > 0 ? height : double.NaN,
            Width = width,
            HorizontalAlignment = height > 0 ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
            FontFamily = new FontFamily("Consolas"),
            VerticalScrollBarVisibility = height > 0 ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
        };
        box.TextChanged += (_, _) => _plan = null;
        _boxes[key] = box;
        return box;
    }

    private static StackPanel Row(string label, UIElement control)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        row.Children.Add(control);
        return row;
    }

    private static StackPanel Buttons(params (string Text, Action Click)[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (text, click) in buttons)
        {
            var b = new Button { Content = text, Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 6, 8, 0) };
            b.Click += (_, _) => click();
            row.Children.Add(b);
        }
        return row;
    }

    private static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    private static TextBlock Header(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) };

    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
}
