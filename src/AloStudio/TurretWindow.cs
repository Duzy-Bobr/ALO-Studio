using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using AloCore;
using Microsoft.Win32;

namespace AloStudio;

/// <summary>Puts a turret model on hardpoint bones (shown live in the main view) and creates one file per hardpoint.</summary>
public sealed class TurretWindow : Window
{
    public sealed class Row : INotifyPropertyChanged
    {
        bool _include;
        public required string Bone { get; init; }
        public required int BoneId { get; init; }
        public bool Include { get => _include; set { if (_include == value) return; _include = value; PropertyChanged?.Invoke(this, new(nameof(Include))); } }
        public string Source { get; init; } = "";
        public string File { get; set; } = "";
        public string State { get; init; } = "";
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    readonly Func<AloModel> _model;
    readonly TextureResolver _search;
    readonly Settings _settings;
    readonly Func<string, Action<AloModel>, bool> _edit;
    readonly string? _modelPath;
    readonly ObservableCollection<Row> _rows = new();
    TurretSource? _source;

    readonly TextBlock _sourceText = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0) };
    readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(10, 0, 10, 6) };
    readonly TextBox _stem = new() { MinWidth = 240, ToolTip = "Each hardpoint gets NAME_01.alo, NAME_02.alo, ..." };
    readonly TextBox _folder = new() { MinWidth = 420, ToolTip = "Data\\Art\\Models of your mod, so the game finds the files" };
    readonly CheckBox _allBones = new() { Content = "List all bones", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    readonly TextBlock _problems = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, Margin = new Thickness(10, 4, 10, 0) };
    readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, RowHeight = 24, Margin = new Thickness(8, 0, 8, 0), CanUserSortColumns = false,
    };
    readonly Button _attach = new() { Content = "Put on ticked bones" };

    public TurretWindow(Window owner, Func<AloModel> model, string? modelPath, TextureResolver search, Settings settings, IEnumerable<int> preselect, Func<string, Action<AloModel>, bool> edit)
    {
        Owner = owner;
        _model = model; _modelPath = modelPath; _search = search; _settings = settings; _edit = edit;
        Title = "Turrets on hardpoints";
        Width = 860; Height = 640;
        // beside the middle, so the preview behind it stays visible
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Math.Max(0, owner.Left + 20); Top = Math.Max(0, owner.Top + 90);
        _folder.Text = modelPath != null ? Path.GetDirectoryName(Path.GetFullPath(modelPath))! : "";

        var top = new WrapPanel { Margin = new Thickness(8, 8, 8, 4) };
        Label(top, "Turret model:");
        top.Children.Add(_sourceText);
        top.Children.Add(Btn("Browse...", BrowseSource));
        top.Children.Add(Btn("From MEG...", BrowseMeg));
        top.Children.Add(Btn("Load from hardpoint XML...", LoadXml, "Shows the turrets a hardpoint file already attaches (Attachment_Bone + Model_To_Attach)"));

        var names = new WrapPanel { Margin = new Thickness(8, 0, 8, 6) };
        Label(names, "File name");
        names.Children.Add(_stem);
        Label(names, "_01.alo, _02.alo, ...");
        _attach.Click += (_, _) => AttachTicked();
        names.Children.Add(_attach);
        names.Children.Add(Btn("Remove from ticked", RemoveTicked, "Files on disk are kept"));

        _grid.ItemsSource = _rows;
        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "✓", Binding = new Binding(nameof(Row.Include)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 30 });
        Column("Bone", nameof(Row.Bone), 170, true);
        Column("Turret model", nameof(Row.Source), 220, true);
        Column("This hardpoint's file", nameof(Row.File), 250, false);
        Column("On disk", nameof(Row.State), 120, true);
        _grid.BeginningEdit += (_, e) => { if (e.Row.Item is Row { Source.Length: 0 } && e.Column.DisplayIndex == 3) e.Cancel = true; };
        _grid.CellEditEnding += (_, e) =>
        {
            if (e.EditAction == DataGridEditAction.Commit && e.Row.Item is Row r && e.EditingElement is TextBox box && box.Text.Trim() is var name && name != r.File)
                Dispatcher.BeginInvoke(() => Rename(r.BoneId, name));
        };

        var tick = new WrapPanel { Margin = new Thickness(8, 4, 8, 0) };
        tick.Children.Add(Btn("Tick all", () => { foreach (var r in _rows) r.Include = true; }));
        tick.Children.Add(Btn("Tick none", () => { foreach (var r in _rows) r.Include = false; }));
        tick.Children.Add(_allBones);
        _allBones.Click += (_, _) => Refresh();

        var bottom = new WrapPanel { Margin = new Thickness(8) };
        Label(bottom, "Create files in");
        bottom.Children.Add(_folder);
        _folder.LostKeyboardFocus += (_, _) => Refresh();
        bottom.Children.Add(Btn("...", BrowseFolder));
        bottom.Children.Add(Btn("Create turret files", CreateFiles, "Writes one copy of the turret, and its animations, per hardpoint"));
        bottom.Children.Add(new Button { Content = "Close", IsCancel = true, MinWidth = 70 });

        var dock = new DockPanel();
        foreach (var p in new UIElement[] { top, _info, names }) { DockPanel.SetDock(p, Dock.Top); dock.Children.Add(p); }
        foreach (var p in new UIElement[] { bottom, _problems, tick }) { DockPanel.SetDock(p, Dock.Bottom); dock.Children.Add(p); }
        dock.Children.Add(_grid);
        Content = dock;

        var m = model();
        var pre = preselect.ToList();
        if (pre.Select(b => Turrets.On(m, b)).FirstOrDefault(t => t != null) is { } current) SetSource(current.Source, Turrets.StemOf(current.FileName));
        else SetSource(null, "");
        Refresh(pre.Select(b => m.Bones[b].Id));
    }

    static void Label(Panel p, string text) => p.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });

    static Button Btn(string text, Action action, string? tip = null)
    {
        var b = new Button { Content = text, ToolTip = tip };
        b.Click += (_, _) => action();
        return b;
    }

    void Column(string header, string path, double width, bool readOnly) =>
        _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path) { Mode = BindingMode.OneWay }, Width = width, IsReadOnly = readOnly });

    void Say(string text, MessageBoxImage icon = MessageBoxImage.Information) => MessageBox.Show(this, text, Title, MessageBoxButton.OK, icon);

    string? Folder => _folder.Text.Trim() is { Length: > 0 } f && Directory.Exists(f) ? f : null;

    void SetSource(TurretSource? source, string stem)
    {
        _source = source;
        _stem.Text = stem;
        _attach.IsEnabled = source != null;
        _sourceText.Text = source?.FileName ?? "(none)";
        _info.Text = source == null
            ? "Pick a turret model, tick the hardpoints and put it on them. The turrets appear in the main view and follow their bone when you move it."
            : $"Turret bone: {source.TurretBone ?? "none found, exported as a fixed attachment"}     Barrel bone: {source.BarrelBone ?? "none found"}     " +
              $"Fire bones: {(source.FireBones.Count > 0 ? string.Join(", ", source.FireBones) : "none found")}" +
              (source.Animations.Count > 0 ? $"     Animations: {source.Animations.Count}" : "");
    }

    void Refresh(IEnumerable<int>? tick = null)
    {
        var m = _model();
        var ticked = (tick ?? _rows.Where(r => r.Include).Select(r => r.BoneId)).ToHashSet();
        _rows.Clear();
        foreach (int i in Enumerable.Range(0, m.Bones.Count)
                     .Where(i => _allBones.IsChecked == true || ticked.Contains(m.Bones[i].Id) || Turrets.IsLikelyMount(m, i))
                     .OrderBy(i => m.Bones[i].Name, Turrets.NaturalOrder))
        {
            var t = Turrets.On(m, i);
            _rows.Add(new Row
            {
                Bone = m.Bones[i].Name, BoneId = m.Bones[i].Id, Include = ticked.Contains(m.Bones[i].Id),
                Source = t?.Source.FileName ?? "", File = t?.FileName ?? "",
                State = t == null || Folder == null || !Turrets.IsValidFileName(t.FileName) ? "" : Turrets.StateOf(t.Source, t.FileName, Folder) switch
                {
                    Turrets.FileState.Missing => "not created yet",
                    Turrets.FileState.Same => "✓ up to date",
                    _ => "different file!",
                },
            });
        }
        if ((_rows.FirstOrDefault(r => r.Include) ?? _rows.FirstOrDefault(r => r.Source.Length > 0)) is { } first)
            Dispatcher.BeginInvoke(() => { if (_rows.Contains(first)) _grid.ScrollIntoView(first); });
        var problems = Turrets.Problems(m);
        _problems.Text = string.Join("\n", problems.Take(5));
        _problems.Visibility = problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ================================================================ choosing the turret

    void BrowseSource()
    {
        var dlg = new OpenFileDialog { Filter = "Alamo model (*.alo)|*.alo", Title = "Choose a turret model" };
        var dir = _settings.LastTurretFolder ?? Folder;
        if (dir != null && Directory.Exists(dir)) dlg.InitialDirectory = dir;
        if (dlg.ShowDialog(this) == true) LoadSource(dlg.FileName);
    }

    public void LoadSource(string path)
    {
        try
        {
            var src = TurretSource.Load(path);
            _settings.LastTurretFolder = Path.GetDirectoryName(path);
            SetSource(src, Turrets.StemOf(src.FileName));
        }
        catch (Exception e) when (App.SnapLog == null) { Say($"Could not load {Path.GetFileName(path)}:\n\n{e.Message}", MessageBoxImage.Error); }
    }

    void BrowseMeg()
    {
        var items = _search.ModelsInMegs().ToList();
        if (items.Count == 0) { Say("No models found in the MEG archives of this mod and the configured game folders."); return; }
        var browser = new MegBrowser(this, items);
        if (browser.ShowDialog() != true || browser.Result is not { } pick) return;
        try
        {
            var src = TurretSource.Load(pick.meg, pick.entry);
            SetSource(src, Turrets.StemOf(src.FileName));
        }
        catch (Exception e) { Say($"Could not load {pick.entry.Name}:\n\n{e.Message}", MessageBoxImage.Error); }
    }

    // ================================================================ placing

    public void Tick(Func<string, bool> bone) { foreach (var r in _rows) r.Include = bone(r.Bone); }

    int IndexOf(AloModel m, int boneId) => m.Bones.FindIndex(b => b.Id == boneId);

    public void AttachTicked()
    {
        if (_source is not { } src) return;
        var ids = _rows.Where(r => r.Include).Select(r => r.BoneId).ToList();
        if (ids.Count == 0) { Say("Tick at least one bone first."); return; }
        var stem = _stem.Text.Trim();
        if (!Turrets.IsValidFileName(stem + "_01.alo")) { Say("Enter a file name without special characters."); return; }
        _edit($"Put {src.FileName} on {ids.Count} bone(s)", m => Turrets.Attach(m, ids.Select(id => IndexOf(m, id)), src, stem, Folder));
        Refresh();
    }

    void RemoveTicked()
    {
        var ids = _rows.Where(r => r.Include && r.Source.Length > 0).Select(r => r.BoneId).ToList();
        if (ids.Count == 0) return;
        _edit($"Remove {ids.Count} turret(s)", m => { foreach (var id in ids) Turrets.Remove(m, IndexOf(m, id)); });
        Refresh();
    }

    void Rename(int boneId, string name)
    {
        if (name.Length > 0 && !name.EndsWith(".alo", StringComparison.OrdinalIgnoreCase)) name += ".alo";
        if (Turrets.On(_model(), IndexOf(_model(), boneId)) is { } t && Turrets.IsValidFileName(name) && name != t.FileName)
            _edit($"Turret file {name}", m => Turrets.Set(m, IndexOf(m, boneId), t.Source, name));
        Refresh();
    }

    void LoadXml()
    {
        var dlg = new OpenFileDialog { Filter = "XML (*.xml)|*.xml", Title = "Choose the ship's hardpoint file" };
        if (dlg.ShowDialog(this) != true) return;
        try { Say(LoadXml(dlg.FileName)); }
        catch (Exception e) { Say($"Could not read {Path.GetFileName(dlg.FileName)}:\n\n{e.Message}", MessageBoxImage.Error); }
    }

    /// <summary>Places the turrets a hardpoint file attaches to this model's bones. Returns a summary.</summary>
    public string LoadXml(string path)
    {
        var m = _model();
        var place = new Dictionary<int, TurretSource>();
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        int otherBones = 0, repeated = 0;
        foreach (var (_, bone, file) in Turrets.ReadHardpoints(File.ReadAllText(path)))
        {
            int b = m.FindBone(bone);
            if (b < 0) { otherBones++; continue; }
            if (place.ContainsKey(m.Bones[b].Id)) { repeated++; continue; }
            if (Turrets.Find(file, _modelPath != null ? Path.GetDirectoryName(Path.GetFullPath(_modelPath)) : null, _search) is { } src) place[m.Bones[b].Id] = src;
            else missing.Add(file);
        }
        if (place.Count > 0)
            _edit($"Load {place.Count} turret(s) from {Path.GetFileName(path)}", mm => { foreach (var (id, src) in place) Turrets.Set(mm, IndexOf(mm, id), src, src.FileName); });
        Refresh();
        return $"{place.Count} turret(s) placed."
            + (missing.Count > 0 ? $"\n\nModels not found: {string.Join(", ", missing.Take(10))}{(missing.Count > 10 ? ", ..." : "")}" : "")
            + (otherBones > 0 ? $"\n\n{otherBones} hardpoint(s) use bones this model does not have (probably another unit)." : "")
            + (repeated > 0 ? $"\n\n{repeated} hardpoint(s) share a bone with an earlier one; the first was used." : "");
    }

    // ================================================================ files

    void BrowseFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Folder for the turret files (Data\\Art\\Models of your mod)" };
        if (Folder != null) dlg.InitialDirectory = Folder;
        if (dlg.ShowDialog(this) != true) return;
        _folder.Text = dlg.FolderName;
        Refresh();
    }

    void CreateFiles()
    {
        var m = _model();
        if (Folder is not { } folder) { Say("Choose an existing folder for the turret files."); return; }
        if (!Turrets.Placed(m).Any()) { Say("Put a turret on at least one bone first."); return; }
        if (Turrets.Problems(m) is { Count: > 0 } problems) { Say(string.Join("\n", problems), MessageBoxImage.Warning); return; }
        try
        {
            var replace = Turrets.WouldReplace(m, folder);
            if (replace.Count > 0 && MessageBox.Show(this,
                    $"{replace.Count} file(s) already exist with different content and may belong to another unit:\n\n{string.Join("\n", replace.Take(12))}{(replace.Count > 12 ? "\n..." : "")}\n\nReplace them? A .bak of each is kept.",
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            Say(CreateFilesIn(folder));
        }
        catch (Exception e) { Say("Creating the files failed:\n\n" + e.Message, MessageBoxImage.Error); }
        Refresh();
    }

    public string CreateFilesIn(string folder)
    {
        var m = _model();
        var written = Turrets.CreateFiles(m, folder);
        int total = Turrets.Placed(m).Count();
        var lost = Turrets.Placed(m).Select(p => p.turret.Source.Model).Distinct().SelectMany(t => t.Meshes).SelectMany(x => x.SubMeshes).SelectMany(s => s.Params)
            .Where(p => p.Type == ShaderParamType.Texture && p.Texture.Length > 0).Select(p => p.Texture).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(t => _search.SourceOf(t) == null).ToList();
        return (written.Count > 0 ? $"Wrote {written.Count} file(s) for {total} turret(s) to {folder}." : $"All {total} turret file(s) are already up to date.")
            + (lost.Count > 0 ? $"\n\nThis mod does not have these turret textures yet, copy them to Data\\Art\\Textures: {string.Join(", ", lost.Take(8))}{(lost.Count > 8 ? ", ..." : "")}" : "")
            + "\n\nTools > Export Hardpoint XML writes the matching Model_To_Attach and turret tags.";
    }
}
