using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Me71Tuner.App;

/// <summary>One editable cell. Writes go through the session so values are rounded to what the ECU can store.</summary>
public sealed class MapCell(double initial, double stock, Func<double, double> write, Func<double, System.Windows.Media.Brush?>? heat = null, string? trace = null) : INotifyPropertyChanged
{
    private double _value = initial;

    public event PropertyChangedEventHandler? PropertyChanged;

    public double Stock { get; } = stock;

    public double Value
    {
        get => _value;
        set
        {
            if (value.Equals(_value))
            {
                return;
            }
            try
            {
                _value = write(value);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
            {
                System.Windows.MessageBox.Show(ex.Message, "Value not stored", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
            OnChanged();
            OnChanged(nameof(IsChanged));
            OnChanged(nameof(Heat));
            OnChanged(nameof(ToolTip));
        }
    }

    public bool IsChanged => Math.Abs(_value - Stock) > 1e-9;

    /// <summary>Cell background colored by value (low blue to high red), like a heat map.</summary>
    public System.Windows.Media.Brush? Heat => heat?.Invoke(_value);

    public string ToolTip => "Stock: " + Stock.ToString("0.#####", CultureInfo.CurrentCulture) + (trace is null ? "" : "\n" + trace);

    private int _live;

    /// <summary>Live view: 2 = the cell the engine is on now, 1 = a neighbor it's interpolating with, 0 = not in use.</summary>
    public int Live
    {
        get => _live;
        set
        {
            if (value != _live)
            {
                _live = value;
                OnChanged();
            }
        }
    }

    /// <summary>Where this cell is in the map (row, column), whatever the grid layout.</summary>
    public (int Row, int Col) At { get; init; }

    /// <summary>Logged samples landed in this cell (see Logging > Show logged data on maps).</summary>
    public bool HasTrace => trace is not null;

    private void OnChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A displayed row: its axis label and its cells.</summary>
public sealed class MapRow(string label, IReadOnlyList<MapCell> cells)
{
    public string Label { get; } = label;

    public IReadOnlyList<MapCell> Cells { get; } = cells;
}
