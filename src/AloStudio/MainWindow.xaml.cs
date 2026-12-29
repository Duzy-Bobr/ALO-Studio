using System.ComponentModel;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AloCore;
using Microsoft.Win32;

namespace AloStudio;

public partial class MainWindow : Window
{
    readonly Settings _settings = Settings.Load();
    readonly SceneView _view = new();
    readonly TextureResolver _textures = new();
    Document? _doc;
    Selection _sel = Selection.None;
    SelKey _key;
    bool _dragging, _treeSync;
    int _dragBone = -1;
    BoneGroup? _dragGroup;

    AloModel? Model => _doc?.Model;

    public MainWindow()
    {
        InitializeComponent();
        ViewHost.Child = _view;
        _view.SelectionRequested += s => Select(s, fromTree: false);
        _view.BoneToggled += b => ToggleBone(b, fromTree: false);
        _view.BoxSelected += OnBoxSelected;
        _view.BoxDisarmed += () => BoxSelectButton.IsChecked = false;
        _view.HoverText += t => HoverStatus.Text = t;
        _view.GizmoDragStarted += OnGizmoStart;
        _view.GizmoDragged += OnGizmoDrag;
        _view.GizmoDragEnded += OnGizmoEnd;
        _view.MeshScaled += OnMeshScaled;
        _view.ScalePreview += s => Status($"Scale {Fmt.F(s.X)}, {Fmt.F(s.Y)}, {Fmt.F(s.Z)}   (hold Ctrl for steps of 0.1)");

        ShowBonesMenu.IsChecked = _settings.ShowBones;
        ShowNamesMenu.IsChecked = _settings.ShowBoneNames;
        ShowHiddenMenu.IsChecked = _settings.ShowHiddenMeshes;
        ShowShadowMenu.IsChecked = _settings.ShowShadowMeshes;
        ShowCollisionMenu.IsChecked = _settings.ShowCollisionMeshes;
        ShowTurretsMenu.IsChecked = _settings.ShowTurrets;
        ShowProxiesMenu.IsChecked = _settings.ShowProxies;
        ShowHiddenProxiesMenu.IsChecked = _settings.ShowHiddenProxies;
        ShowGridMenu.IsChecked = _settings.ShowGrid;
        ShowAxesMenu.IsChecked = _settings.ShowHardpointAxes;
        OnlyHpMenu.IsChecked = _settings.OnlyHardpointMarkers;
        LocalAxesBox.IsChecked = _settings.LocalAxes;
        KeepChildrenBox.IsChecked = _settings.KeepChildrenInPlace;

        PreviewKeyDown += OnKey;
        Drop += OnDrop;
        Closing += OnClosing;
        RebuildRecentMenu();
        ShowProperties();
    }

    // ================================================================ files

    public void OpenFile(string path)
    {
        if (IsParticleFile(path)) { OpenParticles(path).OpenFile(path); return; }
        if (!ConfirmDiscard()) return;
        try
        {
            var model = AloFile.Load(path);
            var lostTurrets = RestoreTurrets(path, model);
            SetDocument(new Document(model, path));
            LoadAnimationsFromDisk(path, model);
            _settings.AddRecent(path);
            RebuildRecentMenu();
            Status($"Opened {path}: {model.Bones.Count} bones, {model.Meshes.Count()} meshes, {model.Proxies.Count} proxies" + (model.Turrets.Count > 0 ? $", {model.Turrets.Count} turrets" : "") + "."
                + (lostTurrets.Count > 0 ? $" Turrets not restored: {string.Join(", ", lostTurrets.Take(4))}." : ""));
            if (model.LoadWarnings.Count > 0 && App.SnapLog == null)
                MessageBox.Show(this, "The file loaded with problems:\n\n" + string.Join("\n", model.LoadWarnings.Take(15)), "Load warnings", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception e)
        {
            if (App.SnapLog != null) throw;
            MessageBox.Show(this, $"Could not open {Path.GetFileName(path)}:\n\n{e.Message}", "Open", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void SetDocument(Document doc, string? texturesFor = null)
    {
        if (_doc != null) _doc.Changed -= OnDocChanged;
        _weapon?.Close();
        _weaponMuzzle = WeaponSwap.DefaultMuzzle;
        _saveUnderNewName = false;
        _doc = doc;
        _doc.Changed += OnDocChanged;
        _view.HiddenBoneIds.Clear();
        ConfigureTextures(texturesFor ?? doc.Path);
        _sel = Selection.None;
        _selIds.Clear();
        _key = SelKey.Capture(_sel, doc.Model);
        _view.SetModel(doc.Model, _textures, _settings, frame: true);
        ShowSelectionInView();
        RebuildTree();
        ShowProperties();
        UpdateTitle();
    }

    bool ConfirmDiscard()
    {
        if (_doc == null || !_doc.Dirty) return true;
        var r = MessageBox.Show(this, $"Save changes to {_doc.Title.TrimEnd(' ', '*')}?", "EaW ALO Studio", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) return false;
        if (r == MessageBoxResult.Yes) return SaveDocument(_doc.Path);
        return true;
    }

    bool SaveDocument(string? path)
    {
        if (_doc == null || !FinishWeaponBeforeSaving()) return false;
        if (_saveUnderNewName && path != null && _doc.Path != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(_doc.Path), StringComparison.OrdinalIgnoreCase)) path = null;
        if (path == null)
        {
            var dlg = new SaveFileDialog { Filter = "Alamo model (*.alo)|*.alo", FileName = _doc.Path != null ? Path.GetFileNameWithoutExtension(_doc.Path) + (_saveUnderNewName ? "_Armed" : "") + Path.GetExtension(_doc.Path) : _suggestedName ?? "NEW_MODEL.ALO" };
            if (_doc.Path != null) dlg.InitialDirectory = Path.GetDirectoryName(_doc.Path);
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
            if (_saveUnderNewName && string.Equals(Path.GetFullPath(path), Path.GetFullPath(_doc.Path!), StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "The model has a new weapon. Choose another name, so the original and its animations stay as they are.", "Save", MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }
        }
        var issues = Editing.Validate(_doc.Model);
        bool newLocation = _doc.Path == null || !string.Equals(Path.GetFullPath(_doc.Path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        try
        {
            _doc.Save(path, backup: true);
            _saveUnderNewName = false;
            RememberTurrets(path, _doc.Model);
            _settings.AddRecent(path);
            RebuildRecentMenu();
            UpdateTitle();
            Status($"Saved {path}" + (issues.Count > 0 ? $"  ({issues.Count} validation warning(s), see Tools > Validate)" : "") + ". The first save of a file keeps the original as .bak.");
            SaveAnimations(path, newLocation);
            if (newLocation) ReconfigureTextures();
            return true;
        }
        catch (Exception e)
        {
            MessageBox.Show(this, "Saving failed:\n\n" + e.Message, "Save", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    string? _suggestedName;

    void New_Click(object s, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        _suggestedName = null;
        SetDocument(Document.NewModel());
        SetAnimations(new());
        Status("New model with a Root bone. Add bones, meshes (Create menu) and proxies, then Save As.");
    }

    void Open_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Alamo model (*.alo)|*.alo|All files|*.*" };
        if (_doc?.Path != null) dlg.InitialDirectory = Path.GetDirectoryName(_doc.Path);
        else if (_settings.RecentFiles.FirstOrDefault() is { } r && Directory.Exists(Path.GetDirectoryName(r))) dlg.InitialDirectory = Path.GetDirectoryName(r);
        if (dlg.ShowDialog(this) == true) OpenFile(dlg.FileName);
    }

    void OpenMeg_Click(object s, RoutedEventArgs e)
    {
        var res = new TextureResolver();
        res.ConfigureFor(null, _settings.GameDataFolders);
        var items = res.ModelsInMegs().ToList();
        if (items.Count == 0) { MessageBox.Show(this, "No models found in the MEG archives of the configured game folders (Tools > Game & Texture Folders).", "Open from MEG"); return; }
        var browser = new MegBrowser(this, items);
        if (browser.ShowDialog() != true || browser.Result is not { } pick) return;
        if (!ConfirmDiscard()) return;
        try
        {
            var data = pick.meg.Read(pick.entry);
            if (ParticleEffect.IsParticleFile(data)) { OpenParticles().OpenNamed(Path.GetFileName(pick.entry.Name)); return; }
            var model = AloFile.Load(data);
            _suggestedName = Path.GetFileName(pick.entry.Name);
            SetDocument(new Document(model, null), texturesFor: null);
            SetAnimations(LinkedAnimation.LoadFromMegs(pick.entry.Name, items.Select(i => i.meg).Distinct(), model));
            Status($"Opened {pick.entry.Name} from {Path.GetFileName(pick.meg.Path)}. Use Save As to write it to your mod.");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Open from MEG", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    void Reload_Click(object s, RoutedEventArgs e)
    {
        if (_doc?.Path == null) return;
        var path = _doc.Path;
        if (_doc.Dirty && MessageBox.Show(this, "Discard all changes and reload from disk?", "Reload", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        _doc = null;
        OpenFile(path);
    }

    void Save_Click(object s, RoutedEventArgs e) => SaveDocument(_doc?.Path);
    void SaveAs_Click(object s, RoutedEventArgs e) => SaveDocument(null);
    void Exit_Click(object s, RoutedEventArgs e) => Close();

    void OnClosing(object? s, CancelEventArgs e)
    {
        if (_forceClose) return;
        if (!CloseParticleWindows() || !ConfirmDiscard()) e.Cancel = true;
        else _settings.Save();
    }

    void OnDrop(object s, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        var f = files[0];
        if (f.EndsWith(".obj", StringComparison.OrdinalIgnoreCase) && _doc != null) ImportObj(f);
        else OpenFile(f);
    }

    void RebuildRecentMenu()
    {
        RecentMenu.Items.Clear();
        foreach (var f in _settings.RecentFiles)
        {
            var mi = new MenuItem { Header = f.Replace("_", "__") };
            mi.Click += (_, _) => OpenFile(f);
            RecentMenu.Items.Add(mi);
        }
        RecentMenu.IsEnabled = RecentMenu.Items.Count > 0;
    }

    void ExportSelectedObj_Click(object s, RoutedEventArgs e)
    {
        if (Model == null || _sel.Object is not Mesh mesh) { Status("Select a mesh first."); return; }
        ExportObj(new[] { mesh }, mesh.Name);
    }

    void ExportAllObj_Click(object s, RoutedEventArgs e)
    {
        if (Model == null) return;
        ExportObj(Model.Meshes.Where(m => !m.SubMeshes.All(x => x.Shader.Contains("Shadow", StringComparison.OrdinalIgnoreCase))).ToList(),
            Path.GetFileNameWithoutExtension(_doc!.Path ?? _suggestedName ?? "model"));
    }

    void ExportObj(IReadOnlyList<Mesh> meshes, string name)
    {
        var opts = FormDialog.Show(this, "Export OBJ",
            new FormDialog.Check("yup", "Convert to Y-up (Blender/Maya)", _settings.ObjYUp),
            new FormDialog.Check("world", "Place meshes where their bones are", true));
        if (opts == null) return;
        var dlg = new SaveFileDialog { Filter = "Wavefront OBJ (*.obj)|*.obj", FileName = name + ".obj" };
        if (dlg.ShowDialog(this) != true) return;
        _settings.ObjYUp = (bool)opts["yup"]!;
        ObjIO.Export(dlg.FileName, Model!, meshes, (bool)opts["world"]!, _settings.ObjYUp);
        Status($"Exported {meshes.Count} mesh(es) to {dlg.FileName}");
    }

    // ================================================================ document changes

    void OnDocChanged(ChangeKind kind)
    {
        if (_doc == null) return;
        if (kind != ChangeKind.Properties || _player != null) InvalidateAnimationPreview();
        var before = _sel;
        _sel = _key.Resolve(_doc.Model, byReference: kind != ChangeKind.Everything);
        KeepGroup(_doc.Model);
        _key = SelKey.Capture(_sel, _doc.Model);
        if (kind == ChangeKind.Everything) _view.SetModel(_doc.Model, _textures, _settings, frame: false);
        else _view.Rebuild(kind);
        if (kind != ChangeKind.Transforms || !before.Equals(_sel)) ShowSelectionInView();
        if (kind != ChangeKind.Transforms) RebuildTree();
        if (!_dragging) ShowProperties();
        _weapon?.RefreshState();
        UpdateTitle();
    }

    void UpdateTitle()
    {
        Title = _doc == null ? "EaW ALO Studio" : $"{_doc.Title} - EaW ALO Studio";
        UndoMenu.Header = _doc?.UndoText is { } u ? $"_Undo {u}" : "_Undo";
        RedoMenu.Header = _doc?.RedoText is { } r ? $"_Redo {r}" : "_Redo";
        UndoMenu.IsEnabled = _doc?.CanUndo == true;
        RedoMenu.IsEnabled = _doc?.CanRedo == true;
    }

    void Status(string text) => StatusText.Text = text;

    /// <summary>Runs an edit; failures are reported and rolled back.</summary>
    bool Edit(string what, ChangeKind kind, Action<AloModel> action)
    {
        if (_doc == null) return false;
        try
        {
            _doc.Edit(what, kind, action);
            Status(what);
            return true;
        }
        catch (Exception e)
        {
            if (App.SnapLog != null) throw;
            MessageBox.Show(this, e.Message, what, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    void Undo_Click(object s, RoutedEventArgs e) { if (_doc?.CanUndo == true) { Status("Undo " + _doc.UndoText); _doc.Undo(); } }
    void Redo_Click(object s, RoutedEventArgs e) { if (_doc?.CanRedo == true) { Status("Redo " + _doc.RedoText); _doc.Redo(); } }

    // ================================================================ gizmo

    void OnGizmoStart()
    {
        if (_doc == null) return;
        _dragBone = _sel.GizmoBone(_doc.Model);
        if (_dragBone < 0) return;
        var bones = ManySelected ? SelectedBones : new List<int> { _dragBone };
        var what = bones.Count > 1 ? $"{bones.Count} bones" : _doc.Model.Bones[_dragBone].Name;
        _doc.Checkpoint(_view.Mode != GizmoMode.Rotate ? $"Move {what}" : $"Rotate {what}");
        _dragging = true;
        _dragGroup = new BoneGroup(_doc.Model, bones, _dragBone, _settings.KeepChildrenInPlace);
        UpdateTitle();
    }

    void OnGizmoDrag(Matrix4x4 world)
    {
        if (_doc == null || _dragGroup == null) return;
        var m = _doc.Model;
        _dragGroup.MoveTo(m, world);
        _doc.MarkChanged(ChangeKind.Transforms);
        var t = world.Translation;
        Status($"{m.Bones[_dragBone].Name}: world position {Fmt.F(t.X)}, {Fmt.F(t.Y)}, {Fmt.F(t.Z)}   (hold Ctrl to snap)");
    }

    void OnGizmoEnd()
    {
        _dragging = false;
        _dragBone = -1;
        _dragGroup = null;
        ShowProperties();
        UpdateTitle();
    }

    void GizmoMode_Checked(object s, RoutedEventArgs e)
    {
        if (ScaleMode == null) return; // fires during InitializeComponent
        _view.Mode = RotateMode.IsChecked == true ? GizmoMode.Rotate : ScaleMode.IsChecked == true ? GizmoMode.Scale : GizmoMode.Move;
        if (_view.Mode == GizmoMode.Scale && _sel.Object is not Mesh) Status("Select a mesh to scale it. Bones are scaled in the side panel.");
        ShowSelectionInView();
    }

    void OnMeshScaled(Mesh mesh, Vector3 scale)
    {
        if (Edit($"Scale {mesh.Name}", ChangeKind.Geometry, _ => Editing.TransformGeometry(mesh, Matrix4x4.CreateScale(scale))))
            Status($"Scaled {mesh.Name} by {Fmt.F(scale.X)}, {Fmt.F(scale.Y)}, {Fmt.F(scale.Z)}.");
    }

    void LocalAxes_Click(object s, RoutedEventArgs e)
    {
        _settings.LocalAxes = LocalAxesBox.IsChecked == true;
        ShowSelectionInView();
    }

    void KeepChildren_Click(object s, RoutedEventArgs e) => _settings.KeepChildrenInPlace = KeepChildrenBox.IsChecked == true;

    // ================================================================ keyboard

    void OnKey(object s, KeyEventArgs e)
    {
        bool inText = Keyboard.FocusedElement is TextBox;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        bool handled = true;
        switch (e.Key)
        {
            case Key.S when ctrl && shift: SaveDocument(null); break;
            case Key.S when ctrl: SaveDocument(_doc?.Path); break;
            case Key.O when ctrl: Open_Click(s, e); break;
            case Key.N when ctrl: New_Click(s, e); break;
            case Key.Z when ctrl && !inText: Undo_Click(s, e); break;
            case Key.Y when ctrl && !inText: Redo_Click(s, e); break;
            case Key.D when ctrl && !inText: Duplicate_Click(s, e); break;
            case Key.B when ctrl: AddBone_Click(s, e); break;
            case Key.B when !inText: BoxSelectButton.IsChecked = BoxSelectButton.IsChecked != true; break;
            case Key.A when ctrl && !inText: SelectHardpoints_Click(s, e); break;
            case Key.P when ctrl: AddProxy_Click(s, e); break;
            case Key.T when ctrl: Turrets_Click(s, e); break;
            case Key.I when ctrl: ImportObj_Click(s, e); break;
            case Key.E when ctrl: Particles_Click(s, e); break;
            case Key.H when ctrl: ExportHardpoints_Click(s, e); break;
            case Key.F when ctrl: Find_Click(s, e); break;
            case Key.F1: Help_Click(s, e); break;
            case Key.F2 when !inText: Rename_Click(s, e); break;
            case Key.Delete when !inText: Delete_Click(s, e); break;
            case Key.Home when !inText: _view.FrameAll(); break;
            case Key.F when !inText: _view.FrameSelection(); break;
            case Key.W when !inText: MoveMode.IsChecked = true; break;
            case Key.E when !inText: RotateMode.IsChecked = true; break;
            case Key.R when !inText && !ctrl: ScaleMode.IsChecked = true; break;
            case Key.P when !inText: ShowProxiesMenu.IsChecked = !ShowProxiesMenu.IsChecked; ViewToggle_Click(s, e); break;
            case Key.N when !inText: ShowNamesMenu.IsChecked = !ShowNamesMenu.IsChecked; ViewToggle_Click(s, e); break;
            case Key.D1 or Key.NumPad1 when !inText: _view.ViewFrom("front"); break;
            case Key.D3 or Key.NumPad3 when !inText: _view.ViewFrom("right"); break;
            case Key.D7 or Key.NumPad7 when !inText: _view.ViewFrom("top"); break;
            case Key.Escape when _view.BoxArmed: _view.BoxArmed = false; BoxSelectButton.IsChecked = false; break;
            case Key.Escape when !inText: Select(Selection.None, false); break;
            case Key.Space when !inText && Keyboard.FocusedElement is not Button: TogglePlay(); break;
            default: handled = false; break;
        }
        if (handled) e.Handled = true;
    }

    // ================================================================ tree

    readonly Dictionary<string, TreeViewItem> _treeItems = new();
    readonly HashSet<string> _expanded = new() { "B:0" };

    static string KeyOf(Selection s, AloModel m) => s.Kind switch
    {
        SelKind.Bone => $"B:{s.Bone}",
        SelKind.Mesh or SelKind.Light => $"O:{m.Objects.IndexOf(s.Object!)}",
        SelKind.SubMesh => $"S:{m.Objects.IndexOf(s.Object!)}:{s.SubMesh}",
        SelKind.Proxy => $"P:{m.Proxies.IndexOf(s.Proxy!)}",
        _ => "M",
    };

    void RebuildTree()
    {
        // remember expansion by stable names
        foreach (var (k, item) in _treeItems)
            if (item.IsExpanded) _expanded.Add(ExpandKey(k)); else _expanded.Remove(ExpandKey(k));

        _treeSync = true;
        Tree.Items.Clear();
        _treeItems.Clear();
        _boneChecks.Clear();
        var m = Model;
        if (m == null) { _treeSync = false; return; }

        var filter = TreeFilter.Text.Trim();
        var root = Item("M", $"Model  ({m.Bones.Count} bones, {m.Meshes.Count()} meshes, {m.Proxies.Count} proxies)", Selection.None, Brushes.Black, bold: true);
        root.IsExpanded = true;
        Tree.Items.Add(root);

        if (filter.Length > 0)
        {
            for (int i = 0; i < m.Bones.Count; i++)
                if (m.Bones[i].Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) root.Items.Add(BoneItem(m, i, recurse: false));
            for (int i = 0; i < m.Objects.Count; i++)
                if (m.Objects[i].Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) root.Items.Add(ObjectItem(m, i));
            for (int i = 0; i < m.Proxies.Count; i++)
                if (m.Proxies[i].Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) root.Items.Add(ProxyItem(m, i));
        }
        else
        {
            for (int i = 0; i < m.Bones.Count; i++)
                if (m.Bones[i].Parent < 0 || m.Bones[i].Parent >= m.Bones.Count) root.Items.Add(BoneItem(m, i, recurse: true));
            var loose = Enumerable.Range(0, m.Objects.Count).Where(i => m.Objects[i].Bone < 0 || m.Objects[i].Bone >= m.Bones.Count).ToList();
            if (loose.Count > 0)
            {
                var group = new TreeViewItem { Header = "Not attached to a bone", IsExpanded = true, Foreground = Brushes.DarkRed };
                foreach (var i in loose) group.Items.Add(ObjectItem(m, i));
                root.Items.Add(group);
            }
        }
        _treeSync = false;
        SelectInTree(_sel);
    }

    static string ExpandKey(string k) => k;

    TreeViewItem Item(string key, string text, Selection sel, Brush color, bool bold = false, string? tip = null)
    {
        var item = new TreeViewItem
        {
            Header = new TextBlock { Text = text, Foreground = color, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal },
            Tag = sel,
            ToolTip = tip,
            IsExpanded = _expanded.Contains(key),
        };
        _treeItems[key] = item;
        return item;
    }

    TreeViewItem BoneItem(AloModel m, int i, bool recurse)
    {
        var b = m.Bones[i];
        var brush = b.Name.StartsWith("HP_", StringComparison.OrdinalIgnoreCase) ? new SolidColorBrush(Color.FromRgb(170, 40, 140))
                  : m.Proxies.Any(p => p.Bone == i) ? new SolidColorBrush(Color.FromRgb(190, 90, 0))
                  : new SolidColorBrush(Color.FromRgb(40, 70, 140));
        var item = Item($"B:{i}", $"◆ {b.Name}" + (b.Visible ? "" : "  (invisible)") + (Turrets.On(m, i) is { } turret ? $"  [{turret.FileName}]" : ""), Selection.OfBone(i), brush, tip: $"Bone {i}");
        // view-only visibility checkbox: unchecking hides the bone (and its children) plus the meshes on it
        var check = new CheckBox
        {
            IsChecked = !_view.HiddenBoneIds.Contains(b.Id),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = "Show or hide in the 3D view (includes child bones; Ctrl+click for just this bone). Does not change the file.",
        };
        int boneId = b.Id;
        check.Click += (_, e) => { ToggleBoneVisibility(boneId, check.IsChecked == true, Keyboard.Modifiers.HasFlag(ModifierKeys.Control)); e.Handled = true; };
        _boneChecks[boneId] = check;
        var label = (UIElement)item.Header;
        item.Header = null; // detach before re-parenting
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(check);
        header.Children.Add(label);
        item.Header = header;
        if (!recurse) return item;
        foreach (int c in m.Children(i)) item.Items.Add(BoneItem(m, c, true));
        for (int o = 0; o < m.Objects.Count; o++) if (m.Objects[o].Bone == i) item.Items.Add(ObjectItem(m, o));
        for (int p = 0; p < m.Proxies.Count; p++) if (m.Proxies[p].Bone == i) item.Items.Add(ProxyItem(m, p));
        return item;
    }

    TreeViewItem ObjectItem(AloModel m, int i)
    {
        var o = m.Objects[i];
        if (o is Light)
            return Item($"O:{i}", $"☀ {o.Name}", Selection.OfObject(o), new SolidColorBrush(Color.FromRgb(160, 120, 0)));
        var mesh = (Mesh)o;
        var flags = (mesh.Hidden ? "hidden " : "") + (mesh.Collidable ? "collidable " : "") + (mesh.SubMeshes.Any(s => s.IsSkinned) ? "skinned" : "");
        var item = Item($"O:{i}", $"▣ {mesh.Name}" + (flags.Length > 0 ? $"  ({flags.Trim()})" : ""), Selection.OfObject(mesh),
            new SolidColorBrush(mesh.Hidden ? Color.FromRgb(120, 120, 120) : Color.FromRgb(30, 120, 60)), tip: $"{mesh.VertexCount} vertices, {mesh.TriangleCount} triangles");
        for (int s = 0; s < mesh.SubMeshes.Count; s++)
            item.Items.Add(Item($"S:{i}:{s}", $"• {mesh.SubMeshes[s].Shader}  {Path.GetFileName(mesh.SubMeshes[s].GetParam("BaseTexture")?.Texture ?? "")}",
                Selection.OfSubMesh(mesh, s), new SolidColorBrush(Color.FromRgb(70, 80, 90))));
        return item;
    }

    TreeViewItem ProxyItem(AloModel m, int i)
        => Item($"P:{i}", $"✦ {m.Proxies[i].Name}" + (m.Proxies[i].Hidden ? "  (hidden)" : ""), Selection.OfProxy(m.Proxies[i]), new SolidColorBrush(Color.FromRgb(200, 100, 0)));

    readonly Dictionary<int, CheckBox> _boneChecks = new();

    void ToggleBoneVisibility(int boneId, bool show, bool onlyThis)
    {
        var m = Model;
        if (m == null) return;
        int root = m.Bones.FindIndex(x => x.Id == boneId);
        if (root < 0) return;
        var ids = new List<int> { boneId };
        if (!onlyThis)
            for (int i = 0; i < m.Bones.Count; i++)
                if (m.IsAncestor(root, i)) ids.Add(m.Bones[i].Id);
        foreach (var id in ids)
        {
            if (show) _view.HiddenBoneIds.Remove(id); else _view.HiddenBoneIds.Add(id);
            if (_boneChecks.TryGetValue(id, out var cb)) cb.IsChecked = show;
        }
        _view.RefreshVisibility();
        Status(_view.HiddenBoneIds.Count == 0 ? "All bones shown." : $"{_view.HiddenBoneIds.Count} bone(s) hidden in the view (the file is not changed).");
    }

    void SetAllBonesVisible(Func<Bone, bool> visible)
    {
        var m = Model;
        if (m == null) return;
        _view.HiddenBoneIds.Clear();
        foreach (var b in m.Bones) if (!visible(b)) _view.HiddenBoneIds.Add(b.Id);
        foreach (var (id, cb) in _boneChecks) cb.IsChecked = !_view.HiddenBoneIds.Contains(id);
        _view.RefreshVisibility();
        Status(_view.HiddenBoneIds.Count == 0 ? "All bones shown." : $"{_view.HiddenBoneIds.Count} bone(s) hidden in the view.");
    }

    void ShowAllBones_Click(object s, RoutedEventArgs e) => SetAllBonesVisible(_ => true);

    void HideAllBones_Click(object s, RoutedEventArgs e) => SetAllBonesVisible(b => b.Parent < 0);

    void SelectInTree(Selection sel, bool scroll = true)
    {
        MarkGroupInTree();
        if (Model == null) return;
        if (!_treeItems.TryGetValue(KeyOf(sel, Model), out var item)) return;
        _treeSync = true;
        for (var p = item.Parent as TreeViewItem; p != null; p = p.Parent as TreeViewItem) p.IsExpanded = true;
        item.IsSelected = true;
        if (scroll) item.BringIntoView();
        _treeSync = false;
    }

    void Tree_SelectedItemChanged(object s, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_treeSync) return;
        if (Tree.SelectedItem is TreeViewItem { Tag: Selection sel }) Select(sel, fromTree: true);
    }

    void TreeFilter_TextChanged(object s, TextChangedEventArgs e) => RebuildTree();

    // ================================================================ view menu

    void ViewToggle_Click(object s, RoutedEventArgs e)
    {
        _settings.ShowBones = ShowBonesMenu.IsChecked;
        _settings.ShowBoneNames = ShowNamesMenu.IsChecked;
        _settings.ShowHiddenMeshes = ShowHiddenMenu.IsChecked;
        _settings.ShowShadowMeshes = ShowShadowMenu.IsChecked;
        _settings.ShowCollisionMeshes = ShowCollisionMenu.IsChecked;
        _settings.ShowTurrets = ShowTurretsMenu.IsChecked;
        _settings.ShowProxies = ShowProxiesMenu.IsChecked;
        _settings.ShowHiddenProxies = ShowHiddenProxiesMenu.IsChecked;
        _settings.ShowGrid = ShowGridMenu.IsChecked;
        _settings.ShowHardpointAxes = ShowAxesMenu.IsChecked;
        _settings.OnlyHardpointMarkers = OnlyHpMenu.IsChecked;
        _view.InvalidateMaterials();
        ShowSelectionInView();
    }

    void TeamColor_Click(object s, RoutedEventArgs e)
    {
        var old = _settings.TeamColor;
        var picker = new ColorPickerWindow(this, ColorPickerWindow.TryParse(old) ?? Color.FromRgb(0x3C, 0x78, 0xFF), _settings.RecentTeamColors,
            c => { _settings.TeamColor = ColorPickerWindow.Hex(c); _view.InvalidateMaterials(); });
        if (picker.ShowDialog() != true)
        {
            _settings.TeamColor = old;
            _view.InvalidateMaterials();
            return;
        }
        var hex = ColorPickerWindow.Hex(picker.Result);
        _settings.TeamColor = hex;
        _settings.RecentTeamColors.RemoveAll(r => r.Equals(hex, StringComparison.OrdinalIgnoreCase));
        _settings.RecentTeamColors.Insert(0, hex);
        if (_settings.RecentTeamColors.Count > 10) _settings.RecentTeamColors.RemoveRange(10, _settings.RecentTeamColors.Count - 10);
        _settings.Save();
        _view.InvalidateMaterials();
    }

    void FrameAll_Click(object s, RoutedEventArgs e) => _view.FrameAll();
    void FrameSel_Click(object s, RoutedEventArgs e) => _view.FrameSelection();
    void ViewSide_Click(object s, RoutedEventArgs e) => _view.ViewFrom((string)((MenuItem)s).Tag);

    void Folders_Click(object s, RoutedEventArgs e)
    {
        var r = FormDialog.Show(this, "Game & texture folders",
            new FormDialog.Note("One folder per line: a game or mod folder, its Data folder, or any folder with textures in it (subfolders are not searched, except Textures and Art\\Textures). Textures are searched in the model's mod first, then in its parent mods (Tools > Parent Mods), then in these folders. The first lines win."),
            new FormDialog.Text("f", "Folders", string.Join(Environment.NewLine, _settings.GameDataFolders), Multiline: true, Folders: true),
            new FormDialog.Check("auto", "Add auto-detected Steam folders", false));
        if (r == null) return;
        var lines = ((string)r["f"]!).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var missing = lines.Where(l => ModLayout.ExpandFolder(l).Count == 0).ToList();
        if ((bool)r["auto"]!) lines.AddRange(Settings.DetectGameDataFolders());
        var list = Settings.ResolveFolders(lines);
        _settings.GameDataFolders = list;
        _settings.Save();
        ConfigureTextures(_texturesFor);
        _view.InvalidateMaterials();
        ShowProperties();
        Status($"{list.Count - missing.Count} folder(s) searched for textures.");
        if (missing.Count > 0) MessageBox.Show(this, "These folders do not exist and are skipped:\n\n" + string.Join("\n", missing), "Game & texture folders", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    void Help_Click(object s, RoutedEventArgs e) => MessageBox.Show(this,
        "Viewport\n" +
        "  Left drag: orbit     Shift+Left / Middle drag: pan     Wheel: zoom\n" +
        "  Click: select bone or mesh     Ctrl+Click: add or remove a bone; on a mesh, select a sub-mesh\n" +
        "  Ctrl+Left drag, or B and then drag: select bones with a box (Ctrl adds to the selection)\n" +
        "  Drag the gizmo arrows to move the selected bone, or the rings to rotate it (Ctrl snaps to 1 unit / 15°)\n" +
        "  Move: drag the white center box to move freely in the view plane\n" +
        "  Rotate: the outer ring turns around the view direction; drag inside the gizmo to turn freely\n" +
        "  Scale: changes the selected mesh itself, not its bone; the center box scales all axes (Ctrl: steps of 0.1)\n" +
        "  Axis cross (top right): click X, Y or Z to look along that axis, click again for the other side, drag to orbit\n\n" +
        "Several bones\n" +
        "  In the list: Shift+Click selects a range, Ctrl+Click adds or removes one     Ctrl+A: all hardpoints\n" +
        "  Move, rotate, duplicate, delete and hardpoint XML export then work on all of them\n\n" +
        "Keys\n" +
        "  W / E / R: move / rotate / scale gizmo     F: frame selection     Home: frame all\n" +
        "  1 / 3 / 7: front / right / top view     N: bone names     Esc: clear selection\n" +
        "  Ctrl+B: new bone   Ctrl+P: new proxy   Ctrl+T: turrets   Ctrl+I: import OBJ   Ctrl+D: duplicate   Ctrl+H: hardpoint XML\n" +
        "  F2: rename   Del: delete   Ctrl+Z / Ctrl+Y: undo / redo   Ctrl+F: find   Space: play / pause animation\n\n" +
        "When a mesh is selected, the gizmo moves the bone the mesh is attached to. Skinned (RSkin) meshes are drawn\n" +
        "in their bind pose, so editing bones does not move them.",
        "Controls");

    /// <summary>The version from the project file, without the commit the build appends after a plus sign.</summary>
    static string AppVersion => System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(App).Assembly)?.InformationalVersion.Split('+')[0] ?? "";

    void About_Click(object s, RoutedEventArgs e) => MessageBox.Show(this,
        $"EaW ALO Studio {AppVersion}\n\nView and edit Alamo (.ALO) models from Star Wars: Empire at War / Forces of Corruption:\n" +
        "bones, proxies, meshes, materials, lights and collision trees.\n\n" +
        "File format knowledge based on alo-viewer by GlyphX Tools (MIT license) and the Astromech editor.",
        "About");
}

/// <summary>Remembers a selection so it can be found again after the model changes or is replaced by undo.</summary>
readonly record struct SelKey(SelKind Kind, Bone? BoneRef, int BoneIdx, SceneObject? ObjRef, int ObjIdx, int Sub, Proxy? ProxyRef, int ProxyIdx)
{
    public static SelKey Capture(Selection s, AloModel m) => new(
        s.Kind,
        s.Kind == SelKind.Bone && s.Bone >= 0 && s.Bone < m.Bones.Count ? m.Bones[s.Bone] : null, s.Bone,
        s.Object, s.Object != null ? m.Objects.IndexOf(s.Object) : -1, s.SubMesh,
        s.Proxy, s.Proxy != null ? m.Proxies.IndexOf(s.Proxy) : -1);

    public Selection Resolve(AloModel m, bool byReference)
    {
        switch (Kind)
        {
            case SelKind.Bone:
            {
                int i = byReference && BoneRef != null ? m.Bones.IndexOf(BoneRef) : BoneIdx;
                return i >= 0 && i < m.Bones.Count ? Selection.OfBone(i) : Selection.None;
            }
            case SelKind.Mesh or SelKind.Light or SelKind.SubMesh:
            {
                var o = byReference ? (ObjRef != null && m.Objects.Contains(ObjRef) ? ObjRef : null)
                                    : (ObjIdx >= 0 && ObjIdx < m.Objects.Count ? m.Objects[ObjIdx] : null);
                if (o == null) return Selection.None;
                if (Kind == SelKind.SubMesh)
                    return o is Mesh mesh && Sub < mesh.SubMeshes.Count ? Selection.OfSubMesh(mesh, Sub) : Selection.OfObject(o);
                return Selection.OfObject(o);
            }
            case SelKind.Proxy:
            {
                var p = byReference ? (ProxyRef != null && m.Proxies.Contains(ProxyRef) ? ProxyRef : null)
                                    : (ProxyIdx >= 0 && ProxyIdx < m.Proxies.Count ? m.Proxies[ProxyIdx] : null);
                return p != null ? Selection.OfProxy(p) : Selection.None;
            }
            default: return Selection.None;
        }
    }
}
