using System.Windows;
using AloCore;

namespace AloStudio;

/// <summary>Weapons taken from other models. The work is done by <see cref="WeaponSwap"/>.</summary>
public partial class MainWindow
{
    WeaponWindow? _weapon;
    string _weaponMuzzle = WeaponSwap.DefaultMuzzle;
    /// <summary>Set once a weapon was added to a model from disk: the next save must not land on the original.</summary>
    bool _saveUnderNewName;

    void Weapon_Click(object s, RoutedEventArgs e)
    {
        if (Model == null) return;
        if (_weapon != null) { _weapon.Activate(); return; }
        int bone = _sel.GizmoBone(Model);
        _weapon = new WeaponWindow(this, () => Model!, _doc!.Path, _textures, _settings, _view, bone,
            (what, action) => Edit(what, ChangeKind.Structure, action), SelectWeaponBone, () => ApplyWeapon());
        _weapon.Closed += (_, _) =>
        {
            _weaponMuzzle = _weapon?.MuzzleName ?? _weaponMuzzle;
            _weapon = null;
            if (Model != null && WeaponSwap.IsPending(Model)) Status("The weapon is not applied yet. Create > Weapon from another Model continues, Undo removes it.");
        };
        _weapon.Show();
    }

    void SelectWeaponBone(int bone)
    {
        if (bone < 0) return;
        // the muzzle has to follow the weapon
        if (_settings.KeepChildrenInPlace) { _settings.KeepChildrenInPlace = false; KeepChildrenBox.IsChecked = false; }
        StopPlayback(resetPose: true); // the gizmo works in the bind pose
        Select(Selection.OfBone(bone), false);
    }

    bool ApplyWeapon()
    {
        var name = _weapon?.MuzzleName ?? _weaponMuzzle;
        var target = Model!.Bones[Model.Bones[WeaponSwap.Holder(Model)].Parent];
        if (!Edit("Apply weapon", ChangeKind.Structure, m => WeaponSwap.Apply(m, name))) return false;
        _saveUnderNewName = _doc!.Path != null;
        Select(Selection.OfBone(Model.Bones.IndexOf(target)), false);
        Status($"The weapon is on {target.Name}. Save writes the model and its animations under a new name.");
        return true;
    }

    /// <summary>A half-placed weapon would leave a helper bone in the file.</summary>
    bool FinishWeaponBeforeSaving()
    {
        if (Model == null || !WeaponSwap.IsPending(Model)) return true;
        if (App.SnapLog == null && MessageBox.Show(this, "The weapon you are placing is not applied yet. Apply it and save?", "Save", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return false;
        return ApplyWeapon();
    }
}
