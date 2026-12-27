"""Decoded slots -> Unity bone rotations -> Blender pose. Pure numpy (no bpy), so it can be tested.

Quaternions are numpy arrays in (w, x, y, z) order, Hamilton product, acting on column vectors.
Unity stores (x, y, z, w); its rotation algebra is the same, only the handedness of the space
differs, which the Unity->Blender axis map takes care of.
"""
import itertools
import json
import numpy as np

from . import codec

# ---------------- quaternion helpers (vectorized over leading axes) ----------------

IDENTITY = np.array([1.0, 0.0, 0.0, 0.0])


def qmul(a, b):
    aw, ax, ay, az = np.moveaxis(np.asarray(a), -1, 0)
    bw, bx, by, bz = np.moveaxis(np.asarray(b), -1, 0)
    return np.stack([aw * bw - ax * bx - ay * by - az * bz,
                     aw * bx + ax * bw + ay * bz - az * by,
                     aw * by - ax * bz + ay * bw + az * bx,
                     aw * bz + ax * by - ay * bx + az * bw], axis=-1)


def qconj(q):
    return np.asarray(q) * np.array([1.0, -1.0, -1.0, -1.0])


def qrot(q, v):
    v = np.asarray(v, dtype=np.float64)
    qv = np.concatenate([np.zeros(v.shape[:-1] + (1,)), v], axis=-1)
    return qmul(qmul(q, qv), qconj(q))[..., 1:]


def qnormalize(q):
    return q / np.linalg.norm(q, axis=-1, keepdims=True)


def q_from_unity(xyzw):
    x, y, z, w = xyzw
    return np.array([w, x, y, z], dtype=np.float64)


def q_to_mat(q):
    w, x, y, z = np.moveaxis(np.asarray(q), -1, 0)
    return np.stack([
        np.stack([1 - 2 * (y * y + z * z), 2 * (x * y - w * z), 2 * (x * z + w * y)], -1),
        np.stack([2 * (x * y + w * z), 1 - 2 * (x * x + z * z), 2 * (y * z - w * x)], -1),
        np.stack([2 * (x * z - w * y), 2 * (y * z + w * x), 1 - 2 * (x * x + y * y)], -1)], -2)


def q_from_mat(m):
    """Rotation matrices (..., 3, 3) -> quaternions (..., 4)."""
    m = np.asarray(m, dtype=np.float64)
    m00, m11, m22 = m[..., 0, 0], m[..., 1, 1], m[..., 2, 2]
    # all four candidates, pick the numerically safest per element
    cand = np.stack([
        np.stack([1 + m00 + m11 + m22, m[..., 2, 1] - m[..., 1, 2], m[..., 0, 2] - m[..., 2, 0], m[..., 1, 0] - m[..., 0, 1]], -1),
        np.stack([m[..., 2, 1] - m[..., 1, 2], 1 + m00 - m11 - m22, m[..., 0, 1] + m[..., 1, 0], m[..., 0, 2] + m[..., 2, 0]], -1),
        np.stack([m[..., 0, 2] - m[..., 2, 0], m[..., 0, 1] + m[..., 1, 0], 1 - m00 + m11 - m22, m[..., 1, 2] + m[..., 2, 1]], -1),
        np.stack([m[..., 1, 0] - m[..., 0, 1], m[..., 0, 2] + m[..., 2, 0], m[..., 1, 2] + m[..., 2, 1], 1 - m00 - m11 + m22], -1),
    ], -2)  # (..., 4 candidates, 4)
    diag = np.stack([1 + m00 + m11 + m22, 1 + m00 - m11 - m22, 1 - m00 + m11 - m22, 1 - m00 - m11 + m22], -1)
    best = np.argmax(diag, axis=-1)
    q = np.take_along_axis(cand, best[..., None, None], axis=-2)[..., 0, :]
    q = qnormalize(q)
    return q * np.where(q[..., :1] < 0, -1.0, 1.0)


def q_axis_angle(axis, angle):
    axis = np.asarray(axis, dtype=np.float64)
    half = np.asarray(angle)[..., None] * 0.5
    return np.concatenate([np.cos(half), axis * np.sin(half)], axis=-1)


def swing_twist(degrees):
    """Port of HumanAxes.SwingTwist: twist about X, then swing about an axis in the YZ plane."""
    d = np.radians(np.asarray(degrees, dtype=np.float64))
    yz = np.concatenate([np.zeros(d.shape[:-1] + (1,)), d[..., 1:]], axis=-1)
    angle = np.linalg.norm(yz, axis=-1)
    axis = np.where(angle[..., None] > 1e-12, yz / np.maximum(angle, 1e-12)[..., None], 0.0)
    swing = q_axis_angle(axis, angle)
    twist = q_axis_angle(np.broadcast_to([1.0, 0, 0], d.shape), d[..., 0])
    return qmul(swing, twist)


def look_rotation(forward, up):
    """Port of Unity's Quaternion.LookRotation (columns: right, up, forward)."""
    f = np.asarray(forward, dtype=np.float64)
    u = np.asarray(up, dtype=np.float64)
    fn = np.linalg.norm(f, axis=-1, keepdims=True)
    ok = fn[..., 0] > 1e-9
    z = f / np.maximum(fn, 1e-9)
    x = np.cross(u, z)
    x = x / np.maximum(np.linalg.norm(x, axis=-1, keepdims=True), 1e-9)
    y = np.cross(z, x)
    q = q_from_mat(np.stack([x, y, z], axis=-1))
    return np.where(ok[..., None], q, IDENTITY)


def orthogonalize(u, v):
    """Port of ShaderImpl.orthogonalize: closest orthogonal pair to (u, v)."""
    dot = lambda a, b: np.sum(a * b, axis=-1, keepdims=True)
    B = dot(u, v) * -2
    A = dot(u, u) + dot(v, v)
    A = A + np.sqrt(np.abs(A * A - B * B))
    U = A * u + B * v
    U = U * dot(u, U) / np.maximum(dot(U, U), 1e-12)
    V = A * v + B * u
    V = V * dot(v, V) / np.maximum(dot(V, V), 1e-12)
    return U, V


def make_continuous(q):
    """Flip signs along axis 0 (frames) so consecutive quaternions don't jump hemispheres."""
    if len(q) < 2:
        return q
    d = np.sum(q[1:] * q[:-1], axis=-1)
    flips = np.concatenate([np.ones((1,) + d.shape[1:]), np.cumprod(np.where(d < 0, -1.0, 1.0), axis=0)])
    return q * flips[..., None]


# ---------------- manifest ----------------

HEADER_MARKER = 0.75


HEADER_SLOTS = np.arange(139, 145)  # width (2 slots), marker, fingerprint (3 slots)


def read_header(values):
    """Look for a player's header. values: (F, 6) decoded HEADER_SLOTS of one layer.
    Returns dict(fingerprint, width or None, frames) or None if no player records there. Frames without a header
    are ignored, so a player may switch Record on later than the others."""
    v = np.asarray(values, dtype=np.float64)
    if len(v) == 0:
        return None
    off = np.abs(v * 16 - np.floor(v * 16) - 0.5) / 16  # distance from the middle of a 4-bit step
    nib = np.clip(np.floor(v * 16), 0, 15).astype(int)
    ok = (np.abs(v[:, 2] - HEADER_MARKER) < 0.03) & (off[:, 3:] < 0.02).all(1)
    if ok.sum() < max(1, 0.02 * len(v)):
        return None
    fps = (nib[:, 3:] << np.array([0, 4, 8])).sum(1)
    fp = int(np.bincount(fps[ok]).argmax())
    same = ok & (fps == fp)
    if same.sum() < 0.5 * ok.sum():  # flickering values: scenery, not a header
        return None
    # recordings from before the width was stored have scenery in those slots
    sized = same & (off[:, :2] < 0.02).all(1)
    width = None
    if sized.sum() > 0.5 * same.sum():
        widths = nib[sized, 0] + 16 * nib[sized, 1]
        w = int(np.bincount(widths).argmax())
        if 4 <= w <= 37 and (widths == w).mean() > 0.9:
            width = w
    return dict(fingerprint=fp, width=width, frames=int(same.sum()))


def find_manifest(folder, fingerprint, avatar=None):
    """Path of a .shadermotion.json in folder whose layout fingerprint matches, preferring the same avatar."""
    import os
    hits = []
    for name in sorted(os.listdir(folder)):
        if not name.endswith(".shadermotion.json"):
            continue
        try:
            with open(os.path.join(folder, name), encoding="utf-8-sig") as f:
                data = json.load(f)
        except (OSError, ValueError):
            continue
        if data.get("format") == "shadermotion-manifest" and data.get("fingerprint") == fingerprint:
            hits.append((data.get("avatar") != avatar, ".layout-" not in name, os.path.join(folder, name)))
    return min(hits)[2] if hits else None


class Manifest:
    def __init__(self, data):
        if data.get("format") != "shadermotion-manifest":
            raise ValueError("Not a ShaderMotion manifest (.shadermotion.json)")
        if data.get("version", 0) > 2:
            raise ValueError(f"Manifest version {data['version']} is newer than this add-on understands")
        self.avatar = data.get("avatar", "")
        self.path = None
        self.human_scale = float(data["humanScale"])
        self.position_scale = float(data.get("positionScale", 2))
        tr = data["transforms"]
        self.names = [t["name"] for t in tr]
        self.paths = [t["path"] for t in tr]
        self.parent = np.array([t["parent"] for t in tr], dtype=np.int64)
        self.local_pos = np.array([t["localPosition"] for t in tr], dtype=np.float64).reshape(-1, 3)
        self.local_rot = np.array([q_from_unity(t["localRotation"]) for t in tr]).reshape(-1, 4)
        self.root_pos = np.array([t["rootPosition"] for t in tr], dtype=np.float64).reshape(-1, 3)
        self.bones = []
        for b in data["bones"]:
            self.bones.append(dict(
                transform=b["transform"], human=b.get("human", ""), slots=np.array(b["slots"], dtype=np.int64),
                preQ=q_from_unity(b["preQ"]), postQ=q_from_unity(b["postQ"]),
                sign=np.array(b["sign"], dtype=np.float64)))
        hips = [b for b in self.bones if b["human"] == "Hips"]
        self.hips = hips[0] if hips else None
        # blendshapes (version 2+): value = 0.5 * weight/100
        self.shapes = [dict(renderer=x.get("renderer", ""), name=x["name"], slot=int(x["slot"]))
                       for x in data.get("shapes") or [] if int(x["slot"]) >= 0]
        # header (version 2+): marker + 12-bit layout fingerprint, 4 bits per slot
        self.fingerprint = data.get("fingerprint")
        self.header_slot = int(data.get("headerSlot", 141))
        header = np.arange(self.header_slot, self.header_slot + 4) if self.fingerprint is not None else []
        self.slots = np.unique(np.concatenate([b["slots"] for b in self.bones] + [[x["slot"] for x in self.shapes]]
                                              + [header, np.zeros(0, np.int64)]).astype(np.int64))
        self.slots = self.slots[self.slots >= 0]
        self._col = {int(s): i for i, s in enumerate(self.slots)}
        for i, p in enumerate(self.parent):  # Unity writes ancestors first; rely on it
            if p >= i:
                raise ValueError("Manifest transforms are not ordered parents-first")
        self.rest_root_rot = self.chain(self.local_rot[None])[0]

    @classmethod
    def load(cls, path):
        with open(path, encoding="utf-8-sig") as f:
            m = cls(json.load(f))
        m.path = path
        return m

    def chain(self, local):
        """Local rotations (F, T, 4) -> rotations relative to the avatar root (F, T, 4)."""
        out = np.empty_like(local)
        for t, p in enumerate(self.parent):
            out[:, t] = local[:, t] if p < 0 else qmul(out[:, p], local[:, t])
        return out

    def column(self, values, slot):
        return np.asarray(values)[:, self._col[int(slot)]]

    def video_fingerprint(self, values):
        """The layout fingerprint stored in the video's header, or None if it has no header."""
        if self.fingerprint is None:
            return None
        h = np.stack([self.column(values, self.header_slot + i) for i in range(4)], -1)
        on = np.abs(h[:, 0] - HEADER_MARKER) <= 0.1  # frames where Record was on
        if on.mean() < 0.02 or not on.any():
            return None
        h = np.median(h[on], axis=0)
        return sum(int(np.clip(np.floor(v * 16), 0, 15)) << (4 * i) for i, v in enumerate(h[1:]))

    def check_header(self, values):
        """Compare the video's header with this manifest. Returns (ok, message)."""
        if self.fingerprint is None:
            return True, ""
        fp = self.video_fingerprint(values)
        if fp is None:
            return False, ("The video has no ShaderMotion-Plus header: it was recorded with an older recorder"
                           " (or the wrong layer), so blendshapes and physbones may not line up with this manifest.")
        if fp != self.fingerprint:
            return False, (f"The video was recorded with slot layout {fp:03X}, but this manifest is layout"
                           f" {self.fingerprint:03X} (the recorder was rebuilt with other bones or blendshapes since,"
                           f" or it's another avatar's manifest). Pick the file ending in .layout-{fp:03X}.shadermotion.json.")
        return True, ""

    def decode_shapes(self, values):
        """Blendshape weights as fractions (1 = 100%), (F, len(self.shapes))."""
        if not self.shapes:
            return np.zeros((len(values), 0))
        return np.stack([self.column(values, x["slot"]) * 2 for x in self.shapes], -1)

    def decode(self, values):
        """values: (F, len(self.slots)) decoded slot values.
        Returns local rotations (F, T, 4), hips position relative to the avatar root at rest scale (F, 3)
        or None, and the avatar scale relative to rest (F,)."""
        values = np.asarray(values, dtype=np.float64)
        F = values.shape[0]
        zero = np.zeros(F)
        col = lambda s: values[:, self._col[int(s)]] if s >= 0 else zero
        local = np.repeat(self.local_rot[None], F, axis=0)
        hips_pos, scale = None, np.ones(F)
        for b in self.bones:
            s = b["slots"]
            if len(s) <= 3:
                deg = np.stack([col(x) for x in s] + [zero] * (3 - len(s)), axis=-1) * 180.0
                Q = swing_twist(deg * b["sign"])
            else:  # hips: [-,-,-, pos hi xyz, pos lo xyz, rotY xyz, rotZ xyz]
                v = np.stack([col(x) for x in s], axis=-1)
                pos = codec.decode_float(v[:, 3:6], v[:, 6:9]) * self.position_scale
                Y, Z = orthogonalize(v[:, 9:12], v[:, 12:15])
                Q = look_rotation(Z, Y)
                zn = np.linalg.norm(Z, axis=-1)
                hs = np.where(zn > 1e-6, np.linalg.norm(Y, axis=-1) / np.maximum(zn, 1e-6), self.human_scale)
                scale = np.where(hs > 1e-6, hs / self.human_scale, 1.0)
                hips_pos = pos / scale[:, None]
            local[:, b["transform"]] = qmul(qmul(b["preQ"], Q), qconj(b["postQ"]))
        return local, hips_pos, scale


# ---------------- Unity -> Blender ----------------

def fit_axes(pu, pb):
    """Find b = s * M @ u + t mapping Unity root-space points to Blender armature-space points,
    where M is a signed axis permutation (FBX axis conversions always are). Returns (M, s, t, error)
    with error relative to the spread of the points."""
    pu, pb = np.asarray(pu, float), np.asarray(pb, float)
    if len(pu) < 4:
        raise ValueError("Need at least 4 bones with matching names to line up Unity and Blender")
    cu, cb = pu - pu.mean(0), pb - pb.mean(0)
    best = None
    for perm in itertools.permutations(range(3)):
        for signs in itertools.product((1.0, -1.0), repeat=3):
            M = np.zeros((3, 3))
            for i in range(3):
                M[i, perm[i]] = signs[i]
            q = cu @ M.T
            s = np.sum(q * cb) / max(np.sum(q * q), 1e-12)
            if s <= 0:
                continue
            err = np.sum((s * q - cb) ** 2) / max(np.sum(cb * cb), 1e-12)
            if best is None or err < best[3]:
                best = (M, s, None, err)
    M, s, _, err = best
    return M, s, pb.mean(0) - s * (M @ pu.mean(0)), float(np.sqrt(err))


def to_blender_rotation(q, M):
    """Conjugate rotations by the axis map: M R M^T (valid even when M flips handedness)."""
    return q_from_mat(M @ q_to_mat(q) @ M.T)


def solve_pose(bones, mapped, hips_bone, hips_head):
    """Compute Blender pose-bone values.

    bones: list of dicts in parents-first order with keys
        name, parent (index or -1), rest_rot (4,) and head (3,) of bone.matrix_local in armature space.
    mapped: {bone index: (F, 4) armature-space rotation change from rest (pose = delta * rest)}.
    hips_bone: bone index whose head follows hips_head (F, 3) in armature space, or None.
    Returns {bone index: (rotation_quaternion (F, 4), location (F, 3) or None)} for every bone that moves.
    """
    F = next(iter(mapped.values())).shape[0] if mapped else (len(hips_head) if hips_head is not None else 1)
    pose_rot, pose_head, out = {}, {}, {}
    for j, b in enumerate(bones):
        p = b["parent"]
        if p < 0:
            rel_rot, rel_pos = b["rest_rot"], b["head"]
            prot, phead = np.broadcast_to(IDENTITY, (F, 4)), np.zeros((F, 3))
        else:
            pr = bones[p]
            inv = qconj(pr["rest_rot"])
            rel_rot, rel_pos = qmul(inv, b["rest_rot"]), qrot(inv, b["head"] - pr["head"])
            prot, phead = pose_rot[p], pose_head[p]
        pred_rot = qmul(prot, rel_rot)
        pred_head = phead + qrot(prot, np.broadcast_to(rel_pos, (F, 3)))
        rot = qmul(mapped[j], b["rest_rot"]) if j in mapped else pred_rot
        head = pred_head
        loc = None
        if j == hips_bone and hips_head is not None:
            head = np.asarray(hips_head, float)
            loc = qrot(qconj(pred_rot), head - pred_head)
        if j in mapped or loc is not None:
            basis = make_continuous(qnormalize(qmul(qconj(pred_rot), rot)))
            out[j] = (basis, loc)
        pose_rot[j], pose_head[j] = rot, head
    return out
