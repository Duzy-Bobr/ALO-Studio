# EaW ALO Studio

A viewer and editor for Alamo `.ALO` models from Star Wars: Empire at War and Forces of Corruption.
It does what alo-viewer (viewing) and Astromech (editing bones, proxies and shaders) did as separate tools,
and adds editing in the 3D view and mesh creation.

Download `AloStudio.exe` from the [latest release](https://github.com/Duzy-Bobr/ALO-Studio/releases/latest) and run it.
It needs 64-bit Windows 10 or 11; .NET does not have to be installed. You can also use it to open a model from Explorer.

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
- Tools > Game & Texture Folders takes game or mod folders, their `Data` folders, and any other folder with textures in it.
- The axis cross at the top right shows how the view is turned. Click an axis to look exactly along it, click it again for
  the opposite side, or drag the cross to orbit.
- Models can be opened straight from the game's MEG archives (File > Open from MEG).
- The skeleton is drawn on top of the geometry. Hardpoints (`HP_`) are magenta, bones with proxies orange,
  and bones carrying meshes green. Bone name labels can be switched on with N.
- Hidden, shadow and collision meshes can be toggled. Skinned (RSkin) meshes are drawn in their bind pose.

### Proxy effects
- The particle effects of proxies (engine glows, smoke, fire, sparks) play in the main view at their bone and follow it
  while you move or rotate it. View > Show Proxy Effects (P) turns them off.
- Hidden, `_ALT` and hardpoint damage proxies only play when they are selected, or all at once with
  View > Proxy Effects: Include Hidden and Damage.
- Effects are looked up like textures: `Art\Models` and the MEGs of the mod, its parent mods and the game. The proxy panel
  shows which file was found or that it is missing.
- It is a preview: heat distortion, weather and shadow emitters are not drawn, effects ignore wind, and an effect that
  burns out starts again after a second.

### Particle and projectile editor
- Tools > Particle and Projectile Editor (Ctrl+E) views and edits particle effects. Opening a particle `.alo`, or
  "Edit effect..." on a proxy, leads there too.
- Projectile... lists the projectiles in the XML of the mod and the game and shows the chosen one in flight, with its model,
  trail and glow. Its hit, shield and end-of-range effects are listed next to it. Bolts drawn by the game itself
  (`Projectile_Custom_Render`) have no particle file; their look is set in the XML.
- The flight speed is `Max_Speed` x 30, assuming the game counts speed per frame at 30 frames a second. It can be typed in.
- Emitters can be added, duplicated, deleted, and attached to another emitter as a trail or as a burst on death. Each can be
  hidden or shown alone in the preview.
- Editable: texture and texture frame, blend mode, colour, alpha, size and rotation over a particle's life, spawn rate or bursts,
  lifetime, spawn position, start speed, gravity, acceleration, tails and the special flags. Undo and redo cover all of it.
- Save writes to a file of the opened mod; effects from the game or a parent mod are saved as a copy. Save As also changes the
  name inside the file, for variants. The first save of a file keeps the original as `.bak`.
- Heat distortion, weather, wind, ground contact and spawning from a mesh can be edited but are not previewed.

### Editing bones and proxies
- Move and rotate gizmo in the viewport (W / E). Ctrl snaps to 1 unit or 15°. The gizmo can use local or world axes,
  and an option keeps child bones in place while you move their parent.
- Several hardpoints or bones can be selected at once. In the list, Shift+click selects a range of the visible rows and
  Ctrl+click adds or removes one. In the 3D view, Ctrl+click a marker, Ctrl+drag a box, or press B and drag a box. Edit >
  Select All Hardpoints (Ctrl+A) takes every visible `HP_` bone except the `EMITDAMAGE` ones. The box takes every marker
  in it; View > Bone Markers: Hardpoints Only or "Keep only hardpoints" in the side panel narrows it down.
- The gizmo sits on the bone selected last and moves or rotates the whole group around it. Duplicate, delete and Export
  Hardpoint XML use the whole group too, and each is one undo step.
- The side panel takes exact position, rotation and scale, local or world.
- Bones can be added, duplicated (with children, meshes, proxies and turrets), renamed, reparented (keeping their world
  position) and deleted. A deleted bone hands its children and meshes to its parent without moving them.
- Proxies can be added, edited and deleted (name, bone, hidden, alt-decrease-stay-hidden).

### Editing and creating meshes
- OBJ import: Y-up/Z-up conversion, scale, one sub-mesh per OBJ material, generated tangents, and sub-meshes split
  automatically at 65,536 vertices. The objects of a file (or its groups, if it has only one object) can become separate
  meshes, each on its own bone with the pivot at its center, so they can be moved, rotated and scaled on their own.
- Each OBJ material can get its own shader. `map_Kd` becomes BaseTexture and `map_Bump` NormalTexture. Materials of the Blender
  Alamo plugin reach the OBJ without any textures; those are found through the material name (`TEXTURE Material`), and normal
  maps through the usual names (`NAME_BUMP`, `NAME_BC`, `NAME_B`) in the mod and the game. Switching to a bump shader later
  fills an empty NormalTexture the same way.
- Glowing parts belong in a separate object with `MeshAdditive.fx` and their own texture, as in existing mods. One OBJ can
  hold both the hull and its lights.
- Scale gizmo (R) for the selected mesh. It scales the vertices, not the bone, so child bones and hardpoints stay put.
- Box, plane, cylinder and sphere meshes.
- Meshes can be copied from another ALO. Rigid meshes keep their position; skinned meshes are remapped to bones
  with the same names.
- Duplicate, delete, flip faces, transform vertices, move the pivot to the mesh center, attach to another bone
  without moving, and set the hidden and collidable flags.
- Shaders come from the stock Alamo list with real default parameters. Switching shaders keeps matching parameters and
  textures and updates the vertex format. Every material parameter is editable.
- One mesh or the whole model can be exported to OBJ, with base textures and normal maps in the MTL file.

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

### Turrets
- Create > Turrets on Hardpoints (Ctrl+T) puts a turret model on any number of bones, whatever the bones are called. The
  turrets are drawn textured in the main view and follow their bone while you move or rotate it, so the attachment bones
  can be placed by eye. Clicking a turret selects its bone. View > Show Turrets hides them.
- The game wants a separate file for each hardpoint. "Create turret files" writes one copy per bone (`NAME_01.alo`,
  `NAME_02.alo`, ...) together with copies of the turret's animations. Numbers that already belong to a different file
  are skipped, every name can be edited, and nothing is replaced without asking (a `.bak` is kept).
- Duplicating a hardpoint (Ctrl+D) also duplicates its turret under the next free name. Create the files again afterwards.
- "Load from hardpoint XML" shows the turrets an existing ship already uses (`Attachment_Bone` + `Model_To_Attach`).
- Export Hardpoint XML fills in `Model_To_Attach`, `Is_Turret`, `Turret_Bone_Name`, `Barrel_Bone_Name` and the fire bones
  from the turret model. Rotation speed (0.5) and extents (90°) are starting values to tune.
- An ALO cannot store which turrets belong to it. ALO Studio remembers them in its own settings when you save the model.
  A turret taken from a MEG is only remembered once its files have been created.

### Weapons from other models
- Create > Weapon from another Model takes the weapon out of one model and puts it on a bone of the open one. Pick the
  donor from disk or a MEG and check the ticked weapon meshes, the bone that holds the weapon, its muzzle bone and the
  target bone. Old weapon meshes can be removed in the same step; their bones stay.
- The window shows the donor in 3D with the ticked meshes in green; clicking a part ticks or unticks it. The main view
  previews the change before anything is edited: the new weapon in green on its bone, meshes to be removed in red. Pick an
  animation to see the new weapon in the character's hands. The colors can be switched off.
- The weapon hangs on a temporary bone (`WEAPON_PLACEMENT`) while you move and rotate it in the main view. The scale is
  typed in the window. The muzzle bone can be moved on its own, and its arrow (+X) must point where the weapon fires.
  A donor without a muzzle bone gets one at the far end of the weapon.
- Apply writes the placement into the vertices, attaches the meshes to the target bone and removes the temporary bone.
  An existing bone with the muzzle's name is replaced.
- Weapons skinned to the donor's bones become rigid: `RSkin` shaders turn into their `Mesh` counterparts and parts such
  as a spinning barrel no longer move by themselves. The window lists this and any texture your mod does not have.
- The first save after adding a weapon asks for a new name, so the original model and its animations stay as they are.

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
- New bones get a track that holds them still in every linked animation.
- An animation belongs to the model with the longest matching name: `TROOPER_COMMANDER_IDLE_00.ALA` is left to
  `TROOPER_COMMANDER.ALO` and does not show up in, or change with, `TROOPER.ALO`.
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


### Collision trees (chunk 0x1200)

Collidable meshes carry a bounding-volume tree per sub-mesh that the game uses for hit detection. Editing the geometry
without rebuilding it breaks collision, so ALO Studio rebuilds the tree on save for every edited collidable sub-mesh.
The layout below was worked out from the shipped models:

| chunk  | content |
|--------|---------|
| 0x1201 | mini chunks: 0 = box min (float3), 1 = box max (float3), 2 = node count, 3 = triangle count |
| 0x1202 | nodes, 10 bytes each: 6 bytes box (min xyz, max xyz) quantized 0..255 relative to the parent node's box, `u16 count` (0 = inner node), `u16 index` (inner: first of two consecutive children; leaf: start in 0x1203) |
| 0x1203 | `u16` triangle indices, grouped per leaf (the shipped models use 1-2 triangles per leaf) |


## Layout

- `src/AloCore`: format library with no UI (chunk reader/writer, model, editing operations, collision trees, animations, OBJ, MEG, DDS/TGA, hardpoint XML, turrets, weapon swaps, particle effects).
- `src/AloStudio`: the WPF application.
  
## Credits

The ALO structure follows alo-viewer by GlyphX Tools (MIT, see `THIRD-PARTY-alo-viewer-LICENSE.txt`), and the app icon
comes from that project. The editing workflow is modeled on Astromech. No Astromech (GPL) code is included.

## Not yet supported

- Turning turrets and raising barrels in the preview; they are shown at rest.
- Editing animation keyframes, creating new animations or copying animations between models.
- Adjusting a new weapon while an animation pose is shown, or scaling it with a gizmo.
- Reparenting an animated bone carries its rest offset into the tracks, but the motion is only exact when neither
  the old nor the new parent moves in that animation.
- Non-uniform scale on an animated bone is carried over approximately (tracks only hold uniform scale per key).
- Painting skin weights or building skinned meshes from scratch (imported meshes are rigid).
- Game shaders: the viewport uses simple lit materials as a preview.
