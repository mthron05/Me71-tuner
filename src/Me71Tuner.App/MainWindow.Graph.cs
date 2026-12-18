using System.Windows;
using System.Windows.Controls;

namespace Me71Tuner.App;

/// <summary>The graph under the map table: kept in step with edits and with the cells picked in the table.</summary>
public partial class MainWindow
{
    private bool _gridTransposed;

    private void RefreshGraph()
    {
        if (_session is null || _selectedMap is null || !_session.TryGetTable(_selectedMap, out _))
        {
            return;
        }
        var working = _session.ReadWorking(_selectedMap);
        for (var r = 0; r < working.GetLength(0); r++)
        {
            for (var c = 0; c < working.GetLength(1); c++)
            {
                Graph.SetCell(r, c, working[r, c]);
            }
        }
    }

    private void MapGrid_SelectedCellsChanged(object sender, SelectedCellsChangedEventArgs e)
    {
        if (MapGrid.ItemsSource is not IList<MapRow> rows)
        {
            return;
        }
        var marked = new List<(int Row, int Col)>();
        foreach (var cell in MapGrid.SelectedCells)
        {
            if (cell.Item is not MapRow row || cell.Column is null)
            {
                continue;
            }
            var rowIndex = rows.IndexOf(row);
            var colIndex = cell.Column.DisplayIndex;
            if (rowIndex < 0 || colIndex < 0)
            {
                continue;
            }
            marked.Add(_gridTransposed ? (0, rowIndex) : (rowIndex, colIndex));
        }
        Graph.Mark(marked);
    }

    private void GraphMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Graph is null)
        {
            return;
        }
        Graph.Mode = GraphModeCombo.SelectedIndex == 1 ? MapGraphMode.Lines : MapGraphMode.Surface;
        Graph.InvalidateVisual();
    }

    private void ShowGraph_Changed(object sender, RoutedEventArgs e)
    {
        if (GraphRow is null)
        {
            return;
        }
        var show = ShowGraphBox.IsChecked == true;
        GraphRow.Height = show ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        GraphSplitterRow.Height = show ? new GridLength(6) : new GridLength(0);
        GraphPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HeatColors_Changed(object sender, RoutedEventArgs e)
    {
        if (_selectedMap is not null && MapGrid is not null)
        {
            ShowMap(_selectedMap);
        }
    }
}
