using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AloCore;

namespace AloStudio;

public partial class MainWindow
{
    List<LinkedAnimation> _anims = new();
    AnimationPlayer? _player;
    LinkedAnimation? _playerFor;
    bool _playing, _sliderSync;
    double _animTime;
    readonly Stopwatch _clock = new();
    System.Windows.Threading.DispatcherTimer? _animTimer;
    TimeSpan _lastTick;

    LinkedAnimation? CurrentAnim => AnimCombo.SelectedIndex > 0 && AnimCombo.SelectedIndex - 1 < _anims.Count ? _anims[AnimCombo.SelectedIndex - 1] : null;

    // ================================================================ loading

    void LoadAnimationsFromDisk(string modelPath, AloModel model)
    {
        var errors = new List<string>();
        SetAnimations(LinkedAnimation.LoadFor(modelPath, model, errors));
        if (errors.Count > 0) Status("Some animations could not be read: " + string.Join("; ", errors.Take(3)));
    }

    void SetAnimations(List<LinkedAnimation> anims)
    {
        StopPlayback(resetPose: true);
        _anims = anims;
        _sliderSync = true;
        AnimCombo.Items.Clear();
        AnimCombo.Items.Add(anims.Count == 0 ? "(no animations found)" : $"(bind pose, {anims.Count} animation{(anims.Count == 1 ? "" : "s")})");
        foreach (var a in anims)
            AnimCombo.Items.Add(a.Name + (a.UnmatchedTracks > 0 ? $"  ⚠{a.UnmatchedTracks}" : ""));
        AnimCombo.SelectedIndex = 0;
        AnimCombo.IsEnabled = anims.Count > 0;
        FrameSlider.Value = 0;
        FrameSlider.Maximum = 1;
        FrameText.Text = "";
        _sliderSync = false;
        ShowProperties();
    }

    // ================================================================ playback

    bool EnsurePlayer()
    {
        var la = CurrentAnim;
        if (la == null || Model == null) { _player = null; return false; }
        if (_player == null || _playerFor != la)
        {
            // preview from the animation as it will be saved (follows renamed / re-sorted bones)
            _player = new AnimationPlayer(Model, la.BuildFor(Model, out _));
            _playerFor = la;
        }
        return true;
    }

    void AnimCombo_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (_sliderSync) return;
        _player = null;
        _animTime = 0;
        if (!EnsurePlayer())
        {
            StopPlayback(resetPose: true);
            return;
        }
        _sliderSync = true;
        FrameSlider.Maximum = _player!.Animation.FrameCount;
        FrameSlider.Value = 0;
        _sliderSync = false;
        ShowPose();
        var la = CurrentAnim!;
        Status($"{la.Name}: {_player.Animation.FrameCount} frames at {Fmt.F(_player.Animation.Fps)} fps, {_player.AnimatedBones} animated bones" +
               (la.FilePath == null ? " (from MEG)" : "") + (_player.Warnings.Count > 0 ? $", {_player.Warnings.Count} track(s) for missing bones" : ""));
    }

    void Play_Click(object s, RoutedEventArgs e) => TogglePlay();

    void TogglePlay()
    {
        if (_playing) { StopPlayback(resetPose: false); return; }
        if (CurrentAnim == null && _anims.Count > 0) AnimCombo.SelectedIndex = 1;
        if (!EnsurePlayer()) return;
        _playing = true;
        PlayButton.Content = "❚❚";
        _clock.Restart();
        _lastTick = TimeSpan.Zero;
        _animTimer ??= new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        _animTimer.Tick -= OnRenderTick;
        _animTimer.Tick += OnRenderTick;
        _animTimer.Start();
    }

    void StopAnim_Click(object s, RoutedEventArgs e)
    {
        StopPlayback(resetPose: true);
        _animTime = 0;
        _sliderSync = true;
        FrameSlider.Value = 0;
        _sliderSync = false;
    }

    void StopPlayback(bool resetPose)
    {
        _animTimer?.Stop();
        _playing = false;
        PlayButton.Content = "▶";
        if (resetPose)
        {
            _view.SetPose(null, null);
            FrameText.Text = CurrentAnim != null ? "bind pose" : "";
        }
    }

    double Speed => SpeedCombo.SelectedIndex switch { 0 => 0.25, 1 => 0.5, 3 => 2.0, _ => 1.0 };

    void OnRenderTick(object? s, EventArgs e)
    {
        if (!_playing || _player == null) return;
        var now = _clock.Elapsed;
        var dt = (now - _lastTick).TotalSeconds;
        _lastTick = now;
        _animTime = (_animTime + dt * Speed) % Math.Max(1e-3, _player.Animation.Duration);
        _sliderSync = true;
        FrameSlider.Value = _animTime * _player.Animation.Fps;
        _sliderSync = false;
        ShowPose();
    }

    void FrameSlider_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_sliderSync) return;
        if (!EnsurePlayer()) return;
        _animTime = FrameSlider.Value / Math.Max(1e-3, _player!.Animation.Fps);
        ShowPose();
    }

    void ShowPose()
    {
        if (_player == null || Model == null) return;
        var abs = new Matrix4x4[Model.Bones.Count];
        var vis = new bool[Model.Bones.Count];
        _player.Evaluate((float)_animTime, abs, vis);
        _view.SetPose(abs, vis);
        var a = _player.Animation;
        if (!_sliderSync)
        {
            _sliderSync = true;
            FrameSlider.Value = _animTime * a.Fps % a.FrameCount;
            _sliderSync = false;
        }
        FrameText.Text = $"frame {(int)(_animTime * a.Fps) % a.FrameCount} / {a.FrameCount}   {_animTime:0.00}s";
    }

    /// <summary>Called after model edits: the preview goes back to the bind pose and rebuilds against the edited bones.</summary>
    void InvalidateAnimationPreview()
    {
        _player = null;
        if (_playing) StopPlayback(resetPose: false);
        FrameText.Text = CurrentAnim != null ? "bind pose (edited)" : "";
    }

    // ================================================================ saving

    /// <summary>Writes the model's animations after the model was saved to <paramref name="modelPath"/>.</summary>
    void SaveAnimations(string modelPath, bool newLocation)
    {
        if (_anims.Count == 0 || Model == null) return;
        if (newLocation && App.SnapLog == null)
        {
            var name = Path.GetFileNameWithoutExtension(modelPath);
            if (MessageBox.Show(this, $"Also save the model's {_anims.Count} animations as {name}_*.ALA next to it?\n\nThey are updated to match the model's bones (added, renamed, re-sorted, deleted, moved) and scale. Without them {name} has no animations.",
                    "Save animations", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        }
        var notes = new List<string>();
        try
        {
            var written = LinkedAnimation.SaveAll(_anims, Model, modelPath, notes);
            if (written.Count > 0)
                Status($"Saved {Path.GetFileName(modelPath)} and updated {written.Count} animation(s)." + (notes.Count > 0 ? " " + notes[0] + (notes.Count > 1 ? $" (+{notes.Count - 1} more)" : "") : ""));
        }
        catch (Exception e)
        {
            MessageBox.Show(this, "The model was saved, but writing its animations failed:\n\n" + e.Message, "Save animations", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>How many animations move this bone.</summary>
    int AnimationsUsing(int bone)
    {
        if (Model == null || bone < 0 || bone >= Model.Bones.Count) return 0;
        int id = Model.Bones[bone].Id;
        return _anims.Count(a => a.Drives(id));
    }
}
