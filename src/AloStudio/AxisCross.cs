using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NVec3 = System.Numerics.Vector3;

namespace AloStudio;

/// <summary>The axis cross in the corner of the view: shows how the camera is turned, a click looks along an axis, a drag orbits.</summary>
public sealed class AxisCross : FrameworkElement
{
    const double Arm = 36, Ball = 9, Pad = 47;
    static readonly Color[] Colors = { Color.FromRgb(235, 70, 70), Color.FromRgb(80, 200, 80), Color.FromRgb(80, 130, 255) };
    static readonly string[] Names = { "X", "Y", "Z" };
    static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    NVec3 _right = NVec3.UnitX, _up = NVec3.UnitZ, _back = -NVec3.UnitY;
    Point _down, _last;
    bool _pressed, _moved;
    (int axis, bool negative)? _hover;

    public event Action<int, bool>? AxisClicked;
    public event Action<Vector>? Turned;

    public AxisCross()
    {
        Width = Height = Pad * 2;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(8);
        Cursor = Cursors.Hand;
        ToolTip = "Click an axis to look along it, again for the other side. Drag to orbit.";
    }

    public void Show(NVec3 right, NVec3 up, NVec3 back)
    {
        (_right, _up, _back) = (right, up, back);
        InvalidateVisual();
    }

    /// <summary>The six ends, farthest first.</summary>
    List<(int axis, bool negative, Point at, float depth)> Ends()
    {
        var list = new List<(int, bool, Point, float depth)>();
        for (int a = 0; a < 3; a++)
            foreach (bool negative in new[] { true, false })
            {
                var d = (a == 0 ? NVec3.UnitX : a == 1 ? NVec3.UnitY : NVec3.UnitZ) * (negative ? -1 : 1);
                list.Add((a, negative, new Point(Pad + NVec3.Dot(d, _right) * Arm, Pad - NVec3.Dot(d, _up) * Arm), NVec3.Dot(d, _back)));
            }
        return list.OrderBy(e => e.depth).ToList();
    }

    (int axis, bool negative)? EndAt(Point p)
    {
        foreach (var e in Enumerable.Reverse(Ends())) if ((p - e.at).Length <= Ball + 2) return (e.axis, e.negative);
        return null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var center = new Point(Pad, Pad);
        // the whole disc takes the mouse, so a drag can start between the axes
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(IsMouseOver ? 45 : 1), 255, 255, 255)), null, center, Pad, Pad);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var (axis, negative, at, depth) in Ends())
        {
            var c = Colors[axis];
            double dim = 0.85 + 0.15 * depth;
            var solid = new SolidColorBrush(Color.FromRgb((byte)(c.R * dim), (byte)(c.G * dim), (byte)(c.B * dim)));
            bool hover = _hover == (axis, negative);
            if (!negative) dc.DrawLine(new Pen(solid, 2.5), center, at);
            dc.DrawEllipse(negative ? new SolidColorBrush(Color.FromArgb(150, (byte)(c.R / 3), (byte)(c.G / 3), (byte)(c.B / 3))) : solid,
                new Pen(hover ? Brushes.White : solid, 1.5), at, Ball, Ball);
            if (negative && !hover) continue;
            var text = new FormattedText((negative ? "-" : "") + Names[axis], System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 11, negative || hover ? Brushes.White : Brushes.Black, dpi);
            dc.DrawText(text, new Point(at.X - text.Width / 2, at.Y - text.Height / 2));
        }
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        _down = _last = e.GetPosition(this);
        _pressed = true;
        _moved = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        e.Handled = true;
        if (_pressed)
        {
            if ((p - _down).Length > 3) _moved = true;
            if (_moved) { var d = p - _last; _last = p; Turned?.Invoke(d); }
            return;
        }
        _hover = EndAt(p);
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (!_pressed || e.ChangedButton != MouseButton.Left) return;
        _pressed = false;
        ReleaseMouseCapture();
        e.Handled = true;
        if (!_moved && EndAt(e.GetPosition(this)) is { } end) AxisClicked?.Invoke(end.axis, end.negative);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => _pressed = false;

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = null;
        InvalidateVisual();
    }
}
