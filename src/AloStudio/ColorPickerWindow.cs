using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AloStudio;

/// <summary>
/// Color picker: saturation/value square, hue bar, RGB sliders, hex entry, preset and recent swatches.
/// Every change is passed to <c>preview</c> so the viewport updates while you pick; Cancel restores the old color.
/// </summary>
public sealed class ColorPickerWindow : Window
{
    const double Size = 240;

    double _h, _s, _v;
    bool _updating;
    readonly Color _old;
    readonly Action<Color>? _preview;

    readonly Rectangle _hueFill = new() { Width = Size, Height = Size };
    readonly Ellipse _svMarker = new() { Width = 12, Height = 12, Stroke = Brushes.White, StrokeThickness = 2, IsHitTestVisible = false };
    readonly Rectangle _hueMarker = new() { Width = 26, Height = 4, Stroke = Brushes.Black, Fill = Brushes.White, IsHitTestVisible = false };
    readonly Rectangle _newSwatch = new() { Height = 34, Width = 70 };
    readonly TextBox _hex = new() { Width = 90, FontFamily = new FontFamily("Consolas") };
    readonly Slider[] _rgb = new Slider[3];
    readonly TextBox[] _rgbText = new TextBox[3];

    public Color Result { get; private set; }

    public static readonly (string name, Color color)[] Presets =
    {
        ("Blue", Color.FromRgb(0x3C, 0x78, 0xFF)), ("Red", Color.FromRgb(0xD0, 0x20, 0x20)), ("Green", Color.FromRgb(0x30, 0xA0, 0x30)),
        ("Yellow", Color.FromRgb(0xE8, 0xC0, 0x20)), ("Orange", Color.FromRgb(0xF0, 0x80, 0x20)), ("Purple", Color.FromRgb(0x90, 0x40, 0xC0)),
        ("Cyan", Color.FromRgb(0x20, 0xC0, 0xD0)), ("Pink", Color.FromRgb(0xF0, 0x60, 0xB0)), ("White", Color.FromRgb(0xF0, 0xF0, 0xF0)),
        ("Gray", Color.FromRgb(0x80, 0x80, 0x80)), ("Black", Color.FromRgb(0x20, 0x20, 0x20)),
    };

    public ColorPickerWindow(Window owner, Color initial, IEnumerable<string> recent, Action<Color>? preview)
    {
        Owner = owner;
        Title = "Team color";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _old = Result = initial;
        _preview = preview;

        // ---- saturation / value square
        var white = new Rectangle { Width = Size, Height = Size, Fill = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0) };
        var black = new Rectangle { Width = Size, Height = Size, Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) };
        var sv = new Canvas { Width = Size, Height = Size, ClipToBounds = true, Cursor = Cursors.Cross, Background = Brushes.Transparent };
        sv.Children.Add(_hueFill); sv.Children.Add(white); sv.Children.Add(black); sv.Children.Add(_svMarker);
        void PickSv(Point p)
        {
            _s = Math.Clamp(p.X / Size, 0, 1);
            _v = 1 - Math.Clamp(p.Y / Size, 0, 1);
            FromHsv();
        }
        sv.MouseLeftButtonDown += (_, e) => { sv.CaptureMouse(); PickSv(e.GetPosition(sv)); };
        sv.MouseMove += (_, e) => { if (sv.IsMouseCaptured) PickSv(e.GetPosition(sv)); };
        sv.MouseLeftButtonUp += (_, _) => sv.ReleaseMouseCapture();

        // ---- hue bar
        var hueBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        for (int i = 0; i <= 6; i++) hueBrush.GradientStops.Add(new GradientStop(HsvToColor(i * 60 % 360, 1, 1), i / 6.0));
        var hue = new Canvas { Width = 26, Height = Size, Margin = new Thickness(10, 0, 0, 0), Cursor = Cursors.Hand, ClipToBounds = false };
        hue.Children.Add(new Rectangle { Width = 26, Height = Size, Fill = hueBrush, Stroke = Brushes.Gray, StrokeThickness = 0.5 });
        hue.Children.Add(_hueMarker);
        void PickHue(Point p) { _h = Math.Clamp(p.Y / Size, 0, 0.9999) * 360; FromHsv(); }
        hue.MouseLeftButtonDown += (_, e) => { hue.CaptureMouse(); PickHue(e.GetPosition(hue)); };
        hue.MouseMove += (_, e) => { if (hue.IsMouseCaptured) PickHue(e.GetPosition(hue)); };
        hue.MouseLeftButtonUp += (_, _) => hue.ReleaseMouseCapture();

        // ---- right column: old/new, hex, RGB
        var right = new StackPanel { Margin = new Thickness(14, 0, 0, 0), Width = 240 };
        var swatches = new StackPanel { Orientation = Orientation.Horizontal };
        var oldSwatch = new Rectangle { Height = 34, Width = 70, Fill = new SolidColorBrush(initial), Cursor = Cursors.Hand, ToolTip = "Current color (click to go back to it)" };
        oldSwatch.MouseLeftButtonDown += (_, _) => SetColor(_old);
        swatches.Children.Add(Labeled("New", _newSwatch));
        swatches.Children.Add(Labeled("Current", oldSwatch));
        right.Children.Add(swatches);

        var hexRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 6) };
        hexRow.Children.Add(new TextBlock { Text = "Hex", Width = 30, VerticalAlignment = VerticalAlignment.Center });
        hexRow.Children.Add(_hex);
        _hex.TextChanged += (_, _) =>
        {
            if (_updating) return;
            var t = _hex.Text.Trim();
            if (!t.StartsWith('#')) t = "#" + t;
            if (t.Length == 7 && t.Skip(1).All(Uri.IsHexDigit) && TryParse(t) is { } c) SetColor(c, keepHex: true);
        };
        right.Children.Add(hexRow);

        string[] names = { "R", "G", "B" };
        for (int i = 0; i < 3; i++)
        {
            int k = i;
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var label = new TextBlock { Text = names[i], Width = 30, VerticalAlignment = VerticalAlignment.Center };
            _rgbText[i] = new TextBox { Width = 42, Margin = new Thickness(6, 0, 0, 0) };
            _rgb[i] = new Slider { Minimum = 0, Maximum = 255, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(label, Dock.Left);
            DockPanel.SetDock(_rgbText[i], Dock.Right);
            row.Children.Add(label); row.Children.Add(_rgbText[i]); row.Children.Add(_rgb[i]);
            _rgb[i].ValueChanged += (_, _) => { if (!_updating) SetColor(FromSliders()); };
            _rgbText[i].TextChanged += (_, _) =>
            {
                if (_updating || !byte.TryParse(_rgbText[k].Text.Trim(), out var b)) return;
                _rgb[k].Value = b;
            };
            right.Children.Add(row);
        }

        // ---- presets and recent colors
        right.Children.Add(new TextBlock { Text = "Presets", Margin = new Thickness(0, 10, 0, 2), Foreground = Brushes.DimGray });
        right.Children.Add(SwatchRow(Presets.Select(p => (p.name, p.color))));
        var recentColors = recent.Select(r => (r, c: TryParse(r))).Where(x => x.c != null).Select(x => (x.r, x.c!.Value)).Take(10).ToList();
        if (recentColors.Count > 0)
        {
            right.Children.Add(new TextBlock { Text = "Recent", Margin = new Thickness(0, 8, 0, 2), Foreground = Brushes.DimGray });
            right.Children.Add(SwatchRow(recentColors));
        }

        var body = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12) };
        body.Children.Add(new Border { Child = sv, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0.5), VerticalAlignment = VerticalAlignment.Top });
        hue.VerticalAlignment = VerticalAlignment.Top;
        body.Children.Add(hue);
        body.Children.Add(right);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        ok.Click += (_, _) => { DialogResult = true; };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 12, 12) };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);

        var root = new StackPanel();
        root.Children.Add(body);
        root.Children.Add(new TextBlock { Text = "The viewport previews the color while you pick it.", Foreground = Brushes.Gray, Margin = new Thickness(12, 0, 12, 6) });
        root.Children.Add(buttons);
        Content = root;

        Closed += (_, _) => { if (DialogResult != true) _preview?.Invoke(_old); };
        SetColor(initial);
    }

    static FrameworkElement Labeled(string text, FrameworkElement e)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        p.Children.Add(new TextBlock { Text = text, Foreground = Brushes.DimGray, FontSize = 11 });
        p.Children.Add(new Border { Child = e, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0.5) });
        return p;
    }

    UIElement SwatchRow(IEnumerable<(string name, Color color)> colors)
    {
        var wrap = new WrapPanel();
        foreach (var (name, color) in colors)
        {
            var r = new Rectangle { Width = 18, Height = 18, Margin = new Thickness(0, 0, 3, 3), Fill = new SolidColorBrush(color), Stroke = Brushes.Gray, StrokeThickness = 0.5, Cursor = Cursors.Hand, ToolTip = name };
            r.MouseLeftButtonDown += (_, _) => SetColor(color);
            wrap.Children.Add(r);
        }
        return wrap;
    }

    Color FromSliders() => Color.FromRgb((byte)_rgb[0].Value, (byte)_rgb[1].Value, (byte)_rgb[2].Value);

    void FromHsv() => SetColor(HsvToColor(_h, _s, _v), fromHsv: true);

    void SetColor(Color c, bool fromHsv = false, bool keepHex = false)
    {
        if (_updating) return;
        _updating = true;
        Result = c;
        if (!fromHsv)
        {
            var (h, s, v) = ColorToHsv(c);
            if (s > 0 && v > 0) _h = h; // keep the hue for grays and black
            if (v > 0) _s = s;
            _v = v;
        }
        _hueFill.Fill = new SolidColorBrush(HsvToColor(_h, 1, 1));
        Canvas.SetLeft(_svMarker, _s * Size - 6);
        Canvas.SetTop(_svMarker, (1 - _v) * Size - 6);
        _svMarker.Stroke = _v > 0.6 && _s < 0.4 ? Brushes.Black : Brushes.White;
        Canvas.SetLeft(_hueMarker, 0);
        Canvas.SetTop(_hueMarker, _h / 360 * Size - 2);
        _newSwatch.Fill = new SolidColorBrush(c);
        if (!keepHex) _hex.Text = Hex(c);
        byte[] ch = { c.R, c.G, c.B };
        for (int i = 0; i < 3; i++) { _rgb[i].Value = ch[i]; _rgbText[i].Text = ch[i].ToString(); }
        _updating = false;
        _preview?.Invoke(c);
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color? TryParse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        try { return ColorConverter.ConvertFromString(s.Trim()) is Color c ? Color.FromRgb(c.R, c.G, c.B) : null; } catch { return null; }
    }

    static Color HsvToColor(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x),
            < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    static (double h, double s, double v) ColorToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max, max);
    }
}
