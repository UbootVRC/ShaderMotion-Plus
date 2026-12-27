"""Headless tests for the ShaderMotion Blender importer.

Run:  blender -b --factory-startup --python-exit-code 1 --python "Blender~/tests/test_import.py"

1. codec round trips (incl. hi/lo precision and mirrored layers)
2. swing-twist decoding inverts the recorder shader's swingTwistAngles
3. end to end: a fake avatar whose "Unity" side differs from Blender in axes, scale, offset,
   bone frames and hierarchy; a known pose is encoded into synthetic frames exactly like the
   recorder shader would, imported, and the posed bone heads/tails are compared.
"""
import os
import sys

import numpy as np

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
import shadermotion_import as smi
from shadermotion_import import codec, solve

rng = np.random.default_rng(7)


def check(cond, msg):
    if not cond:
        raise AssertionError(msg)
    print("  ok:", msg)


# ---------------- 1. codec ----------------
print("codec")
vals = {s: float(v) for s, v in zip(range(0, 600, 7), rng.uniform(-1, 1, 86))}
for layer in (0, 1, 38, 39):
    sq = codec.frame_squares(codec.render_frame(vals, layer=layer))
    got = codec.read_slots(sq, list(vals), layer)
    err = np.abs(got - np.array(list(vals.values()))).max()
    check(err < 2e-4, f"layer {layer}: snorm round trip, max error {err:.2e}")
# the hi/lo pair extends the range past [-1, 1] (hips can be ~700 m from the root), not the precision
for x in (0.123456789, -37.25, 211.5):
    sq = codec.frame_squares(codec.render_frame({200: (x, True), 245: (x, False)}))
    hi, lo = codec.read_slots(sq, [200, 245])
    err = abs(codec.decode_float(hi, lo) - x)
    check(err < 2e-5, f"hi/lo float {x} round trip, error {err:.2e}")
noisy = codec.render_frame(vals).astype(float) + rng.normal(0, 3, (180, 320, 3))
got = codec.read_slots(codec.frame_squares(np.clip(noisy, 0, 255)), list(vals))
err = np.abs(got - np.array(list(vals.values()))).max()
check(err < 0.01, f"robust to compression-like noise (sigma 3/255), max error {err:.2e}")


# ---------------- 2. swing twist ----------------
def swing_twist_angles(R):  # port of Rotation.hlsl swingTwistAngles (radians)
    c0, c1, c2 = R[:, 0], R[:, 1], R[:, 2]
    x = np.arctan2(c1[2] - c2[1], c1[1] + c2[2])
    k = np.arccos(c0[0]) / np.sqrt(1 - c0[0] ** 2) if c0[0] < 1 - 1e-5 else 4 / 3 - c0[0] / 3
    return np.array([x, -c0[2] * k, c0[1] * k])


def rand_rot(max_deg=180):
    axis = rng.normal(size=3)
    axis /= np.linalg.norm(axis)
    return solve.q_axis_angle(axis, np.radians(rng.uniform(-max_deg, max_deg)))


print("swing twist")
worst = 0
for _ in range(200):
    q = rand_rot(150)
    R = solve.q_to_mat(q)
    back = solve.q_to_mat(solve.swing_twist(np.degrees(swing_twist_angles(R))))
    worst = max(worst, np.abs(back - R).max())
check(worst < 1e-9, f"swing_twist(swingTwistAngles(R)) == R, max error {worst:.1e}")

# ---------------- 3. end to end in Blender ----------------
import bpy  # noqa: E402

print("end to end")
bpy.ops.wm.read_factory_settings(use_empty=True)
arm_data = bpy.data.armatures.new("Armature")
arm_obj = bpy.data.objects.new("Avatar", arm_data)
bpy.context.scene.collection.objects.link(arm_obj)
bpy.context.view_layer.objects.active = arm_obj
bpy.ops.object.mode_set(mode='EDIT')
# (name, parent, head, tail, roll)
layout = [
    ("Hips", None, (0, 0, 1.0), (0, 0, 1.1), 0.3),
    ("Spine", "Hips", (0, 0, 1.1), (0, 0.02, 1.3), -0.2),
    ("Twist", "Spine", (0, 0.02, 1.3), (0, 0.02, 1.35), 1.0),       # not recorded
    ("Chest", "Twist", (0, 0.02, 1.35), (0, 0, 1.5), 0.0),
    ("Head", "Chest", (0, 0, 1.5), (0, -0.05, 1.7), 0.5),
    ("Hair.001", "Head", (0, 0.1, 1.65), (0, 0.15, 1.55), 0.1),
    ("Hair.002", "Hair.001", (0, 0.15, 1.55), (0, 0.18, 1.45), -0.4),
    ("Hair.003", "Hair.002", (0, 0.18, 1.45), (0, 0.2, 1.35), 0.7),
    ("UpperArm.L", "Chest", (0.15, 0, 1.45), (0.4, 0, 1.45), 0.2),
    ("LowerArm.L", "UpperArm.L", (0.4, 0, 1.45), (0.65, -0.02, 1.45), -0.1),
    ("UpperLeg.R", "Hips", (-0.1, 0, 0.95), (-0.1, 0.01, 0.5), 0.0),
    ("LowerLeg.R", "UpperLeg.R", (-0.1, 0.01, 0.5), (-0.1, 0.03, 0.08), 0.4),
    ("Foot.R", "LowerLeg.R", (-0.1, 0.03, 0.08), (-0.1, -0.12, 0.02), -0.3),
]
for name, parent, head, tail, roll in layout:
    eb = arm_data.edit_bones.new(name)
    eb.head, eb.tail, eb.roll = head, tail, roll
    if parent:
        eb.parent = arm_data.edit_bones[parent]
        eb.use_connect = False
bpy.ops.object.mode_set(mode='OBJECT')
bones = {b.name: b for b in arm_data.bones}

# Blender = s * M @ Unity + t, with M the usual FBX handedness flip (Unity x=-x, y=z, z=-y)
M_true = np.array([[-1, 0, 0], [0, 0, -1], [0, 1, 0]], float)
s_true, t_true = 1.7, np.array([0.05, -0.1, 0.02])
to_unity_pos = lambda b: M_true.T @ ((np.asarray(b) - t_true) / s_true)
to_unity_rot = lambda q: solve.q_from_mat(M_true.T @ solve.q_to_mat(q) @ M_true)

# Unity hierarchy: an extra non-bone "Armature" transform above Hips, and different bone frames
names = ["Armature"] + [n for n, *_ in layout]
parent_of = {"Armature": None, "Hips": "Armature", **{n: p for n, p, *_ in layout if n != "Hips"}}
root_pos = {"Armature": np.array([0.0, 0.0, 0.0])}
root_rot = {"Armature": solve.q_axis_angle([1, 0, 0], np.radians(-90))}
for n in names[1:]:
    root_pos[n] = to_unity_pos(bones[n].head_local)
    # any frame works; the importer must not care how Unity's bone axes are oriented
    root_rot[n] = solve.qmul(to_unity_rot(np.array(bones[n].matrix_local.to_quaternion())), rand_rot())


def local_of(n, rot, pos):
    p = parent_of[n]
    if p is None:
        return rot[n], pos[n]
    inv = solve.qconj(rot[p])
    return solve.qmul(inv, rot[n]), solve.qrot(inv, pos[n] - pos[p])


human_scale = 0.93
idx = {n: i for i, n in enumerate(names)}
transforms = []
for n in names:
    lr, lp = local_of(n, root_rot, root_pos)
    transforms.append(dict(name=n, path=n, parent=idx[parent_of[n]] if parent_of[n] else -1,
                           localPosition=list(lp), localRotation=[*lr[1:], lr[0]],
                           rootPosition=list(root_pos[n]), rootRotation=[*root_rot[n][1:], root_rot[n][0]]))

recorded = [n for n in names[1:] if n != "Twist"]
slot, bone_entries, axes = 0, [], {}
for n in recorded:
    post = rand_rot()
    lr, _ = local_of(n, root_rot, root_pos)
    if n == "Hips":  # root-bone convention (Skeleton.cs): preQ = inverse(parent rotation relative to root)
        pre, sign, slots = solve.qconj(root_rot["Armature"]), np.ones(3), [-1, -1, -1] + list(range(slot, slot + 12))
        slot += 12
    else:
        pre, sign, slots = solve.qmul(lr, post), rng.choice([-1.0, 1.0], 3) * rng.uniform(0.7, 1.3, 3), list(range(slot, slot + 3))
        slot += 3
    axes[n] = (pre, post, sign, slots)
    bone_entries.append(dict(transform=idx[n], human="Hips" if n == "Hips" else "", slots=slots,
                             preQ=[*pre[1:], pre[0]], postQ=[*post[1:], post[0]], sign=list(sign)))
# blendshapes: two on "Body", one that no mesh has; "Hat" also has jawOpen but isn't the recorded renderer
shape_entries = [dict(renderer="Body", name="jawOpen", slot=1664), dict(renderer="Body", name="mouthSmileLeft", slot=1663),
                 dict(renderer="Body", name="notThere", slot=1662), dict(renderer="Body", name="dropped", slot=-1)]
FP = 0x5A3
header_values = {141: 0.75, **{142 + i: ((FP >> (4 * i) & 15) + 0.5) / 16 for i in range(3)}}
manifest_data = dict(format="shadermotion-manifest", version=2, humanScale=human_scale, positionScale=2,
                     transforms=transforms, bones=bone_entries, shapes=shape_entries, headerSlot=141, fingerprint=FP)
manifest = solve.Manifest(manifest_data)
for mesh_name, keys in (("Body", ["jawOpen", "mouthSmileLeft", "other"]), ("Hat", ["jawOpen"])):
    me = bpy.data.meshes.new(mesh_name)
    me.from_pydata([(0, 0, 1.6), (0.1, 0, 1.6), (0, 0.1, 1.6)], [], [(0, 1, 2)])
    ob = bpy.data.objects.new(mesh_name, me)
    bpy.context.scene.collection.objects.link(ob)
    ob.parent = arm_obj
    ob.modifiers.new("Armature", 'ARMATURE').object = arm_obj
    ob.shape_key_add(name="Basis")
    for k in keys:
        ob.shape_key_add(name=k).value = 0  # Blender 5.3 starts new keys at 1
true_weights = rng.uniform(0, 1.6, (4, 2))  # (frames, shapes)

# poses: random local rotations on recorded bones, hips moved and turned
F = 4
frames, expected, true_unity = [], [], []
for f in range(F):
    rot, pos = dict(root_rot), dict(root_pos)
    local = {n: local_of(n, root_rot, root_pos) for n in names}
    for n in recorded:
        if n != "Hips":
            local[n] = (solve.qmul(local[n][0], rand_rot(70)), local[n][1])
    hips_root_rot = solve.qmul(rand_rot(40), root_rot["Hips"])
    hips_root_pos = root_pos["Hips"] + rng.uniform(-0.3, 0.3, 3)
    for n in names:  # forward kinematics in Unity root space
        p = parent_of[n]
        if n == "Hips":
            rot[n], pos[n] = hips_root_rot, hips_root_pos
        elif p is not None:
            rot[n] = solve.qmul(rot[p], local[n][0])
            pos[n] = pos[p] + solve.qrot(rot[p], local[n][1])
    # encode like MeshRecorder.hlsl
    values = {}
    for n in recorded:
        pre, post, sign, slots = axes[n]
        if n == "Hips":
            Q = solve.qmul(rot[n], post)  # rotation relative to root, times postQ
            R = solve.q_to_mat(Q)
            for i in range(3):
                values[slots[3 + i]] = (hips_root_pos[i] / 2, True)
                values[slots[6 + i]] = (hips_root_pos[i] / 2, False)
                values[slots[9 + i]] = R[i, 1] * min(1, human_scale)
                values[slots[12 + i]] = R[i, 2] * min(1, 1 / human_scale)
        else:
            lq = solve.qmul(solve.qconj(rot[parent_of[n]]), rot[n])
            Q = solve.qmul(solve.qmul(solve.qconj(pre), lq), post)
            ang = swing_twist_angles(solve.q_to_mat(Q))
            for i in range(3):
                values[slots[i]] = ang[i] / np.pi / sign[i]
    values.update(header_values)
    values[1664], values[1663] = true_weights[f] / 2
    frames.append(codec.render_frame(values))
    true_unity.append((dict(rot), hips_root_pos.copy()))
    # expected Blender pose: heads from Unity FK, tails from the rest bone vector rotated by the delta
    exp = {}
    for n in names[1:]:
        delta = solve.qmul(rot[n], solve.qconj(root_rot[n]))
        head = s_true * (M_true @ pos[n]) + t_true
        rest_vec = np.array(bones[n].tail_local - bones[n].head_local)
        exp[n] = (head, head + solve.q_to_mat(solve.to_blender_rotation(delta, M_true)) @ rest_vec)
    expected.append(exp)

values = smi.decode_frames(manifest, frames)

# stage 1: decoded Unity-side rotations and hips position
local, hips_pos, scale = manifest.decode(values)
root_rots = manifest.chain(local)
worst_rot, worst_pos, bad = 0, 0, {}
for f in range(F):
    rot_true, hips_true = true_unity[f]
    worst_pos = max(worst_pos, np.abs(hips_pos[f] - hips_true).max())
    for i, n in enumerate(manifest.names):
        e = 1 - abs(float(np.dot(root_rots[f, i], rot_true[n])))
        worst_rot = max(worst_rot, e)
        if e > 1e-6:
            bad[n] = max(bad.get(n, 0), e)
print("  per-bone rotation errors:", {k: f"{v:.1e}" for k, v in bad.items()})
check(worst_pos < 1e-4, f"decoded hips position, max error {worst_pos:.1e} m")
check(worst_rot < 1e-6, f"decoded Unity rotations (1-|dot|), max {worst_rot:.1e}")
check(np.allclose(scale, 1, atol=1e-3), "decoded avatar scale is 1")

# stage 2: Blender pose
reports = []
action = smi.apply_motion(arm_obj, manifest, values, frame_start=1, action_name="test",
                          report=lambda kind, msg: reports.append((kind, msg)))
print("  report:", reports)
check(not any("WARNING" in k for k, _ in reports), "no warnings (axis fit found the mapping)")
worst = 0
for f in range(F):
    bpy.context.scene.frame_set(1 + f)
    for n in names[1:]:
        pb = arm_obj.pose.bones[n]
        h, t = expected[f][n]
        e = max(np.abs(np.array(pb.head) - h).max(), np.abs(np.array(pb.tail) - t).max())
        if e > 2e-3 and f == 0:
            print(f"    frame 1 {n}: head err {np.abs(np.array(pb.head) - h).max():.3f}"
                  f" tail err {np.abs(np.array(pb.tail) - t).max():.3f}")
        worst = max(worst, e)
check(worst < 2e-3, f"posed heads/tails match the encoded pose over {F} frames, max error {worst:.1e} m")
check(len(action.name) > 0, "action created")

print("blendshapes")
body, hat = bpy.data.objects["Body"].data.shape_keys, bpy.data.objects["Hat"].data.shape_keys
worst = 0
for f in range(F):
    bpy.context.scene.frame_set(1 + f)
    for j, k in enumerate(["jawOpen", "mouthSmileLeft"]):
        worst = max(worst, abs(body.key_blocks[k].value - true_weights[f, j]))
check(worst < 1e-3, f"shape key weights match the recording (up to 160%), max error {worst:.1e}")
check(hat.animation_data is None, "same-named shape on another mesh left alone")
check(any("notThere" in m for _, m in reports), "missing shape reported")
check(body.key_blocks["other"].value == 0, "unrecorded shape untouched")

print("header")
ok, _ = manifest.check_header(values)
check(ok, "header matches the manifest")
other = solve.Manifest(dict(manifest_data, fingerprint=FP ^ 0x010))
check(not other.check_header(values)[0], "changed layout is detected")
old_video = smi.decode_frames(manifest, [codec.render_frame({}) for _ in range(2)])
ok, why = manifest.check_header(old_video)
check(not ok and "older recorder" in why, "video without header is detected")
v1 = solve.Manifest(dict(manifest_data, version=1, shapes=None, fingerprint=None))
check(v1.check_header(old_video)[0] and not v1.shapes, "version 1 manifests still load and skip the check")
print("manifest pick")
import json, os, tempfile  # noqa: E402
with tempfile.TemporaryDirectory() as d:
    stale = dict(manifest_data, fingerprint=FP ^ 0x010)  # rebuilt after recording
    with open(os.path.join(d, "AvatarRecorder.shadermotion.json"), "w") as f:
        json.dump(stale, f)
    with open(os.path.join(d, f"AvatarRecorder.layout-{FP:03X}.shadermotion.json"), "w") as f:
        json.dump(manifest_data, f)
    loaded = solve.Manifest.load(os.path.join(d, "AvatarRecorder.shadermotion.json"))
    ok, why = loaded.check_header(values)
    check(not ok and f"{FP:03X}" in why, f"mismatch message names the video's layout: {why[:70]}...")
    picked, note = smi.pick_manifest(loaded, values)
    check(picked.fingerprint == FP and "layout" in note, "matching .layout-XXX manifest picked automatically")
    check(smi.pick_manifest(picked, values)[0] is picked, "matching manifest kept as is")

print("empty blendshape data")
count, _, empty = smi.apply_shapes(arm_obj, manifest, old_video, 1, "empty")
check(empty, "all-zero blendshape data is flagged")
check(not smi.apply_shapes(arm_obj, manifest, values, 1, "again")[2], "real blendshape data is not flagged")
print("several players")
check([codec.layer_column(la) for la in (0, 1, 2, 3, 10, 38, 39)] == [0, 0, 3, 3, 15, 13, 13], "layer columns")
for a, widths, clash in (("P1+P2", {0: 20, 1: 20}, False), ("P1+P2+P3", {0: 13, 1: 13, 38: 13}, False),
                         ("all four", {0: 13, 1: 13, 38: 7, 39: 7}, False), ("wide P1+P2", {0: 21, 1: 20}, True),
                         ("P3+P4", {38: 8, 39: 7}, True), ("wide P1+P3", {0: 14, 38: 4}, True)):
    ps = {la: dict(fingerprint=1, width=w, frames=1) for la, w in widths.items()}
    check(any(smi.overlap_message(la, ps) for la in ps) == clash, f"overlap check: {a}")


def player_frames(layer, fp, width, seed):
    """Random data for one player: ({slot: value} per frame, manifest-like slots)."""
    r = np.random.default_rng(seed)
    head = {141: 0.75, 139: ((width & 15) + .5) / 16, 140: ((width >> 4) + .5) / 16,
            **{142 + i: ((fp >> (4 * i) & 15) + .5) / 16 for i in range(3)}}
    return [{**{s: float(r.uniform(-1, 1)) for s in range(width * 45)}, **head} for _ in range(4)]


def compose(players, start=None):
    """One video with every player's section, on top of noisy scenery. start: {layer: first recorded frame}."""
    out = []
    for f in range(4):
        img = rng.integers(0, 255, (180, 320, 3)).astype(np.uint8)
        for la, (fp, width, data) in players.items():
            if f >= (start or {}).get(la, 0):
                part = codec.render_frame(data[f], la)
                for c in codec.layer_columns(la, width):
                    img[:, c * 8:c * 8 + 8] = part[:, c * 8:c * 8 + 8]
        out.append(img)
    return out


class Slots:  # just enough of a manifest for decode_frames
    def __init__(self, slots):
        self.slots = np.array(slots)


crowd = {la: (fp, w, player_frames(la, fp, w, la)) for la, fp, w in ((0, FP, 13), (1, 0x850, 13), (38, 0xABC, 7), (39, 0x00F, 7))}
video_frames = compose(crowd)
headers = {}
smi.decode_frames(Slots([0]), video_frames, 0, headers=headers)
players = smi.find_players(headers)
check({la: (p["fingerprint"], p["width"]) for la, p in players.items()} == {la: v[:2] for la, v in crowd.items()},
      "all four players found with their layout and width")
for la, (fp, w, data) in crowd.items():
    slots = range(w * 45)
    got = smi.decode_frames(Slots(slots), video_frames, la)
    err = max(abs(got[f][s] - data[f][s]) for f in range(4) for s in slots)
    check(err < 2e-3, f"{smi.player_name(la)}: every square is their own, max error {err:.1e}")
    check(smi.pick_player(solve.Manifest(dict(manifest_data, fingerprint=fp)), players) == (la, ""),
          f"manifest finds {smi.player_name(la)}")
try:
    smi.pick_player(solve.Manifest(dict(manifest_data, fingerprint=0x777)), players)
    check(False, "foreign manifest must be refused")
except RuntimeError as e:
    check("P2 (layout 850)" in str(e), "foreign manifest is refused and lists the players")
twins = {0: players[0], 1: players[0]}
la, note = smi.pick_player(manifest, twins)
check(la == 0 and "P1 and P2" in note, "two people on the same avatar: asks to choose")
noise = {}
smi.decode_frames(Slots([0]), compose({}), 0, headers=noise)
check(smi.find_players(noise) == {}, "no players seen in plain scenery")
late = {}
smi.decode_frames(Slots([0]), compose(crowd, {1: 2}), 0, headers=late)
check(smi.find_players(late)[1]["fingerprint"] == 0x850 and smi.record_gap(late[1]) == (2, 2),
      "a player who starts recording later is still found")
old_header = {}
smi.decode_frames(manifest, frames, 0, headers=old_header)
check(smi.pick_player(manifest, smi.find_players(old_header)) == (0, ""), "recordings made before widths still import")
check(smi.pick_player(manifest, {}) == (0, ""), "recordings without a header fall back to P1")
print("import dialog")
import addon_utils  # noqa: E402
addon_utils.enable("shadermotion_import", default_set=True)
from shadermotion_import import video  # noqa: E402
both = []  # the known pose as P3, next to someone else as P1
for f in range(F):
    img = codec.render_frame(crowd[0][2][f], 0)
    slots3 = {**dict(zip(manifest.slots.tolist(), values[f].tolist()))}
    part = codec.render_frame({s: v for s, v in slots3.items() if s < 7 * 45}, 38)
    for c in codec.layer_columns(38, 7):
        img[:, c * 8:c * 8 + 8] = part[:, c * 8:c * 8 + 8]
    both.append(img)
video.find_ffmpeg = lambda preferred="": "ffmpeg"
video.probe_duration = lambda ffmpeg, path: 1.0
video.iter_frames = lambda *a, **k: iter(both)
with tempfile.TemporaryDirectory() as d:
    # crowd[0] uses the same layout number as this manifest, so give P1 another one
    for f in range(F):
        alt = codec.render_frame({**crowd[0][2][f], 142: 0.5 / 16}, 0)
        for c in codec.layer_columns(0, 13):
            both[f][:, c * 8:c * 8 + 8] = alt[:, c * 8:c * 8 + 8]
    path = os.path.join(d, "Avatar.shadermotion.json")
    with open(path, "w") as f:
        json.dump(dict(manifest_data, shapes=[]), f)
    bpy.context.view_layer.objects.active = arm_obj
    arm_obj.animation_data_clear()
    done = bpy.ops.import_anim.shadermotion(filepath=os.path.join(d, "clip.mp4"), manifest_path=path)
    action = arm_obj.animation_data.action
    check(done == {'FINISHED'} and action.name.startswith("clip P3"), f"automatic import picks P3 ({action.name})")
    worst = 0
    for f in range(F):
        bpy.context.scene.frame_set(1 + f)
        for n in names[1:]:
            worst = max(worst, np.abs(np.array(arm_obj.pose.bones[n].head) - expected[f][n][0]).max())
    check(worst < 5e-3, f"P3's pose arrives intact, max error {worst:.1e} m")
    done = bpy.ops.import_anim.shadermotion(filepath=os.path.join(d, "clip.mp4"), manifest_path=path, player='38')
    check(done == {'FINISHED'}, "choosing P3 by hand works too")
print("ALL TESTS PASSED")
