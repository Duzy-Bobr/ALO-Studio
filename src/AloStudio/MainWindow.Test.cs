using System.Windows;
using AloCore;

namespace AloStudio;

/// <summary>Tiny scripting hook used by automated UI checks (App --snap).</summary>
public partial class MainWindow
{
    bool _forceClose;

    public void ForceClose()
    {
        _forceClose = true;
        Close();
    }

    /// <summary>
    /// Commands separated by ';': bone NAME | mesh NAME | sub NAME INDEX | proxy NAME | names | hidden | rotate |
    /// frame | frameall | addbone NAME | drag AXIS DX DY | undo | redo | save PATH | view front|right|top
    /// </summary>
    public void RunTestScript(string script)
    {
        foreach (var raw in script.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var a = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var m = Model!;
            switch (a[0])
            {
                case "bone": Select(Selection.OfBone(m.FindBone(a[1])), false); break;
                case "mesh": Select(Selection.OfObject(m.Objects.First(o => o.Name.Equals(a[1], StringComparison.OrdinalIgnoreCase))), false); break;
                case "sub": Select(Selection.OfSubMesh(m.Meshes.First(o => o.Name.Equals(a[1], StringComparison.OrdinalIgnoreCase)), int.Parse(a[2])), false); break;
                case "proxy": Select(Selection.OfProxy(m.Proxies.First(p => p.Name.Equals(a[1], StringComparison.OrdinalIgnoreCase))), false); break;
                case "bones": SelectBones(a.Skip(1).Select(m.FindBone), false); break;
                case "keepchildren": KeepChildrenBox.IsChecked = _settings.KeepChildrenInPlace = a[1] == "on"; break;
                case "allhp": SelectHardpoints_Click(this, new RoutedEventArgs()); break;
                case "listclick": ListClick(_treeItems[$"B:{m.FindBone(a[1])}"], a.Contains("ctrl"), a.Contains("shift")); break;
                case "box": UpdateLayout(); OnBoxSelected(_view.BonesInside(new Rect(new Point(int.Parse(a[1]), int.Parse(a[2])), new Point(int.Parse(a[3]), int.Parse(a[4])))), a.Contains("add")); break;
                case "delete": Delete_Click(this, new RoutedEventArgs()); break;
                case "log": System.IO.File.AppendAllText(App.SnapLog!, $"{string.Join(" ", a.Skip(1))}: primary {_sel.Kind} {(_sel.Kind == SelKind.Bone ? m.Bones[_sel.Bone].Name : "")}; {string.Join(" ", SelectedBones.Select(b => $"{m.Bones[b].Name}@{Fmt.F(m.AbsoluteTransform(b).Translation.X)},{Fmt.F(m.AbsoluteTransform(b).Translation.Y)},{Fmt.F(m.AbsoluteTransform(b).Translation.Z)}"))}; {StatusText.Text}{Environment.NewLine}"); break;
                case "names": ShowNamesMenu.IsChecked = true; ViewToggle_Click(this, new RoutedEventArgs()); break;
                case "hidden": ShowHiddenMenu.IsChecked = true; ViewToggle_Click(this, new RoutedEventArgs()); break;
                case "rotate": RotateMode.IsChecked = true; break;
                case "scalemode": ScaleMode.IsChecked = true; break;
                case "shader": { var sm = ((Mesh)_sel.Object!).SubMeshes[Math.Max(0, _sel.SubMesh)]; Edit("Shader", ChangeKind.Properties, _ => SwitchShader(sm, a[1])); break; }
                case "axis": _view.ClickAxis(a[1]); break;
                case "importform": // importform FILE.obj OUT.png [ok]: opens the import dialog, saves a picture of it and closes it
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () =>
                    {
                        var w = OwnedWindows.OfType<FormDialog>().First();
                        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        bmp.Render(w);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                        using (var fs = System.IO.File.Create(a[2])) enc.Save(fs);
                        w.Finish(a.Length > 3);
                    });
                    ImportObj(a[1].Replace("%20", " "));
                    System.IO.File.AppendAllText(App.SnapLog!, StatusText.Text + Environment.NewLine);
                    break;
                case "folders": // in memory only, the settings file is not touched
                    _settings.GameDataFolders = Settings.ResolveFolders(a.Skip(1).Select(x => x.Replace("%20", " ")));
                    ReconfigureTextures();
                    break;
                case "frame": UpdateLayout(); _view.FrameSelection(); break;
                case "frameall": UpdateLayout(); _view.FrameAll(); break;
                case "view": _view.ViewFrom(a[1]); break;
                case "addbone":
                {
                    int parent = SelectedBoneOrRoot, idx = -1;
                    Edit("Add bone", ChangeKind.Structure, mm => idx = Editing.AddBone(mm, parent, a[1], System.Numerics.Matrix4x4.CreateTranslation(0, 0, 30)));
                    Select(Selection.OfBone(idx), false);
                    break;
                }
                case "drag":
                    UpdateLayout();
                    _view.SimulateGizmoDrag(int.Parse(a[1]), double.Parse(a[2], Fmt.Inv), double.Parse(a[3], Fmt.Inv));
                    break;
                case "undo": Undo_Click(this, new RoutedEventArgs()); break;
                case "redo": Redo_Click(this, new RoutedEventArgs()); break;
                case "save": _doc!.Save(a[1], backup: false); break;
                case "saveall": SaveDocument(a[1]); break;
                case "anim":
                    for (int i = 1; i <= _anims.Count; i++)
                        if (_anims[i - 1].Name.Equals(a[1], StringComparison.OrdinalIgnoreCase)) { AnimCombo.SelectedIndex = i; break; }
                    break;
                case "at":
                    if (EnsurePlayer()) { _animTime = double.Parse(a[1], Fmt.Inv); ShowPose(); }
                    break;
                case "rename": RenameSelection(a[1]); break;
                case "play": TogglePlay(); break;
                case "hide": ToggleBoneVisibility(m.Bones[m.FindBone(a[1])].Id, false, a.Length > 2 && a[2] == "only"); break;
                case "turrets": // turrets SOURCE.alo BONEPREFIX [OUTFOLDER]; turretxml FILE; both also save a picture of the window
                case "turretxml":
                {
                    var w = CreateTurretWindow();
                    w.Show();
                    var arg = a[1].Replace("%20", " ");
                    if (a[0] == "turretxml") System.IO.File.AppendAllText(App.SnapLog!, w.LoadXml(arg) + Environment.NewLine);
                    else
                    {
                        w.LoadSource(arg);
                        w.Tick(b => b.StartsWith(a[2], StringComparison.OrdinalIgnoreCase));
                        w.AttachTicked();
                        if (a.Length > 3) System.IO.File.AppendAllText(App.SnapLog!, w.CreateFilesIn(a[3]) + Environment.NewLine);
                    }
                    w.UpdateLayout();
                    Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(w);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using (var fs = System.IO.File.Create(App.SnapLog + "." + a[0] + ".png")) enc.Save(fs);
                    w.Close();
                    break;
                }
                case "weaponpreview": // as weapon, but stops before placing it
                case "weapon": // weapon SOURCE.alo MESH,MESH BONE [OUT.png|-] [REMOVE,REMOVE]; then drag / weaponscale N / weaponapply
                {
                    Select(Selection.OfBone(m.FindBone(a[3])), false);
                    Weapon_Click(this, new RoutedEventArgs());
                    _weapon!.LoadSource(a[1].Replace("%20", " "));
                    _weapon.Tick(a[2].Replace("%20", " ").Split(','));
                    if (a.Length > 5) _weapon.TickOld(a[5].Replace("%20", " ").Split(','));
                    if (a.Length > 4 && a[4] != "-")
                    {
                        SnapWeaponWindow(a[4]);
                    }
                    if (a[0] == "weapon") _weapon.PlaceWeapon();
                    break;
                }
                case "weaponwindow": SnapWeaponWindow(a[1]); break;
                case "weaponclick": _weapon!.ClickDonor(double.Parse(a[1], Fmt.Inv), double.Parse(a[2], Fmt.Inv)); break;
                case "weapontype": _weapon!.TypeScale(a[1]); break;
                case "weaponscale": Edit("Scale weapon", ChangeKind.Structure, mm => WeaponSwap.SetScale(mm, float.Parse(a[1], Fmt.Inv))); break;
                case "weaponapply": ApplyWeapon(); break;
                case "particles": // particles NAME|proj:NAME|file:PATH OUT.png [command, command, ...]
                {
                    var w = OpenParticles();
                    var arg = a[1].Replace("%20", " ");
                    if (arg.StartsWith("proj:")) w.ShowProjectile(ProjectilePicker.LoadRows(_texturesFor, _settings).First(r => r.Name.Equals(arg[5..], StringComparison.OrdinalIgnoreCase)).Info);
                    else if (arg.StartsWith("file:")) w.OpenFile(arg[5..]);
                    else w.OpenNamed(arg);
                    foreach (var c in string.Join(' ', a.Skip(3)).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) w.RunTest(c.Replace("%20", " "));
                    var until = DateTime.Now.AddSeconds(1.5);
                    while (DateTime.Now < until) { Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); Thread.Sleep(5); }
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(w);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using (var fs = System.IO.File.Create(a[2])) enc.Save(fs);
                    w.Close();
                    break;
                }
                case "damage": ShowHiddenProxiesMenu.IsChecked = true; ViewToggle_Click(this, new RoutedEventArgs()); break;
                case "noproxies": ShowProxiesMenu.IsChecked = false; ViewToggle_Click(this, new RoutedEventArgs()); break;
                case "proxystats": System.IO.File.AppendAllText(App.SnapLog!, _view.ProxyStats() + Environment.NewLine); break;
                case "dup": Duplicate_Click(this, new RoutedEventArgs()); break;
                case "hpwindow":
                {
                    var w = new HardpointExportWindow(this, m, "Hegemon_Carrier", Enumerable.Range(0, m.Bones.Count).Where(i => m.Bones[i].Name.StartsWith(a.Length > 2 ? "HP_" : "HP_TBL")));
                    w.Show();
                    if (a.Length > 2) w.SetHull(a[2]);
                    w.UpdateLayout();
                    Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(w);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using (var fs = System.IO.File.Create(a[1])) enc.Save(fs);
                    w.Close();
                    break;
                }
                case "colorpicker":
                {
                    var w = new ColorPickerWindow(this, System.Windows.Media.Color.FromRgb(0xD0, 0x40, 0x20), new[] { "#3C78FF", "#30A030" }, null);
                    w.Show();
                    w.UpdateLayout();
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(w);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using (var fs = System.IO.File.Create(a[1])) enc.Save(fs);
                    w.Close();
                    break;
                }
                case "dmgunique": // what the export window's rename button does, without the dialogs
                {
                    var links = HardpointXml.LinkDamageBones(m, HardpointXml.HardpointBones(m));
                    var renames = HardpointXml.UniqueDamageNames(m, links.Select(kv => (kv.Key, kv.Value.BoneIndex)));
                    Edit("Rename damage bones", ChangeKind.Structure, mm => { foreach (var (b, n) in renames) mm.Bones[b].Name = n; });
                    break;
                }
                case "parents": // in memory only, the settings file is not touched
                    _settings.SetParents(ModLayout.ParentKeyFor(_texturesFor)!, a.Skip(1).Select(x => x.Replace("%20", " ")).ToList());
                    ReconfigureTextures();
                    break;
                case "onlyhp": OnlyHpMenu.IsChecked = true; ViewToggle_Click(this, new RoutedEventArgs()); break;
                case "hpxml":
                {
                    var bones = Enumerable.Range(0, m.Bones.Count).Where(i => m.Bones[i].Name.StartsWith("HP_", StringComparison.OrdinalIgnoreCase) && !m.Bones[i].Name.Contains("EMITDAMAGE", StringComparison.OrdinalIgnoreCase));
                    var name = System.IO.Path.GetFileNameWithoutExtension(_doc!.Path ?? "MODEL");
                    System.IO.File.WriteAllText(a[1], HardpointXml.ToXml(bones.Select(i => HardpointXml.Describe(m, i, $"HP_{name}_")), "test"));
                    break;
                }
                case "scale": Edit("Scale", ChangeKind.Geometry, mm => Editing.ScaleModel(mm, float.Parse(a[1], Fmt.Inv))); break;
            }
        }
    }

    void SnapWeaponWindow(string path)
    {
        Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        _weapon!.UpdateLayout();
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)_weapon.ActualWidth, (int)_weapon.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(_weapon);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = System.IO.File.Create(path);
        enc.Save(fs);
    }
}
