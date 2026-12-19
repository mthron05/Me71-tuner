using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Me71Tuner.Core.Tuning;
using Microsoft.Win32;

namespace Me71Tuner.App;

/// <summary>
/// Projects: one file per car or tune that remembers the base file, XDF, every edit, the car setup, the map you were
/// on, loaded logs and tool settings. The open project saves itself a moment after each change and when the app
/// closes, and the last one opens again at startup, so you pick up where you left off.
/// </summary>
public partial class MainWindow
{
    private const string BaseTitle = "ME7 Workshop - ME7.1 tuner for the 8D0907551M";
    private TuneProject? _project;
    private string? _projectPath;
    private DispatcherTimer? _autosave;
    private bool _restoringProject;

    // Tool state that projects remember (kept even without a project, for the session).
    private CarSetup? _carSetup;
    private List<string> _logPaths = [];
    private string? _coldStartPoints;
    private double? _ethanolPercent;
    private Dictionary<string, string> _autoTuneInputs = [];

    private static string ProjectsFolder()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), AppSettings.FolderName, "Projects");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Set by the CI smoke test: don't reopen projects or save settings.</summary>
    public bool SmokeTest { get; init; }

    /// <summary>Rendered height of the map list, for the CI layout check.</summary>
    public double MapListHeight => MapTree.ActualHeight;

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (!SmokeTest && _settings.ReopenLastProject && _settings.LastProjectPath is { } last && File.Exists(last))
        {
            await OpenProjectAsync(last);
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!SmokeTest)
        {
            SaveProject(quiet: true);
        }
    }

    /// <summary>Called after anything changes the tune or a remembered setting.</summary>
    private void MarkProjectDirty()
    {
        if (_project is null || _restoringProject)
        {
            return;
        }
        if (_autosave is null)
        {
            _autosave = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _autosave.Tick += (_, _) =>
            {
                _autosave.Stop();
                SaveProject(quiet: true);
            };
        }
        _autosave.Stop();
        _autosave.Start();
        ProjectStatus.Text = $"Project: {_project.Name} (saving…)";
    }

    private bool SaveProject(bool quiet)
    {
        _autosave?.Stop();
        if (_project is null || _projectPath is null || _session is null)
        {
            return false;
        }
        try
        {
            _project.BasePath = _session.StockPath;
            _project.XdfPath = _settings.LastXdfPath ?? _project.XdfPath;
            _project.CaptureFrom(_session);
            _project.SelectedMap = _selectedMap;
            _project.CarSetup = _carSetup;
            _project.LogPaths = [.. _logPaths];
            _project.LastSavedPath = _lastSavedPath;
            _project.UpdateLinkedMaps = AutoLinked.IsChecked == true;
            _project.MirrorCamMaps = MirrorCams.IsChecked == true;
            _project.ColdStartPoints = _coldStartPoints;
            _project.EthanolPercent = _ethanolPercent;
            _project.AutoTuneInputs = _autoTuneInputs.Count == 0 ? null : new(_autoTuneInputs);
            _project.Save(_projectPath);
            ProjectStatus.Text = $"Project: {_project.Name} (saved {DateTime.Now:t})";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ProjectStatus.Text = $"Project: {_project.Name} (NOT saved: {ex.Message})";
            if (!quiet)
            {
                MessageBox.Show(this, "The project couldn't be saved: " + ex.Message, "Projects", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return false;
        }
    }

    /// <summary>Saves and lets go of the open project (the tune stays open, just no longer tracked).</summary>
    private void CloseProject()
    {
        SaveProject(quiet: true);
        _project = null;
        _projectPath = null;
        _settings.LastProjectPath = null;
        _settings.Save();
        Title = BaseTitle;
        ProjectStatus.Text = "No project: Projects > New project keeps your place.";
    }

    private async Task OpenProjectAsync(string path)
    {
        TuneProject project;
        try
        {
            project = TuneProject.Load(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            MessageBox.Show(this, "Can't read that project: " + ex.Message, "Projects", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var basePath = Locate(project.BasePath, $"Find the base file for \"{project.Name}\"", "ECU image (*.bin)|*.bin|All files (*.*)|*.*");
        if (basePath is null)
        {
            return;
        }
        var xdfPath = Locate(project.XdfPath, $"Find the XDF for \"{project.Name}\"", "TunerPro definition (*.xdf)|*.xdf");
        if (xdfPath is null)
        {
            return;
        }

        CloseProject();
        if (!await OpenFilesAsync(basePath, xdfPath))
        {
            return;
        }

        _restoringProject = true;
        try
        {
            var warnings = new List<string>();
            try
            {
                warnings.AddRange(project.RestoreTo(_session!));
            }
            catch (InvalidOperationException ex)
            {
                warnings.Add("Your edits couldn't be put back: " + ex.Message);
            }
            AutoLinked.IsChecked = project.UpdateLinkedMaps;
            MirrorCams.IsChecked = project.MirrorCamMaps;
            _carSetup = project.CarSetup;
            _logPaths = [.. project.LogPaths];
            _coldStartPoints = project.ColdStartPoints;
            _ethanolPercent = project.EthanolPercent;
            _autoTuneInputs = project.AutoTuneInputs is { } inputs ? new(inputs) : [];
            _lastSavedPath = project.LastSavedPath is { } saved && File.Exists(saved) ? saved : null;
            AfterPatchChange();
            _history?.Reset(_session!.Working);
            UpdateEditCommands();
            ShowMap(project.SelectedMap is { } m && _session!.TryGetTable(m, out _) ? m : null);
            if (warnings.Count > 0)
            {
                MessageBox.Show(this, string.Join("\n", warnings), $"Project \"{project.Name}\"", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            _restoringProject = false;
        }

        _project = project;
        _projectPath = path;
        project.BasePath = basePath;
        project.XdfPath = xdfPath;
        _settings.AddRecentProject(path);
        _settings.Save();
        Title = $"{BaseTitle} - {project.Name}";
        var changed = _session!.Changes().Count;
        ProjectStatus.Text = $"Project: {project.Name} (opened, {changed} changed map(s) restored)";
        SaveProject(quiet: true);
    }

    private string? Locate(string path, string title, string filter)
    {
        if (File.Exists(path))
        {
            return path;
        }
        MessageBox.Show(this, $"This project's file isn't where it was:\n{path}\n\nShow the app where it is now.", "Projects", MessageBoxButton.OK, MessageBoxImage.Information);
        var dialog = new OpenFileDialog { Title = title, Filter = filter, FileName = Path.GetFileName(path) };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            MessageBox.Show(this, "Open a base file and its XDF first (File > Open). The project then remembers them and every edit you make.",
                "New project", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var name = Prompt("New project", "Project name (for example the car, or \"E85 tune\"):",
            Path.GetFileNameWithoutExtension(_session.StockPath));
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }
        var path = Path.Combine(ProjectsFolder(), TuneProject.FileNameFor(name));
        if (File.Exists(path)
            && MessageBox.Show(this, $"A project called \"{name}\" already exists. Replace it with the file open now?", "New project",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }
        SaveProject(quiet: true);
        _project = new TuneProject { Name = name.Trim(), BasePath = _session.StockPath, XdfPath = _settings.LastXdfPath ?? "" };
        _projectPath = path;
        _settings.AddRecentProject(path);
        _settings.Save();
        Title = $"{BaseTitle} - {_project.Name}";
        SaveProject(quiet: false);
    }

    private async void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open project",
            Filter = "ME7 Workshop project (*" + TuneProject.Extension + ")|*" + TuneProject.Extension,
            InitialDirectory = ProjectsFolder(),
        };
        if (dialog.ShowDialog(this) == true)
        {
            await OpenProjectAsync(dialog.FileName);
        }
    }

    private void SaveProject_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null)
        {
            NewProject_Click(sender, e);
            return;
        }
        SaveProject(quiet: false);
    }

    private void CloseProject_Click(object sender, RoutedEventArgs e) => CloseProject();

    private void ProjectsFolder_Click(object sender, RoutedEventArgs e) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ProjectsFolder()) { UseShellExecute = true });

    private void ReopenLast_Click(object sender, RoutedEventArgs e)
    {
        _settings.ReopenLastProject = ReopenLastMenu.IsChecked;
        _settings.Save();
    }

    private void ProjectsMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        ReopenLastMenu.IsChecked = _settings.ReopenLastProject;
        RecentProjectsMenu.Items.Clear();
        var recent = _settings.RecentProjects.Where(File.Exists).ToList();
        if (recent.Count == 0)
        {
            RecentProjectsMenu.Items.Add(new MenuItem { Header = "(none yet)", IsEnabled = false });
            return;
        }
        foreach (var path in recent)
        {
            var item = new MenuItem
            {
                Header = Path.GetFileName(path).Replace(TuneProject.Extension, "", StringComparison.OrdinalIgnoreCase).Replace("_", "__"),
                ToolTip = path,
                IsChecked = string.Equals(path, _projectPath, StringComparison.OrdinalIgnoreCase),
            };
            item.Click += async (_, _) => await OpenProjectAsync(path);
            RecentProjectsMenu.Items.Add(item);
        }
    }

    private string? Prompt(string title, string label, string initial)
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 6, 0, 0) };
        var window = new Window
        {
            Title = title,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
        };
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);
        var ok = new Button { Content = "OK", IsDefault = true, Padding = new Thickness(14, 2, 14, 2), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        ok.Click += (_, _) => window.DialogResult = true;
        panel.Children.Add(ok);
        window.Content = panel;
        window.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return window.ShowDialog() == true ? box.Text : null;
    }

    private void ColdStart_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        var window = new ColdStartWindow(_session, _coldStartPoints, _ethanolPercent ?? _carSetup?.EthanolPercent, map =>
        {
            ShowMap(map);
        })
        { Owner = this };
        window.ShowDialog();
        _coldStartPoints = window.PointsText;
        _ethanolPercent = window.EthanolPercent;
        if (window.Changes.Count > 0)
        {
            BuildTree();
            ShowMap(_selectedMap);
            OnMapEdited();
            LinkedInfo.Text = string.Join(" ", window.Changes);
        }
        MarkProjectDirty();
    }

    private void AutoTune_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        var window = new AutoTuneWindow(_session, _autoTuneInputs, (map, description) =>
        {
            ApplyLinked(map, []);
            _pendingEdit = description;
            OnMapEdited();
        })
        { Owner = this };
        window.ShowDialog();
        _autoTuneInputs = window.Inputs;
        if (window.Applied.Count > 0)
        {
            ShowMap(_selectedMap);
            LinkedInfo.Text = "Auto-tune: " + string.Join("; ", window.Applied);
        }
        MarkProjectDirty();
    }

    private void AxisBulk_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }
        var window = new AxisBulkWindow(_session) { Owner = this };
        window.ShowDialog();
        // Recorded as one undo step (nothing is recorded when nothing changed).
        _pendingEdit = window.Applied.Count > 0 ? $"Changed {window.Applied.Count} axes everywhere" : "Axis change";
        ShowMap(_selectedMap);
        OnMapEdited();
        if (window.Applied.Count > 0)
        {
            LinkedInfo.Text = "Axes: " + string.Join(" ", window.Applied);
        }
    }
}
