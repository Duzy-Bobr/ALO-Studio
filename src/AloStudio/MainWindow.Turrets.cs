using System.IO;
using System.Windows;
using AloCore;

namespace AloStudio;

/// <summary>Turrets placed on hardpoints: preview, per-hardpoint files, and remembering them between sessions.</summary>
public partial class MainWindow
{
    void Turrets_Click(object s, RoutedEventArgs e)
    {
        if (Model == null) return;
        CreateTurretWindow().ShowDialog();
    }

    TurretWindow CreateTurretWindow()
    {
        int bone = _sel.GizmoBone(Model!);
        return new TurretWindow(this, () => Model!, _doc!.Path, _textures, _settings,
            bone > 0 ? new[] { bone } : Array.Empty<int>(), (what, action) => Edit(what, ChangeKind.Structure, action));
    }

    static string ModelKey(string path) => Path.GetFullPath(path).ToUpperInvariant();

    void RememberTurrets(string modelPath, AloModel m)
    {
        var links = Turrets.Placed(m).Select(p => new Settings.TurretLink { Bone = m.Bones[p.bone].Name, File = p.turret.FileName, Source = p.turret.Source.Path }).ToList();
        if (links.Count > 0) _settings.ModelTurrets[ModelKey(modelPath)] = links;
        else _settings.ModelTurrets.Remove(ModelKey(modelPath));
        _settings.Save();
    }

    /// <summary>Puts the remembered turrets back on a freshly loaded model. Returns those whose bone or file is gone.</summary>
    List<string> RestoreTurrets(string modelPath, AloModel m)
    {
        var lost = new List<string>();
        if (!_settings.ModelTurrets.TryGetValue(ModelKey(modelPath), out var links)) return lost;
        var folder = Path.GetDirectoryName(Path.GetFullPath(modelPath))!;
        var cache = new Dictionary<string, TurretSource>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in links)
        {
            int bone = m.FindBone(l.Bone);
            // the turret it was copied from first: it is shared, and the hardpoint's own file may not have been created yet
            var file = new[] { l.Source, Path.Combine(folder, l.File) }.FirstOrDefault(f => f != null && File.Exists(f));
            try
            {
                if (bone < 0 || file == null) { lost.Add($"{l.File} on {l.Bone}"); continue; }
                if (!cache.TryGetValue(file, out var src)) cache[file] = src = TurretSource.Load(file);
                Turrets.Set(m, bone, src, l.File);
            }
            catch (Exception ex) { lost.Add($"{l.File} ({ex.Message})"); }
        }
        return lost;
    }
}
