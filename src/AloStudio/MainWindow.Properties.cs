using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AloCore;

namespace AloStudio;

public partial class MainWindow
{
    bool _worldSpace;

    // ================================================================ row helpers

    void Header(string text, string? sub = null)
    {
        Props.Children.Add(new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        if (sub != null) Props.Children.Add(new TextBlock { Text = sub, Foreground = Brushes.Gray, Margin = new Thickness(0, 0, 0, 4), TextWrapping = TextWrapping.Wrap });
    }

    void Section(string text) => Props.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("SectionHeader") });

    void Row(string label, UIElement editor, string? tip = null)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2), ToolTip = tip };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb(75, 85, 99)), TextTrimming = TextTrimming.CharacterEllipsis };
        g.Children.Add(l);
        Grid.SetColumn(editor, 1);
        g.Children.Add(editor);
        Props.Children.Add(g);
    }

    void Info(string label, string value) => Row(label, new TextBox { Text = value, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent });

    /// <summary>Text editor that commits on Enter or focus loss, only when the value changed.</summary>
    TextBox TextRow(string label, string value, Func<string, bool> commit, string? tip = null)
    {
        var box = new TextBox { Text = value, Tag = value };
        void Commit()
        {
            if (box.Text == (string)box.Tag) return;
            if (commit(box.Text)) box.Tag = box.Text;
            else box.Text = (string)box.Tag;
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            else if (e.Key == Key.Escape) { box.Text = (string)box.Tag; e.Handled = true; }
        };
        box.LostKeyboardFocus += (_, _) => Commit();
        Row(label, box, tip);
        return box;
    }

    void VecRow(string label, Vector3 v, Action<Vector3> commit, string? tip = null)
        => TextRow(label, $"{Fmt.F(v.X)}  {Fmt.F(v.Y)}  {Fmt.F(v.Z)}", s =>
        {
            if (!Fmt.TryVec(s, 3, out var f)) { Status("Enter three numbers, e.g. 0 12.5 -3"); return false; }
            commit(new Vector3(f[0], f[1], f[2]));
            return true;
        }, tip ?? "x  y  z, then press Enter to apply");

    void Vec4Row(string label, Vector4 v, Action<Vector4> commit)
        => TextRow(label, $"{Fmt.F(v.X)}  {Fmt.F(v.Y)}  {Fmt.F(v.Z)}  {Fmt.F(v.W)}", s =>
        {
            if (!Fmt.TryVec(s, 4, out var f)) { Status("Enter four numbers"); return false; }
            commit(new Vector4(f[0], f[1], f[2], f[3]));
            return true;
        });

    void FloatRow(string label, float v, Action<float> commit)
        => TextRow(label, Fmt.F(v), s =>
        {
            if (!Fmt.TryF(s, out var f)) { Status("Enter a number"); return false; }
            commit(f);
            return true;
        });

    void CheckRow(string label, bool value, Action<bool> commit, string? tip = null)
    {
        var box = new CheckBox { IsChecked = value, VerticalAlignment = VerticalAlignment.Center };
        box.Click += (_, _) => commit(box.IsChecked == true);
        Row(label, box, tip);
    }

    void ComboRow(string label, IEnumerable<string> options, string value, Action<string> commit, bool editable = false)
    {
        var box = new ComboBox { ItemsSource = options.ToList(), IsEditable = editable, Text = editable ? value : null };
        if (!editable) box.SelectedItem = value;
        bool ready = false;
        box.SelectionChanged += (_, _) => { if (ready && box.SelectedItem is string s && s != value) commit(s); };
        if (editable)
            box.LostKeyboardFocus += (_, _) => { if (ready && box.Text != value && !string.IsNullOrWhiteSpace(box.Text) && !(box.SelectedItem is string si && si == box.Text)) commit(box.Text.Trim()); };
        box.Loaded += (_, _) => ready = true;
        Row(label, box);
    }

    void Buttons(params (string text, Action action, string? tip)[] buttons)
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var (text, action, tip) in buttons)
        {
            var b = new Button { Content = text, ToolTip = tip };
            b.Click += (_, _) => action();
            wrap.Children.Add(b);
        }
        Props.Children.Add(wrap);
    }

    void LinkList(string title, IEnumerable<(string text, Selection sel)> links)
    {
        var items = links.ToList();
        if (items.Count == 0) return;
        Section(title);
        foreach (var (text, sel) in items.Take(60))
        {
            var t = new TextBlock { Margin = new Thickness(6, 1, 0, 1) };
            var h = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(text));
            h.Click += (_, _) => Select(sel, false);
            t.Inlines.Add(h);
            Props.Children.Add(t);
        }
        if (items.Count > 60) Props.Children.Add(new TextBlock { Text = $"... {items.Count - 60} more", Foreground = Brushes.Gray });
    }

    // ================================================================ panels

    void ShowProperties()
    {
        Props.Children.Clear();
        var m = Model;
        if (m == null)
        {
            Header("No model open");
            Props.Children.Add(new TextBlock { Text = "Open an .ALO (Ctrl+O), drop one on the window, open one straight out of the game's MEG archives (File menu), or start a new model (Ctrl+N).", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray });
            Buttons(("Open...", () => Open_Click(this, new RoutedEventArgs()), null), ("New model", () => New_Click(this, new RoutedEventArgs()), null), ("Open from MEG...", () => OpenMeg_Click(this, new RoutedEventArgs()), null));
            return;
        }
        switch (_sel.Kind)
        {
            case SelKind.Bone when ManySelected: GroupPanel(m, SelectedBones); break;
            case SelKind.Bone when _sel.Bone < m.Bones.Count: BonePanel(m, _sel.Bone); break;
            case SelKind.Mesh: MeshPanel(m, (Mesh)_sel.Object!); break;
            case SelKind.SubMesh: SubMeshPanel(m, (Mesh)_sel.Object!, _sel.SubMesh); break;
            case SelKind.Light: LightPanel(m, (Light)_sel.Object!); break;
            case SelKind.Proxy: ProxyPanel(m, _sel.Proxy!); break;
            default: ModelPanel(m); break;
        }
    }

    void ModelPanel(AloModel m)
    {
        Header(_doc!.Path != null ? Path.GetFileName(_doc.Path) : _suggestedName ?? "New model", _doc.Path);
        Info("Bones", m.Bones.Count.ToString());
        Info("Meshes", $"{m.Meshes.Count()}  ({m.Meshes.Sum(x => x.SubMeshes.Count)} sub-meshes)");
        Info("Vertices", m.Meshes.Sum(x => x.VertexCount).ToString("N0"));
        Info("Triangles", m.Meshes.Sum(x => x.TriangleCount).ToString("N0"));
        Info("Lights", m.Lights.Count().ToString());
        Info("Proxies", m.Proxies.Count.ToString());
        if (m.Dazzles.Count > 0) Info("Dazzles", m.Dazzles.Count.ToString());
        Info("Collidable", string.Join(", ", m.Meshes.Where(x => x.Collidable).Select(x => x.Name).DefaultIfEmpty("none")));

        var textures = m.Meshes.SelectMany(x => x.SubMeshes).SelectMany(s => s.Params)
            .Where(p => p.Type == ShaderParamType.Texture && p.Texture.Length > 0).Select(p => p.Texture).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (textures.Count > 0)
        {
            Section("Textures");
            foreach (var t in textures)
            {
                var source = _textures.SourceOf(t);
                Props.Children.Add(new TextBlock { Text = (source != null ? "✓ " : "✗ ") + t, Foreground = source != null ? Brushes.DarkGreen : Brushes.Firebrick, Margin = new Thickness(6, 0, 0, 0),
                    ToolTip = source != null ? "From " + source : "Not found in the mod, its parent mods or the game" });
            }
            if (textures.Any(t => _textures.Load(t) == null))
            {
                var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("Textures from a parent mod? Tools > Parent Mods"));
                link.Click += (_, _) => ParentMods_Click(this, new RoutedEventArgs());
                Props.Children.Add(new TextBlock(link) { Margin = new Thickness(6, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
            }
        }

        if (_anims.Count > 0)
        {
            Section($"Animations ({_anims.Count})");
            Props.Children.Add(new TextBlock { Text = "Kept in sync with new bones, renames, re-sorting, deletes and Scale Model; rewritten next to the model when you save.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 4) });
            for (int i = 0; i < _anims.Count; i++)
            {
                var la = _anims[i];
                int idx = i + 1;
                var t = new TextBlock { Margin = new Thickness(6, 1, 0, 1) };
                var h = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(la.Name));
                h.Click += (_, _) => AnimCombo.SelectedIndex = idx;
                t.Inlines.Add(h);
                t.Inlines.Add(new System.Windows.Documents.Run($"   {la.Original.FrameCount} frames @ {Fmt.F(la.Original.Fps)} fps, {la.Original.Tracks.Count} tracks" + (la.FilePath == null ? ", from MEG" : "") + (la.UnmatchedTracks > 0 ? $", {la.UnmatchedTracks} for unknown bones" : "")) { Foreground = Brushes.DimGray });
                Props.Children.Add(t);
            }
        }

        var issues = m.LoadWarnings.Concat(Editing.Validate(m)).ToList();
        Section(issues.Count == 0 ? "No problems found" : $"Problems ({issues.Count})");
        foreach (var i in issues.Take(30))
            Props.Children.Add(new TextBlock { Text = "• " + i, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkRed, Margin = new Thickness(6, 0, 0, 2) });

        Section("Hardpoint & proxy bones");
        var hp = Enumerable.Range(0, m.Bones.Count).Where(i => m.Bones[i].Name.StartsWith("HP_", StringComparison.OrdinalIgnoreCase)).ToList();
        Info("HP_ bones", hp.Count.ToString());
        Buttons(("Scale model...", () => ScaleModel_Click(this, new RoutedEventArgs()), null),
                ("Validate", () => Validate_Click(this, new RoutedEventArgs()), null),
                ("Export OBJ...", () => ExportAllObj_Click(this, new RoutedEventArgs()), null));
    }

    void BonePanel(AloModel m, int i)
    {
        var b = m.Bones[i];
        Header("◆ " + b.Name, $"Bone {i}" + (b.Parent >= 0 && b.Parent < m.Bones.Count ? $", child of {m.Bones[b.Parent].Name}" : ", root"));

        TextRow("Name", b.Name, s => { s = s.Trim(); if (s.Length == 0) return false; RenameSelection(s); return true; });
        ComboRow("Parent", BoneChoices(m, exclude: i, allowNone: true), b.Parent >= 0 ? BoneLabel(m, b.Parent) : "(none)", s =>
        {
            int p = ParseBoneLabel(s);
            Edit($"Reparent {b.Name}", ChangeKind.Structure, mm => Editing.Reparent(mm, mm.Bones.IndexOf(b), p, keepWorld: true));
        });
        CheckRow("Visible", b.Visible, v => Edit($"{(v ? "Show" : "Hide")} {b.Name}", ChangeKind.Properties, _ => b.Visible = v));
        ComboRow("Billboard", Enum.GetNames<BillboardMode>(), b.Billboard.ToString(), s =>
            Edit($"Billboard {b.Name}", ChangeKind.Properties, _ => b.Billboard = Enum.Parse<BillboardMode>(s)));

        Section("Transform");
        var space = new WrapPanel();
        var local = new RadioButton { Content = "Relative to parent", IsChecked = !_worldSpace, Margin = new Thickness(0, 0, 12, 0), GroupName = "space" };
        var world = new RadioButton { Content = "World", IsChecked = _worldSpace, GroupName = "space" };
        local.Checked += (_, _) => { _worldSpace = false; ShowProperties(); };
        world.Checked += (_, _) => { _worldSpace = true; ShowProperties(); };
        space.Children.Add(local); space.Children.Add(world);
        Props.Children.Add(space);

        var mat = _worldSpace ? m.AbsoluteTransform(i) : b.Relative;
        TransformUtil.Decompose(mat, out var t, out var r, out var sc);

        void Apply(string what, Matrix4x4 newMat)
        {
            Edit(what, ChangeKind.Transforms, mm =>
            {
                int bi = mm.Bones.IndexOf(b);
                var keep = _settings.KeepChildrenInPlace ? mm.Children(bi).ToDictionary(c => c, c => mm.AbsoluteTransform(c)) : null;
                if (_worldSpace) Editing.SetWorldTransform(mm, bi, newMat); else b.Relative = newMat;
                if (keep != null) foreach (var (c, w) in keep) Editing.SetWorldTransform(mm, c, w);
            });
            ShowProperties();
        }
        VecRow("Position", t, v => Apply($"Move {b.Name}", TransformUtil.Compose(v, r, sc)));
        VecRow("Rotation °", r, v => Apply($"Rotate {b.Name}", TransformUtil.Compose(t, v, sc)), "Euler angles in degrees, applied X then Y then Z");
        VecRow("Scale", sc, v => Apply($"Scale {b.Name}", TransformUtil.Compose(t, r, v)));
        if (!_worldSpace) { var wt = m.AbsoluteTransform(i).Translation; Info("World position", $"{Fmt.F(wt.X)}  {Fmt.F(wt.Y)}  {Fmt.F(wt.Z)}"); }
        Buttons(("Reset", () => Apply($"Reset {b.Name}", Matrix4x4.Identity), "Put the bone exactly on its parent"),
                ("Zero rotation", () => Apply($"Zero rotation of {b.Name}", TransformUtil.Compose(t, Vector3.Zero, sc)), null),
                ("Copy", () => Clipboard.SetText($"{Fmt.F(t.X)} {Fmt.F(t.Y)} {Fmt.F(t.Z)}"), "Copy the position shown above"));

        AimSection(m, i, b);

        if (Turrets.On(m, i) is { } turret)
        {
            Section("Turret");
            Info("File", turret.FileName);
            Info("Copied from", turret.Source.Path ?? turret.Source.FileName + " (MEG)");
            Buttons(("Turrets...", () => Turrets_Click(this, new RoutedEventArgs()), "Ctrl+T"),
                    ("Remove turret", () => Edit($"Remove turret from {b.Name}", ChangeKind.Structure, mm => Turrets.Remove(mm, mm.Bones.IndexOf(b))), "Files on disk are kept"));
        }

        int animCount = AnimationsUsing(i);
        if (animCount > 0) {
            Info("Animated", $"by {animCount} of {_anims.Count} animations");
            Props.Children.Add(new TextBlock { Text = "Moving, rotating or scaling this bone carries over into its animation tracks when you save.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 4) });
        }
        LinkList("Child bones", m.Children(i).Select(c => ("◆ " + m.Bones[c].Name, Selection.OfBone(c))));
        LinkList("Attached meshes & lights", m.Objects.Where(o => o.Bone == i).Select(o => ((o is Mesh ? "▣ " : "☀ ") + o.Name, Selection.OfObject(o))));
        LinkList("Proxies", m.Proxies.Where(p => p.Bone == i).Select(p => ("✦ " + p.Name, Selection.OfProxy(p))));
        var skinned = m.Meshes.Where(x => x.SubMeshes.Any(s => s.SkinMap?.Contains(i) == true)).ToList();
        LinkList("Skins this bone deforms", skinned.Select(x => ("▣ " + x.Name, Selection.OfObject(x))));

        Section("Actions");
        Buttons(("Add child bone", () => AddBone_Click(this, new RoutedEventArgs()), "Ctrl+B"),
                ("Add proxy", () => AddProxy_Click(this, new RoutedEventArgs()), "Ctrl+P"),
                ("Duplicate", () => Duplicate_Click(this, new RoutedEventArgs()), "Copies the bone with its children, meshes, proxies and turrets (Ctrl+D)"),
                ("Turrets...", () => Turrets_Click(this, new RoutedEventArgs()), "Put a turret model on this bone (Ctrl+T)"),
                ("Delete", () => Delete_Click(this, new RoutedEventArgs()), "Del"),
                ("Frame", () => _view.FrameSelection(), "F"));
    }

    /// <summary>
    /// World aim of a bone's local +X axis (the direction EaW hardpoints and fire points face) as yaw / pitch / roll,
    /// with quick ways to point it.
    /// </summary>
    void AimSection(AloModel m, int i, Bone b)
    {
        bool aimBone = SceneView.IsAimBone(b.Name);
        Section(aimBone ? "Aim (hardpoint / fire direction)" : "Aim (local +X)");
        if (aimBone)
            Props.Children.Add(new TextBlock { Text = "EaW hardpoint and fire bones face along their local +X axis (the orange arrow in the view). In Rotate mode (E), drag an axis ring, the outer view ring, or anywhere inside the gizmo.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 4) });

        var world = m.AbsoluteTransform(i);
        var (yaw, pitch, roll) = AimAngles(world);
        void SetAim(string what, float y, float p, float r)
        {
            Edit(what, ChangeKind.Transforms, mm =>
            {
                int bi = mm.Bones.IndexOf(b);
                var w = mm.AbsoluteTransform(bi);
                TransformUtil.Decompose(w, out var pos, out _, out var sc);
                var keep = _settings.KeepChildrenInPlace ? mm.Children(bi).ToDictionary(c => c, c => mm.AbsoluteTransform(c)) : null;
                var rot = Matrix4x4.CreateRotationX(TransformUtil.Rad(r)) * Matrix4x4.CreateRotationY(TransformUtil.Rad(-p)) * Matrix4x4.CreateRotationZ(TransformUtil.Rad(y));
                var nw = Matrix4x4.CreateScale(sc) * rot;
                nw.Translation = pos;
                Editing.SetWorldTransform(mm, bi, nw);
                if (keep != null) foreach (var (c, cw) in keep) Editing.SetWorldTransform(mm, c, cw);
            });
            ShowProperties();
        }
        void AimAlong(string what, Vector3 dir)
        {
            if (dir.LengthSquared() < 1e-10f) return;
            dir = Vector3.Normalize(dir);
            SetAim(what, TransformUtil.Deg(MathF.Atan2(dir.Y, dir.X)), TransformUtil.Deg(MathF.Asin(Math.Clamp(dir.Z, -1f, 1f))), roll);
        }

        VecRow("Yaw Pitch Roll °", new Vector3(yaw, pitch, roll), v => SetAim($"Aim {b.Name}", v.X, v.Y, v.Z),
            "World angles: yaw turns around Z (0 = +X), pitch tilts up/down, roll spins around the aim axis");
        var dir = HardpointXml.AimDirection(world);
        Info("Aim vector", $"{Fmt.F(MathF.Round(dir.X, 3))}  {Fmt.F(MathF.Round(dir.Y, 3))}  {Fmt.F(MathF.Round(dir.Z, 3))}");
        Buttons(("Aim outward", () =>
                {
                    var abs = m.ComputeAbsoluteTransforms();
                    var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
                    foreach (var a in abs) { min = Vector3.Min(min, a.Translation); max = Vector3.Max(max, a.Translation); }
                    AimAlong($"Aim {b.Name} outward", world.Translation - (min + max) / 2);
                }, "Point away from the model's center"),
                ("Aim at camera", () => AimAlong($"Aim {b.Name} at camera", _view.CameraPosition - world.Translation), "Point towards where you are looking from"),
                ("Aim along view", () => AimAlong($"Aim {b.Name} along view", world.Translation - _view.CameraPosition), "Point the way the camera looks"),
                ("Level", () => SetAim($"Level {b.Name}", yaw, 0, 0), "Zero pitch and roll, keep the heading"));
    }

    static (float yaw, float pitch, float roll) AimAngles(Matrix4x4 world)
    {
        static Vector3 U(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : v;
        var x = U(new Vector3(world.M11, world.M12, world.M13));
        var y = U(new Vector3(world.M21, world.M22, world.M23));
        float yaw = MathF.Atan2(x.Y, x.X), pitch = MathF.Asin(Math.Clamp(x.Z, -1f, 1f));
        var basis = Matrix4x4.CreateRotationY(-pitch) * Matrix4x4.CreateRotationZ(yaw);
        var by = new Vector3(basis.M21, basis.M22, basis.M23);
        var bz = new Vector3(basis.M31, basis.M32, basis.M33);
        float roll = MathF.Atan2(Vector3.Dot(y, bz), Vector3.Dot(y, by));
        static float R(float d) => MathF.Round(d, 3);
        return (R(TransformUtil.Deg(yaw)), R(TransformUtil.Deg(pitch)), R(TransformUtil.Deg(roll)));
    }

    void ProxyPanel(AloModel m, Proxy p)
    {
        Header("✦ " + p.Name, "Proxy: spawns the named object or particle effect at its bone");
        TextRow("Name", p.Name, s => { s = s.Trim(); if (s.Length == 0) return false; RenameSelection(s); return true; });
        ComboRow("Bone", BoneChoices(m), p.Bone >= 0 && p.Bone < m.Bones.Count ? BoneLabel(m, p.Bone) : "", s =>
            Edit($"Move proxy {p.Name}", ChangeKind.Structure, _ => p.Bone = ParseBoneLabel(s)));
        CheckRow("Hidden", p.Hidden, v => Edit($"{(v ? "Hide" : "Show")} proxy {p.Name}", ChangeKind.Properties, _ => p.Hidden = v));
        CheckRow("Alt: stay hidden", p.AltDecreaseStayHidden, v => Edit($"Alt flag of {p.Name}", ChangeKind.Properties, _ => p.AltDecreaseStayHidden = v), "Stays hidden when the alt (damage) level decreases");
        Section("Effect");
        Row("File", new TextBox { Text = ProxyFile.Describe(_textures, p.Name), IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, TextWrapping = TextWrapping.Wrap });
        if (ProxyFile.Find(_textures, p.Name) is { } fx && ParticleEffect.IsParticleFile(fx.Data)) Buttons(("Edit effect...", () => OpenParticles().OpenNamed(p.Name), "Opens the particle editor. Every object that uses this effect changes with it"));
        if (!_settings.ShowProxies) Info("Preview", "off (View > Show Proxy Effects)");
        Section("Actions");
        Buttons(("Select bone", () => { if (p.Bone >= 0 && p.Bone < m.Bones.Count) Select(Selection.OfBone(p.Bone), false); }, null),
                ("Duplicate", () => Duplicate_Click(this, new RoutedEventArgs()), null),
                ("Delete", () => Delete_Click(this, new RoutedEventArgs()), null));
    }

    void MeshPanel(AloModel m, Mesh mesh)
    {
        bool skinned = mesh.SubMeshes.Any(s => s.IsSkinned);
        Header("▣ " + mesh.Name, $"Mesh {m.Objects.IndexOf(mesh)}" + (skinned ? ", skinned" : ""));
        TextRow("Name", mesh.Name, s => { s = s.Trim(); if (s.Length == 0) return false; RenameSelection(s); return true; }, "Renames the bone too when it has the same name");
        ComboRow("Attached to", BoneChoices(m, allowNone: true), mesh.Bone >= 0 && mesh.Bone < m.Bones.Count ? BoneLabel(m, mesh.Bone) : "(none)", s =>
        {
            int nb = ParseBoneLabel(s);
            Edit($"Attach {mesh.Name} to {(nb >= 0 ? m.Bones[nb].Name : "nothing")}", ChangeKind.Structure, mm =>
            {
                if (!skinned && mesh.Bone >= 0 && nb >= 0)
                {
                    // keep the mesh where it is: bake old-bone -> new-bone into the vertices
                    Matrix4x4.Invert(mm.AbsoluteTransform(nb), out var inv);
                    Editing.TransformGeometry(mesh, mm.AbsoluteTransform(mesh.Bone) * inv);
                }
                mesh.Bone = nb;
            });
        });
        CheckRow("Hidden", mesh.Hidden, v => Edit($"{(v ? "Hide" : "Show")} {mesh.Name}", ChangeKind.Properties, _ => mesh.Hidden = v), "Hidden meshes are usually damage or alternate states");
        CheckRow("Collidable", mesh.Collidable, v => Edit($"Collidable {mesh.Name}", ChangeKind.Properties, _ =>
        {
            mesh.Collidable = v;
            if (v) foreach (var s in mesh.SubMeshes) if (s.CollisionTree == null) s.GeometryDirty = true;
        }), "Collidable meshes get a collision tree, rebuilt on save");

        Section("Geometry");
        Info("Sub-meshes", mesh.SubMeshes.Count.ToString());
        Info("Vertices", mesh.VertexCount.ToString("N0"));
        Info("Triangles", mesh.TriangleCount.ToString("N0"));
        Info("Bounds min", $"{Fmt.F(mesh.BoundsMin.X)}  {Fmt.F(mesh.BoundsMin.Y)}  {Fmt.F(mesh.BoundsMin.Z)}");
        Info("Bounds max", $"{Fmt.F(mesh.BoundsMax.X)}  {Fmt.F(mesh.BoundsMax.Y)}  {Fmt.F(mesh.BoundsMax.Z)}");
        LinkList("Sub-meshes", mesh.SubMeshes.Select((s, i) => ($"• {i}: {s.Shader}  {Path.GetFileName(s.GetParam("BaseTexture")?.Texture ?? "")}", Selection.OfSubMesh(mesh, i))));

        Section("Edit geometry");
        Props.Children.Add(new TextBlock { Text = "Move the mesh in the viewport with the gizmo (it moves the bone). These change the vertices themselves:", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray });
        Buttons(("Transform vertices...", () => TransformMeshDialog(mesh), "Translate / rotate / scale the vertices inside the bone"),
                ("Pivot to center", () => Edit($"Center pivot of {mesh.Name}", ChangeKind.Geometry, mm => CenterPivot(mm, mesh)), "Moves the bone to the middle of the mesh without moving the mesh"),
                ("Flip faces", () => Edit($"Flip faces of {mesh.Name}", ChangeKind.Geometry, _ => Editing.FlipNormals(mesh)), "Reverse triangle winding and normals"));
        Section("Actions");
        Buttons(("Duplicate", () => Duplicate_Click(this, new RoutedEventArgs()), "Copies the mesh onto a new bone (Ctrl+D)"),
                ("Delete", () => Delete_Click(this, new RoutedEventArgs()), "Deletes the mesh (and its bone if nothing else uses it)"),
                ("Export OBJ...", () => ExportObj(new[] { mesh }, mesh.Name), null),
                ("Select bone", () => { if (mesh.Bone >= 0) Select(Selection.OfBone(mesh.Bone), false); }, null),
                ("Frame", () => _view.FrameSelection(), "F"));
    }

    static void CenterPivot(AloModel m, Mesh mesh)
    {
        if (mesh.SubMeshes.Any(s => s.IsSkinned) || mesh.Bone < 0) throw new InvalidOperationException("Only rigid meshes attached to a bone can be re-pivoted.");
        mesh.RecalculateBounds();
        var c = (mesh.BoundsMin + mesh.BoundsMax) / 2;
        var bone = m.Bones[mesh.Bone];
        var shared = m.Objects.Count(o => o.Bone == mesh.Bone) > 1 || m.Proxies.Any(p => p.Bone == mesh.Bone) || m.Children(mesh.Bone).Any();
        if (shared) throw new InvalidOperationException("The mesh's bone also carries other things (child bones, proxies or meshes). Duplicate the mesh first or move it to its own bone.");
        Editing.TransformGeometry(mesh, Matrix4x4.CreateTranslation(-c));
        bone.Relative = Matrix4x4.CreateTranslation(c) * bone.Relative;
    }

    void TransformMeshDialog(Mesh mesh)
    {
        var r = FormDialog.Show(this, $"Transform vertices of {mesh.Name}",
            new FormDialog.Vector("t", "Translate", 0, 0, 0),
            new FormDialog.Vector("r", "Rotate (degrees)", 0, 0, 0),
            new FormDialog.Vector("s", "Scale", 1, 1, 1),
            new FormDialog.Note("Applied in the mesh's own space (scale, then rotate, then translate). Collision trees are rebuilt on save."));
        if (r == null) return;
        var m = TransformUtil.Compose((Vector3)r["t"]!, (Vector3)r["r"]!, (Vector3)r["s"]!);
        if (m.IsIdentity) return;
        Edit($"Transform {mesh.Name}", ChangeKind.Geometry, _ => Editing.TransformGeometry(mesh, m));
    }

    void SubMeshPanel(AloModel m, Mesh mesh, int index)
    {
        if (index < 0 || index >= mesh.SubMeshes.Count) { MeshPanel(m, mesh); return; }
        var s = mesh.SubMeshes[index];
        Header($"• {mesh.Name} [{index}]", "Sub-mesh: one material and its triangles");

        var shaders = ShaderLibrary.All.Select(x => x.Name).ToList();
        if (!shaders.Contains(s.Shader, StringComparer.OrdinalIgnoreCase)) shaders.Insert(0, s.Shader);
        ComboRow("Shader", shaders, s.Shader, v => Edit($"Shader {v} on {mesh.Name}", ChangeKind.Properties, _ => SwitchShader(s, v)), editable: true);
        TextRow("Vertex format", s.VertexFormat, v => { Edit("Vertex format", ChangeKind.Properties, _ => s.VertexFormat = v.Trim()); return true; }, "Must match the shader, e.g. alD3dVertNU2 or alD3dVertNU2U3U3 for bump maps");
        var info = ShaderLibrary.Find(s.Shader);
        if (info?.IsSkinned == true && !s.IsSkinned)
            Props.Children.Add(new TextBlock { Text = "⚠ This is a skinned (RSkin) shader but the sub-mesh has no skin data.", Foreground = Brushes.DarkRed, TextWrapping = TextWrapping.Wrap });

        Section("Material parameters");
        foreach (var p in s.Params)
        {
            switch (p.Type)
            {
                case ShaderParamType.Texture:
                {
                    var source = p.Texture.Length == 0 ? "" : _textures.SourceOf(p.Texture);
                    bool found = source != null;
                    var box = TextRow(p.Name, p.Texture, v => { Edit($"{p.Name} = {v}", ChangeKind.Properties, _ => p.Texture = v.Trim()); _view.InvalidateMaterials(); return true; },
                        source is { Length: > 0 } ? "Texture file name, found in " + source
                        : found ? "Texture file name"
                        : "Texture not found in the mod, its parent mods or the game (Tools > Parent Mods)");
                    if (!found) box.Foreground = Brushes.Firebrick;
                    break;
                }
                case ShaderParamType.Float: FloatRow(p.Name, p.Float, v => Edit($"{p.Name} = {Fmt.F(v)}", ChangeKind.Properties, _ => p.Float = v)); break;
                case ShaderParamType.Int: FloatRow(p.Name, p.Int, v => Edit($"{p.Name} = {(int)v}", ChangeKind.Properties, _ => p.Int = (int)v)); break;
                case ShaderParamType.Float3: VecRow(p.Name, p.Float3, v => Edit($"{p.Name}", ChangeKind.Properties, _ => p.Float3 = v)); break;
                case ShaderParamType.Float4: Vec4Row(p.Name, p.Float4, v => Edit($"{p.Name}", ChangeKind.Properties, _ => p.Float4 = v)); break;
            }
        }
        if (s.Params.Count == 0) Props.Children.Add(new TextBlock { Text = "No parameters.", Foreground = Brushes.Gray });

        Section("Geometry");
        Info("Vertices", s.Vertices.Length.ToString("N0"));
        Info("Triangles", s.TriangleCount.ToString("N0"));
        Info("Collision tree", s.CollisionTree != null ? (s.GeometryDirty ? "rebuilt on save" : "yes") : mesh.Collidable && s.GeometryDirty ? "built on save" : "no");
        if (s.IsSkinned)
            LinkList($"Skinned to {s.SkinMap!.Count} bone(s)", s.SkinMap.Select((b, k) => ($"{k}: {(b >= 0 && b < m.Bones.Count ? m.Bones[b].Name : "?")}", b >= 0 && b < m.Bones.Count ? Selection.OfBone(b) : Selection.None)));

        Section("Actions");
        Buttons(("Reset parameters", () => Edit($"Reset parameters of {mesh.Name}", ChangeKind.Properties, _ => ShaderLibrary.ApplyShader(s, s.Shader)), "Rebuild the parameter list for this shader, keeping matching values"),
                ("Recompute tangents", () => Edit("Recompute tangents", ChangeKind.Geometry, _ => Editing.ComputeTangents(s)), null),
                ("Flip faces", () => Edit("Flip faces", ChangeKind.Geometry, _ => { for (int i = 0; i < s.Vertices.Length; i++) s.Vertices[i].Normal = -s.Vertices[i].Normal; Editing.FlipWinding(s); }), null),
                ("Delete sub-mesh", () => Delete_Click(this, new RoutedEventArgs()), null),
                ("Select mesh", () => Select(Selection.OfObject(mesh), false), null));
    }

    /// <summary>Switches the shader and fills an empty normal map with the one that belongs to the base texture.</summary>
    void SwitchShader(SubMesh s, string shader)
    {
        ShaderLibrary.ApplyShader(s, shader);
        if (s.GetParam("NormalTexture") is { Texture: "" } normal && s.GetParam("BaseTexture") is { Texture.Length: > 0 } b)
            normal.Texture = ObjIO.NormalMapFor(b.Texture, t => _textures.SourceOf(t) != null) ?? "";
    }

    void LightPanel(AloModel m, Light l)
    {
        Header("☀ " + l.Name, "Light");
        TextRow("Name", l.Name, s => { s = s.Trim(); if (s.Length == 0) return false; RenameSelection(s); return true; });
        ComboRow("Attached to", BoneChoices(m, allowNone: true), l.Bone >= 0 && l.Bone < m.Bones.Count ? BoneLabel(m, l.Bone) : "(none)", s =>
            Edit($"Attach {l.Name}", ChangeKind.Structure, _ => l.Bone = ParseBoneLabel(s)));
        ComboRow("Type", Enum.GetNames<LightKind>(), l.Kind.ToString(), s => Edit("Light type", ChangeKind.Properties, _ => l.Kind = Enum.Parse<LightKind>(s)));
        VecRow("Color (RGB)", l.Color, v => Edit("Light color", ChangeKind.Properties, _ => l.Color = v), "0..1 per channel");
        FloatRow("Intensity", l.Intensity, v => Edit("Light intensity", ChangeKind.Properties, _ => l.Intensity = v));
        FloatRow("Far atten. start", l.FarAttenuationStart, v => Edit("Light attenuation", ChangeKind.Properties, _ => l.FarAttenuationStart = v));
        FloatRow("Far atten. end", l.FarAttenuationEnd, v => Edit("Light attenuation", ChangeKind.Properties, _ => l.FarAttenuationEnd = v));
        FloatRow("Hotspot size", l.HotspotSize, v => Edit("Light hotspot", ChangeKind.Properties, _ => l.HotspotSize = v));
        FloatRow("Falloff size", l.FalloffSize, v => Edit("Light falloff", ChangeKind.Properties, _ => l.FalloffSize = v));
        Buttons(("Delete", () => Delete_Click(this, new RoutedEventArgs()), null), ("Frame", () => _view.FrameSelection(), null));
    }
}
