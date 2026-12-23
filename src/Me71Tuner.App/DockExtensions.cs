using System.Windows;
using System.Windows.Controls;

namespace Me71Tuner.App;

internal static class DockExtensions
{
    public static T Docked<T>(this T element, Dock dock)
        where T : UIElement
    {
        DockPanel.SetDock(element, dock);
        return element;
    }
}
