using System.IO;
using System.Windows;
using AloCore;

namespace AloStudio;

public partial class MainWindow
{
    readonly List<ParticleWindow> _particleWindows = new();

    void Particles_Click(object s, RoutedEventArgs e) => OpenParticles();

    ParticleWindow OpenParticles(string? context = null)
    {
        var w = new ParticleWindow(_settings, context ?? _texturesFor, () => { _view.InvalidateMaterials(); ShowProperties(); });
        _particleWindows.Add(w);
        w.Closed += (_, _) => _particleWindows.Remove(w);
        w.Show();
        return w;
    }

    static bool IsParticleFile(string path)
    {
        var head = new byte[8];
        try { using var f = File.OpenRead(path); return f.Read(head) == 8 && ParticleEffect.IsParticleFile(head); }
        catch (IOException) { return false; }
    }

    /// <summary>False when the user wants to keep working on an unsaved effect.</summary>
    bool CloseParticleWindows()
    {
        foreach (var w in _particleWindows.ToList())
        {
            w.Close();
            if (_particleWindows.Contains(w)) return false;
        }
        return true;
    }
}
