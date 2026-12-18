using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Me71Tuner.Core.Tuning;

namespace Me71Tuner.App;

/// <summary>Asks for the launch rpm (NMAX) and normal redline (NMAXOG) before turning on the soft launch limiter.
/// Both boxes start at the file's current rev limit; the app does not pick a launch rpm for you.</summary>
public sealed class SoftLimiterDialog : Window
{
    private readonly TextBox _launch;
    private readonly TextBox _redline;

    public double LaunchRpm { get; private set; }

    public double RedlineRpm { get; private set; }

    public SoftLimiterDialog(TuneSession session)
    {
        Title = SettingSwitches.DisplayName(SettingSwitch.SoftLaunchLimiter);
        Width = 520;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var current = SettingSwitches.EffectiveRevLimit(session).ToString("0", CultureInfo.InvariantCulture);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = SettingSwitches.Explanation(SettingSwitch.SoftLaunchLimiter) });
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Text = "Both boxes start at your file's current rev limit. Enter your own launch rpm. NMAXF (over-rev) is raised if it would be less than 300 rpm above the redline.",
        });
        _launch = AddRow(panel, "Launch rpm while stopped (NMAX)", current);
        _redline = AddRow(panel, "Normal redline (NMAXOG)", current);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = "Turn on", IsDefault = true, Padding = new Thickness(12, 2, 12, 2) };
        ok.Click += (_, _) => Apply();
        buttons.Children.Add(ok);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(12, 2, 12, 2), Margin = new Thickness(8, 0, 0, 0) });
        panel.Children.Add(buttons);
        Content = panel;
    }

    private static TextBox AddRow(Panel panel, string label, string value)
    {
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(new TextBlock { Text = label, Width = 240, VerticalAlignment = VerticalAlignment.Center });
        var box = new TextBox { Text = value };
        row.Children.Add(box);
        panel.Children.Add(row);
        return box;
    }

    private void Apply()
    {
        if (!double.TryParse(_launch.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var launch)
            || !double.TryParse(_redline.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var redline))
        {
            MessageBox.Show(this, "Enter both rpm values as numbers.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (SettingSwitches.CheckSoftLimiterRpm(launch, redline) is { } problem)
        {
            MessageBox.Show(this, problem, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        LaunchRpm = launch;
        RedlineRpm = redline;
        DialogResult = true;
    }
}
