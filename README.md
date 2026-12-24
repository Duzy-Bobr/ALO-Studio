# EaW ALO Studio

A viewer and editor for Alamo `.ALO` models from Star Wars: Empire at War and Forces of Corruption.
It does what alo-viewer (viewing) and Astromech (editing bones, proxies and shaders) did as separate tools,
and adds editing in the 3D view and mesh creation.

Run `dist\AloStudio.exe` (needs the .NET 8 Desktop Runtime), or use it to open a model from Explorer.

## What it does

### Viewing
- Textured 3D view with a team-color preview for colorize shaders, additive and alpha materials, and both triangle faces drawn.
  View > Team Color opens a color picker (color square, hue bar, RGB, hex, presets and recent colors) that updates
  the viewport while you pick.
- Textures are looked up the way the game does it: the mod's own `Data\Art\Textures` and MEG archives, then those of
  its parent mods, then the game's. MEG archives follow `megafiles.xml`. Texture names ending in `.tga` also match
  `.dds` files. The model panel lists every texture and, in its tooltip, where it was found.
- Submods that use textures from the mod they build on: Tools > Parent Mods takes Steam Workshop IDs or mod folders,
  and parents listed in a mod's `modinfo.json` are used automatically. The same dialog can search all installed mods
  for the missing textures and add the mods that have them.
- Models can be opened straight from the game's MEG archives (File > Open from MEG).
- The skeleton is drawn on top of the geometry. Hardpoints (`HP_`) are magenta, bones with proxies orange,
  and bones carrying meshes green. Bone name labels can be switched on with N.
- Hidden, shadow and collision meshes can be toggled. Skinned (RSkin) meshes are drawn in their bind pose.

### Editing bones and proxies
- Move and rotate gizmo in the viewport (W / E). Ctrl snaps to 1 unit or 15°. The gizmo can use local or world axes,
  and an option keeps child bones in place while you move their parent.
- The side panel takes exact position, rotation and scale, local or world.
- Bones can be added, duplicated (with children, meshes and proxies), renamed, reparented (keeping their world
  position) and deleted. A deleted bone hands its children and meshes to its parent without moving them.
- Proxies can be added, edited and deleted (name, bone, hidden, alt-decrease-stay-hidden).

### Editing and creating meshes
- OBJ import as a new mesh: Y-up/Z-up conversion, scale, one sub-mesh per OBJ material, `map_Kd` becomes BaseTexture,
  tangents are generated, and sub-meshes split automatically at 65,536 vertices.
- Box, plane, cylinder and sphere meshes.
- Meshes can be copied from another ALO. Rigid meshes keep their position; skinned meshes are remapped to bones
  with the same names.
- Duplicate, delete, flip faces, transform vertices, move the pivot to the mesh center, attach to another bone
  without moving, and set the hidden and collidable flags.
- Shaders come from the stock Alamo list with real default parameters. Switching shaders keeps matching parameters and
  textures and updates the vertex format. Every material parameter is editable.
- One mesh or the whole model can be exported to OBJ.

### Hardpoints
- Every hardpoint, fire point and muzzle bone (`HP_*`, `FP*`, `Muzzle*`) shows its aim as an orange arrow along local +X,
  with short green and blue ticks for Y and Z (View > Show Hardpoint Orientation). The shipped models use +X: on
  869 of 1,468 rotated hardpoint bones it points away from the hull, far more often than any other axis.
- Rotate mode (E) has the three axis rings, an outer ring that turns around the view direction, and a trackball when
  you drag inside the gizmo. Ctrl snaps to 15°.
- The bone panel shows the aim as world yaw, pitch and roll, which you can edit, and has buttons for Aim outward,
  Aim at camera, Aim along view and Level.
- Tools > Export Hardpoint XML (Ctrl+H) writes the `<HardPoints>` format EaW reads. The type is guessed from the
  bone name (TBL/LC laser, IC ion, MIS missile, TORP torpedo, SPAWN bay, S shield, E engine, T special). Fire bones
  and `*COLL` meshes are found by name. Each hardpoint is a row in an editable grid with a live
  preview. The result can be copied, saved as a new file, or appended to an existing hardpoint file (with a `.bak`,
  and names that already exist are skipped). The default values are the most common ones per type in real hardpoint files.
- Under the grid, the export window adds up the health of the selected hardpoints, in total and per type. If you enter
  the unit's hull health, it also shows hull plus hardpoints and the hardpoints' share. None of this goes into the XML.
- `Damage_Particles` is filled from the model's damage proxies (hidden `P_HP_..._DAMAGE`-style proxies; the visible
  `PI_DAMAGE_ELEC` hull sparks are left out). A proxy below the hardpoint bone wins, then an `*EMITDAMAGE` bone below
  it or named after it, then a free-standing damage proxy that is clearly closer to this hardpoint than to any other
  (marked "check"). The Damage match column says which rule found each one, and the drop-down lists every damage bone.
  Many models give all damage bones the same name, so an XML name cannot pick one of them. The window warns about
  that, and "Give damage bones unique names" renames them to `<hardpoint>_EMITDAMAGE` (undoable; save the model).

### Bone visibility
- Each bone in the list has a checkbox that hides it in the view together with its child bones (Ctrl+click hides
  only that bone) and the meshes attached to them. This only affects the view; the file's own Visible flag is in
  the bone panel.
- The View menu also has Bone Markers: Hardpoints Only, Show All Bones and Hide All Bones.

### Animations (.ALA)
- Every `MODEL_*.ALA` next to the model appears in the animation bar under the viewport. For models opened from a
  MEG, the animations come from the MEG archives. You can play and pause (Space), scrub, change the speed, or go
  back to the bind pose.
- Skinned meshes deform on the CPU, rigid meshes follow their bones, and bone visibility tracks hide attached meshes.
- Animations stay linked to the model's bones. When you save, they are rewritten for renamed, re-sorted and deleted
  bones (tracks of deleted bones are dropped) and for Scale Model. Files that did not change are left alone; changed
  files get a one-time `.bak`. Save As under a new name offers to write `NEWNAME_*.ALA` copies.
- Moving, rotating or scaling an animated bone carries the change into its tracks, so an idle animation no longer
  snaps the bone back to where it was. Every key gets the same change the bone got (in the parent's space); the motion
  itself stays as it was. A pure move only changes the track's offset. A rotation rewrites that track's rotation
  keys and repacks its translations. Other tracks are not touched. The bone panel shows how many animations drive the
  selected bone, and the preview plays the animations as they will be saved.
- Both ALA format versions (v1 with per-bone data, v2 with shared data blocks) are read and written back unchanged.

### Model tools
- Undo and redo (60 steps), validation (missing bones, RSkin shaders without skin data, more than 24 skin bones,
  vertex limits and more), scaling the whole model, rebuilding collision trees, recomputing tangents.
- The first save keeps a `.bak` of the original file.

## File format safety

Data you did not edit is written back byte for byte. `tools\AloCheck` loads and re-saves every ALO and ALA it finds
and compares the bytes. All 7,829 models and 15,948 animations in the local EaW/FoC install and mods come back
identical, except one model that is already corrupt on disk; the loader reports that one as a warning. Particle
systems (ALOs that are not models) are refused.

### Collision trees (chunk 0x1200)

Collidable meshes carry a bounding-volume tree per sub-mesh that the game uses for hit detection. Editing the geometry
without rebuilding it breaks collision, so ALO Studio rebuilds the tree on save for every edited collidable sub-mesh.
The layout below was worked out from the shipped models:

| chunk  | content |
|--------|---------|
| 0x1201 | mini chunks: 0 = box min (float3), 1 = box max (float3), 2 = node count, 3 = triangle count |
| 0x1202 | nodes, 10 bytes each: 6 bytes box (min xyz, max xyz) quantized 0..255 relative to the parent node's box, `u16 count` (0 = inner node), `u16 index` (inner: first of two consecutive children; leaf: start in 0x1203) |
| 0x1203 | `u16` triangle indices, grouped per leaf (the shipped models use 1-2 triangles per leaf) |

## Building

```powershell
dotnet build AloStudio.sln -c Release
```

```powershell
dotnet publish src/AloStudio -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

Regression checks:

```powershell
dotnet run --project tools/AloCheck -c Release -- "C:\Program Files (x86)\Steam\steamapps\common\Star Wars Empire at War"
```

```powershell
dotnet run --project tools/AloCheck -c Release -- --selftest "path\to\model.alo" "path\to\corruption\Data"
```

```powershell
dotnet run --project tools/AloCheck -c Release -- --ala "C:\Program Files (x86)\Steam\steamapps\common\Star Wars Empire at War"
```

```powershell
dotnet run --project tools/AloCheck -c Release -- --animsync "path\to\model.alo"
```

```powershell
dotnet run --project tools/AloCheck -c Release -- --animrebase "path\to\model.alo or folder"
```

## Layout

- `src/AloCore`: format library with no UI (chunk reader/writer, model, editing operations, collision trees, animations, OBJ, MEG, DDS/TGA, hardpoint XML).
- `src/AloStudio`: the WPF application.
- `tools/AloCheck`: round-trip, editing and animation regression tests.

## Credits

The ALO structure follows alo-viewer by GlyphX Tools (MIT, see `THIRD-PARTY-alo-viewer-LICENSE.txt`), and the app icon
comes from that project. The editing workflow is modeled on Astromech. No Astromech (GPL) code is included.

## Not yet supported

- Editing animation keyframes or creating new animations.
- Reparenting an animated bone carries its rest offset into the tracks, but the motion is only exact when neither
  the old nor the new parent moves in that animation.
- Non-uniform scale on an animated bone is carried over approximately (tracks only hold uniform scale per key).
- Painting skin weights or building skinned meshes from scratch (imported meshes are rigid).
- Game shaders: the viewport uses simple lit materials as a preview.
