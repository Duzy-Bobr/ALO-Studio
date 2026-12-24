using System.IO;
using AloCore;

namespace AloStudio;

public enum SelKind { None, Bone, Mesh, SubMesh, Light, Proxy }

/// <summary>What is selected. Objects are referenced directly (stable across bone re-sorting); bones by index.</summary>
public readonly record struct Selection(SelKind Kind, int Bone = -1, SceneObject? Object = null, int SubMesh = -1, Proxy? Proxy = null)
{
    public static readonly Selection None = new(SelKind.None);
    public static Selection OfBone(int b) => new(SelKind.Bone, Bone: b);
    public static Selection OfObject(SceneObject o) => new(o is Mesh ? SelKind.Mesh : SelKind.Light, Object: o);
    public static Selection OfSubMesh(Mesh m, int i) => new(SelKind.SubMesh, Object: m, SubMesh: i);
    public static Selection OfProxy(Proxy p) => new(SelKind.Proxy, Proxy: p);

    /// <summary>The bone the gizmo manipulates for this selection, or -1.</summary>
    public int GizmoBone(AloModel m) => Kind switch
    {
        SelKind.Bone => Bone,
        SelKind.Mesh or SelKind.Light or SelKind.SubMesh => Object?.Bone ?? -1,
        SelKind.Proxy => Proxy?.Bone ?? -1,
        _ => -1,
    } is var b && b >= 0 && b < m.Bones.Count ? b : -1;
}

public enum ChangeKind { Transforms, Properties, Structure, Geometry, Everything }

/// <summary>The open model plus undo/redo history and change notifications.</summary>
public sealed class Document
{
    public AloModel Model { get; private set; }
    public string? Path { get; set; }
    public bool Dirty { get; private set; }

    readonly Stack<(AloModel model, string what)> _undo = new();
    readonly Stack<(AloModel model, string what)> _redo = new();
    const int MaxUndo = 60;

    /// <summary>Raised after any change; the argument says how much of the view needs refreshing.</summary>
    public event Action<ChangeKind>? Changed;

    public Document(AloModel model, string? path)
    {
        Model = model;
        Path = path;
    }

    public static Document NewModel()
    {
        var m = new AloModel();
        m.Bones.Add(new Bone { Name = "Root" });
        return new Document(m, null) { Dirty = true };
    }

    public string Title => (Path != null ? System.IO.Path.GetFileName(Path) : "Untitled.alo") + (Dirty ? " *" : "");
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoText => _undo.Count > 0 ? _undo.Peek().what : null;
    public string? RedoText => _redo.Count > 0 ? _redo.Peek().what : null;

    /// <summary>Records the current state so the next change can be undone.</summary>
    public void Checkpoint(string what)
    {
        _undo.Push((Model.Clone(), what));
        _redo.Clear();
        if (_undo.Count > MaxUndo)
        {
            var keep = _undo.Take(MaxUndo).Reverse().ToList();
            _undo.Clear();
            foreach (var k in keep) _undo.Push(k);
        }
    }

    /// <summary>Runs an edit with an undo checkpoint and a change notification.</summary>
    public void Edit(string what, ChangeKind kind, Action<AloModel> action)
    {
        Checkpoint(what);
        try { action(Model); }
        catch
        {
            // roll back a half-applied edit
            Model = _undo.Pop().model;
            Changed?.Invoke(ChangeKind.Everything);
            throw;
        }
        MarkChanged(kind);
    }

    public void MarkChanged(ChangeKind kind)
    {
        Dirty = true;
        Changed?.Invoke(kind);
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        var (m, what) = _undo.Pop();
        _redo.Push((Model, what));
        Model = m;
        Dirty = true;
        Changed?.Invoke(ChangeKind.Everything);
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        var (m, what) = _redo.Pop();
        _undo.Push((Model, what));
        Model = m;
        Dirty = true;
        Changed?.Invoke(ChangeKind.Everything);
    }

    public void Save(string path, bool backup)
    {
        if (backup && File.Exists(path))
        {
            var bak = path + ".bak";
            if (!File.Exists(bak)) File.Copy(path, bak);
        }
        AloFile.Save(Model, path);
        Path = path;
        Dirty = false;
        Changed?.Invoke(ChangeKind.Properties);
    }
}
