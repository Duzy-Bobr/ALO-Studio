using System.IO;
using System.Windows;
using System.Windows.Input;
using AloCore;

namespace AloStudio;

/// <summary>Texture search paths: the model's mod, its parent mods (for submods) and the game.</summary>
public partial class MainWindow
{
    string? _texturesFor;

    void ConfigureTextures(string? modelPath)
    {
        _texturesFor = modelPath;
        _textures.ConfigureFor(modelPath, _settings.GameDataFolders, _settings.ParentsOf);
    }

    void ReconfigureTextures()
    {
        ConfigureTextures(_texturesFor);
        _view.InvalidateMaterials();
        ShowProperties();
    }

    List<string> MissingTextures() => Model == null ? new() :
        Model.Meshes.SelectMany(x => x.SubMeshes).SelectMany(s => s.Params)
            .Where(p => p.Type == ShaderParamType.Texture && p.Texture.Length > 0).Select(p => p.Texture)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(t => _textures.Load(t) == null).ToList();

    void ParentMods_Click(object s, RoutedEventArgs e)
    {
        var key = ModLayout.ParentKeyFor(_texturesFor);
        if (key == null)
        {
            MessageBox.Show(this, "This model was not opened from a file. Save it into your mod first, then set the parent mods.", "Parent mods");
            return;
        }

        var modData = ModLayout.FindDataFolder(_texturesFor);
        var fromModInfo = ModLayout.ModInfoDependencies(key);
        var missing = MissingTextures();
        var order = string.Join("\n", _textures.Layers.Where(l => l.DataFolder != null).Select((l, i) => $"  {i + 1}. {l.Label}"));

        var fields = new List<FormDialog.Field>
        {
            new FormDialog.Note(modData != null
                ? $"Mod: {ModLayout.DisplayName(modData)}\n{key}"
                : $"Loose model folder (not inside a mod's Data folder):\n{key}"),
            new FormDialog.Note("Submods often use textures from the mod they build on. List those mods here, one per line: " +
                                "a Steam Workshop ID (e.g. 1125571106), a mod folder, a folder with textures, or Mods\\Name. Parents of parents are followed too."),
        };
        if (fromModInfo.Count > 0)
            fields.Add(new FormDialog.Note("Already listed in the mod's modinfo.json: " + string.Join(", ", fromModInfo)));
        fields.Add(new FormDialog.Text("p", "Parent mods", string.Join(Environment.NewLine, _settings.ParentsOf(key)), Multiline: true));
        fields.Add(new FormDialog.Check("find", missing.Count > 0
            ? $"Search the installed mods for the {missing.Count} missing texture(s) and add the mods that have them"
            : "Search the installed mods for missing textures (none are missing right now)", missing.Count > 0));
        fields.Add(new FormDialog.Note("Search order now:\n" + order));

        var r = FormDialog.Show(this, "Parent mods", fields.ToArray());
        if (r == null) return;

        var parents = ((string)r["p"]!).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var unresolved = parents.Where(p => ModLayout.Resolve(p, _settings.GameDataFolders) == null).ToList();
        _settings.SetParents(key, parents);
        _settings.Save();
        ConfigureTextures(_texturesFor);

        var report = new List<string>();
        if (unresolved.Count > 0) report.Add("Not found (check the ID or path): " + string.Join(", ", unresolved));

        if ((bool)r["find"]! && (missing = MissingTextures()).Count > 0)
        {
            List<(string dataFolder, List<string> textures)> found;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                found = ModLayout.SuggestParents(missing, _settings.GameDataFolders,
                    _textures.Layers.Select(l => l.DataFolder).OfType<string>().Append(modData ?? key));
            }
            finally { Mouse.OverrideCursor = null; }

            foreach (var (data, tex) in found)
            {
                parents.Add(ModLayout.ReferenceFor(data));
                report.Add($"Added {ModLayout.DisplayName(data)}: {tex.Count} texture(s), e.g. {string.Join(", ", tex.Take(3))}");
            }
            _settings.SetParents(key, parents.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            _settings.Save();
            ConfigureTextures(_texturesFor);
            var still = MissingTextures();
            if (still.Count > 0) report.Add($"Still missing in every installed mod ({still.Count}): " + string.Join(", ", still.Take(8)) + (still.Count > 8 ? ", ..." : ""));
            else if (found.Count > 0) report.Add("All textures are found now.");
        }

        _view.InvalidateMaterials();
        ShowProperties();
        Status($"Texture search: {string.Join(" > ", _textures.Layers.Where(l => l.DataFolder != null).Select(l => l.Label))}.");
        if (report.Count > 0) MessageBox.Show(this, string.Join("\n\n", report), "Parent mods");
    }
}
