using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace AloStudio;

/// <summary>Edits a value over a particle's life. Drag keys, double-click to add one, right-click to remove one.</summary>
public sealed class CurveEditor : FrameworkElement
{
    const double Pad = 8, Left = 44, Bottom = 16;
    List<(float time, float value)> _keys = new() { (0, 0), (1, 0) };
    int _interpolation, _drag = -1;
    bool _unit;               // values limited to 0..1
    float _low, _high = 1;

    public int Selected { get; private set; }
    public IReadOnlyList<(float time, float value)> Keys => _keys;
    /// <summary>The keys changed. True for the first change of a drag, false for the ones after it.</summary>
    public event Action<bool>? Changed;
    public event Action? SelectionChanged;
    bool _fresh;

    public CurveEditor() { Height = 150; Focusable = true; Cursor = Cursors.Cross; ToolTip = "Drag a point. Double-click adds one, right-click removes one."; }

    public void Show(IEnumerable<(float time, float value)> keys, int interpolation, bool unit)
    {
        _keys = keys.ToList(); _interpolation = interpolation; _unit = unit;
        Selected = Math.Clamp(Selected, 0, _keys.Count - 1);
        if (_drag < 0) FitRange();
        InvalidateVisual();
    }

    void FitRange()
    {
        if (_unit) { _low = 0; _high = 1; return; }
        _low = Math.Min(0, _keys.Min(k => k.value)); _high = Math.Max(0, _keys.Max(k => k.value));
        if (_high - _low < 1e-4f) _high = _low + 1;
        float room = (_high - _low) * 0.15f;
        if (_high > 0) _high += room;
        if (_low < 0) _low -= room;
    }

    Rect Plot => new(Left, Pad, Math.Max(1, ActualWidth - Left - Pad), Math.Max(1, ActualHeight - Pad - Bottom));
    Point At((float time, float value) k) => new(Plot.Left + k.time * Plot.Width, Plot.Bottom - (k.value - _low) / (_high - _low) * Plot.Height);
    (float time, float value) From(Point p) => ((float)Math.Clamp((p.X - Plot.Left) / Plot.Width, 0, 1), (float)(_low + Math.Clamp((Plot.Bottom - p.Y) / Plot.Height, 0, 1) * (_high - _low)));

    int Hit(Point p)
    {
        int best = -1; double d = 10;
        for (int i = 0; i < _keys.Count; i++) if ((At(_keys[i]) - p).Length is var l && l < d) { d = l; best = i; }
        return best;
    }

    /// <summary>Moves the selected key, for exact values typed in.</summary>
    public void SetSelected(float time, float value) { Place(Selected, time, value); Changed?.Invoke(true); }

    void Place(int i, float time, float value)
    {
        if (i == 0) time = 0;
        else if (i == _keys.Count - 1) time = 1;
        else time = Math.Clamp(time, _keys[i - 1].time + 0.001f, Math.Max(_keys[i - 1].time + 0.001f, _keys[i + 1].time - 0.001f));
        _keys[i] = (time, _unit ? Math.Clamp(value, 0, 1) : value);
        InvalidateVisual();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        var p = e.GetPosition(this);
        int hit = Hit(p);
        if (e.ChangedButton == MouseButton.Right)
        {
            if (hit > 0 && hit < _keys.Count - 1) { _keys.RemoveAt(hit); Selected = hit - 1; InvalidateVisual(); Changed?.Invoke(true); SelectionChanged?.Invoke(); }
        }
        else if (e.ChangedButton == MouseButton.Left)
        {
            if (hit < 0 && e.ClickCount == 2)
            {
                var k = From(p);
                hit = _keys.FindIndex(x => x.time > k.time);
                if (hit <= 0) return;
                _keys.Insert(hit, k);
                Changed?.Invoke(true);
            }
            if (hit < 0) return;
            Selected = _drag = hit; _fresh = true;
            CaptureMouse();
            InvalidateVisual();
            SelectionChanged?.Invoke();
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag < 0) return;
        var (t, v) = From(e.GetPosition(this));
        if (_keys[_drag] == (t, v)) return;
        Place(_drag, t, v);
        Changed?.Invoke(_fresh);
        _fresh = false;
        SelectionChanged?.Invoke();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e) => EndDrag();
    protected override void OnLostMouseCapture(MouseEventArgs e) => EndDrag();
    void EndDrag() { if (_drag < 0) return; _drag = -1; ReleaseMouseCapture(); FitRange(); InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, new Pen(Brushes.LightGray, 1), new Rect(0, 0, ActualWidth, ActualHeight));
        var faint = new Pen(new SolidColorBrush(Color.FromRgb(0xE2, 0xE5, 0xEA)), 1);
        for (int i = 0; i <= 4; i++)
        {
            float v = _low + (_high - _low) * i / 4, t = i / 4f;
            dc.DrawLine(faint, At((0, v)), At((1, v)));
            dc.DrawLine(faint, At((t, _low)), At((t, _high)));
            Text(v.ToString("0.##", CultureInfo.InvariantCulture), new Point(3, At((0, v)).Y - 7));
            Text($"{i * 25}%", new Point(At((t, _low)).X - (i == 4 ? 26 : 8), Plot.Bottom + 1));
        }
        var line = new Pen(new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xDE)), 2);
        for (int i = 1; i < _keys.Count; i++)
        {
            var a = _keys[i - 1]; var b = _keys[i];
            if (_interpolation == 2) { dc.DrawLine(line, At(a), At((b.time, a.value))); dc.DrawLine(line, At((b.time, a.value)), At(b)); }
            else if (_interpolation == 1)
                for (int s = 0; s < 12; s++)
                {
                    (float, float) P(float u) => (a.time + (b.time - a.time) * u, a.value + (b.value - a.value) * u * u * (3 - 2 * u));
                    dc.DrawLine(line, At(P(s / 12f)), At(P((s + 1) / 12f)));
                }
            else dc.DrawLine(line, At(a), At(b));
        }
        for (int i = 0; i < _keys.Count; i++)
            dc.DrawEllipse(i == Selected ? Brushes.Orange : Brushes.White, new Pen(new SolidColorBrush(Color.FromRgb(0x1F, 0x4F, 0xA8)), 1.5), At(_keys[i]), 5, 5);

        void Text(string s, Point p) => dc.DrawText(new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, Brushes.Gray, 1), p);
    }
}

/// <summary>Shows a particle's colour over its life. Click a marker to change that colour, elsewhere to add one, right-click to remove one.</summary>
public sealed class ColorStrip : FrameworkElement
{
    const double Pad = 8, Bar = 24;
    Func<float, Color> _at = _ => Colors.White;
    IReadOnlyList<float> _times = Array.Empty<float>();

    /// <summary>The time of the marker, or of the new one.</summary>
    public event Action<float>? Picked;
    public event Action<float>? Removed;

    public ColorStrip() { Height = Bar + 14; Cursor = Cursors.Hand; ToolTip = "Click a marker to change its colour, or the bar to add one. Right-click a marker to remove it."; }

    public void Show(IReadOnlyList<float> times, Func<float, Color> at) { _times = times; _at = at; InvalidateVisual(); }

    double X(float t) => Pad + t * Math.Max(1, ActualWidth - 2 * Pad);

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        double x = e.GetPosition(this).X;
        float t = (float)Math.Clamp((x - Pad) / Math.Max(1, ActualWidth - 2 * Pad), 0, 1);
        int near = -1;
        for (int i = 0; i < _times.Count; i++) if (Math.Abs(X(_times[i]) - x) < 8 && (near < 0 || Math.Abs(X(_times[i]) - x) < Math.Abs(X(_times[near]) - x))) near = i;
        if (e.ChangedButton == MouseButton.Right) { if (near > 0 && near < _times.Count - 1) Removed?.Invoke(_times[near]); }
        else if (e.ChangedButton == MouseButton.Left) Picked?.Invoke(near >= 0 ? _times[near] : t);
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var stops = new GradientStopCollection(Enumerable.Range(0, 33).Select(i => new GradientStop(_at(i / 32f), i / 32f)));
        dc.DrawRectangle(new LinearGradientBrush(stops, 0), new Pen(Brushes.Gray, 1), new Rect(Pad, 0, Math.Max(1, ActualWidth - 2 * Pad), Bar));
        foreach (var t in _times)
        {
            var g = new StreamGeometry();
            using (var c = g.Open()) { c.BeginFigure(new Point(X(t), Bar - 3), true, true); c.LineTo(new Point(X(t) + 6, Bar + 11), true, false); c.LineTo(new Point(X(t) - 6, Bar + 11), true, false); }
            dc.DrawGeometry(new SolidColorBrush(_at(t)), new Pen(Brushes.DimGray, 1.5), g);
        }
    }
}
