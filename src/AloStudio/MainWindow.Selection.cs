using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AloCore;

namespace AloStudio;

/// <summary>Several bones selected at once. <see cref="_sel"/> is the one clicked last: it carries the gizmo.</summary>
public partial class MainWindow
{
    /// <summary>Ids of the selected bones, last clicked at the end. Ids survive undo and re-sorting, indices do not. Empty if no bone is selected.</summary>
    List<int> _selIds = new();
    /// <summary>Where a Shift+click range in the list starts.</summary>
    int _rangeStartId = -1;
    readonly List<TreeViewItem> _marked = new();
    static readonly Brush GroupBrush = Frozen(Color.FromRgb(255, 232, 150));

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    List<int> SelectedBones => Model is { } m ? _selIds.Select(id => m.Bones.FindIndex(b => b.Id == id)).Where(i => i >= 0).ToList() : new();
    bool ManySelected => _selIds.Count > 1;

    static bool IsHardpoint(string name) => name.StartsWith("HP_", StringComparison.OrdinalIgnoreCase) && !name.Contains("EMITDAMAGE", StringComparison.OrdinalIgnoreCase);

    void ShowSelectionInView() => _view.SetSelection(_sel, SelectedBones);

    void Select(Selection sel, bool fromTree)
    {
        if (ManySelected) Status(sel.Kind == SelKind.None ? "Nothing selected." : "Ready."); // the bone count no longer applies
        _selIds.Clear();
        if (sel.Kind == SelKind.Bone && Model != null && sel.Bone >= 0 && sel.Bone < Model.Bones.Count) _selIds.Add(Model.Bones[sel.Bone].Id);
        _rangeStartId = _selIds.Count > 0 ? _selIds[0] : -1;
        SetPrimary(sel, fromTree);
    }

    /// <summary>Selects bones together; the last one carries the gizmo.</summary>
    void SelectBones(IEnumerable<int> bones, bool fromTree)
    {
        var m = Model;
        if (m == null) return;
        var list = bones.Distinct().ToList();
        if (list.Count < 2) { Select(list.Count == 1 ? Selection.OfBone(list[0]) : Selection.None, fromTree); return; }
        _selIds = list.Select(b => m.Bones[b].Id).ToList();
        if (!_selIds.Contains(_rangeStartId)) _rangeStartId = _selIds[^1];
        SetPrimary(Selection.OfBone(list[^1]), fromTree);
        int hp = list.Count(b => IsHardpoint(m.Bones[b].Name));
        Status($"{list.Count} bones selected" + (hp > 0 ? $", {hp} of them hardpoints." : "."));
    }

    void SetPrimary(Selection sel, bool fromTree)
    {
        _sel = sel;
        if (Model != null) _key = SelKey.Capture(sel, Model);
        ShowSelectionInView();
        SelectInTree(sel, scroll: !fromTree);
        ShowProperties();
    }

    void ToggleBone(int bone, bool fromTree)
    {
        var bones = SelectedBones;
        if (!bones.Remove(bone)) bones.Add(bone);
        if (Model != null) _rangeStartId = Model.Bones[bone].Id;
        SelectBones(bones, fromTree);
    }

    void OnBoxSelected(IReadOnlyList<int> bones, bool add)
    {
        if (!_settings.ShowBones) { Status("Bone markers are hidden, so the box has nothing to select. Turn on View > Show Bones."); return; }
        if (add && bones.Count == 0) return;
        SelectBones(add ? SelectedBones.Except(bones).Concat(bones) : bones, fromTree: false);
    }

    /// <summary>Finds the selected bones again after an edit or undo. The group survives as long as one of its bones does.</summary>
    void KeepGroup(AloModel m)
    {
        if (ManySelected)
        {
            var left = SelectedBones;
            _selIds = left.Select(b => m.Bones[b].Id).ToList();
            if (left.Count > 0 && (_sel.Kind != SelKind.Bone || !left.Contains(_sel.Bone))) _sel = Selection.OfBone(left[^1]);
            if (left.Count > 0) return;
        }
        _selIds.Clear();
        if (_sel.Kind == SelKind.Bone) _selIds.Add(m.Bones[_sel.Bone].Id);
    }

    void SelectHardpoints_Click(object s, RoutedEventArgs e)
    {
        var m = Model;
        if (m == null) return;
        var hp = Enumerable.Range(0, m.Bones.Count).Where(i => IsHardpoint(m.Bones[i].Name) && !_view.HiddenBoneIds.Contains(m.Bones[i].Id)).ToList();
        if (hp.Count == 0) { Status("This model has no visible HP_ bones."); return; }
        SelectBones(hp, fromTree: false);
    }

    void BoxSelect_Toggled(object s, RoutedEventArgs e)
    {
        _view.BoxArmed = BoxSelectButton.IsChecked == true;
        if (_view.BoxArmed) Status("Drag a box around bone markers in the 3D view (hold Ctrl to add to the selection).");
    }

    // ================================================================ list

    void Tree_PreviewMouseLeftButtonDown(object s, MouseButtonEventArgs e)
    {
        TreeViewItem? item = null;
        for (var d = e.OriginalSource as DependencyObject; d != null && d != Tree; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is ToggleButton) return; // expander or visibility checkbox
            if (d is TreeViewItem t) { item = t; break; }
        }
        if (item != null && ListClick(item, Keyboard.Modifiers.HasFlag(ModifierKeys.Control), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))) e.Handled = true;
    }

    /// <summary>Clicks that select several bones, or go back to one. Returns false if the list should handle the click itself.</summary>
    bool ListClick(TreeViewItem item, bool ctrl, bool shift)
    {
        if (Model is not { } m || item.Tag is not Selection { Kind: SelKind.Bone } sel) return false;
        if (!ctrl && !shift)
        {
            // the list sees no change when its current row is clicked again
            if (ManySelected && _sel.Equals(sel)) Select(sel, fromTree: true);
            return false;
        }

        _treeSync = true;
        item.Focus(); // otherwise Delete would still go to a text box
        _treeSync = false;

        if (!shift) { ToggleBone(sel.Bone, fromTree: true); return true; }

        var rows = VisibleBones(Tree.Items).ToList();
        int from = rows.FindIndex(b => m.Bones[b].Id == _rangeStartId), to = rows.IndexOf(sel.Bone);
        if (from < 0) from = to;
        var range = rows.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1);
        if (from > to) range.Reverse();
        SelectBones(ctrl ? SelectedBones.Except(range).Concat(range) : range, fromTree: true);
        return true;
    }

    static IEnumerable<int> VisibleBones(ItemCollection items)
    {
        foreach (var item in items.OfType<TreeViewItem>())
        {
            if (item.Tag is Selection { Kind: SelKind.Bone } sel) yield return sel.Bone;
            if (!item.IsExpanded) continue;
            foreach (int b in VisibleBones(item.Items)) yield return b;
        }
    }

    void MarkGroupInTree()
    {
        foreach (var item in _marked) item.ClearValue(BackgroundProperty);
        _marked.Clear();
        if (!ManySelected) return;
        foreach (int b in SelectedBones)
            if (_treeItems.TryGetValue($"B:{b}", out var item)) { item.Background = GroupBrush; _marked.Add(item); }
    }

    // ================================================================ group panel and commands

    void GroupPanel(AloModel m, List<int> bones)
    {
        var hardpoints = bones.Where(b => IsHardpoint(m.Bones[b].Name)).ToList();
        Header($"{bones.Count} bones selected", $"{hardpoints.Count} hardpoint(s)");
        Props.Children.Add(new TextBlock
        {
            Text = $"The gizmo moves and rotates all of them together, around {m.Bones[_sel.Bone].Name}. Select a single bone to rename it or type in exact values.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 4),
        });
        Section("Actions");
        if (hardpoints.Count > 0 && hardpoints.Count < bones.Count)
            Buttons(("Keep only hardpoints", () => SelectBones(hardpoints, fromTree: false), "Takes all other bones out of the selection"));
        Buttons(("Export hardpoint XML...", () => ExportHardpoints_Click(this, new RoutedEventArgs()), "Ctrl+H"),
                ("Duplicate", () => Duplicate_Click(this, new RoutedEventArgs()), "Copies the bones with their children, meshes, proxies and turrets (Ctrl+D)"),
                ("Delete", () => Delete_Click(this, new RoutedEventArgs()), "Del"),
                ("Frame", () => _view.FrameSelection(), "F"));
        LinkList("Selected (click to select only this one)", bones.Select(b => ("◆ " + m.Bones[b].Name, Selection.OfBone(b))));
    }

    void DuplicateGroup(AloModel m)
    {
        var tops = BoneGroup.Topmost(m, SelectedBones);
        var copies = new List<int>();
        if (Edit($"Duplicate {tops.Count} bone(s)", ChangeKind.Structure, mm =>
                { foreach (int b in tops) copies.Add(Editing.DuplicateBone(mm, b, withChildren: true, withAttachments: true)); }))
            SelectBones(copies, fromTree: false);
    }

    void DeleteGroup(AloModel m)
    {
        var bones = SelectedBones;
        var group = bones.ToHashSet();
        if (bones.Any(b => m.Bones[b].Parent < 0)) { MessageBox.Show(this, "The root bone is part of the selection and cannot be deleted. Ctrl+click it to take it out.", "Delete bones"); return; }
        int kids = bones.Sum(b => m.Children(b).Count(c => !group.Contains(c)));
        int objs = m.Objects.Count(o => group.Contains(o.Bone)), proxies = m.Proxies.Count(p => group.Contains(p.Bone));
        int anims = _anims.Count(a => _selIds.Any(a.Drives));
        if (App.SnapLog == null && MessageBox.Show(this,
                $"Delete {bones.Count} bones?\n\n{string.Join(", ", bones.Take(12).Select(b => m.Bones[b].Name))}{(bones.Count > 12 ? $" and {bones.Count - 12} more" : "")}\n\n" +
                $"{kids} other child bone(s) and {objs} mesh(es)/light(s) move to the parent and keep their position.\n{proxies} proxy(ies) on them are deleted." +
                (anims > 0 ? $"\n{anims} animation(s) move these bones; their tracks are removed when you save." : ""),
                "Delete bones", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var refs = bones.Select(b => m.Bones[b]).ToList();
        if (Edit($"Delete {refs.Count} bones", ChangeKind.Structure, mm => { foreach (var b in refs) Editing.DeleteBone(mm, mm.Bones.IndexOf(b)); }))
            Select(Selection.None, false);
    }
}
