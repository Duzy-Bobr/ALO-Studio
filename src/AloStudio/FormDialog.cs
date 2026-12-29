using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AloStudio;

/// <summary>A small dialog built from a list of fields. Used for every prompt in the app.</summary>
public sealed class FormDialog : Window
{
    public abstract record Field(string Key, string Label);
    public sealed record Text(string Key, string Label, string Value = "", bool Multiline = false, bool Folders = false) : Field(Key, Label);
    public sealed record Number(string Key, string Label, float Value) : Field(Key, Label);
    public sealed record Vector(string Key, string Label, float X, float Y, float Z) : Field(Key, Label);
    public sealed record Check(string Key, string Label, bool Value) : Field(Key, Label);
    public sealed record Choice(string Key, string Label, string[] Options, string Value) : Field(Key, Label);
    public sealed record Note(string Message) : Field("", "");

    readonly Dictionary<string, Func<object?>> _getters = new();
    public Dictionary<string, object?> Values { get; } = new();
    /// <summary>Presses OK or Cancel (for automated checks).</summary>
    internal Action<bool> Finish { get; }

    public FormDialog(Window owner, string title, IEnumerable<Field> fields, string okText = "OK")
    {
        Owner = owner;
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        MinWidth = 360;

        var grid = new Grid { Margin = new Thickness(14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });
        int row = 0;
        Control? first = null;

        foreach (var f in fields)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (f is Note n)
            {
                var tb = new TextBlock { Text = n.Message, TextWrapping = TextWrapping.Wrap, MaxWidth = 420, Margin = new Thickness(0, 0, 0, 8), Foreground = System.Windows.Media.Brushes.DimGray };
                Grid.SetRow(tb, row); Grid.SetColumnSpan(tb, 2);
                grid.Children.Add(tb);
                row++;
                continue;
            }
            var label = new TextBlock { Text = f.Label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 10, 3) };
            Grid.SetRow(label, row);
            grid.Children.Add(label);
            FrameworkElement editor;
            switch (f)
            {
                case Text t:
                {
                    var box = new TextBox { Text = t.Value, Margin = new Thickness(0, 3, 0, 3), AcceptsReturn = t.Multiline, MinHeight = t.Multiline ? 90 : 0, MinWidth = t.Multiline ? 460 : 0, VerticalScrollBarVisibility = t.Multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled, VerticalContentAlignment = t.Multiline ? VerticalAlignment.Top : VerticalAlignment.Center };
                    _getters[t.Key] = () => box.Text;
                    editor = box; first ??= box;
                    if (t.Folders)
                    {
                        var add = new Button { Content = "Add folder...", HorizontalAlignment = HorizontalAlignment.Left };
                        add.Click += (_, _) =>
                        {
                            var pick = new Microsoft.Win32.OpenFolderDialog { Multiselect = true };
                            if (pick.ShowDialog(this) != true) return;
                            box.Text = string.Join(Environment.NewLine, box.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Concat(pick.FolderNames));
                        };
                        var stack = new StackPanel();
                        stack.Children.Add(box);
                        stack.Children.Add(add);
                        editor = stack;
                    }
                    break;
                }
                case Number num:
                {
                    var box = new TextBox { Text = Fmt.F(num.Value), Margin = new Thickness(0, 3, 0, 3) };
                    _getters[num.Key] = () => Fmt.TryF(box.Text, out var v) ? v : null;
                    editor = box; first ??= box;
                    break;
                }
                case Vector vec:
                {
                    var box = new TextBox { Text = $"{Fmt.F(vec.X)} {Fmt.F(vec.Y)} {Fmt.F(vec.Z)}", Margin = new Thickness(0, 3, 0, 3), ToolTip = "Three numbers separated by spaces" };
                    _getters[vec.Key] = () => Fmt.TryVec(box.Text, 3, out var v) ? new System.Numerics.Vector3(v[0], v[1], v[2]) : null;
                    editor = box; first ??= box;
                    break;
                }
                case Check c:
                {
                    var box = new CheckBox { IsChecked = c.Value, Margin = new Thickness(0, 5, 0, 5), VerticalAlignment = VerticalAlignment.Center };
                    _getters[c.Key] = () => box.IsChecked == true;
                    editor = box;
                    break;
                }
                case Choice ch:
                {
                    var box = new ComboBox { ItemsSource = ch.Options, SelectedItem = ch.Value, Margin = new Thickness(0, 3, 0, 3), IsEditable = false };
                    _getters[ch.Key] = () => box.SelectedItem as string;
                    editor = box; first ??= box;
                    break;
                }
                default: continue;
            }
            Grid.SetRow(editor, row); Grid.SetColumn(editor, 1);
            grid.Children.Add(editor);
            row++;
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var ok = new Button { Content = okText, IsDefault = true, MinWidth = 80 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Margin = new Thickness(0, 0, 0, 4) };
        void Accept()
        {
            foreach (var (k, g) in _getters)
            {
                var v = g();
                if (v == null) { MessageBox.Show(this, $"Please enter a valid value for \"{fields.First(f => f.Key == k).Label}\".", Title); return; }
                Values[k] = v;
            }
            DialogResult = true;
        }
        ok.Click += (_, _) => Accept();
        Finish = accept => { if (accept) Accept(); else DialogResult = false; };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(buttons, row); Grid.SetColumnSpan(buttons, 2);
        grid.Children.Add(buttons);
        MaxHeight = SystemParameters.WorkArea.Height * 0.9;
        Content = new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Loaded += (_, _) => { if (first is TextBox tb) { tb.Focus(); tb.SelectAll(); } else first?.Focus(); };
    }

    public static Dictionary<string, object?>? Show(Window owner, string title, params Field[] fields)
    {
        var d = new FormDialog(owner, title, fields);
        return d.ShowDialog() == true ? d.Values : null;
    }

    public static string? Ask(Window owner, string title, string label, string value)
        => Show(owner, title, new Text("v", label, value)) is { } r ? (string)r["v"]! : null;
}

/// <summary>Lists the models inside the configured MEG archives so one can be opened.</summary>
public sealed class MegBrowser : Window
{
    public (AloCore.MegArchive meg, AloCore.MegArchive.Entry entry)? Result { get; private set; }

    public MegBrowser(Window owner, IReadOnlyList<(AloCore.MegArchive meg, AloCore.MegArchive.Entry entry)> items)
    {
        Owner = owner;
        Title = "Open model from MEG archive";
        Width = 620; Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var filter = new TextBox { Margin = new Thickness(8) };
        var list = new ListBox { Margin = new Thickness(8, 0, 8, 8) };
        var all = items.Select(i => (label: $"{System.IO.Path.GetFileName(i.entry.Name)}    ({System.IO.Path.GetFileName(i.meg.Path)})", item: i))
                       .OrderBy(x => x.label, StringComparer.OrdinalIgnoreCase).ToList();
        void Refresh()
        {
            var f = filter.Text.Trim();
            list.ItemsSource = all.Where(x => f.Length == 0 || x.label.Contains(f, StringComparison.OrdinalIgnoreCase)).Select(x => x.label).Take(3000).ToList();
        }
        filter.TextChanged += (_, _) => Refresh();
        void Accept()
        {
            if (list.SelectedItem is string s) { Result = all.First(x => x.label == s).item; DialogResult = true; }
        }
        list.MouseDoubleClick += (_, _) => Accept();
        list.KeyDown += (_, e) => { if (e.Key == Key.Enter) Accept(); };
        var open = new Button { Content = "Open", IsDefault = true, MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 0, 8, 8) };
        open.Click += (_, _) => Accept();
        var dock = new DockPanel();
        DockPanel.SetDock(filter, Dock.Top);
        DockPanel.SetDock(open, Dock.Bottom);
        dock.Children.Add(filter);
        dock.Children.Add(open);
        dock.Children.Add(list);
        Content = dock;
        Refresh();
        Loaded += (_, _) => filter.Focus();
    }
}
