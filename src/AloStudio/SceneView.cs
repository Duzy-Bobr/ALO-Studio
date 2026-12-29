using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AloCore;
using static AloStudio.TransformUtil;
using Matrix4x4 = System.Numerics.Matrix4x4;
using NVec3 = System.Numerics.Vector3;

namespace AloStudio;

public enum GizmoMode { Move, Rotate, Scale }

/// <summary>How a mesh is tinted to show what an edit does with it.</summary>
public enum MeshMark { Added, Removed, Focus, Dimmed }

/// <summary>A bone pointed out by name, with its aim arrow if <paramref name="Aim"/> is set.</summary>
public sealed record BoneMark(int Bone, string Label, bool Aim = false);

/// <summary>Meshes shown on a bone without being part of the model yet.</summary>
public sealed record GhostMeshes(IReadOnlyList<Mesh> Meshes, Matrix4x4 Muzzle, int Bone, float Scale);

/// <summary>
/// 3D view of an ALO model. Two stacked viewports: the model below, and an overlay above it for
/// bones and the gizmo so they are never hidden inside geometry.
/// </summary>
public sealed class SceneView : Grid
{
    readonly Viewport3D _main = new() { ClipToBounds = true };
    readonly Viewport3D _overlay = new() { ClipToBounds = true };
    readonly Canvas _labels = new() { IsHitTestVisible = false };
    readonly PerspectiveCamera _cam = new() { FieldOfView = 50, UpDirection = new Vector3D(0, 0, 1) };
    readonly PerspectiveCamera _cam2 = new() { FieldOfView = 50, UpDirection = new Vector3D(0, 0, 1) };

    readonly ModelVisual3D _meshVisual = new();
    readonly ModelVisual3D _gridVisual = new();
    readonly ModelVisual3D _boneVisual = new();
    readonly ModelVisual3D _gizmoVisual = new();
    readonly ModelVisual3D _axesVisual = new();
    readonly ModelVisual3D _ghostVisual = new();
    readonly ModelVisual3D _ghostAimVisual = new();

    /// <summary>Bones hidden in the view (by <see cref="Bone.Id"/>): their markers and the meshes on them are not drawn.</summary>
    public HashSet<int> HiddenBoneIds { get; } = new();
    bool MarkerHidden(int i) => BoneHidden(i) || (_settings.OnlyHardpointMarkers && _model != null && !IsSelected(i) && !IsAimBone(_model.Bones[i].Name));
    bool BoneHidden(int i) => HiddenBoneIds.Count > 0 && _model != null && i >= 0 && i < _model.Bones.Count && HiddenBoneIds.Contains(_model.Bones[i].Id);

    /// <summary>Hardpoints, fire points and muzzles: bones whose aim (local +X) matters.</summary>
    public static bool IsAimBone(string name) =>
        name.StartsWith("HP_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("FP", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("MUZZLE", StringComparison.OrdinalIgnoreCase) || name.Contains("_FP", StringComparison.OrdinalIgnoreCase);

    public NVec3 CameraPosition => CameraPos;
    readonly ModelVisual3D _lightVisual = new();

    readonly ProxyPreview _proxies = new();
    readonly System.Windows.Threading.DispatcherTimer _proxyTimer = new(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly System.Diagnostics.Stopwatch _proxyClock = new();

    AloModel? _model;
    TextureResolver? _textures;
    Settings _settings = new();
    Selection _selection = Selection.None;
    HashSet<int> _selectedBones = new();
    /// <summary>Selected on its own, in a group, or through the mesh or proxy on it.</summary>
    bool IsSelected(int bone) => _selectedBones.Contains(bone) || (_model != null && bone == _selection.GizmoBone(_model));
    Matrix4x4[] _abs = Array.Empty<Matrix4x4>();
    // animation preview: posed absolute transforms and per-bone visibility (null = bind pose)
    Matrix4x4[]? _pose;
    bool[]? _poseVisible;
    Matrix4x4[] Eff => _pose != null && _pose.Length == _abs.Length ? _pose : _abs;
    public bool IsPosed => _pose != null;

    // picking maps
    readonly Dictionary<GeometryModel3D, (Mesh mesh, int sub)> _meshHits = new();
    readonly Dictionary<GeometryModel3D, int> _boneHits = new();
    readonly Dictionary<GeometryModel3D, (bool rotate, int axis)> _gizmoHits = new();
    readonly Dictionary<SceneObject, Model3DGroup> _objectGroups = new();
    readonly Dictionary<Mesh, List<(GeometryModel3D g, Material baseMat, Material? baseBack)>> _meshModels = new();
    readonly Dictionary<GeometryModel3D, int> _turretHits = new();
    readonly List<(int bone, Model3DGroup group)> _turretGroups = new();
    GeometryModel3D?[] _boneMarkers = Array.Empty<GeometryModel3D?>();
    GeometryModel3D? _linkModel;

    // camera (Z up)
    NVec3 _target;
    float _yaw = -2.2f, _pitch = 0.45f, _dist = 100f;
    float _modelRadius = 50f;

    // interaction
    enum Drag { None, Orbit, Pan, Gizmo, Box }
    Drag _drag;
    Point _mouseDown, _mouseLast;
    bool _moved;
    (bool rotate, int axis) _gizmoPart;
    Matrix4x4 _dragStartWorld;
    NVec3 _dragOrigin, _dragAxis;

    public GizmoMode Mode { get; set; } = GizmoMode.Move;

    public event Action<Selection>? SelectionRequested;
    /// <summary>A bone was clicked with Ctrl: add it to the selection or take it out.</summary>
    public event Action<int>? BoneToggled;
    /// <summary>Bones inside a selection box, and whether they are added to the selection. Views without a listener have no box.</summary>
    public event Action<IReadOnlyList<int>, bool>? BoxSelected;
    /// <summary>The box asked for with <see cref="BoxArmed"/> was drawn.</summary>
    public event Action? BoxDisarmed;
    public event Action? GizmoDragStarted;
    public event Action<Matrix4x4>? GizmoDragged;
    public event Action? GizmoDragEnded;
    public event Action<string>? HoverText;
    /// <summary>The user scaled a mesh with the gizmo; factors are along the mesh's own axes.</summary>
    public event Action<Mesh, NVec3>? MeshScaled;
    public event Action<NVec3>? ScalePreview;

    public SceneView()
    {
        Background = new LinearGradientBrush(Color.FromRgb(0x3A, 0x40, 0x4A), Color.FromRgb(0x16, 0x19, 0x1E), 90);
        Focusable = true;
        _main.Camera = _cam;
        _overlay.Camera = _cam2;

        var lights = new Model3DGroup();
        lights.Children.Add(new AmbientLight(Color.FromRgb(0x50, 0x50, 0x55)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0xE0, 0xDC, 0xD0), new Vector3D(-0.5, 0.6, -0.8)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0x50, 0x58, 0x68), new Vector3D(0.6, -0.4, 0.3)));
        _lightVisual.Content = lights;
        _main.Children.Add(_lightVisual);
        _main.Children.Add(_gridVisual);
        _main.Children.Add(_meshVisual);
        _main.Children.Add(_ghostVisual);
        _main.Children.Add(_proxies.Visual); // after the meshes: see-through
        _proxyTimer.Tick += (_, _) => PlayProxies();
        Unloaded += (_, _) => _proxyTimer.Stop();

        var overlayLights = new Model3DGroup();
        overlayLights.Children.Add(new AmbientLight(Color.FromRgb(0x90, 0x90, 0x90)));
        overlayLights.Children.Add(new DirectionalLight(Color.FromRgb(0x80, 0x80, 0x80), new Vector3D(-0.3, 0.5, -0.8)));
        _overlay.Children.Add(new ModelVisual3D { Content = overlayLights });
        _overlay.Children.Add(_boneVisual);
        _overlay.Children.Add(_axesVisual);
        _overlay.Children.Add(_ghostAimVisual);
        _overlay.Children.Add(_gizmoVisual);

        Children.Add(_main);
        Children.Add(_overlay);
        Children.Add(_labels);
        Children.Add(_box);
        Children.Add(_cross);
        _cross.Turned += Orbit;
        _cross.AxisClicked += LookFrom;
        UpdateCamera();
        SizeChanged += (_, _) => UpdateLabels();
    }

    // ================================================================ public API

    public void SetModel(AloModel? model, TextureResolver? textures, Settings settings, bool frame)
    {
        _model = model;
        _textures = textures;
        _settings = settings;
        _materialCache.Clear();
        _proxies.Clear();
        Rebuild(ChangeKind.Everything);
        if (frame) FrameAll();
    }

    // ---------------------------------------------------------------- marks: what an edit adds, removes and where

    Dictionary<Mesh, MeshMark> _marks = new();
    IReadOnlyList<BoneMark> _boneMarks = Array.Empty<BoneMark>();
    GhostMeshes? _ghost;

    /// <summary>Views that only show something have no gizmo.</summary>
    public bool ShowGizmo { get => _showGizmo; init { _showGizmo = value; _cross.Visibility = value ? Visibility.Visible : Visibility.Collapsed; } }
    readonly bool _showGizmo = true;
    readonly AxisCross _cross = new();

    /// <summary>Tints meshes, names bones and shows meshes that are not in the model yet. Marked meshes are drawn even if their kind is hidden.</summary>
    public void SetMarks(Dictionary<Mesh, MeshMark>? marks, IReadOnlyList<BoneMark>? bones = null, GhostMeshes? ghost = null)
    {
        _marks = marks ?? new();
        _boneMarks = bones ?? Array.Empty<BoneMark>();
        _ghost = ghost;
        if (_model == null) return;
        RebuildMeshes();
        ScaleBoneMarkers();
        UpdateLabels();
    }

    bool IsMarked(Mesh m) => _marks.TryGetValue(m, out var k) && k != MeshMark.Dimmed;

    void RebuildGhost()
    {
        _ghostVisual.Content = null;
        if (_ghost == null) return;
        var root = new Model3DGroup();
        foreach (var mesh in _ghost.Meshes)
            foreach (var s in mesh.SubMeshes.Where(s => s.Vertices.Length > 0 && s.Indices.Length >= 3))
            {
                var mat = Tinted(MaterialFor(mesh, s).front, AddedTint);
                root.Children.Add(new GeometryModel3D(GeometryFor(s), mat) { BackMaterial = mat });
            }
        _ghostVisual.Content = root;
        PlaceGhost();
    }

    void PlaceGhost()
    {
        _ghostAimVisual.Content = null;
        if (_ghost is not { } g || g.Bone < 0 || g.Bone >= Eff.Length || _ghostVisual.Content == null) return;
        var world = Matrix4x4.CreateScale(g.Scale) * Eff[g.Bone];
        _ghostVisual.Content.Transform = NotShownNow(g.Bone) ? Hidden : new MatrixTransform3D(ToMedia(world));
        var muzzle = g.Muzzle * world;
        var o = muzzle.Translation;
        var x = Unit(muzzle.M11, muzzle.M12, muzzle.M13);
        float s = MarkerSize;
        var b = new MeshBuilder();
        b.Cylinder(o, o + x * s * 9.6f, s * 0.15f, 6);
        b.Cone(o + x * s * 9.6f, o + x * s * 12, s * 0.45f, 8);
        _ghostAimVisual.Content = new GeometryModel3D(b.Build(), LitMaterial(Color.FromRgb(255, 170, 40)));
    }

    /// <summary>Fits the view to some of the model's meshes.</summary>
    public void FrameMeshes(IReadOnlyCollection<Mesh> meshes)
    {
        if (meshes.Count == 0 || _model == null) { FrameAll(); return; }
        var min = new NVec3(float.MaxValue); var max = new NVec3(float.MinValue);
        foreach (var m in meshes)
            foreach (var c in Corners(m.BoundsMin, m.BoundsMax)) { var p = NVec3.Transform(c, ObjectMatrix(m)); min = NVec3.Min(min, p); max = NVec3.Max(max, p); }
        _target = (min + max) / 2;
        _dist = Math.Max(_modelRadius * 0.05f, (max - min).Length() * 1.3f);
        UpdateCamera();
    }

    /// <param name="bones">All selected bones if there are several; <paramref name="sel"/> is the one with the gizmo.</param>
    public void SetSelection(Selection sel, IReadOnlyCollection<int>? bones = null)
    {
        _selection = sel;
        _selectedBones = bones is { Count: > 1 } ? new(bones) : new();
        SyncProxies();
        UpdateHighlight();
        RebuildBones();
        RebuildGizmo();
        UpdateLabels();
    }

    public void Rebuild(ChangeKind kind)
    {
        if (_model == null)
        {
            _meshVisual.Content = null; _boneVisual.Content = null; _gizmoVisual.Content = null; _gridVisual.Content = null;
            _labels.Children.Clear();
            _ghostVisual.Content = null; _ghostAimVisual.Content = null;
            SyncProxies();
            return;
        }
        _abs = _model.ComputeAbsoluteTransforms();
        _pose = null; _poseVisible = null; // any edit returns to the bind pose
        if (kind == ChangeKind.Transforms && _boneMarkers.Length == _model.Bones.Count)
        {
            // cheap path used while dragging: only move things
            PlaceGroups();
            ScaleBoneMarkers();
            DrawProxies();
        }
        else
        {
            if (kind is ChangeKind.Everything or ChangeKind.Structure or ChangeKind.Geometry) _geometryCache.Clear();
            RebuildMeshes();
            RebuildGrid();
            RebuildBones();
            SyncProxies();
        }
        RebuildGizmo();
        UpdateLabels();
    }

    public void InvalidateMaterials()
    {
        _materialCache.Clear();
        _proxies.Clear();
        Rebuild(ChangeKind.Properties);
    }

    public void FrameAll()
    {
        if (_model == null) return;
        var min = new NVec3(float.MaxValue); var max = new NVec3(float.MinValue);
        foreach (var o in _model.Meshes.Where(IsMeshShown))
        {
            var t = ObjectMatrix(o);
            foreach (var c in Corners(o.BoundsMin, o.BoundsMax))
            {
                var p = NVec3.Transform(c, t);
                min = NVec3.Min(min, p); max = NVec3.Max(max, p);
            }
        }
        foreach (var m in _abs) { min = NVec3.Min(min, m.Translation); max = NVec3.Max(max, m.Translation); }
        if (min.X > max.X) { min = new NVec3(-10); max = new NVec3(10); }
        _target = (min + max) / 2;
        _modelRadius = Math.Max(1f, (max - min).Length() / 2);
        _dist = _modelRadius * 2.0f;
        UpdateCamera();
        RebuildGrid();
        RebuildBones();
    }

    public void FrameSelection()
    {
        if (_model == null) return;
        int bone = _selection.GizmoBone(_model);
        if (_selection.Object is Mesh mesh)
        {
            var t = ObjectMatrix(mesh);
            var min = new NVec3(float.MaxValue); var max = new NVec3(float.MinValue);
            foreach (var c in Corners(mesh.BoundsMin, mesh.BoundsMax)) { var p = NVec3.Transform(c, t); min = NVec3.Min(min, p); max = NVec3.Max(max, p); }
            _target = (min + max) / 2;
            _dist = Math.Max(_modelRadius * 0.05f, (max - min).Length() * 1.4f);
        }
        else if (_selectedBones.Count > 0)
        {
            var points = _selectedBones.Where(b => b < Eff.Length).Select(b => Eff[b].Translation).ToList();
            var min = points.Aggregate(NVec3.Min); var max = points.Aggregate(NVec3.Max);
            _target = (min + max) / 2;
            _dist = Math.Max(_modelRadius * 0.9f, (max - min).Length() * 1.3f);
        }
        else if (bone >= 0)
        {
            _target = Eff[bone].Translation;
            _dist = _modelRadius * 0.9f;
        }
        else { FrameAll(); return; }
        UpdateCamera();
    }

    public void ViewFrom(string side)
    {
        (_yaw, _pitch) = side switch
        {
            "front" => (-MathF.PI / 2, 0.0f),
            "back" => (MathF.PI / 2, 0.0f),
            "left" => (MathF.PI, 0.0f),
            "right" => (0.0f, 0.0f),
            "top" => (-MathF.PI / 2, MathF.PI / 2),
            "bottom" => (-MathF.PI / 2, -MathF.PI / 2),
            _ => (-2.2f, 0.45f),
        };
        UpdateCamera();
    }

    /// <summary>Looks at the model from the +X, -X, +Y, ... side; from the opposite side when it is already seen from there.</summary>
    void LookFrom(int axis, bool negative)
    {
        var dir = (axis == 0 ? NVec3.UnitX : axis == 1 ? NVec3.UnitY : NVec3.UnitZ) * (negative ? -1 : 1);
        if (NVec3.Dot(dir, CameraAxes().back) > 0.9999f) negative = !negative;
        ViewFrom(axis switch { 0 => negative ? "left" : "right", 1 => negative ? "front" : "back", _ => negative ? "bottom" : "top" });
    }

    void Orbit(Vector d)
    {
        _yaw -= (float)d.X * 0.01f;
        _pitch = Math.Clamp(_pitch + (float)d.Y * 0.01f, -MathF.PI / 2, MathF.PI / 2);
        UpdateCamera();
    }

    // ================================================================ camera

    /// <summary>Right, up and backward direction of the camera. Also exact when looking straight down or up.</summary>
    (NVec3 right, NVec3 up, NVec3 back) CameraAxes()
    {
        var right = new NVec3(-MathF.Sin(_yaw), MathF.Cos(_yaw), 0);
        var back = new NVec3(MathF.Cos(_pitch) * MathF.Cos(_yaw), MathF.Cos(_pitch) * MathF.Sin(_yaw), MathF.Sin(_pitch));
        return (right, NVec3.Cross(back, right), back);
    }

    NVec3 CameraPos => _target + _dist * CameraAxes().back;

    void UpdateCamera()
    {
        var pos = CameraPos;
        var (right, up, back) = CameraAxes();
        _cross.Show(right, up, back);
        foreach (var cam in new[] { _cam, _cam2 })
        {
            cam.Position = P(pos);
            cam.LookDirection = V(back * -_dist);
            cam.UpDirection = V(up);
            cam.NearPlaneDistance = Math.Max(0.001, _dist * 0.002);
            cam.FarPlaneDistance = _dist * 50 + _modelRadius * 20;
        }
        RebuildGizmo();
        ScaleBoneMarkers();
        PlaceGhost();
        UpdateLabels();
        DrawProxies();
    }

    /// <summary>Projects a world point to view pixels. Returns false when behind the camera.</summary>
    public bool Project(NVec3 world, out Point screen)
    {
        screen = default;
        double w = _main.ActualWidth, h = _main.ActualHeight;
        if (w < 1 || h < 1) return false;
        var pos = CameraPos;
        var (xAxis, yAxis, zAxis) = CameraAxes();
        var d = world - pos;
        float xv = NVec3.Dot(d, xAxis), yv = NVec3.Dot(d, yAxis), zv = NVec3.Dot(d, zAxis);
        if (zv > -1e-4f) return false;
        double tanH = Math.Tan(_cam.FieldOfView * Math.PI / 360);
        double aspect = w / h;
        double xn = xv / -zv / tanH, yn = yv / -zv / (tanH / aspect);
        screen = new Point((xn + 1) / 2 * w, (1 - yn) / 2 * h);
        return true;
    }

    double WorldPerPixel(NVec3 at)
    {
        double w = Math.Max(1, _main.ActualWidth);
        double depth = Math.Max(1e-3, (CameraPos - at).Length());
        return 2 * depth * Math.Tan(_cam.FieldOfView * Math.PI / 360) / w;
    }

    // ================================================================ meshes

    readonly Dictionary<string, (Material front, Material? back)> _materialCache = new();
    readonly Dictionary<SubMesh, MeshGeometry3D> _geometryCache = new();

    bool IsShadow(SubMesh s) => s.Shader.Contains("Shadow", StringComparison.OrdinalIgnoreCase);
    bool IsCollision(SubMesh s) => s.Shader.Contains("Collision", StringComparison.OrdinalIgnoreCase);

    bool IsMeshShown(Mesh m) => IsMarked(m) || (!m.Hidden || _settings.ShowHiddenMeshes) && m.SubMeshes.Any(IsSubShown);
    bool IsSubShown(SubMesh s) => (!IsShadow(s) || _settings.ShowShadowMeshes) && (!IsCollision(s) || _settings.ShowCollisionMeshes);

    Matrix4x4 ObjectMatrix(SceneObject o)
    {
        if (o is Mesh m && m.SubMeshes.Any(s => s.IsSkinned)) return Matrix4x4.Identity; // skinned vertices are in model space
        var eff = Eff;
        return o.Bone >= 0 && o.Bone < eff.Length ? eff[o.Bone] : Matrix4x4.Identity;
    }

    Transform3D ObjectTransform(SceneObject o) => new MatrixTransform3D(ToMedia(ObjectMatrix(o)));

    Transform3D GroupTransform(SceneObject o)
    {
        if (BoneHidden(o.Bone)) return Hidden;
        if (_poseVisible != null && o.Bone >= 0 && o.Bone < _poseVisible.Length && !_poseVisible[o.Bone]) return Hidden;
        return ObjectTransform(o);
    }

    void PlaceGroups()
    {
        foreach (var (obj, group) in _objectGroups) group.Transform = GroupTransform(obj);
        foreach (var (bone, group) in _turretGroups) group.Transform = TurretTransform(bone);
        PlaceGhost();
    }

    bool NotShownNow(int bone) => BoneHidden(bone) || (_poseVisible != null && bone < _poseVisible.Length && !_poseVisible[bone]);

    Transform3D TurretTransform(int bone) => NotShownNow(bone) ? Hidden : new MatrixTransform3D(ToMedia(Eff[bone]));

    // ---------------------------------------------------------------- proxy effects

    public ProxyPreview Effects => _proxies;
    /// <summary>1 = real time, 0 = paused.</summary>
    public double EffectSpeed { get; set; } = 1;
    /// <summary>Shows the model as flying: it stays in view while the grid and loose particles stream past.</summary>
    public NVec3 Flight { get => _proxies.Flight; set { _proxies.Flight = value; if (value == default) { _flown = default; _gridVisual.Transform = Transform3D.Identity; } } }
    NVec3 _flown;
    float _gridStep = 1;

    /// <summary>Call after changing the effects or the settings they depend on.</summary>
    public void RefreshEffects() => SyncProxies();

    /// <summary>Fits the view to the particles (and the model, when there is one).</summary>
    public void FrameEffects()
    {
        if (_model == null) return;
        var body = (min: new NVec3(float.MaxValue), max: new NVec3(float.MinValue));
        foreach (var m in _model.Meshes.Where(IsMeshShown))
            foreach (var c in Corners(m.BoundsMin, m.BoundsMax)) { var p = NVec3.Transform(c, ObjectMatrix(m)); body = (NVec3.Min(body.min, p), NVec3.Max(body.max, p)); }
        bool solid = body.min.X <= body.max.X;
        var b = _proxies.Bounds(Eff) ?? (solid ? body : (new NVec3(-10), new NVec3(10)));
        if (solid)
        {
            // trails are far longer than the projectile: show it with the start of its trail
            var room = new NVec3(Math.Max(1, (body.max - body.min).Length()) * 1.5f);
            b = (NVec3.Min(body.min, NVec3.Max(b.min, body.min - room)), NVec3.Max(body.max, NVec3.Min(b.max, body.max + room)));
        }
        _target = (b.min + b.max) / 2;
        _modelRadius = Math.Max(1f, (b.max - b.min).Length() / 2);
        _dist = _modelRadius * 2.4f;
        UpdateCamera();
        RebuildGrid();
    }

    void SyncProxies()
    {
        _proxies.Sync(_model, _textures, _settings, _selection.Kind == SelKind.Proxy ? _selection.Proxy : null);
        if (_proxies.Any && !_proxyTimer.IsEnabled) { _proxyClock.Restart(); _proxyTimer.Start(); }
        else if (!_proxies.Any) _proxyTimer.Stop();
        DrawProxies();
    }

    void PlayProxies()
    {
        double dt = _proxyClock.Elapsed.TotalSeconds;
        _proxyClock.Restart();
        if (!IsVisible) return;
        dt = Math.Min(dt, 0.1) * EffectSpeed;
        _proxies.Advance(dt);
        if (Flight != default)
        {
            _flown -= Flight * (float)dt;
            _flown = new NVec3(_flown.X % _gridStep, _flown.Y % _gridStep, 0);
            _gridVisual.Transform = new TranslateTransform3D(_flown.X, _flown.Y, 0);
        }
        DrawProxies();
    }

    void DrawProxies()
    {
        if (_model != null && _abs.Length == _model.Bones.Count) _proxies.Draw(Eff, NotShownNow, CameraPos, _target, CameraAxes().right);
    }

    /// <summary>For automated checks: how much is playing and what one frame costs.</summary>
    public string ProxyStats()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 30; i++) { _proxies.Advance(0.033); DrawProxies(); }
        return $"{_proxies.EffectCount} proxy effects, {_proxies.ParticleCount} particles, {sw.Elapsed.TotalMilliseconds / 30:0.0} ms per frame";
    }

    /// <summary>Attached turrets: the turret model's root sits exactly on the attachment bone, as in game.</summary>
    void AddTurrets(Model3DGroup root)
    {
        _turretHits.Clear();
        _turretGroups.Clear();
        if (!_settings.ShowTurrets) return;
        foreach (var (bone, turret) in Turrets.Placed(_model!))
        {
            var tm = turret.Source.Model;
            var tabs = tm.ComputeAbsoluteTransforms();
            var group = new Model3DGroup { Transform = TurretTransform(bone) };
            foreach (var mesh in tm.Meshes.Where(IsMeshShown))
            {
                bool skinned = mesh.SubMeshes.Any(s => s.IsSkinned);
                var part = new Model3DGroup();
                if (!skinned && mesh.Bone >= 0 && mesh.Bone < tabs.Length) part.Transform = new MatrixTransform3D(ToMedia(tabs[mesh.Bone]));
                foreach (var s in mesh.SubMeshes.Where(s => IsSubShown(s) && s.Vertices.Length > 0 && s.Indices.Length >= 3))
                {
                    var (front, back) = MaterialFor(mesh, s);
                    var g = new GeometryModel3D(GeometryFor(s), front) { BackMaterial = back };
                    _turretHits[g] = bone;
                    part.Children.Add(g);
                }
                group.Children.Add(part);
            }
            _turretGroups.Add((bone, group));
            root.Children.Add(group);
        }
    }

    /// <summary>Re-applies bone hiding after <see cref="HiddenBoneIds"/> changed.</summary>
    public void RefreshVisibility()
    {
        if (_model == null) return;
        PlaceGroups();
        RebuildBones();
        UpdateLabels();
    }

    void RebuildMeshes()
    {
        _meshHits.Clear();
        _objectGroups.Clear();
        _meshModels.Clear();
        var root = new Model3DGroup();
        // dimmed meshes last: see-through surfaces hide what is drawn after them
        foreach (var mesh in _model!.Meshes.OrderBy(m => _marks.GetValueOrDefault(m) == MeshMark.Dimmed))
        {
            if (!IsMeshShown(mesh)) continue;
            var group = new Model3DGroup { Transform = GroupTransform(mesh) };
            var list = new List<(GeometryModel3D, Material, Material?)>();
            for (int i = 0; i < mesh.SubMeshes.Count; i++)
            {
                var s = mesh.SubMeshes[i];
                if (!(IsSubShown(s) || IsMarked(mesh)) || s.Vertices.Length == 0 || s.Indices.Length < 3) continue;
                var (front, back) = MaterialFor(mesh, s);
                if (_marks.TryGetValue(mesh, out var mark))
                    front = back = mark switch
                    {
                        MeshMark.Added => Tinted(front, AddedTint),
                        MeshMark.Removed => Tinted(front, RemovedTint),
                        MeshMark.Focus => Tinted(front, FocusTint),
                        _ => DimmedMaterial,
                    };
                var g = new GeometryModel3D(_pose != null && s.IsSkinned ? SkinnedGeometry(s, Eff) : GeometryFor(s), front) { BackMaterial = back };
                group.Children.Add(g);
                _meshHits[g] = (mesh, i);
                list.Add((g, front, back));
            }
            _objectGroups[mesh] = group;
            _meshModels[mesh] = list;
            root.Children.Add(group);
        }
        AddTurrets(root);
        _meshVisual.Content = root;
        RebuildGhost();
        UpdateHighlight();
    }

    MeshGeometry3D GeometryFor(SubMesh s)
    {
        if (_geometryCache.TryGetValue(s, out var g)) return g;
        var pos = new Point3DCollection(s.Vertices.Length);
        var nrm = new Vector3DCollection(s.Vertices.Length);
        var uv = new PointCollection(s.Vertices.Length);
        foreach (var v in s.Vertices)
        {
            pos.Add(new Point3D(v.Position.X, v.Position.Y, v.Position.Z));
            nrm.Add(new Vector3D(v.Normal.X, v.Normal.Y, v.Normal.Z));
            uv.Add(new Point(v.UV0.X, v.UV0.Y));
        }
        var idx = new Int32Collection(s.Indices.Length);
        int n = s.Indices.Length / 3 * 3;
        for (int i = 0; i < n; i++) idx.Add(s.Indices[i] < s.Vertices.Length ? s.Indices[i] : 0);
        g = new MeshGeometry3D { Positions = pos, Normals = nrm, TextureCoordinates = uv, TriangleIndices = idx };
        g.Freeze();
        _geometryCache[s] = g;
        return g;
    }

    (Material front, Material? back) MaterialFor(Mesh mesh, SubMesh s)
    {
        var shader = s.Shader.ToLowerInvariant();
        string tex = s.GetParam("BaseTexture")?.Texture ?? s.GetParam("DistortionTexture")?.Texture ?? "";
        bool additive = shader.Contains("additive") || shader.Contains("heat") || shader.Contains("shield");
        bool alpha = shader.Contains("alpha") || additive;
        bool colorize = shader.Contains("colorize");
        bool shadow = IsShadow(s), collision = IsCollision(s);
        string key = $"{tex}|{additive}|{alpha}|{colorize}|{shadow}|{collision}|{mesh.Hidden}";
        if (_materialCache.TryGetValue(key, out var cached)) return cached;

        Material front;
        if (shadow || collision)
        {
            var c = shadow ? Color.FromArgb(90, 40, 220, 220) : Color.FromArgb(90, 60, 90, 255);
            front = new DiffuseMaterial(new SolidColorBrush(c));
        }
        else
        {
            Brush brush;
            var img = _textures?.Load(tex);
            if (img != null)
            {
                Color? team = colorize && ColorConverter.ConvertFromString(_settings.TeamColor) is Color tc ? tc : null;
                var bmp = ImageUtil.ToBitmap(img, alpha && img.HasAlpha, team);
                brush = new ImageBrush(bmp) { ViewportUnits = BrushMappingMode.Absolute, TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 1, 1) };
            }
            else brush = new SolidColorBrush(tex.Length > 0 ? Color.FromRgb(0xB0, 0x60, 0xB0) : Color.FromRgb(0xA8, 0xAC, 0xB2));
            if (mesh.Hidden) brush.Opacity = 0.35;
            brush.Freeze();

            if (additive) front = new EmissiveMaterial(brush);
            else
            {
                var grp = new MaterialGroup();
                grp.Children.Add(new DiffuseMaterial(brush));
                var spec = s.GetParam("Specular")?.Float4;
                if (spec is { } sp && sp.X + sp.Y + sp.Z > 0.05f)
                    grp.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromRgb(60, 60, 60)), Math.Max(4, s.GetParam("Shininess")?.Float ?? 32)));
                var em = s.GetParam("Emissive")?.Float4;
                if (em is { } e && e.X + e.Y + e.Z > 0.05f)
                    grp.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb((byte)(Math.Clamp(e.X, 0, 1) * 120), (byte)(Math.Clamp(e.Y, 0, 1) * 120), (byte)(Math.Clamp(e.Z, 0, 1) * 120)))));
                front = grp;
            }
        }
        front.Freeze();
        var result = (front, (Material?)front);
        _materialCache[key] = result;
        return result;
    }

    static readonly Material HighlightMaterial = Glow(Color.FromArgb(55, 255, 170, 30));
    static readonly Material AddedTint = Glow(Color.FromArgb(55, 40, 255, 90));
    static readonly Material RemovedTint = Glow(Color.FromArgb(120, 255, 40, 40));
    static readonly Material FocusTint = Glow(Color.FromArgb(110, 255, 190, 40));
    static readonly Material DimmedMaterial = Dimmed();

    static Material Glow(Color c)
    {
        var m = new EmissiveMaterial(new SolidColorBrush(c));
        m.Freeze();
        return m;
    }

    static Material Dimmed()
    {
        var m = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(60, 170, 180, 195)));
        m.Freeze();
        return m;
    }

    static Material Tinted(Material material, Material tint)
    {
        var g = new MaterialGroup();
        g.Children.Add(material);
        g.Children.Add(tint);
        g.Freeze();
        return g;
    }

    void UpdateHighlight()
    {
        foreach (var (mesh, list) in _meshModels)
        {
            bool meshSel = _selection.Object == mesh;
            for (int i = 0; i < list.Count; i++)
            {
                var (g, baseMat, baseBack) = list[i];
                int sub = _meshHits.TryGetValue(g, out var h) ? h.sub : -1;
                bool sel = meshSel && (_selection.Kind == SelKind.Mesh || _selection.SubMesh == sub);
                if (sel)
                {
                    var grp = new MaterialGroup();
                    grp.Children.Add(baseMat);
                    grp.Children.Add(HighlightMaterial);
                    g.Material = grp;
                    g.BackMaterial = grp;
                }
                else { g.Material = baseMat; g.BackMaterial = baseBack; }
            }
        }
    }

    // ================================================================ grid

    void RebuildGrid()
    {
        if (!_settings.ShowGrid || _model == null) { _gridVisual.Content = null; return; }
        double step = Math.Pow(10, Math.Floor(Math.Log10(_modelRadius / 2)));
        _gridStep = (float)step;
        int count = (int)Math.Ceiling(_modelRadius * 1.5 / step);
        double ext = count * step, th = step * 0.008;
        var b = new MeshBuilder();
        for (int i = -count; i <= count; i++)
        {
            double x = i * step;
            double t = i == 0 ? th * 3 : th;
            b.Quad(new Point3D(x - t, -ext, 0), new Point3D(x + t, -ext, 0), new Point3D(x + t, ext, 0), new Point3D(x - t, ext, 0));
            b.Quad(new Point3D(-ext, x - t, 0), new Point3D(ext, x - t, 0), new Point3D(ext, x + t, 0), new Point3D(-ext, x + t, 0));
        }
        var mat = new EmissiveMaterial(new SolidColorBrush(Color.FromArgb(45, 200, 210, 230)));
        _gridVisual.Content = new GeometryModel3D(b.Build(), mat) { BackMaterial = mat };
    }

    // ================================================================ bones

    float MarkerSize => (float)Math.Max(_modelRadius * 0.004, _dist * 0.008);

    Color BoneColor(int i)
    {
        if (_selectedBones.Contains(i) || (_selection.Kind == SelKind.Bone && _selection.Bone == i)) return Color.FromRgb(255, 220, 40);
        if (_selection.Kind == SelKind.Proxy && _selection.Proxy?.Bone == i) return Color.FromRgb(255, 220, 40);
        var m = _model!;
        if (m.Proxies.Any(p => p.Bone == i)) return Color.FromRgb(255, 140, 40);
        var name = m.Bones[i].Name;
        if (name.StartsWith("HP_", StringComparison.OrdinalIgnoreCase)) return Color.FromRgb(240, 80, 200);
        if (m.Objects.Any(o => o.Bone == i)) return Color.FromRgb(90, 200, 120);
        return Color.FromRgb(140, 170, 230);
    }

    void RebuildBones()
    {
        _boneHits.Clear();
        if (_model == null || !_settings.ShowBones) { _boneVisual.Content = null; _boneMarkers = Array.Empty<GeometryModel3D?>(); return; }
        var root = new Model3DGroup();
        _boneMarkers = new GeometryModel3D?[_model.Bones.Count];
        var octa = MeshBuilder.Octahedron(1);
        var brushes = new Dictionary<Color, Material>();
        for (int i = 0; i < _model.Bones.Count; i++)
        {
            if (MarkerHidden(i)) continue;
            var c = BoneColor(i);
            if (!brushes.TryGetValue(c, out var mat))
            {
                var g = new MaterialGroup();
                g.Children.Add(new DiffuseMaterial(new SolidColorBrush(c)));
                g.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromArgb(255, (byte)(c.R / 3), (byte)(c.G / 3), (byte)(c.B / 3)))));
                g.Freeze();
                brushes[c] = mat = g;
            }
            var gm = new GeometryModel3D(octa, mat);
            _boneMarkers[i] = gm;
            _boneHits[gm] = i;
            root.Children.Add(gm);
        }
        _linkModel = new GeometryModel3D { Material = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb(110, 150, 170, 210))) };
        _linkModel.BackMaterial = _linkModel.Material;
        root.Children.Add(_linkModel);
        _boneVisual.Content = root;
        ScaleBoneMarkers();
    }

    void ScaleBoneMarkers()
    {
        if (_model == null || _boneMarkers.Length != _model.Bones.Count || _abs.Length != _model.Bones.Count) { RebuildAimAxes(); return; }
        float s = MarkerSize;
        for (int i = 0; i < _boneMarkers.Length; i++)
        {
            if (_boneMarkers[i] is not { } gm) continue;
            float k = IsSelected(i) ? 1.6f : 1f;
            var t = Eff[i].Translation;
            gm.Transform = new MatrixTransform3D(new Matrix3D(s * k, 0, 0, 0, 0, s * k, 0, 0, 0, 0, s * k, 0, t.X, t.Y, t.Z, 1));
        }
        if (_linkModel != null)
        {
            var b = new MeshBuilder();
            for (int i = 0; i < _model.Bones.Count; i++)
            {
                int p = _model.Bones[i].Parent;
                if (p < 0 || p >= _abs.Length || MarkerHidden(i) || MarkerHidden(p)) continue;
                b.Spike(Eff[p].Translation, Eff[i].Translation, s * 0.3f);
            }
            _linkModel.Geometry = b.Build();
        }
        RebuildAimAxes();
    }

    /// <summary>Draws the orientation of hardpoints / fire points: an arrow along local +X (the aim) plus short Y and Z ticks.</summary>
    void RebuildAimAxes()
    {
        if (_model == null || _abs.Length != _model.Bones.Count) { _axesVisual.Content = null; return; }
        int sel = _selection.GizmoBone(_model);
        float s = MarkerSize;
        var aim = new MeshBuilder(); var yb = new MeshBuilder(); var zb = new MeshBuilder();
        int count = 0;
        var eff = Eff;
        for (int i = 0; i < _model.Bones.Count; i++)
        {
            bool show = IsSelected(i) || _boneMarks.Any(b => b.Aim && b.Bone == i) || (_settings.ShowHardpointAxes && _settings.ShowBones && IsAimBone(_model.Bones[i].Name));
            if (!show || BoneHidden(i)) continue;
            var m = i == sel && _drag == Drag.Gizmo ? _dragPreviewWorld : eff[i];
            var o = m.Translation;
            var ax = Unit(m.M11, m.M12, m.M13); var ay = Unit(m.M21, m.M22, m.M23); var az = Unit(m.M31, m.M32, m.M33);
            float len = s * (i == sel ? 12 : 8);
            aim.Cylinder(o, o + ax * len * 0.8f, s * 0.12f, 6);
            aim.Cone(o + ax * len * 0.8f, o + ax * len, s * 0.35f, 8);
            yb.Cylinder(o, o + ay * len * 0.35f, s * 0.08f, 4);
            zb.Cylinder(o, o + az * len * 0.35f, s * 0.08f, 4);
            if (++count > 2000) break;
        }
        if (count == 0) { _axesVisual.Content = null; return; }
        var root = new Model3DGroup();
        root.Children.Add(new GeometryModel3D(aim.Build(), LitMaterial(Color.FromRgb(255, 170, 40))));
        root.Children.Add(new GeometryModel3D(yb.Build(), LitMaterial(Color.FromRgb(80, 210, 80))));
        root.Children.Add(new GeometryModel3D(zb.Build(), LitMaterial(Color.FromRgb(70, 120, 255))));
        _axesVisual.Content = root;
    }

    static NVec3 Unit(float x, float y, float z)
    {
        var v = new NVec3(x, y, z);
        return v.LengthSquared() > 1e-12f ? NVec3.Normalize(v) : v;
    }

    static Material LitMaterial(Color c)
    {
        var g = new MaterialGroup();
        g.Children.Add(new DiffuseMaterial(new SolidColorBrush(c)));
        g.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb((byte)(c.R / 2), (byte)(c.G / 2), (byte)(c.B / 2)))));
        g.Freeze();
        return g;
    }

    // ================================================================ gizmo

    void RebuildGizmo()
    {
        _gizmoHits.Clear();
        if (_model == null) { _gizmoVisual.Content = null; return; }
        int bone = _selection.GizmoBone(_model);
        if (!ShowGizmo || bone < 0 || bone >= _abs.Length || _pose != null || (Mode == GizmoMode.Scale && ScalableMesh == null)) { _gizmoVisual.Content = null; return; }

        var world = _drag == Drag.Gizmo ? _dragPreviewWorld : _abs[bone];
        var o = world.Translation;
        float size = (float)(WorldPerPixel(o) * 115);
        var axes = GizmoAxes(world);
        var root = new Model3DGroup();
        Color[] cols = { Color.FromRgb(235, 70, 70), Color.FromRgb(80, 210, 80), Color.FromRgb(70, 120, 255) };
        for (int a = 0; a < 3; a++)
        {
            var col = _drag == Drag.Gizmo && _gizmoPart.axis == a ? Color.FromRgb(255, 230, 60) : cols[a];
            var mat = new MaterialGroup();
            mat.Children.Add(new DiffuseMaterial(new SolidColorBrush(col)));
            mat.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb((byte)(col.R / 2), (byte)(col.G / 2), (byte)(col.B / 2)))));
            var b = new MeshBuilder();
            if (Mode == GizmoMode.Move)
            {
                b.Cylinder(o, o + axes[a] * size * 0.8f, size * 0.025f, 8);
                b.Cone(o + axes[a] * size * 0.8f, o + axes[a] * size, size * 0.07f, 12);
                // fat invisible-ish pick volume is the shaft itself; widen it a bit
                b.Cylinder(o + axes[a] * size * 0.15f, o + axes[a] * size * 0.8f, size * 0.05f, 6);
            }
            else if (Mode == GizmoMode.Scale)
            {
                float reach = size * 0.9f * (_drag == Drag.Gizmo ? Math.Clamp(Component(_dragScale, a), 0.1f, 3f) : 1);
                b.Cylinder(o, o + axes[a] * reach, size * 0.03f, 8);
                b.Box(o + axes[a] * reach, size * 0.06f);
            }
            else b.Torus(o, axes[a], size * 0.85f, size * 0.03f, 48, 6);
            var gm = new GeometryModel3D(b.Build(), mat) { BackMaterial = mat };
            _gizmoHits[gm] = (Mode == GizmoMode.Rotate, a);
            root.Children.Add(gm);
        }
        if (Mode == GizmoMode.Rotate)
        {
            // outer ring: rotate around the view direction; dragging inside the rings rotates freely (trackball)
            var toCam = NVec3.Normalize(CameraPos - o);
            var vr = new MeshBuilder();
            vr.Torus(o, toCam, size * 1.02f, size * 0.022f, 64, 5);
            var col = _drag == Drag.Gizmo && _gizmoPart.axis == 3 ? Color.FromRgb(255, 230, 60) : Color.FromRgb(225, 225, 230);
            var vm = new DiffuseMaterial(new SolidColorBrush(col));
            var vg = new GeometryModel3D(vr.Build(), vm) { BackMaterial = vm };
            _gizmoHits[vg] = (true, 3);
            root.Children.Add(vg);
            var disc = new MeshBuilder();
            disc.Disc(o, toCam, size * 0.84f, 48);
            var dm = new DiffuseMaterial(new SolidColorBrush(Color.FromArgb((byte)(_drag == Drag.Gizmo && _gizmoPart.axis == 4 ? 60 : 22), 255, 255, 255)));
            root.Children.Add(new GeometryModel3D(disc.Build(), dm) { BackMaterial = dm });
        }
        if (Mode != GizmoMode.Rotate)
        {
            var c = new MeshBuilder();
            c.Box(o, size * 0.07f);
            var cm = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(230, 230, 230)));
            var cg = new GeometryModel3D(c.Build(), cm);
            _gizmoHits[cg] = (false, 3);
            root.Children.Add(cg);
        }
        _gizmoVisual.Content = root;
    }

    NVec3[] GizmoAxes(Matrix4x4 world)
    {
        if (!_settings.LocalAxes && Mode != GizmoMode.Scale) return new[] { NVec3.UnitX, NVec3.UnitY, NVec3.UnitZ };
        NVec3 N(NVec3 v) => v.LengthSquared() > 1e-12f ? NVec3.Normalize(v) : v;
        return new[] { N(new NVec3(world.M11, world.M12, world.M13)), N(new NVec3(world.M21, world.M22, world.M23)), N(new NVec3(world.M31, world.M32, world.M33)) };
    }

    // ================================================================ labels

    void UpdateLabels()
    {
        _labels.Children.Clear();
        if (_model == null || _abs.Length != _model.Bones.Count) return;
        int selBone = _selection.GizmoBone(_model);
        int shown = 0;
        for (int i = 0; i < _model.Bones.Count && shown < 600; i++)
        {
            bool sel = i == selBone;
            var mark = _boneMarks.FirstOrDefault(b => b.Bone == i);
            if (mark == null && MarkerHidden(i)) continue;
            if (!sel && mark == null && !(_settings.ShowBones && _settings.ShowBoneNames)) continue;
            if (!Project(Eff[i].Translation, out var p) || p.X < 0 || p.Y < 0 || p.X > ActualWidth || p.Y > ActualHeight) continue;
            var proxies = _model.Proxies.Where(x => x.Bone == i).Select(x => x.Name).ToList();
            var text = _model.Bones[i].Name + (proxies.Count > 0 ? "  [" + string.Join(", ", proxies) + "]" : "") + (mark != null ? $": {mark.Label}" : "");
            var tb = new TextBlock
            {
                Text = text,
                Foreground = IsSelected(i) ? Brushes.Yellow : mark != null ? Brushes.LightGreen : new SolidColorBrush(Color.FromRgb(220, 225, 235)),
                FontSize = sel ? 13 : 11,
                FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal,
                Background = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)),
                Padding = new Thickness(3, 0, 3, 1),
            };
            Canvas.SetLeft(tb, p.X + 8);
            Canvas.SetTop(tb, p.Y - 8);
            _labels.Children.Add(tb);
            shown++;
        }
    }

    // ================================================================ mouse

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        _mouseDown = _mouseLast = e.GetPosition(this);
        _moved = false;
        if (e.ChangedButton == MouseButton.Left && BoxArmed) _drag = Drag.Box;
        else if (e.ChangedButton == MouseButton.Left && !Keyboard.IsKeyDown(Key.LeftAlt) && TryHitGizmo(_mouseDown, out var part))
        {
            BeginGizmoDrag(part);
        }
        else if (e.ChangedButton == MouseButton.Left && Mode == GizmoMode.Rotate && InsideTrackball(_mouseDown))
        {
            BeginGizmoDrag((true, 4));
        }
        else if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
            _drag = Drag.Pan;
        else if (e.ChangedButton == MouseButton.Left && BoxSelected != null && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            _drag = Drag.Box;
        else if (e.ChangedButton is MouseButton.Left or MouseButton.Right)
            _drag = Drag.Orbit;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        var d = p - _mouseLast;
        if ((p - _mouseDown).Length > 3) _moved = true;
        switch (_drag)
        {
            case Drag.Orbit when _moved:
                Orbit(d);
                break;
            case Drag.Pan when _moved:
            {
                var (x, y, _) = CameraAxes();
                float k = (float)WorldPerPixel(_target);
                _target += (-x * (float)d.X + y * (float)d.Y) * k;
                UpdateCamera();
                break;
            }
            case Drag.Box when _moved:
                DrawBox(new Rect(_mouseDown, p));
                break;
            case Drag.Gizmo:
                ContinueGizmoDrag(p);
                break;
            case Drag.None:
                UpdateHover(p);
                break;
        }
        _mouseLast = p;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        var p = e.GetPosition(this);
        var was = _drag;
        _drag = Drag.None;
        ReleaseMouseCapture();
        if (was == Drag.Box) EndBox(p);
        else if (was == Drag.Gizmo) EndGizmoDrag();
        else if (!_moved && e.ChangedButton == MouseButton.Left) Pick(p);
    }

    // ---------------------------------------------------------------- selection box

    readonly System.Windows.Shapes.Rectangle _box = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        Stroke = Brushes.Gold, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 }, Fill = new SolidColorBrush(Color.FromArgb(36, 255, 220, 40)),
    };
    bool _boxArmed;

    /// <summary>The next left drag draws a selection box instead of turning the view.</summary>
    public bool BoxArmed { get => _boxArmed; set { _boxArmed = value; Cursor = value ? Cursors.Cross : null; } }

    void DrawBox(Rect r)
    {
        _box.Margin = new Thickness(r.X, r.Y, 0, 0);
        _box.Width = r.Width;
        _box.Height = r.Height;
        _box.Visibility = Visibility.Visible;
    }

    void EndBox(Point p)
    {
        _box.Visibility = Visibility.Collapsed;
        bool wasArmed = BoxArmed;
        BoxArmed = false;
        if (_moved) BoxSelected?.Invoke(BonesInside(new Rect(_mouseDown, p)), Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        else Pick(p);
        if (wasArmed) BoxDisarmed?.Invoke();
    }

    /// <summary>The bones whose markers are drawn inside a rectangle of the view.</summary>
    internal List<int> BonesInside(Rect r) => Enumerable.Range(0, _boneMarkers.Length)
        .Where(i => _boneMarkers[i] != null && !NotShownNow(i) && Project(Eff[i].Translation, out var p) && r.Contains(p)).ToList();

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        _dist = Math.Clamp(_dist * (e.Delta > 0 ? 0.85f : 1.18f), _modelRadius * 0.005f, _modelRadius * 60f);
        UpdateCamera();
        e.Handled = true;
    }

    void UpdateHover(Point p)
    {
        if (_model == null) return;
        if (HitOverlay(p) is GeometryModel3D g && _boneHits.TryGetValue(g, out int bone))
        {
            var proxies = string.Join(", ", _model.Proxies.Where(x => x.Bone == bone).Select(x => x.Name));
            HoverText?.Invoke($"Bone {bone}: {_model.Bones[bone].Name}" + (proxies.Length > 0 ? $"   proxies: {proxies}" : ""));
        }
        else if (HitMain(p) is not GeometryModel3D mg) HoverText?.Invoke("");
        else if (_turretHits.TryGetValue(mg, out int tb))
            HoverText?.Invoke($"Turret {Turrets.On(_model, tb)?.FileName} on {_model.Bones[tb].Name}");
        else if (_meshHits.TryGetValue(mg, out var mh))
            HoverText?.Invoke($"Mesh {mh.mesh.Name}  (sub-mesh {mh.sub}: {mh.mesh.SubMeshes[mh.sub].Shader})");
    }

    internal void Pick(Point p)
    {
        if (_model == null) return;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (HitOverlay(p) is GeometryModel3D g && _boneHits.TryGetValue(g, out int bone))
        {
            PickBone(bone, ctrl);
            return;
        }
        var main = HitMain(p);
        if (main != null && _turretHits.TryGetValue(main, out int turretBone))
        {
            PickBone(turretBone, ctrl);
            return;
        }
        if (ctrl && _selectedBones.Count > 0) return; // a Ctrl+click that misses a marker must not drop the group
        if (main is GeometryModel3D mg && _meshHits.TryGetValue(mg, out var mh))
        {
            SelectionRequested?.Invoke(ctrl ? Selection.OfSubMesh(mh.mesh, mh.sub) : Selection.OfObject(mh.mesh));
            return;
        }
        SelectionRequested?.Invoke(Selection.None);
    }

    void PickBone(int bone, bool toggle)
    {
        if (toggle && BoneToggled != null) BoneToggled(bone);
        else SelectionRequested?.Invoke(Selection.OfBone(bone));
    }

    GeometryModel3D? HitOverlay(Point p) => Hit(_overlay, p, g => _boneHits.ContainsKey(g) || _gizmoHits.ContainsKey(g));
    GeometryModel3D? HitMain(Point p) => Hit(_main, p, g => _meshHits.ContainsKey(g) || _turretHits.ContainsKey(g));

    static GeometryModel3D? Hit(Viewport3D vp, Point p, Func<GeometryModel3D, bool> pickable)
    {
        GeometryModel3D? found = null;
        VisualTreeHelper.HitTest(vp, null, r =>
        {
            if (r is RayMeshGeometry3DHitTestResult rm && rm.ModelHit is GeometryModel3D gm && pickable(gm)) { found = gm; return HitTestResultBehavior.Stop; }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(p));
        return found;
    }

    // ================================================================ animation pose

    static readonly Transform3D Hidden = new ScaleTransform3D(0, 0, 0);

    /// <summary>
    /// Shows the model in an animated pose (absolute bone transforms + bone visibility), or the bind pose when null.
    /// Rigid meshes follow their bone; skinned meshes are deformed on the CPU.
    /// </summary>
    public void SetPose(Matrix4x4[]? abs, bool[]? visible)
    {
        if (_model == null) return;
        bool wasPosed = _pose != null;
        _pose = abs;
        _poseVisible = visible;

        PlaceGroups();

        if (abs != null || wasPosed)
        {
            foreach (var (g, (mesh, subIndex)) in _meshHits)
            {
                var sub = mesh.SubMeshes[subIndex];
                if (!sub.IsSkinned) continue;
                g.Geometry = abs == null ? GeometryFor(sub) : SkinnedGeometry(sub, abs);
            }
        }
        ScaleBoneMarkers();
        RebuildGizmo();
        UpdateLabels();
    }

    MeshGeometry3D SkinnedGeometry(SubMesh s, Matrix4x4[] pose)
    {
        var bind = GeometryFor(s);
        var map = s.SkinMap!;
        var skin = new Matrix4x4[map.Count];
        for (int k = 0; k < map.Count; k++)
        {
            int b = map[k];
            if (b < 0 || b >= pose.Length || b >= _abs.Length) { skin[k] = Matrix4x4.Identity; continue; }
            Matrix4x4.Invert(_abs[b], out var inv);
            skin[k] = inv * pose[b];
        }
        var pos = new Point3DCollection(s.Vertices.Length);
        var nrm = new Vector3DCollection(s.Vertices.Length);
        foreach (var v in s.Vertices)
        {
            NVec3 p = NVec3.Zero, n = NVec3.Zero;
            float wsum = v.Weight0 + v.Weight1 + v.Weight2 + v.Weight3;
            if (wsum < 1e-4f)
            {
                var m = v.Bone0 < skin.Length ? skin[v.Bone0] : Matrix4x4.Identity;
                p = NVec3.Transform(v.Position, m);
                n = NVec3.TransformNormal(v.Normal, m);
            }
            else
            {
                void Add(uint bi, float w)
                {
                    if (w <= 0 || bi >= skin.Length) return;
                    p += NVec3.Transform(v.Position, skin[bi]) * w;
                    n += NVec3.TransformNormal(v.Normal, skin[bi]) * w;
                }
                Add(v.Bone0, v.Weight0); Add(v.Bone1, v.Weight1); Add(v.Bone2, v.Weight2); Add(v.Bone3, v.Weight3);
                p /= wsum;
            }
            pos.Add(new Point3D(p.X, p.Y, p.Z));
            nrm.Add(new Vector3D(n.X, n.Y, n.Z));
        }
        var g = new MeshGeometry3D { Positions = pos, Normals = nrm, TextureCoordinates = bind.TextureCoordinates, TriangleIndices = bind.TriangleIndices };
        g.Freeze();
        return g;
    }

    bool InsideTrackball(Point p)
    {
        if (_model == null || _pose != null || _gizmoVisual.Content == null) return false;
        int bone = _selection.GizmoBone(_model);
        if (bone < 0 || !Project(_abs[bone].Translation, out var c)) return false;
        return (p - c).Length < 115 * 0.84;
    }

    bool TryHitGizmo(Point p, out (bool rotate, int axis) part)
    {
        part = default;
        if (HitOverlay(p) is GeometryModel3D g && _gizmoHits.TryGetValue(g, out part)) return true;
        return false;
    }

    // ================================================================ gizmo dragging

    NVec3 _dragScale = NVec3.One;
    bool _scaling; // set for the whole drag, the mode can change by key meanwhile

    /// <summary>The selected mesh when its vertices can be scaled; skinned meshes would no longer fit their bones.</summary>
    Mesh? ScalableMesh => _selection.Object is Mesh m && !m.SubMeshes.Any(s => s.IsSkinned) ? m : null;

    static float Component(NVec3 v, int i) => i == 0 ? v.X : i == 1 ? v.Y : v.Z;

    void ContinueScaleDrag(Point p, bool snap)
    {
        if (ScalableMesh is not { } mesh) return;
        var md = p - _mouseDown;
        double along;
        if (_gizmoPart.axis == 3) along = (md.X - md.Y) / 115;
        else
        {
            float size = (float)(WorldPerPixel(_dragOrigin) * 115 * 0.9);
            if (!Project(_dragOrigin, out var s0) || !Project(_dragOrigin + _dragAxis * size, out var s1)) return;
            var dir = s1 - s0;
            if (dir.Length < 1) return;
            along = (md.X * dir.X + md.Y * dir.Y) / dir.LengthSquared;
        }
        float f = (float)Math.Clamp(1 + along, 0.01, 100);
        if (snap) f = Math.Max(0.1f, MathF.Round(f * 10) / 10);
        _dragScale = _gizmoPart.axis switch { 0 => new NVec3(f, 1, 1), 1 => new NVec3(1, f, 1), 2 => new NVec3(1, 1, f), _ => new NVec3(f) };
        if (_objectGroups.TryGetValue(mesh, out var group)) group.Transform = new MatrixTransform3D(ToMedia(Matrix4x4.CreateScale(_dragScale) * ObjectMatrix(mesh)));
        RebuildGizmo();
        ScalePreview?.Invoke(_dragScale);
    }

    void EndGizmoDrag()
    {
        if (!_scaling) { GizmoDragEnded?.Invoke(); RebuildGizmo(); return; }
        var scale = _dragScale;
        _dragScale = NVec3.One;
        PlaceGroups();
        if (scale != NVec3.One && ScalableMesh is { } mesh) MeshScaled?.Invoke(mesh, scale);
        RebuildGizmo();
    }

    Matrix4x4 _dragPreviewWorld;

    void BeginGizmoDrag((bool rotate, int axis) part)
    {
        int bone = _selection.GizmoBone(_model!);
        if (bone < 0) return;
        _drag = Drag.Gizmo;
        _gizmoPart = part;
        _dragStartWorld = _dragPreviewWorld = _abs[bone];
        _dragOrigin = _dragStartWorld.Translation;
        _dragAxis = part.axis < 3 ? GizmoAxes(_dragStartWorld)[part.axis]
                  : part.rotate && part.axis == 3 ? NVec3.Normalize(CameraPos - _dragOrigin)
                  : NVec3.Zero;
        _dragScale = NVec3.One;
        _scaling = Mode == GizmoMode.Scale;
        if (!_scaling) GizmoDragStarted?.Invoke(); // scaling changes the model only when it ends
    }

    void ContinueGizmoDrag(Point p)
    {
        if (_model == null) return;
        bool snap = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (_scaling) { ContinueScaleDrag(p, snap); return; }
        Matrix4x4 world = _dragStartWorld;
        if (!_gizmoPart.rotate)
        {
            NVec3 delta;
            if (_gizmoPart.axis == 3)
            {
                // free move in the view plane
                var (x, y, _) = CameraAxes();
                var md = p - _mouseDown;
                float k = (float)WorldPerPixel(_dragOrigin);
                delta = (x * (float)md.X - y * (float)md.Y) * k;
                if (snap) delta = new NVec3(MathF.Round(delta.X), MathF.Round(delta.Y), MathF.Round(delta.Z));
            }
            else
            {
                if (!Project(_dragOrigin, out var s0) || !Project(_dragOrigin + _dragAxis, out var s1)) return;
                var dir = s1 - s0;
                double len = dir.Length;
                if (len < 1e-6) return;
                var md = p - _mouseDown;
                float dist = (float)((md.X * dir.X + md.Y * dir.Y) / (len * len));
                if (snap) dist = MathF.Round(dist);
                delta = _dragAxis * dist;
            }
            world.Translation = _dragStartWorld.Translation + delta;
        }
        else if (_gizmoPart.axis == 4)
        {
            // trackball: horizontal drag turns around the view's up axis, vertical drag around its right axis
            var (x, y, _) = CameraAxes();
            var md = p - _mouseDown;
            var axis = y * (float)md.X + x * (float)md.Y;
            float ang = axis.Length() * 0.01f;
            if (ang < 1e-5f) return;
            if (snap) ang = MathF.Round(ang / Rad(15)) * Rad(15);
            world = RotateAbout(_dragStartWorld, _dragOrigin, NVec3.Normalize(axis), ang);
        }
        else
        {
            if (!Project(_dragOrigin, out var c)) return;
            double a0 = Math.Atan2(_mouseDown.Y - c.Y, _mouseDown.X - c.X);
            double a1 = Math.Atan2(p.Y - c.Y, p.X - c.X);
            float ang = (float)(a1 - a0);
            var toCam = NVec3.Normalize(CameraPos - _dragOrigin);
            if (NVec3.Dot(_dragAxis, toCam) > 0) ang = -ang;
            if (snap) ang = MathF.Round(ang / Rad(15)) * Rad(15);
            world = RotateAbout(_dragStartWorld, _dragOrigin, _dragAxis, ang);
        }
        _dragPreviewWorld = world;
        GizmoDragged?.Invoke(world);
    }

    /// <summary>Drives a gizmo drag programmatically (for automated checks): mouse moves by (dx, dy) pixels from the gizmo origin.</summary>
    public void SimulateGizmoDrag(int axis, double dx, double dy)
    {
        if (_model == null) return;
        int bone = _selection.GizmoBone(_model);
        if (bone < 0 || !Project(_abs[bone].Translation, out var o)) return;
        var start = Mode == GizmoMode.Rotate ? new Point(o.X + 80, o.Y) : o;
        _mouseDown = start;
        BeginGizmoDrag((Mode == GizmoMode.Rotate, axis));
        ContinueGizmoDrag(new Point(start.X + dx, start.Y + dy));
        _drag = Drag.None;
        EndGizmoDrag();
    }

    /// <summary>For automated checks: clicks an axis of the cross, e.g. "x" or "-z".</summary>
    public void ClickAxis(string axis) => LookFrom("xyz".IndexOf(axis[^1]), axis[0] == '-');

    static IEnumerable<NVec3> Corners(NVec3 a, NVec3 b)
    {
        for (int i = 0; i < 8; i++) yield return new NVec3((i & 1) != 0 ? b.X : a.X, (i & 2) != 0 ? b.Y : a.Y, (i & 4) != 0 ? b.Z : a.Z);
    }
}

/// <summary>Small helper that accumulates triangles into a MeshGeometry3D.</summary>
public sealed class MeshBuilder
{
    readonly Point3DCollection _p = new();
    readonly Vector3DCollection _n = new();
    readonly Int32Collection _i = new();

    public MeshGeometry3D Build()
    {
        var g = new MeshGeometry3D { Positions = _p, Normals = _n, TriangleIndices = _i };
        g.Freeze();
        return g;
    }

    void Tri(Point3D a, Point3D b, Point3D c)
    {
        var n = Vector3D.CrossProduct(b - a, c - a);
        if (n.LengthSquared > 0) n.Normalize();
        int s = _p.Count;
        _p.Add(a); _p.Add(b); _p.Add(c);
        _n.Add(n); _n.Add(n); _n.Add(n);
        _i.Add(s); _i.Add(s + 1); _i.Add(s + 2);
    }

    public void Quad(Point3D a, Point3D b, Point3D c, Point3D d) { Tri(a, b, c); Tri(a, c, d); }

    public static MeshGeometry3D Octahedron(double r)
    {
        var b = new MeshBuilder();
        var v = new[] { new Point3D(r, 0, 0), new Point3D(-r, 0, 0), new Point3D(0, r, 0), new Point3D(0, -r, 0), new Point3D(0, 0, r), new Point3D(0, 0, -r) };
        int[][] f = { new[] { 0, 2, 4 }, new[] { 2, 1, 4 }, new[] { 1, 3, 4 }, new[] { 3, 0, 4 }, new[] { 2, 0, 5 }, new[] { 1, 2, 5 }, new[] { 3, 1, 5 }, new[] { 0, 3, 5 } };
        foreach (var t in f) b.Tri(v[t[0]], v[t[1]], v[t[2]]);
        return b.Build();
    }

    static (NVec3 u, NVec3 v) Basis(NVec3 dir)
    {
        var u = NVec3.Cross(dir, MathF.Abs(dir.Z) < 0.9f ? NVec3.UnitZ : NVec3.UnitX);
        u = NVec3.Normalize(u);
        return (u, NVec3.Cross(dir, u));
    }

    /// <summary>A thin pyramid from <paramref name="a"/> (wide) to <paramref name="b"/> (point): bone link.</summary>
    public void Spike(NVec3 a, NVec3 b, float width)
    {
        var d = b - a;
        if (d.LengthSquared() < 1e-12f) return;
        var (u, v) = Basis(NVec3.Normalize(d));
        var c = new[] { a + u * width, a + v * width, a - u * width, a - v * width };
        for (int i = 0; i < 4; i++) Tri(TransformUtil.P(c[i]), TransformUtil.P(c[(i + 1) % 4]), TransformUtil.P(b));
    }

    public void Cylinder(NVec3 a, NVec3 b, float r, int seg)
    {
        var d = b - a;
        if (d.LengthSquared() < 1e-12f) return;
        var (u, v) = Basis(NVec3.Normalize(d));
        for (int i = 0; i < seg; i++)
        {
            float t0 = i * MathF.Tau / seg, t1 = (i + 1) * MathF.Tau / seg;
            var o0 = (u * MathF.Cos(t0) + v * MathF.Sin(t0)) * r;
            var o1 = (u * MathF.Cos(t1) + v * MathF.Sin(t1)) * r;
            Quad(TransformUtil.P(a + o0), TransformUtil.P(a + o1), TransformUtil.P(b + o1), TransformUtil.P(b + o0));
        }
    }

    public void Cone(NVec3 a, NVec3 tip, float r, int seg)
    {
        var d = tip - a;
        if (d.LengthSquared() < 1e-12f) return;
        var (u, v) = Basis(NVec3.Normalize(d));
        for (int i = 0; i < seg; i++)
        {
            float t0 = i * MathF.Tau / seg, t1 = (i + 1) * MathF.Tau / seg;
            var p0 = a + (u * MathF.Cos(t0) + v * MathF.Sin(t0)) * r;
            var p1 = a + (u * MathF.Cos(t1) + v * MathF.Sin(t1)) * r;
            Tri(TransformUtil.P(p0), TransformUtil.P(p1), TransformUtil.P(tip));
            Tri(TransformUtil.P(p1), TransformUtil.P(p0), TransformUtil.P(a));
        }
    }

    public void Torus(NVec3 c, NVec3 axis, float R, float r, int seg, int side)
    {
        var (u, v) = Basis(NVec3.Normalize(axis));
        NVec3 At(int i, int j)
        {
            float a = i * MathF.Tau / seg, b = j * MathF.Tau / side;
            var radial = u * MathF.Cos(a) + v * MathF.Sin(a);
            return c + radial * (R + r * MathF.Cos(b)) + NVec3.Normalize(axis) * r * MathF.Sin(b);
        }
        for (int i = 0; i < seg; i++)
            for (int j = 0; j < side; j++)
                Quad(TransformUtil.P(At(i, j)), TransformUtil.P(At(i + 1, j)), TransformUtil.P(At(i + 1, j + 1)), TransformUtil.P(At(i, j + 1)));
    }

    public void Disc(NVec3 c, NVec3 normal, float r, int seg)
    {
        var (u, v) = Basis(NVec3.Normalize(normal));
        for (int i = 0; i < seg; i++)
        {
            float t0 = i * MathF.Tau / seg, t1 = (i + 1) * MathF.Tau / seg;
            Tri(TransformUtil.P(c), TransformUtil.P(c + (u * MathF.Cos(t0) + v * MathF.Sin(t0)) * r), TransformUtil.P(c + (u * MathF.Cos(t1) + v * MathF.Sin(t1)) * r));
        }
    }

    public void Box(NVec3 c, float h)
    {
        Point3D Q(int x, int y, int z) => TransformUtil.P(c + new NVec3(x * h, y * h, z * h));
        Quad(Q(-1, -1, 1), Q(1, -1, 1), Q(1, 1, 1), Q(-1, 1, 1));
        Quad(Q(-1, 1, -1), Q(1, 1, -1), Q(1, -1, -1), Q(-1, -1, -1));
        Quad(Q(-1, -1, -1), Q(1, -1, -1), Q(1, -1, 1), Q(-1, -1, 1));
        Quad(Q(1, 1, -1), Q(-1, 1, -1), Q(-1, 1, 1), Q(1, 1, 1));
        Quad(Q(1, -1, -1), Q(1, 1, -1), Q(1, 1, 1), Q(1, -1, 1));
        Quad(Q(-1, 1, -1), Q(-1, -1, -1), Q(-1, -1, 1), Q(-1, 1, 1));
    }
}
