using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using AloCore;
using Microsoft.Win32;

namespace AloStudio;

/// <summary>Takes a weapon out of another model and puts it on a bone. Stays open beside the viewport, where the weapon is moved.</summary>
public sealed class WeaponWindow : Window
{
    public sealed class Row
    {
        public bool Include { get; set; }
        public required Mesh Mesh { get; init; }
        public required string Name { get; init; }
        public required string Info { get; init; }
    }

    readonly Func<AloModel> _model;
    readonly TextureResolver _search;
    readonly Settings _settings;
    readonly string? _modelPath;
    readonly Func<string, Action<AloModel>, bool> _edit;
    readonly Action<int> _select;
    readonly SceneView _view, _donorView;
    readonly ObservableCollection<Row> _rows = new(), _oldRows = new();
    WeaponSource? _source;

    readonly TextBlock _sourceText = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0), Text = "(none)" };
    readonly TextBlock _notes = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, Margin = new Thickness(10, 2, 10, 4) };
    readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(10, 6, 10, 4) };
    readonly ComboBox _grip = new() { MinWidth = 170, ToolTip = "The donor bone that holds the weapon. It ends up exactly on the target bone" };
    readonly ComboBox _muzzle = new() { MinWidth = 170, ToolTip = "The donor bone at the end of the barrel" };
    readonly ComboBox _target = new() { MinWidth = 170, ToolTip = "The bone of the open model that will carry the weapon" };
    readonly TextBox _muzzleName = new() { MinWidth = 120, Text = WeaponSwap.DefaultMuzzle, ToolTip = "Name of the muzzle bone in the open model. An existing bone with this name is replaced" };
    readonly TextBox _scale = new() { Width = 70, Text = "1", ToolTip = "Press Enter to apply" };
    readonly DataGrid _grid, _oldGrid;
    readonly Button _place, _apply, _selectWeapon, _selectMuzzle;
    readonly Panel _donorPart;
    readonly CheckBox _colors = new() { Content = "Color the changes in the main view", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    bool _pending;
    double _fullHeight;

    const string Guess = "(place at the far end)";

    public string MuzzleName => _muzzleName.Text.Trim();

    public WeaponWindow(Window owner, Func<AloModel> model, string? modelPath, TextureResolver search, Settings settings, SceneView view, int preselect,
        Func<string, Action<AloModel>, bool> edit, Action<int> select, Action apply)
    {
        Owner = owner;
        _model = model; _modelPath = modelPath; _search = search; _settings = settings; _edit = edit; _select = select; _view = view;
        _donorView = new SceneView { ShowGizmo = false, ToolTip = "Click a part to tick or untick it. Drag to turn, wheel to zoom" };
        Title = "Weapon from another model";
        Width = 580; Height = _fullHeight = Math.Min(900, SystemParameters.WorkArea.Height - 40);
        // at the left edge, so the viewport stays visible
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Math.Max(0, owner.Left + 20); Top = Math.Clamp(owner.Top + 90, 0, Math.Max(0, SystemParameters.WorkArea.Height - Height));

        var source = new WrapPanel { Margin = new Thickness(8, 8, 8, 4) };
        Label(source, "Take from:");
        source.Children.Add(_sourceText);
        source.Children.Add(Btn("Browse...", BrowseSource));
        source.Children.Add(Btn("From MEG...", BrowseMeg));

        _grid = MeshGrid(_rows, "Weapon meshes to copy");
        _oldGrid = MeshGrid(_oldRows, "Meshes to remove from the open model");
        _oldGrid.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, e) => { if (e.OriginalSource is CheckBox) ShowMarks(); }));
        _oldGrid.SelectionChanged += (_, _) => ShowMarks();
        _grid.SelectionChanged += (_, _) => ShowDonorMarks();
        _donorView.SelectionRequested += sel =>
        {
            if (_rows.FirstOrDefault(r => r.Mesh == sel.Object) is not { } row) return;
            row.Include = !row.Include;
            _grid.Items.Refresh();
            MeshesChanged();
        };
        _grid.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, e) => { if (e.OriginalSource is CheckBox) MeshesChanged(); }));

        var bones = new WrapPanel { Margin = new Thickness(8, 4, 8, 0) };
        Pair(bones, "Held at", _grip);
        Pair(bones, "Muzzle", _muzzle);
        Pair(bones, "Put on bone", _target);
        _grip.SelectionChanged += (_, _) => Refresh();
        _muzzle.SelectionChanged += (_, _) => Refresh();
        _target.SelectionChanged += (_, _) => ShowMarks();
        _scale.TextChanged += (_, _) => { if (!_pending) ShowMarks(); };
        _colors.Click += (_, _) => ShowMarks();
        _place = Btn("Put on bone", PlaceWeapon, "Shows the weapon in the main view, ready to be moved");
        _place.FontWeight = FontWeights.SemiBold;
        bones.Children.Add(_place);

        var donor = new Grid();
        foreach (var h in new[] { new GridLength(1.7, GridUnitType.Star), new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star), GridLength.Auto })
            donor.RowDefinitions.Add(new RowDefinition { Height = h });
        var frame = new Border { Child = _donorView, Margin = new Thickness(8, 0, 8, 6), ClipToBounds = true };
        foreach (var (e, i) in new UIElement[] { frame, _grid, _oldGrid, bones }.Select((e, i) => (e, i))) { Grid.SetRow(e, i); donor.Children.Add(e); }
        _donorPart = donor;

        var adjust = new WrapPanel { Margin = new Thickness(8, 4, 8, 8) };
        _selectWeapon = Btn("Select weapon", () => _select(WeaponSwap.Holder(_model())), "Then move (W) and rotate (E) it in the main view");
        _selectMuzzle = Btn("Select muzzle", () => _select(WeaponSwap.PendingMuzzle(_model())), "The arrow shows where the weapon fires");
        adjust.Children.Add(_selectWeapon);
        adjust.Children.Add(_selectMuzzle);
        Pair(adjust, "Scale", _scale);
        _scale.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { ApplyScale(); e.Handled = true; } };
        _scale.LostKeyboardFocus += (_, _) => ApplyScale();
        Pair(adjust, "Muzzle bone name", _muzzleName);
        _apply = Btn("Apply", apply, "Attaches the weapon to the bone for good. Undo brings the placement back");
        _apply.FontWeight = FontWeights.SemiBold;
        adjust.Children.Add(_apply);
        adjust.Children.Add(Btn("Close", Close));

        var dock = new DockPanel();
        DockPanel.SetDock(source, Dock.Top); dock.Children.Add(source);
        var legend = new WrapPanel { Margin = new Thickness(10, 6, 10, 0) };
        legend.Children.Add(_colors);
        foreach (var (text, brush) in new[] { ("added", Brushes.ForestGreen), ("removed", Brushes.Firebrick), ("row you clicked", Brushes.DarkOrange) })
            legend.Children.Add(new TextBlock { Text = "\u25A0 " + text, Foreground = brush, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        foreach (var p in new UIElement[] { adjust, _hint, legend, _notes }) { DockPanel.SetDock(p, Dock.Bottom); dock.Children.Add(p); }
        dock.Children.Add(donor);
        Content = dock;

        FillTarget(preselect);
        RefreshState(force: true);
        Closed += (_, _) => _view.SetMarks(null);
    }

    static void Label(Panel p, string text) => p.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });

    static void Pair(Panel p, string label, FrameworkElement editor)
    {
        var pair = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 12, 2) };
        Label(pair, label);
        pair.Children.Add(editor);
        p.Children.Add(pair);
    }

    static Button Btn(string text, Action action, string? tip = null)
    {
        var b = new Button { Content = text, ToolTip = tip };
        b.Click += (_, _) => action();
        return b;
    }

    static DataGrid MeshGrid(ObservableCollection<Row> rows, string header)
    {
        var g = new DataGrid
        {
            AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, RowHeight = 24, Margin = new Thickness(8, 0, 8, 6), CanUserSortColumns = false, ItemsSource = rows,
        };
        var box = new FrameworkElementFactory(typeof(CheckBox));
        box.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(Row.Include)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        box.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        box.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        g.Columns.Add(new DataGridTemplateColumn { Header = "✓", Width = 30, CellTemplate = new DataTemplate { VisualTree = box } });
        g.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(nameof(Row.Name)) { Mode = BindingMode.OneWay }, Width = 250, IsReadOnly = true });
        g.Columns.Add(new DataGridTextColumn { Header = "", Binding = new Binding(nameof(Row.Info)) { Mode = BindingMode.OneWay }, Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
        return g;
    }

    void Say(string text, MessageBoxImage icon = MessageBoxImage.Information) => MessageBox.Show(this, text, Title, MessageBoxButton.OK, icon);

    static string BoneLabel(AloModel m, int i) => $"{i}: {m.Bones[i].Name}";

    static Row RowFor(AloModel m, Mesh mesh, bool include)
    {
        var bones = WeaponSwap.BonesOf(mesh);
        var on = bones.Count == 0 ? "" : bones.Count > 2 ? $"on {bones.Count} bones" : "on " + string.Join(", ", bones.Keys.Select(b => b < m.Bones.Count ? m.Bones[b].Name : "?"));
        return new Row { Mesh = mesh, Include = include, Name = mesh.Name, Info = $"{mesh.TriangleCount} tris, {on}" + (mesh.Hidden ? ", hidden" : "") };
    }

    // ================================================================ keeping up with the main window

    void FillTarget(int preselect)
    {
        var m = _model();
        var keep = _target.SelectedIndex >= 0 ? _target.SelectedItem as string : null;
        _target.ItemsSource = Enumerable.Range(0, m.Bones.Count).Select(i => BoneLabel(m, i)).ToList();
        int gun = preselect > 0 ? preselect : m.Bones.FindIndex(b => b.Name.Contains("gun", StringComparison.OrdinalIgnoreCase) || b.Name.Contains("weapon", StringComparison.OrdinalIgnoreCase));
        _target.SelectedItem = keep;
        if (_target.SelectedIndex < 0) _target.SelectedIndex = Math.Max(0, gun);
    }

    /// <summary>Called after every change of the model, undo included.</summary>
    public void RefreshState(bool force = false)
    {
        var m = _model();
        bool pending = WeaponSwap.IsPending(m);
        if (pending && !_scale.IsKeyboardFocused) _scale.Text = Fmt.F(WeaponSwap.Scale(m));
        // undo swaps in other mesh objects, so the list can be stale even when nothing else changed
        bool stale = !pending && (!_oldRows.Select(r => r.Mesh).SequenceEqual(m.Meshes)
            || !Enumerable.Range(0, m.Bones.Count).Select(i => BoneLabel(m, i)).SequenceEqual(_target.Items.Cast<string>()));
        if (pending == _pending && !stale && !force) return;
        // while placing, only the controls below are needed: free the view behind the window
        if (pending != _pending)
        {
            if (pending) { _fullHeight = ActualHeight > 0 ? ActualHeight : Height; SizeToContent = SizeToContent.Height; }
            else { SizeToContent = SizeToContent.Manual; Height = _fullHeight; }
        }
        _pending = pending;
        _donorPart.Visibility = pending ? Visibility.Collapsed : Visibility.Visible;
        foreach (var b in new[] { _selectWeapon, _selectMuzzle, _apply }) b.IsEnabled = pending;
        if (!pending)
        {
            var ticked = _oldRows.Where(r => r.Include).Select(r => r.Name).ToHashSet();
            _oldRows.Clear();
            foreach (var mesh in m.Meshes) _oldRows.Add(RowFor(m, mesh, ticked.Contains(mesh.Name)));
            FillTarget(-1);
        }
        _hint.Text = pending
            ? "Move and rotate the weapon in the main view until it sits right, set its scale here, then press Apply. The muzzle bone can be moved on its own. Its arrow must point where the weapon fires."
            : "Pick a model, click its weapon in the picture or tick the meshes, and put them on a bone. The main view already shows the result. Skinned weapons become rigid. Nothing is written until you save, and the first save asks for a new name.";
        ShowMarks();
    }

    // ================================================================ showing what changes

    void Refresh()
    {
        ShowNotes();
        ShowDonorMarks();
        ShowMarks();
    }

    /// <summary>The donor: ticked meshes in green, the rest see-through.</summary>
    void ShowDonorMarks()
    {
        if (_source == null) return;
        bool any = _rows.Any(r => r.Include);
        var marks = new Dictionary<Mesh, MeshMark>();
        foreach (var r in _rows)
            if (_grid.SelectedItem == r) marks[r.Mesh] = MeshMark.Focus;
            else if (r.Include) marks[r.Mesh] = MeshMark.Added;
            else if (any) marks[r.Mesh] = MeshMark.Dimmed;
        var bones = new List<BoneMark>();
        if (_grip.SelectedIndex >= 0) bones.Add(new(_grip.SelectedIndex, "held here"));
        if (_muzzle.SelectedIndex > 0) bones.Add(new(_muzzle.SelectedIndex - 1, "muzzle", Aim: true));
        _donorView.SetMarks(marks, bones);
    }

    /// <summary>The open model: what goes, what comes and on which bone.</summary>
    void ShowMarks()
    {
        var m = _model();
        if (_colors.IsChecked != true) { _view.SetMarks(null); return; }
        var marks = new Dictionary<Mesh, MeshMark>();
        if (_pending)
        {
            int holder = WeaponSwap.Holder(m), muzzle = WeaponSwap.PendingMuzzle(m);
            foreach (var mesh in m.Meshes.Where(x => x.Bone == holder)) marks[mesh] = MeshMark.Added;
            _view.SetMarks(marks, new BoneMark[] { new(m.Bones[holder].Parent, "weapon goes here"), new(muzzle, "muzzle", Aim: true) });
            return;
        }
        foreach (var r in _oldRows)
            if (r.Include) marks[r.Mesh] = MeshMark.Removed;
            else if (_oldGrid.SelectedItem == r) marks[r.Mesh] = MeshMark.Focus;
        GhostMeshes? ghost = null;
        int target = _target.SelectedIndex;
        var chosen = Chosen;
        if (_source != null && chosen.Count > 0 && _grip.SelectedIndex >= 0 && target >= 0 && Fmt.TryF(_scale.Text, out var scale) && scale > 0)
            try
            {
                var (meshes, aim) = WeaponSwap.Extract(_source, chosen, _grip.SelectedIndex, _muzzle.SelectedIndex - 1);
                ghost = new GhostMeshes(meshes, aim, target, scale);
            }
            catch (InvalidOperationException) { } // unusable grip bone: placing it reports why
        _view.SetMarks(marks, target >= 0 && _source != null ? new[] { new BoneMark(target, "weapon goes here") } : null, ghost);
    }

    // ================================================================ choosing the weapon

    void BrowseSource()
    {
        var dlg = new OpenFileDialog { Filter = "Alamo model (*.alo)|*.alo", Title = "Choose the model that has the weapon" };
        var dir = _settings.LastWeaponFolder ?? (_modelPath != null ? Path.GetDirectoryName(Path.GetFullPath(_modelPath)) : null);
        if (dir != null && Directory.Exists(dir)) dlg.InitialDirectory = dir;
        if (dlg.ShowDialog(this) == true) LoadSource(dlg.FileName);
    }

    public void LoadSource(string path)
    {
        try
        {
            SetSource(WeaponSource.Load(path));
            _settings.LastWeaponFolder = Path.GetDirectoryName(path);
        }
        catch (Exception e) when (App.SnapLog == null) { Say($"Could not load {Path.GetFileName(path)}:\n\n{e.Message}", MessageBoxImage.Error); }
    }

    void BrowseMeg()
    {
        var items = _search.ModelsInMegs().ToList();
        if (items.Count == 0) { Say("No models found in the MEG archives of this mod and the configured game folders."); return; }
        var browser = new MegBrowser(this, items);
        if (browser.ShowDialog() != true || browser.Result is not { } pick) return;
        try { SetSource(WeaponSource.Load(pick.meg, pick.entry)); }
        catch (Exception e) { Say($"Could not load {pick.entry.Name}:\n\n{e.Message}", MessageBoxImage.Error); }
    }

    void SetSource(WeaponSource source)
    {
        _source = source;
        _sourceText.Text = source.FileName;
        var d = source.Model;
        var likely = source.LikelyMeshes();
        _rows.Clear();
        foreach (var mesh in d.Meshes.OrderByDescending(likely.Contains)) _rows.Add(RowFor(d, mesh, likely.Contains(mesh)));
        _grip.ItemsSource = Enumerable.Range(0, d.Bones.Count).Select(i => BoneLabel(d, i)).ToList();
        _muzzle.ItemsSource = new[] { Guess }.Concat(Enumerable.Range(0, d.Bones.Count).Select(i => BoneLabel(d, i))).ToList();
        _muzzle.SelectedIndex = source.MuzzleBone() + 1;
        var look = new Settings { ShowBones = false, ShowProxies = false, ShowTurrets = false, ShowGrid = false, TeamColor = _settings.TeamColor };
        _donorView.SetModel(d, _search, look, frame: true);
        MeshesChanged();
        // needs the final size
        Dispatcher.BeginInvoke(() => _donorView.FrameMeshes(Chosen), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    List<Mesh> Chosen => _rows.Where(r => r.Include).Select(r => r.Mesh).ToList();

    void MeshesChanged()
    {
        if (_source == null) return;
        _grip.SelectedIndex = _source.GripFor(Chosen);
        Refresh();
    }

    void ShowNotes()
    {
        if (_source == null || _grip.SelectedIndex < 0) { _notes.Text = ""; return; }
        var meshes = Chosen;
        var notes = WeaponSwap.Notes(_source, meshes, _grip.SelectedIndex, _muzzle.SelectedIndex - 1);
        var missing = meshes.SelectMany(x => x.SubMeshes).SelectMany(s => s.Params).Where(p => p.Type == ShaderParamType.Texture && p.Texture.Length > 0)
            .Select(p => p.Texture).Distinct(StringComparer.OrdinalIgnoreCase).Where(t => _search.SourceOf(t) == null).ToList();
        if (missing.Count > 0) notes.Add($"This mod does not have these textures yet, copy them to Data\\Art\\Textures: {string.Join(", ", missing.Take(6))}{(missing.Count > 6 ? ", ..." : "")}");
        _notes.Text = string.Join("\n", notes.Take(6));
    }

    // ================================================================ placing

    public void Tick(IReadOnlyCollection<string> meshes)
    {
        foreach (var r in _rows) r.Include = meshes.Contains(r.Name, StringComparer.OrdinalIgnoreCase);
        _grid.Items.Refresh();
        MeshesChanged();
    }

    /// <summary>For automated checks: a click at a point of the donor picture, given as fractions of its size, and the scale box.</summary>
    internal void ClickDonor(double x, double y) => _donorView.Pick(new Point(x * _donorView.ActualWidth, y * _donorView.ActualHeight));
    internal void TypeScale(string text) => _scale.Text = text;

    public void TickOld(IReadOnlyCollection<string> meshes)
    {
        foreach (var r in _oldRows) r.Include = meshes.Contains(r.Name, StringComparer.OrdinalIgnoreCase);
        _oldGrid.Items.Refresh();
        ShowMarks();
    }

    public void PlaceWeapon()
    {
        if (_source is not { } src) { Say("Choose the model that has the weapon first."); return; }
        var meshes = Chosen;
        if (meshes.Count == 0) { Say("Tick at least one weapon mesh."); return; }
        if (!Fmt.TryF(_scale.Text, out var scale) || scale <= 0) { Say("Enter a scale above 0."); return; }
        int grip = _grip.SelectedIndex, muzzle = _muzzle.SelectedIndex - 1, target = _target.SelectedIndex;
        var remove = _oldRows.Where(r => r.Include).Select(r => (SceneObject)r.Mesh).ToList();
        if (_edit($"Place weapon from {src.FileName}", m => WeaponSwap.Place(m, src, meshes, grip, muzzle, target, scale, remove)))
            _select(WeaponSwap.Holder(_model()));
    }

    void ApplyScale()
    {
        if (!_pending) return;
        if (!Fmt.TryF(_scale.Text, out var f) || f <= 0) { _scale.Text = Fmt.F(WeaponSwap.Scale(_model())); return; }
        if (Math.Abs(f - WeaponSwap.Scale(_model())) > 1e-4f * f) _edit($"Scale weapon to {Fmt.F(f)}", m => WeaponSwap.SetScale(m, f));
    }
}
