"""ShaderMotion Import: decode a ShaderMotion recording (video) straight onto a Blender armature.

File > Import > ShaderMotion Video. Needs the avatar's .shadermotion.json manifest (written by Unity
when the recorder is built, or via the Animator's "ExportMotionManifest" menu) and ffmpeg.
"""
bl_info = {
    "name": "ShaderMotion Import",
    "author": "ShaderMotion-Plus contributors",
    "version": (0, 2, 0),
    "blender": (2, 93, 0),
    "location": "File > Import > ShaderMotion Video",
    "description": "Decode ShaderMotion recordings (humanoid, physbones, blendshapes) onto an armature",
    "category": "Import-Export",
}

import re
import numpy as np

from . import codec, solve, video

try:
    import bpy
    from bpy.props import FloatProperty, IntProperty, StringProperty
    from bpy_extras.io_utils import ImportHelper
except ImportError:  # imported outside Blender (tests)
    bpy = None


# ---------------- core (also used by the tests) ----------------

def _norm(name):
    return re.sub(r"[^0-9a-z]", "", name.lower())


def match_bones(manifest, arm_bones):
    """Manifest transform index -> Blender bone name, exact names first, then loosely normalized."""
    exact = {b.name: b.name for b in arm_bones}
    loose = {}
    for b in arm_bones:
        loose.setdefault(_norm(b.name), b.name)
    out = {}
    for t, name in enumerate(manifest.names):
        hit = exact.get(name) or loose.get(_norm(name))
        if hit:
            out[t] = hit
    return out


def _bones_parents_first(arm_data):
    order, seen = [], set()

    def visit(b):
        if b.name in seen:
            return
        seen.add(b.name)
        order.append(b)
        for c in b.children:
            visit(c)
    for b in arm_data.bones:
        if b.parent is None:
            visit(b)
    return order


def _fcurves(idb, action, id_type='OBJECT'):
    """F-curve collection that idb (an object or shape-key datablock) will actually play. Blender 4.4+
    (layered/slotted actions) only evaluates the slot assigned to it, so create and assign one explicitly."""
    ad = idb.animation_data
    if hasattr(action, "layers") and hasattr(action, "slots"):
        slot = ad.action_slot or action.slots.new(id_type=id_type, name=idb.name)
        ad.action_slot = slot
        layer = action.layers[0] if len(action.layers) else action.layers.new("Layer")
        strip = layer.strips[0] if len(layer.strips) else layer.strips.new(type='KEYFRAME')
        return strip.channelbag(slot, ensure=True).fcurves
    return action.fcurves  # Blender <= 4.3


def _new_fcurve(fcurves, path, index, group):
    for kw in ("group_name", "action_group"):
        try:
            return fcurves.new(path, index=index, **{kw: group})
        except TypeError:
            continue
    return fcurves.new(path, index=index)


def _write_curves(fcurves, path, frames, values, group):
    F = len(frames)
    for i in range(values.shape[1]):
        fc = _new_fcurve(fcurves, path, i, group)
        kp = fc.keyframe_points
        kp.add(F)
        co = np.empty(2 * F, dtype=np.float32)
        co[0::2], co[1::2] = frames, values[:, i]
        kp.foreach_set("co", co)
        kp.foreach_set("interpolation", np.ones(F, dtype=np.int32))  # LINEAR
        fc.update()


def decode_frames(manifest, frames, layer=0, progress=None):
    values = []
    for i, fr in enumerate(frames):
        values.append(codec.read_slots(codec.frame_squares(fr), manifest.slots, layer))
        if progress and i % 30 == 0:
            progress(i)
    if not values:
        raise RuntimeError("No video frames were read")
    return np.array(values)


def _deformed_meshes(arm_obj):
    out = []
    for obj in bpy.data.objects:
        if obj.type != 'MESH' or not obj.data.shape_keys:
            continue
        if obj.parent == arm_obj or any(m.type == 'ARMATURE' and m.object == arm_obj for m in obj.modifiers):
            out.append(obj)
    return out


def apply_shapes(arm_obj, manifest, values, frame_start=1, action_name="ShaderMotion"):
    """Key the recorded blendshapes onto the shape keys of meshes deformed by arm_obj.
    Returns (number of shape keys animated, names not found, whether the video's shape data is all zero)."""
    if not manifest.shapes:
        return 0, [], False
    weights = manifest.decode_shapes(values)
    empty = bool(np.abs(weights).max() < 0.005)
    meshes = _deformed_meshes(arm_obj)
    frames = frame_start + np.arange(len(values), dtype=np.float32)
    by_mesh, missing = {}, []
    for i, shape in enumerate(manifest.shapes):
        renderer = shape["renderer"].rsplit("/", 1)[-1]
        # prefer the mesh named like the Unity renderer (Blender may add .001), else any mesh with the key
        ranked = sorted(meshes, key=lambda o: (_norm(o.name.split(".")[0]) != _norm(renderer), o.name))
        hit = next((o for o in ranked if shape["name"] in o.data.shape_keys.key_blocks), None)
        if hit is None:
            missing.append(shape["name"])
        else:
            by_mesh.setdefault(hit, []).append(i)
    for obj, idx in by_mesh.items():
        key = obj.data.shape_keys
        if key.animation_data is None:
            key.animation_data_create()
        action = bpy.data.actions.new(f"{action_name} {obj.name}")
        key.animation_data.action = action
        fcurves = _fcurves(key, action, 'KEY')
        for i in idx:
            name = manifest.shapes[i]["name"]
            kb = key.key_blocks[name]
            w = weights[:, i]
            kb.slider_max = max(kb.slider_max, float(np.ceil(w.max() * 10) / 10))
            kb.slider_min = min(kb.slider_min, float(np.floor(w.min() * 10) / 10))
            _write_curves(fcurves, f'key_blocks["{bpy.utils.escape_identifier(name)}"].value',
                          frames, w[:, None], "Shapes")
    return sum(len(v) for v in by_mesh.values()), missing, empty


def pick_manifest(manifest, values):
    """If the video's header names another slot layout, look for that layout's manifest next to this one
    (Unity keeps a .layout-XXX copy per layout). Returns (manifest to use, message or "")."""
    fp = manifest.video_fingerprint(values)
    if fp is None or fp == manifest.fingerprint or not manifest.path:
        return manifest, ""
    import os
    other = solve.find_manifest(os.path.dirname(os.path.abspath(manifest.path)), fp, manifest.avatar)
    if other is None:
        return manifest, ""
    return solve.Manifest.load(other), f"Using {os.path.basename(other)}, which matches the video's slot layout."


def apply_motion(arm_obj, manifest, values, frame_start=1, action_name="ShaderMotion", report=print):
    """Turn decoded slot values (F, slots) into an action on arm_obj, plus shape-key actions on the
    meshes it deforms. Returns the armature action."""
    ok, why = manifest.check_header(values)
    if not ok:
        report({'WARNING'}, why)
    local, hips_pos, scale = manifest.decode(values)
    delta_u = solve.qmul(manifest.chain(local), solve.qconj(manifest.rest_root_rot)[None])  # (F, T, 4)

    arm = arm_obj.data
    order = _bones_parents_first(arm)
    index = {b.name: j for j, b in enumerate(order)}
    bones = [dict(name=b.name, parent=index[b.parent.name] if b.parent else -1,
                  rest_rot=np.array(b.matrix_local.to_quaternion()),
                  head=np.array(b.matrix_local.translation)) for b in order]

    matched = match_bones(manifest, order)
    if not matched:
        raise RuntimeError("No bone names in the armature match the manifest")
    ts = sorted(matched)
    M, s, t, err = solve.fit_axes(manifest.root_pos[ts], [bones[index[matched[x]]]["head"] for x in ts])
    if err > 0.1:
        report({'WARNING'}, f"Rest poses line up poorly (error {err:.2f}): is this the same avatar, unposed?")

    mapped = {index[matched[x]]: solve.to_blender_rotation(delta_u[:, x], M) for x in ts}
    hips_bone = hips_head = None
    if manifest.hips is not None and hips_pos is not None and manifest.hips["transform"] in matched:
        hips_bone = index[matched[manifest.hips["transform"]]]
        hips_head = s * (hips_pos @ M.T) + t
    result = solve.solve_pose(bones, mapped, hips_bone, hips_head)

    action = bpy.data.actions.new(action_name)
    if arm_obj.animation_data is None:
        arm_obj.animation_data_create()
    arm_obj.animation_data.action = action
    fcurves = _fcurves(arm_obj, action)
    frames = frame_start + np.arange(len(values), dtype=np.float32)
    for j, (rot, loc) in result.items():
        name = order[j].name
        arm_obj.pose.bones[name].rotation_mode = 'QUATERNION'
        base = f'pose.bones["{bpy.utils.escape_identifier(name)}"]'
        _write_curves(fcurves, base + ".rotation_quaternion", frames, rot, name)
        if loc is not None:
            _write_curves(fcurves, base + ".location", frames, loc, name)
    action["shadermotion_avatar_scale"] = float(np.median(scale))

    shape_count, shape_missing, shape_empty = apply_shapes(arm_obj, manifest, values, frame_start, action_name)
    if shape_empty:
        report({'WARNING'}, "The video has no blendshape data (all weights are 0): the face mesh's hidden probes"
               " weren't drawn. Check the uploaded avatar still had the generated \"...Shapes\" mesh on the face"
               " (avatar optimizers can strip it).")

    recorded = {b["transform"] for b in manifest.bones}
    missing = [manifest.names[x] for x in sorted(recorded - set(matched))]
    msg = (f"Imported {len(values)} frames onto {len(result)} bones "
           f"(axis fit error {err:.3f}, avatar scale {np.median(scale):.2f}).")
    if missing:
        msg += f" {len(missing)} recorded bones not found in the armature: " + ", ".join(missing[:8]) \
               + ("..." if len(missing) > 8 else "")
    if manifest.shapes:
        msg += f" {shape_count} shape keys animated."
        if shape_missing:
            msg += f" {len(shape_missing)} not found on the armature's meshes: " \
                   + ", ".join(shape_missing[:8]) + ("..." if len(shape_missing) > 8 else "")
    report({'INFO'}, msg)
    return action


# ---------------- Blender UI ----------------

if bpy is not None:
    class ShaderMotionPreferences(bpy.types.AddonPreferences):
        bl_idname = __package__

        ffmpeg_path: StringProperty(
            name="ffmpeg", subtype='FILE_PATH',
            description="Path to ffmpeg(.exe). Leave empty to use ffmpeg from PATH")

        def draw(self, context):
            col = self.layout.column()
            col.prop(self, "ffmpeg_path")
            found = video.find_ffmpeg(self.ffmpeg_path)
            col.label(text=f"Using: {found}" if found else
                      "ffmpeg not found: install it (e.g. winget install Gyan.FFmpeg) or set the path above",
                      icon='CHECKMARK' if found else 'ERROR')

    class IMPORT_OT_shadermotion(bpy.types.Operator, ImportHelper):
        """Decode a ShaderMotion recording onto the active armature"""
        bl_idname = "import_anim.shadermotion"
        bl_label = "Import ShaderMotion Video"
        bl_options = {'REGISTER', 'UNDO'}

        filter_glob: StringProperty(default="*.mp4;*.mkv;*.mov;*.webm;*.flv;*.avi;*.ts", options={'HIDDEN'})
        manifest_path: StringProperty(
            name="Manifest", subtype='FILE_PATH',
            description="The avatar's .shadermotion.json (in the Unity project, next to the Recorder asset)")
        layer: IntProperty(name="Layer", default=0, min=0, max=11,
                           description="Recorder layer (0 unless several avatars were recorded at once)")
        start_time: FloatProperty(name="Start (s)", default=0, min=0, description="Skip this much of the video")
        duration: FloatProperty(name="Length (s)", default=0, min=0, description="0 = until the end")
        frame_start: IntProperty(name="Start Frame", default=1)

        @classmethod
        def poll(cls, context):
            return context.active_object is not None and context.active_object.type == 'ARMATURE'

        def draw(self, context):
            col = self.layout.column()
            col.label(text=f"Armature: {context.active_object.name}", icon='ARMATURE_DATA')
            col.prop(self, "manifest_path")
            col.prop(self, "layer")
            col.prop(self, "start_time")
            col.prop(self, "duration")
            col.prop(self, "frame_start")

        def execute(self, context):
            prefs = context.preferences.addons[__package__].preferences
            ffmpeg = video.find_ffmpeg(prefs.ffmpeg_path)
            if not ffmpeg:
                self.report({'ERROR'}, "ffmpeg not found. Set its path in the add-on preferences.")
                return {'CANCELLED'}
            if not self.manifest_path:
                self.report({'ERROR'}, "Choose the avatar's .shadermotion.json manifest (sidebar of the file browser).")
                return {'CANCELLED'}
            try:
                manifest = solve.Manifest.load(bpy.path.abspath(self.manifest_path))
            except Exception as e:
                self.report({'ERROR'}, f"Could not read manifest: {e}")
                return {'CANCELLED'}

            scene = context.scene
            fps = scene.render.fps / scene.render.fps_base
            length = self.duration or ((video.probe_duration(ffmpeg, self.filepath) or 0) - self.start_time)
            wm = context.window_manager
            wm.progress_begin(0, max(1, int(length * fps)))
            try:
                frames = video.iter_frames(ffmpeg, self.filepath, fps, self.start_time, self.duration)
                values = decode_frames(manifest, frames, self.layer, progress=wm.progress_update)
                picked, note = pick_manifest(manifest, values)
                if picked is not manifest:  # other slots: decode again with the matching manifest
                    self.report({'INFO'}, note)
                    manifest = picked
                    frames = video.iter_frames(ffmpeg, self.filepath, fps, self.start_time, self.duration)
                    values = decode_frames(manifest, frames, self.layer, progress=wm.progress_update)
                name = bpy.path.display_name_from_filepath(self.filepath)
                apply_motion(context.active_object, manifest, values, self.frame_start, name, self.report)
            except Exception as e:
                self.report({'ERROR'}, str(e))
                return {'CANCELLED'}
            finally:
                wm.progress_end()
            scene.frame_end = max(scene.frame_end, self.frame_start + len(values) - 1)
            return {'FINISHED'}

    def menu_func(self, context):
        self.layout.operator(IMPORT_OT_shadermotion.bl_idname, text="ShaderMotion Video (.mp4)")

    classes = (ShaderMotionPreferences, IMPORT_OT_shadermotion)

    def register():
        for c in classes:
            bpy.utils.register_class(c)
        bpy.types.TOPBAR_MT_file_import.append(menu_func)

    def unregister():
        bpy.types.TOPBAR_MT_file_import.remove(menu_func)
        for c in reversed(classes):
            bpy.utils.unregister_class(c)
