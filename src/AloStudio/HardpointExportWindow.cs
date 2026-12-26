using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using AloCore;
using Microsoft.Win32;

namespace AloStudio;

/// <summary>Builds EaW hardpoint XML from the model's hardpoint bones, with per-hardpoint overrides and a live preview.</summary>
public sealed class HardpointExportWindow : Window
{
    public sealed class Row : INotifyPropertyChanged
    {
        bool _include;
        string _name = "", _type = "", _health = "", _projectile = "", _fireA = "", _fireB = "", _damage = "", _collision = "", _coneW = "", _coneH = "", _range = "", _attachModel = "";
        public int BoneIndex { get; init; }
        public string Bone { get; init; } = "";
        public bool Include { get => _include; set => Set(ref _include, value); }
        public string Name { get => _name; set => Set(ref _name, value); }
        public string Type { get => _type; set => Set(ref _type, value); }
        public string Health { get => _health; set => Set(ref _health, value); }
        public string Projectile { get => _projectile; set => Set(ref _projectile, value); }
        public string FireBoneA { get => _fireA; set => Set(ref _fireA, value); }
        public string FireBoneB { get => _fireB; set => Set(ref _fireB, value); }
        public string DamageParticles { get => _damage; set => Set(ref _damage, value); }
        public string CollisionMesh { get => _collision; set => Set(ref _collision, value); }
        public string ConeWidth { get => _coneW; set => Set(ref _coneW, value); }
        public string ConeHeight { get => _coneH; set => Set(ref _coneH, value); }
        public string Range { get => _range; set => Set(ref _range, value); }
        public string AttachModel { get => _attachModel; set => Set(ref _attachModel, value); }
        string _damageHow = "";
        /// <summary>How the damage bone was found (shown, not exported).</summary>
        public int DamageBoneIndex { get; set; } = -1;
        public string DamageHow { get => _damageHow; set { Set(ref _damageHow, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DamageMatch))); } }
        public string DamageMatch =>
            _damageHow.Length == 0 ? (_damage.Length == 0 ? "none found" : "") :
            _damageHow.StartsWith("proxy") ? "proxy below HP" :
            _damageHow.StartsWith("EMITDAMAGE bone below") ? "emitdamage below HP" :
            _damageHow.StartsWith("EMITDAMAGE") ? "by name" :
            _damageHow.StartsWith("nearest") ? "nearest, check" : _damageHow;

        public event PropertyChangedEventHandler? PropertyChanged;
        void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    readonly AloModel _model;
    readonly string _modelName;
    readonly ObservableCollection<Row> _rows = new();
    readonly TextBox _prefix = new() { MinWidth = 220 };
    readonly CheckBox _targetable = new() { Content = "Targetable", IsChecked = true, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _destroyable = new() { Content = "Destroyable", IsChecked = true, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _attach = new() { MinWidth = 180, ToolTip = "Optional Model_To_Attach (.alo) for every exported hardpoint without a model of its own in the Model to attach column" };
    readonly CheckBox _allBones = new() { Content = "List all bones", Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _preview = new()
    {
        IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 12, AcceptsReturn = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
    };
    readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
        SelectionUnit = DataGridSelectionUnit.CellOrRowHeader, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, RowHeight = 24,
    };
    readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DimGray };
    readonly TextBlock _healthTotal = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
    readonly TextBlock _healthTypes = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap };
    readonly TextBox _hull = new() { Width = 80, ToolTip = "The unit's own health (Tactical_Health). Only used for the sum here, not exported." };
    readonly TextBlock _hullTotal = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _damageNotes = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DarkOrange, TextWrapping = TextWrapping.Wrap };
    readonly List<string> _damageBones;
    readonly Action<string, Action<AloModel>>? _edit;
    readonly Button _uniqueNames = new()
    {
        Content = "Give damage bones unique names", Margin = new Thickness(12, 0, 0, 0), Visibility = Visibility.Collapsed,
        ToolTip = "Renames damage bones that share their name with other bones to <hardpoint bone>_EMITDAMAGE, so each hardpoint's Damage_Particles points at its own bone. Changes the model (undoable).",
    };

    public HardpointExportWindow(Window owner, AloModel model, string modelName, IEnumerable<int> preselect, Action<string, Action<AloModel>>? edit = null)
    {
        Owner = owner;
        _model = model;
        _modelName = modelName;
        _damageBones = HardpointXml.DamageBoneCandidates(model);
        _edit = edit;
        Title = $"Export hardpoint XML: {modelName}";
        Width = 1280; Height = 820;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _prefix.Text = $"HP_{modelName}_";

        var pre = new HashSet<int>(preselect);
        FillRows(pre);

        // ---- top: global settings
        var top = new WrapPanel { Margin = new Thickness(8, 8, 8, 4) };
        void Lbl(string t) => top.Children.Add(new TextBlock { Text = t, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        Lbl("Name prefix");
        top.Children.Add(_prefix);
        var applyPrefix = new Button { Content = "Rename all", Margin = new Thickness(6, 0, 0, 0), ToolTip = "Name = prefix + bone name without HP_" };
        applyPrefix.Click += (_, _) => { foreach (var r in _rows) r.Name = _prefix.Text + Suffix(r.Bone); };
        top.Children.Add(applyPrefix);
        top.Children.Add(_targetable);
        top.Children.Add(_destroyable);
        top.Children.Add(new TextBlock { Text = "Model_To_Attach", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 6, 0) });
        top.Children.Add(_attach);
        top.Children.Add(_allBones);
        foreach (var c in new[] { _targetable, _destroyable }) c.Click += (_, _) => Regenerate();
        _attach.TextChanged += (_, _) => Regenerate();
        _allBones.Click += (_, _) => { FillRows(new HashSet<int>(_rows.Where(r => r.Include).Select(r => r.BoneIndex))); Regenerate(); };

        // ---- grid
        _grid.ItemsSource = _rows;
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "✓", Binding = new Binding(nameof(Row.Include)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 30 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Bone", Binding = new Binding(nameof(Row.Bone)), IsReadOnly = true, Width = 140 });
        Text("Hardpoint name", nameof(Row.Name), 200);
        _grid.Columns.Add(new DataGridComboBoxColumn { Header = "Type", ItemsSource = HardpointXml.Types, SelectedItemBinding = new Binding(nameof(Row.Type)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 240 });
        Text("Health", nameof(Row.Health), 60);
        Text("Projectile", nameof(Row.Projectile), 170);
        Text("Model to attach", nameof(Row.AttachModel), 170);
        Text("Fire bone A", nameof(Row.FireBoneA), 110);
        Text("Fire bone B", nameof(Row.FireBoneB), 110);
        DamageColumn();
        Text("Collision mesh", nameof(Row.CollisionMesh), 110);
        Text("Cone W", nameof(Row.ConeWidth), 55);
        Text("Cone H", nameof(Row.ConeHeight), 55);
        Text("Range", nameof(Row.Range), 60);

        var gridTools = new DockPanel { Margin = new Thickness(8, 2, 8, 2) };
        var all = new Button { Content = "Select all" };
        var none = new Button { Content = "Select none" };
        all.Click += (_, _) => { foreach (var r in _rows) r.Include = true; };
        none.Click += (_, _) => { foreach (var r in _rows) r.Include = false; };
        var wp = new StackPanel { Orientation = Orientation.Horizontal };
        wp.Children.Add(all); wp.Children.Add(none);
        _uniqueNames.Click += (_, _) => MakeDamageNamesUnique();
        wp.Children.Add(_uniqueNames);
        wp.Children.Add(new TextBlock { Text = "  Values start at the most common ones for each type in real EaW files; fire bones and collision meshes are found by name, damage bones through their damage proxies.", Foreground = Brushes.DimGray, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        DockPanel.SetDock(_count, Dock.Right);
        _count.Margin = new Thickness(12, 0, 0, 0);
        gridTools.Children.Add(_count);
        gridTools.Children.Add(wp);

        // ---- combined health (information only, never written to the XML)
        var health = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
        var line1 = new WrapPanel();
        line1.Children.Add(new TextBlock { Text = "Combined hardpoint health: ", VerticalAlignment = VerticalAlignment.Center });
        line1.Children.Add(_healthTotal);
        line1.Children.Add(new TextBlock { Text = "Hull health", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28, 0, 6, 0) });
        line1.Children.Add(_hull);
        _hullTotal.Margin = new Thickness(8, 0, 0, 0);
        line1.Children.Add(_hullTotal);
        line1.Children.Add(new TextBlock { Text = "(not exported, for balancing only)", Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) });
        health.Children.Add(line1);
        _healthTypes.Margin = new Thickness(0, 3, 0, 0);
        health.Children.Add(_healthTypes);
        _damageNotes.Margin = new Thickness(0, 3, 0, 0);
        health.Children.Add(_damageNotes);
        _hull.TextChanged += (_, _) => UpdateHealth(Specs());
        var healthBox = new Border { Child = health, Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF6, 0xFA)), BorderBrush = Brushes.Gainsboro, BorderThickness = new Thickness(0, 1, 0, 0) };

        // ---- bottom buttons
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        var copy = new Button { Content = "Copy XML" };
        var save = new Button { Content = "Save as new file..." };
        var append = new Button { Content = "Append to hardpoint file...", ToolTip = "Insert the hardpoints before </HardPoints> of an existing file (a .bak is kept)" };
        var close = new Button { Content = "Close", IsCancel = true, MinWidth = 70 };
        copy.Click += (_, _) => { Clipboard.SetText(Build()); Flash(copy, "Copied ✓"); };
        save.Click += (_, _) => SaveNew();
        append.Click += (_, _) => AppendTo();
        close.Click += (_, _) => Close();
        foreach (var b in new[] { copy, save, append, close }) buttons.Children.Add(b);

        var split = new Grid();
        split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
        split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
        var gridPanel = new DockPanel();
        DockPanel.SetDock(healthBox, Dock.Bottom);
        DockPanel.SetDock(gridTools, Dock.Bottom);
        gridPanel.Children.Add(healthBox);
        gridPanel.Children.Add(gridTools);
        gridPanel.Children.Add(_grid);
        Grid.SetRow(gridPanel, 0);
        var splitter = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Gainsboro };
        Grid.SetRow(splitter, 1);
        Grid.SetRow(_preview, 2);
        _preview.Margin = new Thickness(8, 0, 8, 0);
        split.Children.Add(gridPanel); split.Children.Add(splitter); split.Children.Add(_preview);

        var dock = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(top);
        dock.Children.Add(buttons);
        dock.Children.Add(split);
        Content = dock;
        Regenerate();
    }

    /// <summary>Damage_Particles as an editable drop-down of the model's damage bones, plus how each one was matched.</summary>
    void DamageColumn()
    {
        var combo = new FrameworkElementFactory(typeof(ComboBox));
        combo.SetValue(ComboBox.IsEditableProperty, true);
        combo.SetValue(ComboBox.ItemsSourceProperty, _damageBones);
        combo.SetBinding(ComboBox.TextProperty, new Binding(nameof(Row.DamageParticles)) { UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
        var shown = new FrameworkElementFactory(typeof(TextBlock));
        shown.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.DamageParticles)));
        shown.SetValue(TextBlock.PaddingProperty, new Thickness(2, 0, 2, 0));
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Damage particles (bone)", Width = 190,
            CellTemplate = new DataTemplate { VisualTree = shown },
            CellEditingTemplate = new DataTemplate { VisualTree = combo },
        });

        var match = new FrameworkElementFactory(typeof(TextBlock));
        match.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.DamageMatch)));
        match.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(Row.DamageHow)));
        match.SetValue(TextBlock.PaddingProperty, new Thickness(2, 0, 2, 0));
        var style = new Style(typeof(TextBlock));
        var check = new DataTrigger { Binding = new Binding(nameof(Row.DamageMatch)), Value = "nearest, check" };
        check.Setters.Add(new Setter(TextBlock.ForegroundProperty, Brushes.DarkOrange));
        var none = new DataTrigger { Binding = new Binding(nameof(Row.DamageMatch)), Value = "none found" };
        none.Setters.Add(new Setter(TextBlock.ForegroundProperty, Brushes.Gray));
        style.Triggers.Add(check); style.Triggers.Add(none);
        match.SetValue(FrameworkElement.StyleProperty, style);
        _grid.Columns.Add(new DataGridTemplateColumn { Header = "Damage match", Width = 120, CellTemplate = new DataTemplate { VisualTree = match }, IsReadOnly = true });
    }

    void Text(string header, string path, double width) =>
        _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.LostFocus }, Width = width });

    static string Suffix(string bone) => bone.StartsWith("HP_", StringComparison.OrdinalIgnoreCase) ? bone[3..] : bone;

    void FillRows(HashSet<int> include)
    {
        foreach (var r in _rows) r.PropertyChanged -= OnRowChanged;
        _rows.Clear();
        bool all = _allBones.IsChecked == true;
        for (int i = 0; i < _model.Bones.Count; i++)
        {
            var name = _model.Bones[i].Name;
            if (!all && Turrets.On(_model, i) == null && !name.StartsWith("HP_", StringComparison.OrdinalIgnoreCase)) continue;
            if (!all && Turrets.On(_model, i) == null && name.Contains("EMITDAMAGE", StringComparison.OrdinalIgnoreCase)) continue;
            var spec = HardpointXml.Describe(_model, i, _prefix.Text);
            var row = new Row
            {
                BoneIndex = i, Bone = name, Include = include.Contains(i), Name = spec.Name, Type = spec.Type,
                FireBoneA = spec.FireBoneA ?? "", FireBoneB = spec.FireBoneB ?? "", DamageParticles = spec.DamageParticles ?? "", CollisionMesh = spec.CollisionMesh ?? "",
                AttachModel = spec.ModelToAttach ?? "",
                DamageHow = spec.DamageHow ?? "", DamageBoneIndex = spec.DamageBoneIndex,
            };
            ApplyTypeDefaults(row, spec.Values);
            row.PropertyChanged += OnRowChanged;
            _rows.Add(row);
        }
    }

    static void ApplyTypeDefaults(Row r, HardpointXml.TypeDefaults v)
    {
        static string N(float f) => f.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        r.Health = N(v.Health);
        r.Projectile = HardpointXml.IsWeapon(r.Type) ? v.Projectile : "";
        r.ConeWidth = HardpointXml.IsWeapon(r.Type) ? N(v.ConeWidth) : "";
        r.ConeHeight = HardpointXml.IsWeapon(r.Type) ? N(v.ConeHeight) : "";
        r.Range = HardpointXml.IsWeapon(r.Type) ? N(v.Range) : "";
    }

    bool _applying;

    void OnRowChanged(object? s, PropertyChangedEventArgs e)
    {
        if (_applying) return;
        if (e.PropertyName == nameof(Row.DamageParticles) && s is Row edited)
        {
            edited.DamageHow = edited.DamageParticles.Length == 0 ? "" : "set by hand";
            // a hand-picked name: the bone is known only when the name is unique
            var idx = Enumerable.Range(0, _model.Bones.Count).Where(i => _model.Bones[i].Name.Equals(edited.DamageParticles.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            edited.DamageBoneIndex = idx.Count == 1 ? idx[0] : -1;
        }
        if (e.PropertyName == nameof(Row.Type) && s is Row r)
        {
            // a new type brings that type's defaults
            _applying = true;
            HardpointXml.GuessType(r.Bone, out bool turbo);
            ApplyTypeDefaults(r, HardpointXml.DefaultsFor(r.Type, turbo && r.Type == "HARD_POINT_WEAPON_LASER"));
            _applying = false;
        }
        Regenerate();
    }

    List<HardpointXml.Spec> Specs()
    {
        var list = new List<HardpointXml.Spec>();
        foreach (var r in _rows.Where(r => r.Include))
        {
            var spec = HardpointXml.Describe(_model, r.BoneIndex, _prefix.Text, string.IsNullOrWhiteSpace(r.Type) ? null : r.Type);
            spec.Name = string.IsNullOrWhiteSpace(r.Name) ? spec.Name : r.Name.Trim();
            spec.Targetable = _targetable.IsChecked == true;
            spec.Destroyable = _destroyable.IsChecked == true;
            var turretFile = spec.ModelToAttach;
            spec.ModelToAttach = Opt(r.AttachModel) ?? Opt(_attach.Text);
            // the turret bones were read from the attached turret, so they do not apply to another model typed in here
            if (!string.Equals(spec.ModelToAttach, turretFile, StringComparison.OrdinalIgnoreCase)) spec.TurretBone = spec.BarrelBone = null;
            spec.FireBoneA = Opt(r.FireBoneA) ?? spec.FireBoneA;
            spec.FireBoneB = Opt(r.FireBoneB) ?? spec.FireBoneA;
            spec.DamageParticles = Opt(r.DamageParticles);
            spec.CollisionMesh = Opt(r.CollisionMesh);
            if (Fmt.TryF(r.Health, out var h)) spec.Values.Health = h;
            if (Opt(r.Projectile) is { } p) spec.Values.Projectile = p;
            if (Fmt.TryF(r.ConeWidth, out var cw)) spec.Values.ConeWidth = cw;
            if (Fmt.TryF(r.ConeHeight, out var ch)) spec.Values.ConeHeight = ch;
            if (Fmt.TryF(r.Range, out var rg)) spec.Values.Range = rg;
            list.Add(spec);
        }
        return list;
    }

    static string? Opt(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    string Build() => HardpointXml.ToXml(Specs(), $"Generated by EaW ALO Studio from {_modelName}.alo");

    void Regenerate()
    {
        var specs = Specs();
        _count.Text = $"{specs.Count} of {_rows.Count} hardpoints selected";
        var dupes = specs.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        UpdateHealth(specs);
        _preview.Text = (dupes.Count > 0 ? $"<!-- WARNING: duplicate hardpoint names: {string.Join(", ", dupes)} -->\n" : "") + HardpointXml.ToXml(specs, $"Generated by EaW ALO Studio from {_modelName}.alo");
    }

    /// <summary>Test hook: fills the hull health box.</summary>
    public void SetHull(string text) => _hull.Text = text;

    static string N0(double v) => v.ToString("#,0.##", System.Globalization.CultureInfo.CurrentCulture);

    static string TypeLabel(string type)
    {
        var t = type.StartsWith("HARD_POINT_", StringComparison.OrdinalIgnoreCase) ? type[11..] : type;
        t = t.Replace("WEAPON_", "").Replace('_', ' ').ToLowerInvariant();
        return t.Length == 0 ? "untyped" : char.ToUpperInvariant(t[0]) + t[1..];
    }

    /// <summary>Sums the health of the selected hardpoints, per type and together with the hull.</summary>
    void UpdateHealth(List<HardpointXml.Spec> specs)
    {
        double total = specs.Sum(s => (double)s.Values.Health);
        int bad = _rows.Count(r => r.Include && !Fmt.TryF(r.Health, out _));
        _healthTotal.Text = specs.Count == 0 ? "nothing selected"
            : $"{N0(total)} from {specs.Count} hardpoint{(specs.Count == 1 ? "" : "s")}" +
              (specs.Count > 1 ? $" (average {N0(total / specs.Count)})" : "");

        var weapons = specs.Where(s => HardpointXml.IsWeapon(s.Type)).ToList();
        var parts = specs.GroupBy(s => s.Type).OrderByDescending(g => g.Sum(s => s.Values.Health))
            .Select(g => $"{TypeLabel(g.Key)} {g.Count()}× = {N0(g.Sum(s => (double)s.Values.Health))}");
        var notes = new List<string>();
        if (specs.Count > 0) notes.Add(string.Join("   ·   ", parts));
        if (weapons.Count > 0 && weapons.Count < specs.Count)
            notes.Add($"Weapons {N0(weapons.Sum(s => (double)s.Values.Health))}, other systems {N0(total - weapons.Sum(s => (double)s.Values.Health))}");
        if (bad > 0) notes.Add($"{bad} row(s) have no valid number in Health and count with the type default");
        if (_destroyable.IsChecked != true && specs.Count > 0) notes.Add("Is_Destroyable is off, so these hardpoints cannot be destroyed");
        _healthTypes.Text = string.Join(Environment.NewLine, notes);
        _healthTypes.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        UpdateDamageNotes(specs);

        if (Fmt.TryF(_hull.Text, out var hull) && hull > 0)
        {
            double all = hull + total;
            _hullTotal.Text = $"Hull + hardpoints = {N0(all)}  (hardpoints {total / all * 100:0.#}%)";
        }
        else _hullTotal.Text = "";
    }

    /// <summary>Warnings about Damage_Particles: missing, shared between hardpoints, or a bone name used several times.</summary>
    void UpdateDamageNotes(List<HardpointXml.Spec> specs)
    {
        var notes = new List<string>();
        var selected = _rows.Where(r => r.Include).ToList();
        int missing = selected.Count(r => string.IsNullOrWhiteSpace(r.DamageParticles));
        if (missing > 0 && _damageBones.Count > 0)
            notes.Add($"{missing} selected hardpoint(s) have no damage bone. Pick one from the drop-down if the model has one for them.");
        int check = selected.Count(r => r.DamageMatch == "nearest, check");
        if (check > 0) notes.Add($"{check} damage bone(s) were matched by distance only. Check them.");
        var shared = specs.Where(s => s.DamageParticles != null).GroupBy(s => s.DamageParticles!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => $"{g.Key} ({g.Count()}x)").ToList();
        if (shared.Count > 0) notes.Add("Used by several hardpoints: " + string.Join(", ", shared.Take(6)) + (shared.Count > 6 ? ", ..." : ""));
        var dupes = specs.Where(s => s.DamageParticles != null).Select(s => s.DamageParticles!).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(n => (n, c: _model.Bones.Count(b => b.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))).Where(x => x.c > 1)
            .Select(x => $"{x.n} ({x.c} bones)").ToList();
        if (dupes.Count > 0) notes.Add("Several bones share these names, so the XML cannot point at one of them: " + string.Join(", ", dupes.Take(6)));
        _damageNotes.Text = string.Join(Environment.NewLine, notes);
        _damageNotes.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _uniqueNames.Visibility = _edit != null && dupes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Renames shared damage bone names to HARDPOINT_EMITDAMAGE (one undo step), then re-reads the rows.</summary>
    void MakeDamageNamesUnique()
    {
        if (_edit == null) return;
        var links = _rows.Where(r => r.Include && r.DamageBoneIndex >= 0).Select(r => (r.BoneIndex, r.DamageBoneIndex)).ToList();
        var renames = HardpointXml.UniqueDamageNames(_model, links);
        if (renames.Count == 0)
        {
            MessageBox.Show(this, "The shared names belong to hand-picked or unmatched bones, so it is not clear which bone each hardpoint means. Pick the damage bones in the model and rename them there.", "Damage bones");
            return;
        }
        var preview = string.Join("\n", renames.Take(12).Select(kv => $"{_model.Bones[kv.Key].Name}  ->  {kv.Value}")) + (renames.Count > 12 ? "\n..." : "");
        if (MessageBox.Show(this, $"Rename {renames.Count} damage bone(s) in the model?\n\n{preview}\n\nYou can undo this with Ctrl+Z. Save the model so the game sees the new names.",
                "Damage bones", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        _edit("Rename damage bones", m => { foreach (var (bone, name) in renames) m.Bones[bone].Name = name; });
        _damageBones.Clear();
        _damageBones.AddRange(HardpointXml.DamageBoneCandidates(_model));
        // keep the user's other edits: only the damage names change
        _applying = true;
        foreach (var r in _rows)
            if (r.DamageBoneIndex >= 0 && renames.TryGetValue(r.DamageBoneIndex, out var n)) r.DamageParticles = n;
        _applying = false;
        Regenerate();
    }

    void SaveNew()
    {
        var dlg = new SaveFileDialog { Filter = "XML (*.xml)|*.xml", FileName = $"Hardpoints_{_modelName}.xml" };
        if (dlg.ShowDialog(this) != true) return;
        File.WriteAllText(dlg.FileName, Build());
        MessageBox.Show(this, $"Saved {Specs().Count} hardpoints to {dlg.FileName}.\n\nRemember to list the file in Data\\XML\\HardpointDataFiles.xml and add the names to the unit's <HardPoints> tag (see the comment at the top of the file).", "Hardpoint XML");
    }

    void AppendTo()
    {
        var dlg = new OpenFileDialog { Filter = "XML (*.xml)|*.xml", Title = "Choose a hardpoint file to append to" };
        if (dlg.ShowDialog(this) != true) return;
        var text = File.ReadAllText(dlg.FileName);
        int end = text.LastIndexOf("</HardPoints>", StringComparison.OrdinalIgnoreCase);
        if (end < 0) { MessageBox.Show(this, "That file has no </HardPoints> closing tag.", "Hardpoint XML"); return; }

        var specs = Specs();
        var existing = specs.Where(s => text.Contains($"Name=\"{s.Name}\"", StringComparison.OrdinalIgnoreCase)).Select(s => s.Name).ToList();
        if (existing.Count > 0 && MessageBox.Show(this, $"These names already exist in the file and will be skipped:\n\n{string.Join("\n", existing.Take(20))}", "Hardpoint XML", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        var add = specs.Where(s => !existing.Contains(s.Name)).ToList();
        if (add.Count == 0) return;

        // take just the <HardPoint> blocks from the generated document
        var xml = HardpointXml.ToXml(add);
        int s0 = xml.IndexOf("<HardPoints>", StringComparison.Ordinal) + "<HardPoints>".Length;
        int s1 = xml.LastIndexOf("</HardPoints>", StringComparison.Ordinal);
        var block = $"\n\t<!-- Added by EaW ALO Studio from {_modelName}.alo -->" + xml[s0..s1].TrimEnd() + "\n\n";

        var bak = dlg.FileName + ".bak";
        if (!File.Exists(bak)) File.Copy(dlg.FileName, bak);
        File.WriteAllText(dlg.FileName, text[..end] + block.TrimStart('\r', '\n') + text[end..]);
        MessageBox.Show(this, $"Added {add.Count} hardpoint(s) to {Path.GetFileName(dlg.FileName)} (backup: {Path.GetFileName(bak)}).", "Hardpoint XML");
    }

    static async void Flash(Button b, string text)
    {
        var old = b.Content;
        b.Content = text;
        await Task.Delay(1200);
        b.Content = old;
    }
}
