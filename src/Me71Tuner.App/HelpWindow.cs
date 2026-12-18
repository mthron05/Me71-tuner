using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Me71Tuner.App;

/// <summary>A plain scrolling page of help text.</summary>
public sealed class HelpWindow : Window
{
    public HelpWindow(string title, string text)
    {
        Title = title;
        Width = 820;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13,
            Padding = new Thickness(12),
            BorderThickness = new Thickness(0),
        };
    }
}
