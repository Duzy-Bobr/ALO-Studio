using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using AloCore;
using Microsoft.Win32;

namespace AloStudio;

public partial class MainWindow
{
    int SelectedBoneOrRoot => Model == null ? -1 : _sel.GizmoBone(Model) is var b && b >= 0 ? b : (Model.Bones.Count > 0 ? 0 : -1);

    string[] BoneChoices(AloModel m, int exclude = -1, bool allowNone = false)
    {
        var list = new List<string>();
        if (allowNone) list.Add("(none)");
        for (int i = 0; i < m.Bones.Count; i++)
            if (exclude < 0 || (i != exclude && !m.IsAncestor(exclude, i))) list.Add(BoneLabel(m, i));
        return list.ToArray();
    }

    static string BoneLabel(AloModel m, int i) => $"{i}: {m.Bones[i].Name}";
    static int ParseBoneLabel(string? s) => s != null && s.IndexOf(':') is var c && c > 0 && int.TryParse(s[..c], out var i) ? i : -1;

    // ================================================================ edit menu

    void Rename_Click(object s, RoutedEventArgs e)
    {
        var m = Model;
        if (m == null) return;
        if (ManySelected) { Status("Select a single bone to rename it."); return; }
        string? current = _sel.Kind switch
        {
            SelKind.Bone => m.Bones[_sel.Bone].Name,
            SelKind.Mesh or SelKind.Light or SelKind.SubMesh => _sel.Object!.Name,
            SelKind.Proxy => _sel.Proxy!.Name,
            _ => null,
        };
        if (current == null) return;
        var name = FormDialog.Ask(this, "Rename", "New name:", current)?.Trim();
        if (string.IsNullOrEmpty(name) || name == current) return;
        RenameSelection(name);
    }

    void RenameSelection(string name)
    {
        var m = Model!;
        switch (_sel.Kind)
        {
            case SelKind.Bone:
            {
                int other = m.FindBone(name);
                if (other >= 0 && other != _sel.Bone) { MessageBox.Show(this, $"A bone named {name} already exists.", "Rename"); return; }
                int b = _sel.Bone;
                // keep a mesh's bone and the mesh in sync when they share a name, as exporters do
                Edit($"Rename bone to {name}", ChangeKind.Structure, mm => mm.Bones[b].Name = name);
                break;
            }
            case SelKind.Mesh or SelKind.Light or SelKind.SubMesh:
            {
                var o = _sel.Object!;
                Edit($"Rename {o.Name} to {name}", ChangeKind.Structure, mm =>
                {
                    if (o.Bone >= 0 && string.Equals(mm.Bones[o.Bone].Name, o.Name, StringComparison.OrdinalIgnoreCase) && mm.FindBone(name) < 0)
                        mm.Bones[o.Bone].Name = name;
                    o.Name = name;
                });
                break;
            }
            case SelKind.Proxy:
            {
                var p = _sel.Proxy!;
                Edit($"Rename proxy to {name}", ChangeKind.Structure, _ => p.Name = name);
                break;
            }
        }
    }

    void Duplicate_Click(object s, RoutedEventArgs e)
    {
        var m = Model;
        if (m == null) return;
        switch (_sel.Kind)
        {
            case SelKind.Bone when ManySelected: DuplicateGroup(m); break;
            case SelKind.Bone:
            {
                int b = _sel.Bone, copy = -1;
                if (Edit($"Duplicate {m.Bones[b].Name}", ChangeKind.Structure, mm => copy = Editing.DuplicateBone(mm, b, withChildren: true, withAttachments: true)))
                    Select(Selection.OfBone(copy), false);
                break;
            }
            case SelKind.Mesh or SelKind.SubMesh:
            {
                var mesh = (Mesh)_sel.Object!;
                Mesh? copy = null;
                if (Edit($"Duplicate {mesh.Name}", ChangeKind.Structure, mm => copy = Editing.DuplicateMesh(mm, mesh)))
                    Select(Selection.OfObject(copy!), false);
                break;
            }
            case SelKind.Proxy:
            {
                var p = _sel.Proxy!;
                Proxy? copy = null;
                if (Edit($"Duplicate proxy {p.Name}", ChangeKind.Structure, mm => { copy = p.Clone(); mm.Proxies.Add(copy); }))
                    Select(Selection.OfProxy(copy!), false);
                break;
            }
        }
    }

    void Delete_Click(object s, RoutedEventArgs e)
    {
        var m = Model;
        if (m == null) return;
        switch (_sel.Kind)
        {
            case SelKind.Bone when ManySelected: DeleteGroup(m); break;
            case SelKind.Bone:
            {
                int b = _sel.Bone;
                var bone = m.Bones[b];
                int objs = m.Objects.Count(o => o.Bone == b), proxies = m.Proxies.Count(p => p.Bone == b), kids = m.Children(b).Count(), anims = AnimationsUsing(b);
                if (objs + proxies + kids + anims > 0 && MessageBox.Show(this,
                        $"Delete bone {bone.Name}?\n\n{kids} child bone(s) and {objs} mesh(es)/light(s) move to its parent and keep their position.\n{proxies} proxy(ies) on it are deleted." +
                        (anims > 0 ? $"\n{anims} animation(s) move this bone; its tracks are removed from them when you save." : ""),
                        "Delete bone", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                var parentRef = bone.Parent >= 0 ? m.Bones[bone.Parent] : null;
                if (Edit($"Delete bone {bone.Name}", ChangeKind.Structure, mm => Editing.DeleteBone(mm, b)))
                {
                    int pi = parentRef != null ? Model!.Bones.IndexOf(parentRef) : -1;
                    Select(pi >= 0 ? Selection.OfBone(pi) : Selection.None, false);
                }
                break;
            }
            case SelKind.Mesh or SelKind.Light:
            {
                var o = _sel.Object!;
                if (Edit($"Delete {o.Name}", ChangeKind.Structure, mm => Editing.DeleteObject(mm, o, deleteBoneIfUnused: true)))
                    Select(Selection.None, false);
                break;
            }
            case SelKind.SubMesh:
            {
                var mesh = (Mesh)_sel.Object!;
                int i = _sel.SubMesh;
                if (mesh.SubMeshes.Count == 1)
                {
                    if (MessageBox.Show(this, $"This is the only sub-mesh of {mesh.Name}. Delete the whole mesh?", "Delete", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                    if (Edit($"Delete {mesh.Name}", ChangeKind.Structure, mm => Editing.DeleteObject(mm, mesh, true))) Select(Selection.None, false);
                    return;
                }
                if (Edit($"Delete sub-mesh {i} of {mesh.Name}", ChangeKind.Structure, _ => { mesh.SubMeshes.RemoveAt(i); mesh.RecalculateBounds(); }))
                    Select(Selection.OfObject(mesh), false);
                break;
            }
            case SelKind.Proxy:
            {
                var p = _sel.Proxy!;
                int bone = p.Bone;
                if (Edit($"Delete proxy {p.Name}", ChangeKind.Structure, mm => mm.Proxies.Remove(p)))
                    Select(bone >= 0 && bone < Model!.Bones.Count ? Selection.OfBone(bone) : Selection.None, false);
                break;
            }
        }
    }

    int _findIndex;
    string _lastFind = "";

    void Find_Click(object s, RoutedEventArgs e)
    {
        var m = Model;
        if (m == null) return;
        var q = FormDialog.Ask(this, "Find", "Name contains:", _lastFind);
        if (string.IsNullOrWhiteSpace(q)) return;
        if (q != _lastFind) _findIndex = 0;
        _lastFind = q;
        var hits = new List<Selection>();
        for (int i = 0; i < m.Bones.Count; i++) if (m.Bones[i].Name.Contains(q, StringComparison.OrdinalIgnoreCase)) hits.Add(Selection.OfBone(i));
        foreach (var o in m.Objects) if (o.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) hits.Add(Selection.OfObject(o));
        foreach (var p in m.Proxies) if (p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) hits.Add(Selection.OfProxy(p));
        if (hits.Count == 0) { Status($"Nothing named like \"{q}\"."); return; }
        var hit = hits[_findIndex++ % hits.Count];
        Select(hit, false);
        _view.FrameSelection();
        Status($"Match {(_findIndex - 1) % hits.Count + 1} of {hits.Count} for \"{q}\" (Ctrl+F again for the next).");
    }

    // ================================================================ create menu

    void AddBone_Click(object s, RoutedEventArgs e) => AddBone("BONE");

    void AddHardpoint_Click(object s, RoutedEventArgs e) => AddBone("HP_");

    void AddBone(string prefix)
    {
        var m = Model;
        if (m == null) { New_Click(this, new RoutedEventArgs()); m = Model; if (m == null) return; }
        int parent = SelectedBoneOrRoot;
        var r = FormDialog.Show(this, "New bone",
            new FormDialog.Text("name", "Name", Editing.UniqueBoneName(m, prefix == "HP_" ? "HP_NEW" : "BONE")),
            new FormDialog.Choice("parent", "Parent", BoneChoices(m, allowNone: m.Bones.Count == 0), parent >= 0 ? BoneLabel(m, parent) : "(none)"),
            new FormDialog.Vector("pos", "Offset from parent", 0, 0, 0));
        if (r == null) return;
        int p = ParseBoneLabel((string?)r["parent"]);
        var pos = (Vector3)r["pos"]!;
        int idx = -1;
        if (Edit($"Add bone {r["name"]}", ChangeKind.Structure, mm => idx = Editing.AddBone(mm, p, ((string)r["name"]!).Trim(), Matrix4x4.CreateTranslation(pos))))
            Select(Selection.OfBone(idx), false);
    }

    void AddProxy_Click(object s, RoutedEventArgs e)
    {
        var m = Model;
        if (m == null) return;
        int bone = SelectedBoneOrRoot;
        if (bone < 0) return;
        var r = FormDialog.Show(this, "New proxy",
            new FormDialog.Note("Proxies attach a particle effect or other object to a bone. Use the effect's name, e.g. P_SMOKE_SMALL_THIN2."),
            new FormDialog.Text("name", "Proxy name", "P_"),
            new FormDialog.Choice("bone", "Bone", BoneChoices(m), BoneLabel(m, bone)),
            new FormDialog.Check("hidden", "Hidden (shown by damage/alt states)", false));
        if (r == null) return;
        Proxy? p = null;
        if (Edit($"Add proxy {r["name"]}", ChangeKind.Structure, mm =>
            {
                p = Editing.AddProxy(mm, ParseBoneLabel((string?)r["bone"]), ((string)r["name"]!).Trim());
                p.Hidden = (bool)r["hidden"]!;
            }))
            Select(Selection.OfProxy(p!), false);
    }

    void AddLight_Click(object s, RoutedEventArgs e)
    {
        var m = Model;
        if (m == null) return;
        int bone = SelectedBoneOrRoot;
        var name = FormDialog.Ask(this, "New light", "Light name:", "LIGHT");
        if (string.IsNullOrWhiteSpace(name)) return;
        var light = new Light { Name = Editing.UniqueObjectName(m, name.Trim()), Bone = bone, Intensity = 1, FarAttenuationStart = 10, FarAttenuationEnd = 50 };
        if (Edit($"Add light {light.Name}", ChangeKind.Structure, mm => mm.Objects.Add(light))) Select(Selection.OfObject(light), false);
    }

    string[] ShaderNames => ShaderLibrary.All.Where(x => !x.IsSkinned).Select(x => x.Name).ToArray();

    void AddPrimitive(string kind)
    {
        var m = Model;
        if (m == null) { New_Click(this, new RoutedEventArgs()); m = Model; if (m == null) return; }
        int parent = SelectedBoneOrRoot;
        var fields = new List<FormDialog.Field> { new FormDialog.Text("name", "Name", Editing.UniqueObjectName(m, kind.ToUpperInvariant())) };
        switch (kind)
        {
            case "Box": fields.Add(new FormDialog.Vector("size", "Size (x y z)", 10, 10, 10)); break;
            case "Plane": fields.Add(new FormDialog.Number("w", "Width (x)", 10)); fields.Add(new FormDialog.Number("l", "Length (y)", 10)); break;
            case "Cylinder": fields.Add(new FormDialog.Number("r", "Radius", 5)); fields.Add(new FormDialog.Number("h", "Height (z)", 10)); break;
            case "Sphere": fields.Add(new FormDialog.Number("r", "Radius", 5)); break;
        }
        fields.Add(new FormDialog.Choice("shader", "Shader", ShaderNames, "MeshGloss.fx"));
        fields.Add(new FormDialog.Text("tex", "Base texture", ""));
        fields.Add(new FormDialog.Choice("parent", "Parent bone", BoneChoices(m), BoneLabel(m, parent)));
        fields.Add(new FormDialog.Vector("pos", "Offset from parent", 0, 0, 0));
        fields.Add(new FormDialog.Check("coll", "Collidable", false));
        var r = FormDialog.Show(this, $"New {kind.ToLowerInvariant()} mesh", fields.ToArray());
        if (r == null) return;
        string name = ((string)r["name"]!).Trim(), shader = (string)r["shader"]!;
        Mesh mesh = kind switch
        {
            "Box" => Editing.CreateBox(name, (Vector3)r["size"]!, shader),
            "Plane" => Editing.CreatePlane(name, (float)r["w"]!, (float)r["l"]!, shader),
            "Cylinder" => Editing.CreateCylinder(name, (float)r["r"]!, (float)r["h"]!, 24, shader),
            _ => Editing.CreateSphere(name, (float)r["r"]!, 12, 24, shader),
        };
        mesh.Collidable = (bool)r["coll"]!;
        var tex = ((string)r["tex"]!).Trim();
        if (tex.Length > 0) foreach (var sm in mesh.SubMeshes) if (sm.GetParam("BaseTexture") is { } bt) bt.Texture = tex;
        AddMeshToModel(mesh, ParseBoneLabel((string?)r["parent"]), Matrix4x4.CreateTranslation((Vector3)r["pos"]!), $"Add {kind.ToLowerInvariant()} {name}");
    }

    void AddMeshToModel(Mesh mesh, int parent, Matrix4x4 boneTransform, string what)
    {
        if (Edit(what, ChangeKind.Structure, mm => Editing.AddMesh(mm, mesh, parent, boneTransform)))
        {
            Select(Selection.OfObject(mesh), false);
            _view.FrameSelection();
        }
    }

    void AddBox_Click(object s, RoutedEventArgs e) => AddPrimitive("Box");
    void AddPlane_Click(object s, RoutedEventArgs e) => AddPrimitive("Plane");
    void AddCylinder_Click(object s, RoutedEventArgs e) => AddPrimitive("Cylinder");
    void AddSphere_Click(object s, RoutedEventArgs e) => AddPrimitive("Sphere");

    void ImportObj_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Wavefront OBJ (*.obj)|*.obj" };
        if (dlg.ShowDialog(this) == true) ImportObj(dlg.FileName);
    }

    void ImportObj(string path)
    {
        var m = Model;
        if (m == null) { New_Click(this, new RoutedEventArgs()); m = Model; if (m == null) return; }
        try
        {
            var scene = ObjIO.Read(path);
            int parent = SelectedBoneOrRoot;
            const string same = "(shader above)";
            bool several = scene.Parts.Count > 1, manyMaterials = scene.Materials.Count > 1;
            var fields = new List<FormDialog.Field>
            {
                new FormDialog.Text("name", several ? "Mesh name (if joined)" : "Mesh name", Editing.UniqueObjectName(m, scene.Name.ToUpperInvariant())),
                new FormDialog.Check("yup", "File is Y-up (Blender/Maya export)", _settings.ObjYUp),
                new FormDialog.Number("scale", "Scale", 1),
            };
            if (several) fields.Add(new FormDialog.Check("split", $"Import the {scene.Parts.Count} objects as separate meshes", true));
            fields.Add(new FormDialog.Check("center", "Put the pivot at the center of each mesh", several));
            fields.Add(new FormDialog.Choice("parent", "Parent bone", BoneChoices(m), BoneLabel(m, parent)));
            fields.Add(new FormDialog.Check("coll", "Collidable (builds a collision tree)", false));
            fields.Add(new FormDialog.Choice("shader", "Shader", ShaderNames, (manyMaterials ? null : ObjIO.SuggestShader(scene, scene.Materials[0])) ?? "MeshGloss.fx"));
            if (manyMaterials)
                for (int i = 0; i < scene.Materials.Count; i++)
                    fields.Add(new FormDialog.Choice($"mat{i}", "   " + scene.Materials[i].Name, ShaderNames.Prepend(same).ToArray(), ObjIO.SuggestShader(scene, scene.Materials[i]) ?? same));
            fields.Add(new FormDialog.Note("Each material becomes a sub-mesh. Textures come from the MTL file; what it does not name is looked up in your mod and the game by the material name (base texture) and NAME_BUMP, NAME_BC or NAME_B (normal map)."));
            fields.Add(new FormDialog.Note("Glowing parts are separate objects with MeshAdditive.fx and their own texture. The normal shaders have no slot for an emissive texture."));

            var r = FormDialog.Show(this, $"Import {Path.GetFileName(path)}", fields.ToArray());
            if (r == null) return;
            _settings.ObjYUp = (bool)r["yup"]!;
            var shaders = new Dictionary<string, string>();
            if (manyMaterials)
                for (int i = 0; i < scene.Materials.Count; i++)
                    if ((string)r[$"mat{i}"]! is var shader && shader != same) shaders[scene.Materials[i].Name] = shader;
            ImportScene(scene, Path.GetFileName(path),
                new ObjIO.ImportOptions { YUpToZUp = _settings.ObjYUp, Scale = (float)r["scale"]!, Shader = (string)r["shader"]!, MaterialShaders = shaders },
                several && (bool)r["split"]!, (bool)r["center"]!, (bool)r["coll"]!, ParseBoneLabel((string?)r["parent"]), ((string)r["name"]!).Trim());
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Import OBJ", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    void ImportScene(ObjIO.Scene scene, string file, ObjIO.ImportOptions opt, bool separate, bool center, bool collidable, int parent, string name)
    {
        opt.HasTexture = t => _textures.SourceOf(t) != null;
        var meshes = ObjIO.Build(scene, opt, separate);
        if (!separate) meshes[0].Name = name;
        bool done = Edit($"Import {file}", ChangeKind.Structure, mm =>
        {
            foreach (var mesh in meshes)
            {
                mesh.Collidable = collidable;
                var pivot = center ? (mesh.BoundsMin + mesh.BoundsMax) / 2 : Vector3.Zero;
                if (center) Editing.TransformGeometry(mesh, Matrix4x4.CreateTranslation(-pivot));
                Editing.AddMesh(mm, mesh, parent, Matrix4x4.CreateTranslation(pivot));
            }
        });
        if (!done) return;
        Select(Selection.OfObject(meshes[0]), false);
        if (meshes.Count == 1) _view.FrameSelection(); else _view.FrameMeshes(meshes);

        var subs = meshes.SelectMany(x => x.SubMeshes).ToList();
        var open = new[] { "BaseTexture", "NormalTexture" }.Select(p => (p, n: subs.Count(x => x.GetParam(p) is { Texture: "" }))).Where(x => x.n > 0).ToList();
        Status($"Imported {(meshes.Count == 1 ? meshes[0].Name : $"{meshes.Count} meshes")}: {meshes.Sum(x => x.VertexCount)} vertices, {meshes.Sum(x => x.TriangleCount)} triangles, {subs.Count} sub-mesh(es)."
            + (open.Count > 0 ? $" Not found, set by hand in the sub-mesh panel: {string.Join(", ", open.Select(x => $"{x.p} ({x.n}x)"))}." : ""));
    }

    void ImportAlo_Click(object s, RoutedEventArgs e)
    {
        var m = Model;
        if (m == null) return;
        var dlg = new OpenFileDialog { Filter = "Alamo model (*.alo)|*.alo" };
        if (dlg.ShowDialog(this) != true) return;
        AloModel src;
        try { src = AloFile.Load(dlg.FileName); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Import ALO"); return; }

        var meshes = src.Meshes.ToList();
        var picker = new Window
        {
            Title = $"Import meshes from {Path.GetFileName(dlg.FileName)}", Owner = this, Width = 440, Height = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var list = new ListBox { SelectionMode = SelectionMode.Extended, Margin = new Thickness(8) };
        foreach (var mesh in meshes) list.Items.Add($"{mesh.Name}   ({mesh.TriangleCount} tris{(mesh.SubMeshes.Any(x => x.IsSkinned) ? ", skinned" : "")})");
        var ok = new Button { Content = "Import selected", IsDefault = true, Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Right };
        ok.Click += (_, _) => picker.DialogResult = true;
        var dock = new DockPanel();
        DockPanel.SetDock(ok, Dock.Bottom);
        dock.Children.Add(ok); dock.Children.Add(list);
        picker.Content = dock;
        if (picker.ShowDialog() != true || list.SelectedItems.Count == 0) return;

        var chosen = list.SelectedItems.Cast<string>().Select(x => meshes[list.Items.IndexOf(x)]).ToList();
        var srcAbs = src.ComputeAbsoluteTransforms();
        int parent = SelectedBoneOrRoot;
        var skipped = new List<string>();
        Edit($"Import {chosen.Count} mesh(es) from {Path.GetFileName(dlg.FileName)}", ChangeKind.Structure, mm =>
        {
            foreach (var mesh in chosen)
            {
                var copy = mesh.Clone();
                if (copy.SubMeshes.Any(x => x.IsSkinned))
                {
                    // skinned meshes need their bones: map by name
                    bool ok = true;
                    foreach (var sub in copy.SubMeshes.Where(x => x.SkinMap != null))
                        for (int i = 0; i < sub.SkinMap!.Count; i++)
                        {
                            int t = sub.SkinMap[i] < src.Bones.Count ? mm.FindBone(src.Bones[sub.SkinMap[i]].Name) : -1;
                            if (t < 0) ok = false; else sub.SkinMap[i] = t;
                        }
                    if (!ok) { skipped.Add(mesh.Name); continue; }
                    copy.Name = Editing.UniqueObjectName(mm, copy.Name);
                    copy.Bone = mesh.Bone >= 0 && mesh.Bone < src.Bones.Count ? Math.Max(0, mm.FindBone(src.Bones[mesh.Bone].Name)) : 0;
                    mm.Objects.Add(copy);
                }
                else
                {
                    var world = mesh.Bone >= 0 && mesh.Bone < srcAbs.Length ? srcAbs[mesh.Bone] : Matrix4x4.Identity;
                    var parentWorld = parent >= 0 ? mm.AbsoluteTransform(parent) : Matrix4x4.Identity;
                    Matrix4x4.Invert(parentWorld, out var inv);
                    Editing.AddMesh(mm, copy, parent, world * inv);
                    foreach (var sub in copy.SubMeshes) sub.GeometryDirty = false; // trees came along unchanged
                }
            }
        });
        if (skipped.Count > 0)
            MessageBox.Show(this, "These skinned meshes were skipped because this model lacks bones with the same names:\n\n" + string.Join("\n", skipped), "Import ALO");
    }

    // ================================================================ tools menu

    void Validate_Click(object s, RoutedEventArgs e)
    {
        if (Model == null) return;
        var issues = Editing.Validate(Model);
        MessageBox.Show(this, issues.Count == 0 ? "No problems found." : string.Join("\n", issues.Take(40)) + (issues.Count > 40 ? $"\n... and {issues.Count - 40} more" : ""),
            "Validate model", MessageBoxButton.OK, issues.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    void ScaleModel_Click(object s, RoutedEventArgs e)
    {
        if (Model == null) return;
        var r = FormDialog.Show(this, "Scale whole model",
            new FormDialog.Number("f", "Scale factor", 1),
            new FormDialog.Note("Scales bone positions, all geometry, collision trees and light ranges. The model's animations get the same scale when you save."));
        if (r == null || (float)r["f"]! is var f && (f <= 0 || f == 1)) return;
        Edit($"Scale model by {Fmt.F(f)}", ChangeKind.Geometry, mm => Editing.ScaleModel(mm, f));
        _view.FrameAll();
    }

    void RebuildCollision_Click(object s, RoutedEventArgs e)
    {
        if (Model == null) return;
        int n = 0;
        Edit("Rebuild collision trees", ChangeKind.Properties, mm =>
        {
            foreach (var mesh in mm.Meshes)
                foreach (var sub in mesh.SubMeshes)
                    if (mesh.Collidable || sub.CollisionTree != null) { sub.GeometryDirty = true; n++; }
        });
        Status($"{n} collision tree(s) will be rebuilt when you save.");
    }

    void Tangents_Click(object s, RoutedEventArgs e)
    {
        if (Model == null) return;
        Edit("Recompute tangents", ChangeKind.Geometry, mm =>
        {
            foreach (var sub in mm.Meshes.SelectMany(x => x.SubMeshes)) Editing.ComputeTangents(sub);
        });
    }

    void ExportHardpoints_Click(object s, RoutedEventArgs e)
    {
        var m = Model;
        if (m == null) return;
        var hp = Enumerable.Range(0, m.Bones.Count).Where(i => m.Bones[i].Name.StartsWith("HP_", StringComparison.OrdinalIgnoreCase) || Turrets.On(m, i) != null).ToList();
        if (hp.Count == 0 && MessageBox.Show(this, "This model has no HP_ bones. Open the exporter anyway (you can list all bones there)?", "Hardpoint XML", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;

        // preselect: the selected hardpoints, or a single bone and the HP_ bones below it, otherwise every HP_ bone
        var pre = new List<int>();
        int sel = _sel.Kind == SelKind.Bone ? _sel.Bone : -1;
        if (ManySelected) pre = hp.Intersect(SelectedBones).ToList();
        else if (sel >= 0)
            pre = hp.Where(i => i == sel || m.IsAncestor(sel, i)).ToList();
        if (pre.Count == 0) pre = hp.Where(i => !m.Bones[i].Name.Contains("EMITDAMAGE", StringComparison.OrdinalIgnoreCase)).ToList();

        var name = Path.GetFileNameWithoutExtension(_doc?.Path ?? _suggestedName ?? "MODEL");
        new HardpointExportWindow(this, m, name, pre, (what, action) => Edit(what, ChangeKind.Structure, action)).ShowDialog();
    }

    void SortBones_Click(object s, RoutedEventArgs e)
    {
        if (Model == null) return;
        Edit("Sort bones", ChangeKind.Structure, Editing.SortBonesTopologically);
    }
}
