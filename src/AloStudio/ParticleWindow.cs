using System.ComponentModel;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AloCore;
using Microsoft.Win32;
using Shape = AloCore.ParticleEffect.Shape;

namespace AloStudio;

/// <summary>Views and edits particle effects, on their own or on the projectile that uses them.</summary>
public sealed class ParticleWindow : Window
{
    /// <summary>The game counts projectile speed per logic frame, 30 of them a second.</summary>
    const float FramesPerSecond = 30;

    readonly Settings _settings;
    readonly TextureResolver _files = new();
    readonly Action _saved;
    readonly SceneView _view = new();
    readonly Settings _viewSettings = new() { ShowBones = false, ShowHiddenProxies = true, ShowHardpointAxes = false };

    ParticleFile _file = ParticleFile.New("p_new_effect");
    string _fileName = "p_new_effect.alo";
    string? _path;          // where Save writes; null = ask
    string? _context;       // decides which mod's files are used
    bool _dirty;
    int _emitter;
    readonly HashSet<int> _muted = new();
    readonly Stack<(byte[] state, string what)> _undo = new(), _redo = new();

    ProjectileInfo? _projectile;
    AloModel? _projectileModel;
    bool _onProjectile;     // the open effect is part of the flying projectile, not of its explosion

    readonly StackPanel _props = new() { Margin = new Thickness(10, 0, 10, 10) };
    readonly StackPanel _emitters = new();
    readonly StackPanel _parts = new();
    readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 8, 4) };
    readonly TextBlock _stats = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DimGray };
    readonly CheckBox _fly = new() { Content = "Fly at", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0), ToolTip = "Moves the effect forward (the model's -Y), so trails form behind it" };
    readonly TextBox _speed = new() { Text = "500", Width = 50, ToolTip = "Units per second. From a projectile: Max_Speed x 30" };
    readonly CheckBox _model = new() { Content = "Projectile model", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    readonly CheckBox _solo = new() { Content = "Only selected emitter", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 4, 0, 4) };
    readonly ComboBox _playSpeed = new() { Width = 64, ItemsSource = new[] { "0.1x", "0.25x", "0.5x", "1x", "2x" }, SelectedIndex = 3 };
    readonly Button _pause = new() { Content = "Pause", Width = 60 };
    int _curveTrack = 4;

    ParticleEffect Fx => _file.Effect;
    ParticleEffect.Emitter Current => Fx.Emitters[_emitter];

    public ParticleWindow(Settings settings, string? context, Action saved)
    {
        _settings = settings; _saved = saved;
        Width = 1360; Height = 860;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetContext(context);

        var bar = new WrapPanel { Margin = new Thickness(8, 8, 8, 4) };
        bar.Children.Add(Btn("New", () => { if (ConfirmDiscard()) OpenNew(); }, "A new effect with one glowing emitter"));
        bar.Children.Add(Btn("Open...", Browse, "Open a particle effect (.alo)"));
        bar.Children.Add(Btn("From MEG...", BrowseMeg, "Open an effect of the mod or the game"));
        bar.Children.Add(Btn("Projectile...", PickProjectile, "Choose a projectile from the XML and edit the effects it uses"));
        bar.Children.Add(Btn("Save", () => Save(), "Ctrl+S"));
        bar.Children.Add(Btn("Save As...", () => SaveAs(), "Save under a new name, for a variant"));
        bar.Children.Add(Btn("Undo", Undo, "Ctrl+Z"));
        bar.Children.Add(Btn("Redo", Redo, "Ctrl+Y"));

        var emitterButtons = new WrapPanel { Margin = new Thickness(8, 4, 8, 4) };
        emitterButtons.Children.Add(Btn("Add", () => AddEmitter(ParticleFile.Role.Root, -1), "An emitter that runs on its own"));
        emitterButtons.Children.Add(Btn("Add trail", () => AddEmitter(ParticleFile.Role.DuringLife, _emitter), "Every particle of the selected emitter spawns this one while it lives"));
        emitterButtons.Children.Add(Btn("Add on death", () => AddEmitter(ParticleFile.Role.OnDeath, _emitter), "Every particle of the selected emitter bursts into this one when it dies"));
        emitterButtons.Children.Add(Btn("Duplicate", () => { int n = -1; if (Edit("Duplicate emitter", f => n = f.Duplicate(_emitter), true)) SelectEmitter(n); }));
        emitterButtons.Children.Add(Btn("Delete", DeleteEmitter, "Also deletes the emitters it spawns"));

        var left = new DockPanel { Background = (Brush)Application.Current.FindResource("PanelBrush") };
        void Top(UIElement u) { DockPanel.SetDock(u, Dock.Top); left.Children.Add(u); }
        Top(_parts);
        Top(new TextBlock { Text = "Emitters", Style = (Style)Application.Current.FindResource("SectionHeader"), Margin = new Thickness(8, 8, 8, 2) });
        Top(emitterButtons);
        Top(_solo);
        left.Children.Add(new ScrollViewer { Content = _emitters, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var play = new WrapPanel { Margin = new Thickness(8, 5, 8, 5) };
        play.Children.Add(Btn("Restart", () => _view.Effects.Restart(), "R"));
        _pause.Click += (_, _) => TogglePause();
        play.Children.Add(_pause);
        play.Children.Add(_playSpeed);
        play.Children.Add(_fly); play.Children.Add(_speed); play.Children.Add(_model);
        play.Children.Add(new Border { Width = 10 });
        play.Children.Add(Btn("Fit view", () => _view.FrameEffects(), "F"));
        play.Children.Add(_stats);
        _playSpeed.SelectionChanged += (_, _) => ApplySpeed();
        _fly.Click += (_, _) => { ApplyFlight(); _view.FrameEffects(); };
        _speed.LostKeyboardFocus += (_, _) => ApplyFlight();
        _speed.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplyFlight(); };
        _model.Click += (_, _) => ShowPreview(reframe: true);
        _solo.Click += (_, _) => ApplyMuted();

        var middle = new DockPanel();
        var playBar = new Border { Child = play, Background = (Brush)Application.Current.FindResource("HeaderBrush") };
        DockPanel.SetDock(playBar, Dock.Bottom);
        middle.Children.Add(playBar);
        middle.Children.Add(_view);

        var grid = new Grid();
        foreach (var w in new[] { new GridLength(280), new GridLength(5), new GridLength(1, GridUnitType.Star), new GridLength(5), new GridLength(390) }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        void At(int c, UIElement u) { Grid.SetColumn(u, c); grid.Children.Add(u); }
        At(0, left);
        At(1, new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch });
        At(2, middle);
        At(3, new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch });
        At(4, new ScrollViewer { Content = _props, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var dock = new DockPanel();
        var bottom = new Border { Child = _status, Background = (Brush)Application.Current.FindResource("HeaderBrush") };
        DockPanel.SetDock(bar, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bar); dock.Children.Add(bottom); dock.Children.Add(grid);
        Content = dock;

        PreviewKeyDown += OnKey;
        Closing += (_, e) => { if (!ConfirmDiscard()) e.Cancel = true; };
        AllowDrop = true;
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } f && ConfirmDiscard()) OpenFile(f[0]); };
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => _stats.Text = $"  {_view.Effects.ParticleCount} particles";
        timer.Start();
        Closed += (_, _) => timer.Stop();
        ShowEverything(reframe: true);
    }

    static Button Btn(string text, Action action, string? tip = null)
    {
        var b = new Button { Content = text, ToolTip = tip };
        b.Click += (_, _) => action();
        return b;
    }

    void Say(string text) => _status.Text = text;
    void Fail(string what, Exception e)
    {
        if (App.SnapLog != null) File.AppendAllText(App.SnapLog, $"{what}: {e}{Environment.NewLine}");
        else MessageBox.Show(this, $"{what}:\n\n{e.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    void OnKey(object s, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), text = Keyboard.FocusedElement is TextBox;
        switch (e.Key)
        {
            case Key.S when ctrl && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift): Commit(); SaveAs(); break;
            case Key.S when ctrl: Commit(); Save(); break;
            case Key.Z when ctrl && !text: Undo(); break;
            case Key.Y when ctrl && !text: Redo(); break;
            case Key.Space when !text && Keyboard.FocusedElement is not (Button or CheckBox or ComboBox): TogglePause(); break;
            case Key.R when !ctrl && !text: _view.Effects.Restart(); break;
            case Key.F when !ctrl && !text: _view.FrameEffects(); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Takes over a value still being typed.</summary>
    void Commit() { if (Keyboard.FocusedElement is TextBox) Focus(); if (Keyboard.FocusedElement is TextBox) Keyboard.ClearFocus(); }

    // ================================================================ files

    void SetContext(string? path)
    {
        _context = path;
        _files.ConfigureFor(path, _settings.GameDataFolders, _settings.ParentsOf);
    }

    void OpenNew()
    {
        _projectile = null; _projectileModel = null;
        SetFile(ParticleFile.New("p_new_effect"), "p_new_effect.alo", null);
        Say("New effect. Save As writes it to your mod.");
    }

    public void OpenFile(string path)
    {
        try
        {
            var data = File.ReadAllBytes(path);
            if (!ParticleEffect.IsParticleFile(data)) throw new InvalidDataException("This is a model, not a particle effect. Open it in the main window.");
            var file = ParticleFile.Load(data);
            _projectile = null; _projectileModel = null;
            SetContext(path);
            SetFile(file, Path.GetFileName(path), Path.GetFullPath(path));
            Say($"Opened {path}");
        }
        catch (Exception e) { Fail($"Could not open {Path.GetFileName(path)}", e); }
    }

    /// <summary>Opens the effect a proxy or projectile names, wherever the game would find it.</summary>
    public bool OpenNamed(string name)
    {
        try
        {
            if (ProxyFile.Find(_files, name) is not { } f) { Say($"{name} was not found in the mod or the game. If it comes from a mod this one builds on, add that under Tools > Parent Mods in the main window."); return false; }
            if (!ParticleEffect.IsParticleFile(f.Data)) { Say($"{f.FileName} is a model, not a particle effect."); return false; }
            SetFile(ParticleFile.Load(f.Data), f.FileName, IsOwn(f.Path) ? f.Path : null);
            Say($"{f.FileName} from {f.Source}." + (_path == null ? " Saving creates a copy in your mod." : ""));
            return true;
        }
        catch (Exception e) { Fail($"Could not open {name}", e); return false; }
    }

    /// <summary>The Art\Models folder new files belong in: the open model's mod, never the game or a parent mod.</summary>
    string? OwnModels => ModLayout.FindDataFolder(_context) is { } data ? Path.Combine(data, "Art", "Models") : _context != null ? Path.GetDirectoryName(Path.GetFullPath(_context)) : null;

    bool IsOwn(string? path) => path != null && OwnModels is { } own && !_settings.GameDataFolders.Any(g => own.StartsWith(g.TrimEnd('\\') + "\\Art", StringComparison.OrdinalIgnoreCase))
        && string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(own), StringComparison.OrdinalIgnoreCase);

    void SetFile(ParticleFile file, string name, string? path)
    {
        _file = file; _fileName = name; _path = path; _dirty = false; _emitter = 0;
        _muted.Clear(); _undo.Clear(); _redo.Clear();
        ShowEverything(reframe: true);
    }

    void Browse()
    {
        if (!ConfirmDiscard()) return;
        var dlg = new OpenFileDialog { Filter = "Particle effect (p*.alo)|p*.alo|All ALO files (*.alo)|*.alo" };
        if (OwnModels is { } dir && Directory.Exists(dir)) dlg.InitialDirectory = dir;
        if (dlg.ShowDialog(this) == true) OpenFile(dlg.FileName);
    }

    void BrowseMeg()
    {
        if (!ConfirmDiscard()) return;
        var items = _files.ModelsInMegs().Where(i => Path.GetFileName(i.entry.Name).StartsWith("P", StringComparison.OrdinalIgnoreCase)).ToList();
        if (items.Count == 0) { Say("No effects found in the MEG archives. Check Tools > Game & Texture Folders in the main window."); return; }
        var browser = new MegBrowser(this, items);
        if (browser.ShowDialog() != true || browser.Result is not { } pick) return;
        try
        {
            var data = pick.meg.Read(pick.entry);
            if (!ParticleEffect.IsParticleFile(data)) { Say($"{Path.GetFileName(pick.entry.Name)} is a model, not a particle effect."); return; }
            var file = ParticleFile.Load(data);
            _projectile = null; _projectileModel = null;
            SetFile(file, Path.GetFileName(pick.entry.Name), null);
            Say($"{_fileName} from {Path.GetFileName(pick.meg.Path)}. Saving creates a copy in your mod.");
        }
        catch (Exception e) { Fail("Could not open the effect", e); }
    }

    bool Save() => _path != null ? Write(_path) : SaveAs();

    bool SaveAs()
    {
        var dlg = new SaveFileDialog { Filter = "Particle effect (*.alo)|*.alo", FileName = _fileName };
        if (OwnModels is { } dir && Directory.Exists(dir)) dlg.InitialDirectory = dir;
        return dlg.ShowDialog(this) == true && Write(dlg.FileName);
    }

    public bool Write(string path)
    {
        try
        {
            bool renamed = !ProxyFile.Names(_fileName, path);
            // the game's files carry their own name inside
            if (renamed) _file.SetName(Path.GetFileNameWithoutExtension(path).ToLowerInvariant());
            var data = _file.Save();
            if (File.Exists(path) && !File.Exists(path + ".bak")) File.Copy(path, path + ".bak");
            File.WriteAllBytes(path, data);
            _path = Path.GetFullPath(path); _fileName = Path.GetFileName(path); _dirty = false;
            if (_context == null) SetContext(path);
            if (renamed && _projectile != null) { _onProjectile = false; ShowParts(); }
            ShowPreview(reframe: false);
            UpdateTitle();
            _saved();
            Say($"Saved {path}." + (renamed && _projectile != null ? $" {_projectile.Name} still uses the old effect; point its proxy or XML at {Path.GetFileNameWithoutExtension(path)} to use this one." : " The first save of a file keeps the original as .bak."));
            return true;
        }
        catch (Exception e) { Fail("Saving failed", e); return false; }
    }

    public bool ConfirmDiscard()
    {
        Commit();
        if (!_dirty || App.SnapLog != null) return true;
        return MessageBox.Show(this, $"Save changes to {_fileName}?", "Particle editor", MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
        {
            MessageBoxResult.Yes => Save(),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    void UpdateTitle() => Title = $"{_fileName}{(_dirty ? " *" : "")} - Particle editor";

    // ================================================================ projectiles

    void PickProjectile()
    {
        if (!ConfirmDiscard()) return;
        var picker = new ProjectilePicker(this, _context, _settings);
        if (picker.ShowDialog() == true && picker.Result is { } p) ShowProjectile(p);
    }

    public void ShowProjectile(ProjectileInfo p)
    {
        _projectile = p; _projectileModel = null;
        var notes = new List<string>();
        bool opened = false;
        if (p.Model.Length > 0)
        {
            try
            {
                if (ProxyFile.Find(_files, p.Model) is not { } f) notes.Add($"model {p.Model} was not found in the mod or the game (Tools > Parent Mods in the main window)");
                else if (!ParticleEffect.IsParticleFile(f.Data)) _projectileModel = AloFile.Load(f.Data);
            }
            catch (Exception e) { notes.Add($"{p.Model} could not be read: {e.Message}"); }
        }
        if (p.DrawnByGame) notes.Add("the game draws the bolt itself (Projectile_Custom_Render): its colour and size are set in the XML");
        _speed.Text = Fmt.F(p.Speed > 0 ? p.Speed * FramesPerSecond : 500);
        // start with the first effect that can be opened, the projectile's own ones first
        foreach (var (name, own) in FlightEffects().Select(n => (n, true)).Concat(p.Hits.Where(h => h.file != null).Select(h => (h.file!, false))))
        {
            _onProjectile = own;
            if (opened = OpenNamed(name)) break;
        }
        if (!opened) { _onProjectile = _projectileModel != null; SetFile(ParticleFile.New("p_new_effect"), "p_new_effect.alo", null); }
        _fly.IsChecked = _onProjectile;
        ShowPreview(reframe: true);
        ShowParts();
        Say($"{p.Name} ({p.Source})" + (notes.Count > 0 ? ": " + string.Join("; ", notes) : "") + "." + (opened ? "" : " None of its effects could be opened, so this is a new one."));
    }

    /// <summary>The effects flying with the projectile: the file itself, or the proxies on its model.</summary>
    List<string> FlightEffects() =>
        _projectileModel != null ? _projectileModel.Proxies.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        : _projectile is { Model.Length: > 0 } p && ProxyFile.Find(_files, p.Model) is { } f && ParticleEffect.IsParticleFile(f.Data) ? new List<string> { p.Model } : new List<string>();

    void ShowParts()
    {
        _parts.Children.Clear();
        _model.Visibility = _projectileModel != null ? Visibility.Visible : Visibility.Collapsed;
        if (_projectile is not { } p) return;
        _parts.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 8, 8, 2), TextWrapping = TextWrapping.Wrap });
        void Part(string label, string file, bool own)
        {
            bool open = ProxyFile.Names(file, _fileName) && own == _onProjectile;
            var b = new Button { Content = new TextBlock { Text = $"{label}: {file}", TextWrapping = TextWrapping.Wrap, FontWeight = open ? FontWeights.SemiBold : FontWeights.Normal }, HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(8, 1, 8, 1), Background = open ? Brushes.LightSteelBlue : Brushes.White };
            b.Click += (_, _) =>
            {
                if (open || !ConfirmDiscard()) return;
                bool was = _onProjectile;
                _onProjectile = own;
                if (!OpenNamed(file)) { _onProjectile = was; return; }
                _fly.IsChecked = own;
                ShowPreview(reframe: true);
                ShowParts();
            };
            _parts.Children.Add(b);
        }
        foreach (var n in FlightEffects()) Part("in flight", n, true);
        foreach (var h in p.Hits.Where(h => h.file != null).GroupBy(h => h.file!, StringComparer.OrdinalIgnoreCase)) Part(string.Join(", ", h.Select(x => x.what)), h.Key, false);
        foreach (var h in p.Hits.Where(h => h.file == null).Select(h => h.particle).Distinct())
            _parts.Children.Add(new TextBlock { Text = $"{h}: not defined in the mod or the game", Foreground = Brushes.Gray, Margin = new Thickness(8, 1, 8, 1), TextWrapping = TextWrapping.Wrap });
    }

    // ================================================================ preview

    void ShowPreview(bool reframe)
    {
        AloModel scene;
        if (_projectileModel != null && _onProjectile && _model.IsChecked == true) scene = _projectileModel;
        else
        {
            scene = new AloModel();
            scene.Bones.Add(new Bone { Name = "Root" });
            scene.Proxies.Add(new Proxy { Name = _fileName, Bone = 0 });
        }
        _view.Effects.SetEdited(_fileName, Fx);
        ApplyMuted();
        ApplyFlight();
        _view.SetModel(scene, _files, _viewSettings, frame: false);
        ApplySpeed();
        if (reframe) Dispatcher.BeginInvoke(_view.FrameEffects, DispatcherPriority.Loaded);
    }

    void ApplyMuted()
    {
        var solo = _solo.IsChecked == true ? _file.WithChildren(_emitter) : null;
        for (int i = 0; i < Fx.Emitters.Count; i++) Fx.Emitters[i].Muted = solo != null ? !solo.Contains(i) : _muted.Contains(i);
    }

    void ApplyFlight()
    {
        float v = _fly.IsChecked == true && Fmt.TryF(_speed.Text, out float s) && float.IsFinite(s) ? Math.Clamp(s, -20000, 20000) : 0;
        _view.Flight = new Vector3(0, -v, 0);
    }

    bool _paused;
    void TogglePause() { _paused = !_paused; _pause.Content = _paused ? "Play" : "Pause"; ApplySpeed(); }
    void ApplySpeed() => _view.EffectSpeed = _paused ? 0 : new[] { 0.1, 0.25, 0.5, 1, 2 }[Math.Max(0, _playSpeed.SelectedIndex)];

    // ================================================================ editing

    /// <summary>Runs an edit with undo. <paramref name="checkpoint"/> is false for the later steps of one drag.</summary>
    bool Edit(string what, Action<ParticleFile> change, bool rebuildPanel = false, bool checkpoint = true)
    {
        var before = _file.Snapshot();
        try { change(_file); }
        catch (Exception e) { _file.Restore(before); ShowPreview(false); Fail(what, e); return false; }
        if (checkpoint) { _undo.Push((before, what)); _redo.Clear(); }
        _dirty = true;
        AfterChange(rebuildPanel);
        return true;
    }

    void AfterChange(bool rebuildPanel)
    {
        _emitter = Math.Clamp(_emitter, 0, Fx.Emitters.Count - 1);
        _view.Effects.SetEdited(_fileName, Fx);
        ApplyMuted();
        _view.RefreshEffects();
        UpdateTitle();
        if (rebuildPanel) { ShowEmitters(); ShowProperties(); }
    }

    void Undo() => Swap(_undo, _redo, "Undid");
    void Redo() => Swap(_redo, _undo, "Redid");
    void Swap(Stack<(byte[], string)> from, Stack<(byte[], string)> to, string verb)
    {
        Commit();
        if (from.Count == 0) return;
        var (state, what) = from.Pop();
        to.Push((_file.Snapshot(), what));
        _file.Restore(state);
        _dirty = true;
        AfterChange(rebuildPanel: true);
        Say($"{verb}: {what}");
    }

    void SelectEmitter(int i)
    {
        _emitter = Math.Clamp(i, 0, Fx.Emitters.Count - 1);
        ApplyMuted();
        ShowEmitters();
        ShowProperties();
    }

    void AddEmitter(ParticleFile.Role role, int parent)
    {
        int n = -1;
        if (Edit("Add emitter", f => n = f.AddEmitter(role, parent, role switch { ParticleFile.Role.DuringLife => "trail", ParticleFile.Role.OnDeath => "burst", _ => "emitter" }), true)) SelectEmitter(n);
    }

    void DeleteEmitter()
    {
        if (Edit($"Delete emitter {Current.Name}", f => f.Delete(_emitter))) { _muted.Clear(); SelectEmitter(Math.Max(0, _emitter - 1)); }
    }

    // ================================================================ lists and panel

    void ShowEverything(bool reframe)
    {
        UpdateTitle();
        ShowParts();
        ShowEmitters();
        ShowProperties();
        ShowPreview(reframe);
    }

    void ShowEmitters()
    {
        _emitters.Children.Clear();
        var done = new HashSet<int>();
        void Add(int i, int depth, string how)
        {
            if (i < 0 || !done.Add(i)) return;
            var e = Fx.Emitters[i];
            var on = new CheckBox { IsChecked = !_muted.Contains(i), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Show in the preview (the file is not changed)", Margin = new Thickness(0, 0, 6, 0) };
            on.Click += (_, _) => { if (on.IsChecked == true) _muted.Remove(i); else _muted.Add(i); ApplyMuted(); };
            var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
            text.Inlines.Add(new System.Windows.Documents.Run(e.Name.Length > 0 ? e.Name : "(no name)") { FontWeight = i == _emitter ? FontWeights.SemiBold : FontWeights.Normal });
            text.Inlines.Add(new System.Windows.Documents.Run("  " + how + (e.CanPreview ? "" : "not previewed")) { Foreground = Brushes.Gray });
            var row = new DockPanel { Background = i == _emitter ? Brushes.LightSteelBlue : Brushes.Transparent, Cursor = Cursors.Hand };
            var inner = new DockPanel { Margin = new Thickness(8 + depth * 16, 3, 6, 3) };
            inner.Children.Add(on); inner.Children.Add(text);
            row.Children.Add(inner);
            row.MouseLeftButtonDown += (_, _) => { Commit(); SelectEmitter(i); };
            _emitters.Children.Add(row);
            Add(e.SpawnDuringLife, depth + 1, "during life ");
            Add(e.SpawnOnDeath, depth + 1, "on death ");
        }
        for (int i = 0; i < Fx.Emitters.Count; i++) if (_file.ParentOf(i).role == ParticleFile.Role.Root) Add(i, 0, "");
        for (int i = 0; i < Fx.Emitters.Count; i++) Add(i, 0, ""); // only reached when links run in a circle
    }

    void Section(string text) => _props.Children.Add(new TextBlock { Text = text, Style = (Style)Application.Current.FindResource("SectionHeader") });

    void Row(string label, UIElement editor, string? tip = null)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2), ToolTip = tip };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray });
        Grid.SetColumn(editor, 1);
        g.Children.Add(editor);
        _props.Children.Add(g);
    }

    /// <summary>A text box that commits on Enter or when left. The commit returns the text to show, or null to refuse.</summary>
    static TextBox Box(string value, Func<string, string?> commit)
    {
        var box = new TextBox { Text = value };
        string shown = value;
        void Done()
        {
            if (box.Text == shown) return;
            var result = commit(box.Text);
            if (result != null) shown = result;
            box.Text = shown;
        }
        box.LostKeyboardFocus += (_, _) => Done();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Done(); box.SelectAll(); } else if (e.Key == Key.Escape) box.Text = shown; };
        return box;
    }

    static string Show(float[] v) => string.Join("  ", v.Select(Fmt.F));

    void Numbers(string label, float[] value, Func<float[], bool> commit, string? tip = null) =>
        Row(label, Box(Show(value), s => Fmt.TryVec(s, value.Length, out var v) && v.All(float.IsFinite) && commit(v) ? Show(v) : null), tip);

    void Property(byte id)
    {
        var p = ParticleProperty.Get(id);
        int at = _emitter;
        if (_file.Get(at, p) is not { } value) value = p.Type switch { ParticleProperty.Kind.Vector => new float[3], ParticleProperty.Kind.Color => new float[4], ParticleProperty.Kind.MinimumPercent => new[] { 100f }, _ => new float[1] };
        switch (p.Type)
        {
            case ParticleProperty.Kind.Bool or ParticleProperty.Kind.NotBool:
                var check = new CheckBox { IsChecked = value[0] != 0, VerticalAlignment = VerticalAlignment.Center };
                check.Click += (_, _) => Edit(p.Label, f => f.Set(at, p, check.IsChecked == true ? 1 : 0), rebuildPanel: true);
                Row(p.Label, check, p.Tip);
                break;
            case ParticleProperty.Kind.Choice:
                var combo = new ComboBox { ItemsSource = p.Options, SelectedIndex = Math.Clamp((int)value[0], 0, p.Options!.Length - 1) };
                combo.SelectionChanged += (_, _) => Edit(p.Label, f => f.Set(at, p, combo.SelectedIndex), rebuildPanel: true);
                Row(p.Label, combo, p.Tip);
                break;
            default:
                Numbers(p.Label, value, v =>
                {
                    if (!Edit(p.Label, f => f.Set(at, p, v))) return false;
                    if (_file.Get(at, p) is { } now) now.CopyTo(v, 0); // shows what was really stored
                    return true;
                }, p.Tip);
                break;
        }
    }

    void ShowProperties()
    {
        _props.Children.Clear();
        int at = _emitter;
        var e = Current;
        _props.Children.Add(new TextBlock { Text = e.Name.Length > 0 ? e.Name : "(no name)", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
        var (parent, role) = _file.ParentOf(at);
        _props.Children.Add(new TextBlock { Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, Text = role switch
        {
            ParticleFile.Role.DuringLife => $"Spawned along the way by each particle of \"{Fx.Emitters[parent].Name}\"",
            ParticleFile.Role.OnDeath => $"Spawned when a particle of \"{Fx.Emitters[parent].Name}\" dies",
            _ => "Runs on its own",
        } + (e.CanPreview ? "" : ". Heat, weather and stencil emitters can be edited but not previewed") });
        Row("Name", Box(e.Name, s => { if (!Edit("Rename emitter", f => f.SetEmitterName(at, s.Trim()))) return null; ShowEmitters(); return s.Trim(); }));

        Section("Texture");
        Row("Texture", Box(e.Texture, s => { s = s.Trim(); return s.Length > 0 && Edit("Texture", f => f.SetTexture(at, s), rebuildPanel: true) ? s : null; }), "File name in Art\\Textures");
        var image = _files.Load(e.Texture);
        if (image == null) _props.Children.Add(new TextBlock { Text = "Not found in the mod or the game.", Foreground = Brushes.Firebrick });
        else _props.Children.Add(FramePicker(at, e, image));
        Property(0x10);
        if (e.BlendMode is 11 or 12) Row("Bump texture", Box(_file.BumpTexture(at), s => Edit("Bump texture", f => f.SetBumpTexture(at, s.Trim())) ? s.Trim() : null));
        Property(0x04);

        Section("Over a particle's life");
        _props.Children.Add(ColorEditor(at));
        AddCurve(at);

        Section("Look");
        Property(0x12);
        Property(0x2E);
        Property(0x48);
        if (e.RandomRotation)
        {
            Numbers("Average angle °", new[] { e.RotationAverage * 360 }, v => Edit("Average angle", f => f.SetTrack(at, 6, new[] { (0f, v[0] / 360), (1f, 0f) }, 0)));
            Property(0x17);
        }
        Property(0x23);
        Property(0x41);
        if (e.HasTail) Property(0x42);
        Property(0x2C);
        Property(0x2D);

        Section("Spawning");
        Property(0x07);
        foreach (byte id in e.UseBursts ? new byte[] { 0x26, 0x25, 0x27 } : new byte[] { 0x2A }) Property(id);
        Property(0x0F);
        Property(0x13);
        Property(0x24);

        Section("Spawn position");
        Group(at, position: true);
        Section("Start speed");
        Group(at, position: false);

        Section("Motion");
        foreach (byte id in new byte[] { 0x08, 0x28, 0x09, 0x0B, 0x0A, 0x35, 0x0C }) Property(id);

        Section("Special");
        foreach (byte id in new byte[] { 0x33, 0x32, 0x46, 0x3B, 0x31, 0x2F }) Property(id);
        if (_file.Get(at, ParticleProperty.Get(0x2F)) is { } ground && ground[0] == 2) Property(0x30);
        Property(0x34);
        if (_file.Get(at, ParticleProperty.Get(0x34)) is { } mesh && mesh[0] != 0) Property(0x3C);
        Property(0x3D);
        if (e.Weather) { Property(0x3E); Property(0x47); }

        Section("Whole effect");
        var leave = new CheckBox { IsChecked = _file.LeaveParticles, VerticalAlignment = VerticalAlignment.Center };
        leave.Click += (_, _) => Edit("Particles outlive the object", f => f.LeaveParticles = leave.IsChecked == true);
        Row("Particles outlive the object", leave, "On: a trail fades out after the projectile hits. Off: it disappears with it");
    }

    void Group(int at, bool position)
    {
        var v = position ? Current.Position : Current.Speed;
        string what = position ? "Spawn position" : "Start speed";
        var shape = new ComboBox { ItemsSource = new[] { "Exact", "Box", "Cube", "Sphere", "Cylinder" }, SelectedIndex = Math.Clamp((int)v.Shape, 0, 4) };
        bool Change(Action<ParticleEffect.RandomVector> set, bool rebuild = false)
        {
            var now = position ? Fx.Emitters[at].Position : Fx.Emitters[at].Speed; // re-read: every edit replaces the emitter
            return Edit(what, f => { set(now); f.SetGroup(at, position, now); }, rebuild);
        }
        shape.SelectionChanged += (_, _) => Change(g => g.Shape = (Shape)shape.SelectedIndex, rebuild: true);
        Row("Random inside", shape, position ? "Where particles appear, in units around the bone" : "Direction and speed in units per second. Forward on a projectile is -Y");
        static float[] A(Vector3 x) => new[] { x.X, x.Y, x.Z };
        static Vector3 V(float[] x) => new(x[0], x[1], x[2]);
        void Edge(string label, bool on, Action<ParticleEffect.RandomVector, bool> set)
        {
            var c = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
            c.Click += (_, _) => Change(g => set(g, c.IsChecked == true));
            Row(label, c);
        }
        switch (v.Shape)
        {
            case Shape.Box:
                Numbers("From X Y Z", A(v.Min), x => Change(g => g.Min = V(x)));
                Numbers("To X Y Z", A(v.Max), x => Change(g => g.Max = V(x)));
                break;
            case Shape.Cube: Numbers("Side length", new[] { v.Side }, x => Change(g => g.Side = x[0])); break;
            case Shape.Sphere:
                Numbers("Radius", new[] { v.SphereRadius }, x => Change(g => g.SphereRadius = x[0]));
                Edge("Only on the surface", v.SphereSurface, (g, on) => g.SphereSurface = on);
                break;
            case Shape.Cylinder:
                Numbers("Radius", new[] { v.CylinderRadius }, x => Change(g => g.CylinderRadius = x[0]));
                Numbers("Height", new[] { v.CylinderHeight }, x => Change(g => g.CylinderHeight = x[0]));
                Edge("Only on the surface", v.CylinderSurface, (g, on) => g.CylinderSurface = on);
                break;
            default: Numbers("X Y Z", A(v.Value), x => Change(g => g.Value = V(x))); break;
        }
    }

    // ---------------------------------------------------------------- texture frame

    UIElement FramePicker(int at, ParticleEffect.Emitter e, DecodedImage image)
    {
        const double size = 256;
        int side = Math.Max(1, (int)Math.Sqrt(e.TextureFrames));
        var canvas = new Canvas { Width = size, Height = size, Background = new SolidColorBrush(Color.FromRgb(0x20, 0x24, 0x2A)), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 4), ToolTip = "Click the picture the particles should use" };
        // additive effects ignore the texture's alpha
        canvas.Children.Add(new Image { Source = ImageUtil.ToBitmap(image, e.BlendMode is not (0 or 1 or 4) && image.HasAlpha, null), Width = size, Height = size, Stretch = Stretch.Fill });
        double cell = size / side;
        foreach (int frame in e.Tracks[5].Keys.Select(k => (int)k.value).Where(k => k >= 0 && k < side * side).Distinct())
        {
            var mark = new Border { Width = cell, Height = cell, BorderBrush = Brushes.Orange, BorderThickness = new Thickness(2) };
            Canvas.SetLeft(mark, frame % side * cell); Canvas.SetTop(mark, frame / side * cell);
            canvas.Children.Add(mark);
        }
        canvas.MouseLeftButtonDown += (_, m) =>
        {
            var p = m.GetPosition(canvas);
            int frame = Math.Clamp((int)(p.Y / cell), 0, side - 1) * side + Math.Clamp((int)(p.X / cell), 0, side - 1);
            Edit($"Texture frame {frame}", f => f.SetTrack(at, 5, new[] { (0f, (float)frame), (1f, (float)frame) }, 2), rebuildPanel: true);
        };
        return canvas;
    }

    // ---------------------------------------------------------------- colour and curves

    static Color ToColor(ParticleEffect.Emitter e, float t)
    {
        byte B(int track) => (byte)(Math.Clamp(e.Tracks[track].At(t), 0, 1) * 255);
        return Color.FromRgb(B(0), B(1), B(2));
    }

    UIElement ColorEditor(int at)
    {
        var strip = new ColorStrip { Margin = new Thickness(0, 2, 0, 6) };
        List<float> Times() => Enumerable.Range(0, 3).SelectMany(t => Fx.Emitters[at].Tracks[t].Keys.Select(k => k.time)).Distinct().OrderBy(t => t).ToList();
        void Refresh() { var e = Fx.Emitters[at]; strip.Show(Times(), t => ToColor(e, t)); }
        void SetColor(ParticleFile f, float time, Color c)
        {
            var e = f.Effect.Emitters[at];
            var times = Times().Append(time).Distinct().OrderBy(t => t).ToList();
            var tracks = Enumerable.Range(0, 3).Select(i => times.Select(t => (t, t == time ? new[] { c.R, c.G, c.B }[i] / 255f : e.Tracks[i].At(t))).ToList()).ToList();
            for (int i = 0; i < 3; i++) f.SetTrack(at, i, tracks[i], e.Tracks[i].Interpolation);
        }
        strip.Picked += time =>
        {
            var before = _file.Snapshot(); bool dirty = _dirty;
            var dialog = new ColorPickerWindow(this, ToColor(Fx.Emitters[at], time), _settings.RecentTeamColors, c => { Edit("Colour", f => SetColor(f, time, c), checkpoint: false); Refresh(); }) { Title = $"Colour at {time * 100:0}% of the particle's life" };
            bool ok = dialog.ShowDialog() == true;
            _file.Restore(before);
            if (ok) Edit("Colour", f => SetColor(f, time, dialog.Result), rebuildPanel: true);
            else { _dirty = dirty; AfterChange(rebuildPanel: true); }
        };
        strip.Removed += time => Edit("Remove colour", f =>
        {
            for (int i = 0; i < 3; i++) { var t = f.Effect.Emitters[at].Tracks[i]; f.SetTrack(at, i, t.Keys.Where(k => k.time != time).ToList(), t.Interpolation); }
        }, rebuildPanel: true);
        Refresh();
        return strip;
    }

    void AddCurve(int at)
    {
        var which = new ComboBox { ItemsSource = new[] { "Red", "Green", "Blue", "Alpha", "Size", "Texture frame", "Turning speed (turns/s)" }, SelectedIndex = _curveTrack, Width = 160 };
        var shape = new ComboBox { ItemsSource = new[] { "Straight", "Smooth", "Steps" }, Width = 90, Margin = new Thickness(6, 0, 0, 0) };
        var curve = new CurveEditor { Margin = new Thickness(0, 6, 0, 4) };
        var values = new WrapPanel();
        bool filling = false;

        ParticleEffect.Track Track() => Fx.Emitters[at].Tracks[_curveTrack];
        void Store(bool first)
        {
            int track = _curveTrack, interpolation = Math.Max(0, shape.SelectedIndex);
            Edit(which.Text + " curve", f => f.SetTrack(at, track, curve.Keys, interpolation), checkpoint: first);
            ShowKey();
        }
        void ShowKey()
        {
            values.Children.Clear();
            var k = curve.Keys[curve.Selected];
            void Add(string label, float value, Action<float> set)
            {
                values.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), Foreground = Brushes.DimGray });
                var box = Box(Fmt.F(value), s => { if (!Fmt.TryF(s, out float v) || !float.IsFinite(v)) return null; set(v); return Fmt.F(v); });
                box.Width = 70; box.Margin = new Thickness(0, 0, 12, 0);
                values.Children.Add(box);
            }
            Add("Time %", k.time * 100, v => curve.SetSelected(v / 100, curve.Keys[curve.Selected].value));
            Add("Value", k.value, v => curve.SetSelected(curve.Keys[curve.Selected].time, v));
        }
        void Load()
        {
            filling = true;
            shape.SelectedIndex = Math.Clamp(Track().Interpolation, 0, 2);
            curve.Show(Track().Keys, Track().Interpolation, unit: _curveTrack < 4);
            ShowKey();
            filling = false;
        }
        which.SelectionChanged += (_, _) => { _curveTrack = which.SelectedIndex; Load(); };
        shape.SelectionChanged += (_, _) => { if (!filling) { Store(true); curve.Show(Track().Keys, Track().Interpolation, _curveTrack < 4); } };
        curve.Changed += Store;
        curve.SelectionChanged += ShowKey;

        var top = new WrapPanel();
        top.Children.Add(which); top.Children.Add(shape);
        _props.Children.Add(top); _props.Children.Add(curve); _props.Children.Add(values);
        Load();
    }

    // ================================================================ automated checks

    /// <summary>set ID VALUE.. | emitter N | add | trail | death | del | undo | redo | curve TRACK | write PATH | nofly | fly SPEED | slow | fit</summary>
    public void RunTest(string command)
    {
        var a = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (a[0])
        {
            case "set": { var p = ParticleProperty.Get(Convert.ToByte(a[1], 16)); Edit(p.Label, f => f.Set(_emitter, p, a.Skip(2).Select(x => float.Parse(x, Fmt.Inv)).ToArray()), true); break; }
            case "emitter": SelectEmitter(int.Parse(a[1])); break;
            case "add": AddEmitter(ParticleFile.Role.Root, -1); break;
            case "trail": AddEmitter(ParticleFile.Role.DuringLife, _emitter); break;
            case "death": AddEmitter(ParticleFile.Role.OnDeath, _emitter); break;
            case "del": DeleteEmitter(); break;
            case "undo": Undo(); break;
            case "redo": Redo(); break;
            case "curve": _curveTrack = int.Parse(a[1]); ShowProperties(); break;
            case "write": Write(a[1]); break;
            case "nofly": _fly.IsChecked = false; ApplyFlight(); break;
            case "fly": _fly.IsChecked = true; _speed.Text = a[1]; ApplyFlight(); break;
            case "slow": _playSpeed.SelectedIndex = 1; _view.Effects.Restart(); break;
            case "fit": _view.Effects.Advance(1); _view.FrameEffects(); break;
        }
    }
}

/// <summary>Lists the projectiles of the mod and the game.</summary>
public sealed class ProjectilePicker : Window
{
    public sealed record Row(ProjectileInfo Info, string Name, string Model, string Kind, string Source);
    public ProjectileInfo? Result { get; private set; }

    static (string key, List<Row> rows)? _cache;

    public ProjectilePicker(Window owner, string? context, Settings settings)
    {
        Owner = owner;
        Title = "Choose a projectile";
        Width = 900; Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var filter = new TextBox { Margin = new Thickness(8), ToolTip = "Filter by name or model" };
        var info = new TextBlock { Text = "Reading the XML files...", Margin = new Thickness(8), Foreground = Brushes.DimGray };
        var usable = new CheckBox { Content = "Only with an effect that can be opened", IsChecked = true, Margin = new Thickness(8, 0, 8, 6) };
        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, Margin = new Thickness(8, 0, 8, 0) };
        foreach (var (h, w) in new[] { ("Name", 300), ("Model", 220), ("Kind", 170), ("Source", 260) })
            grid.Columns.Add(new DataGridTextColumn { Header = h, Binding = new System.Windows.Data.Binding(h), Width = w });
        var ok = new Button { Content = "Open", IsDefault = true, MinWidth = 80 };
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
        buttons.Children.Add(ok); buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 });
        var dock = new DockPanel();
        void Put(UIElement u, Dock d) { DockPanel.SetDock(u, d); dock.Children.Add(u); }
        Put(filter, Dock.Top); Put(usable, Dock.Top); Put(buttons, Dock.Bottom); Put(info, Dock.Bottom);
        dock.Children.Add(grid);
        Content = dock;

        List<Row> all = new();
        void Refresh()
        {
            var words = filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var shown = all.Where(r => (usable.IsChecked != true || r.Kind.Length > 0) && words.All(w => r.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || r.Model.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
            grid.ItemsSource = shown;
            info.Text = $"{shown.Count} of {all.Count} projectiles";
        }
        void Accept() { if (grid.SelectedItem is Row r) { Result = r.Info; DialogResult = true; } }
        filter.TextChanged += (_, _) => Refresh();
        usable.Click += (_, _) => Refresh();
        ok.Click += (_, _) => Accept();
        grid.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: Row }) Accept(); };
        Loaded += async (_, _) =>
        {
            filter.Focus();
            try { all = await Task.Run(() => LoadRows(context, settings)); Refresh(); }
            catch (Exception e) { info.Text = "The XML files could not be read: " + e.Message; }
        };
    }

    public static List<Row> LoadRows(string? context, Settings settings)
    {
        // its own search, because this runs beside the preview
        var files = new TextureResolver();
        files.ConfigureFor(context, settings.GameDataFolders, settings.ParentsOf);
        var key = string.Join("|", files.Layers.Select(l => l.DataFolder));
        if (_cache is { } c && c.key == key) return c.rows;
        var kinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string Kind(string? file)
        {
            if (string.IsNullOrEmpty(file)) return "";
            if (kinds.TryGetValue(file, out var k)) return k;
            try
            {
                k = ProxyFile.Find(files, file) is not { } f ? "" : ParticleEffect.IsParticleFile(f.Data) ? "effect"
                    : AloFile.Load(f.Data).Proxies.Any(p => Kind(p.Name) == "effect") ? "model with effects" : "";
            }
            catch { k = ""; }
            return kinds[file] = k;
        }
        var rows = ProjectileCatalog.Load(files).Select(p =>
        {
            var parts = new[] { Kind(p.Model), p.Hits.Any(h => Kind(h.file) == "effect") ? "hit effects" : "" }.Where(x => x.Length > 0);
            return new Row(p, p.Name, p.Model, string.Join(", ", parts), p.Source);
        }).ToList();
        _cache = (key, rows);
        return rows;
    }
}
