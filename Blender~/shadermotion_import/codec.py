"""Video tile codec: a numpy port of ShaderMotion's Shader/Codec.hlsl and Shader/VideoLayout.hlsl.

Each slot is a 2x1 "tile" of colored squares on an 80x45 square grid covering the whole frame.
A tile stores one number in [-1, 1] as a continuous base-3 Gray code over 6 color channels.
No Blender imports here, so it can be tested with plain Python + numpy.
"""
import numpy as np

RADIX = 3
TILE_LEN = 2  # squares per tile
TILE_POW = RADIX ** (TILE_LEN * 3)  # 729
HALF = (TILE_POW - 1) // 2  # 364
GRID_W, GRID_H = 80, 45  # squares
TILES_X = GRID_W // TILE_LEN  # 40 tile columns
LAYER_COLS = 3  # tile columns per original layer stripe (layers 0-11)
PLAYER_LAYERS = (0, 1, 38, 39)  # recorder layers of P1-P4, same as MotionLayout.PlayerLayers


# ---- frame -> squares ----

def frame_squares(frame):
    """Average the inner part of every square. frame: (H, W, 3) uint8/float in 0..255, H and W
    multiples of 45 and 80 (the importer asks ffmpeg for 320x180, i.e. 4x4 px per square).
    Returns (45, 80, 3) floats in 0..1."""
    h, w = frame.shape[:2]
    sy, sx = h // GRID_H, w // GRID_W
    f = np.asarray(frame, dtype=np.float32)[:GRID_H * sy, :GRID_W * sx].reshape(GRID_H, sy, GRID_W, sx, 3)
    # skip the outer ring of pixels in each square, where compression blurs neighbours together
    y0, y1 = (1, sy - 1) if sy > 2 else (0, sy)
    x0, x1 = (1, sx - 1) if sx > 2 else (0, sx)
    return f[:, y0:y1, :, x0:x1].mean(axis=(1, 3)) / 255.0


def layer_column(layer):
    """First tile column of a layer, counted from its edge of the frame (even: left, odd: right, mirrored)."""
    return layer // 2 * LAYER_COLS if layer < 12 else layer // 2 - 6


def layer_columns(layer, width):
    """The set of tile columns, from the left, that a section of this width covers."""
    x = range(layer_column(layer), layer_column(layer) + width)
    return {TILES_X - 1 - c for c in x} if layer & 1 else set(x)


def slot_squares(slots, layer=0):
    """Grid coordinates of each slot's two squares: (rows, cols0, cols1) index arrays."""
    slots = np.asarray(slots)
    x = slots // GRID_H + layer_column(layer)
    y = slots % GRID_H
    if layer & 1:  # odd layers are mirrored on the right edge, squares included
        x = TILES_X - 1 - x
        return y, 2 * x + 1, 2 * x
    return y, 2 * x, 2 * x + 1


def read_slots(squares, slots, layer=0):
    """Decode the given slots from a (45, 80, 3) squares array. Returns float array in ~[-1, 1]."""
    rows, c0, c1 = slot_squares(slots, layer)
    colors = np.stack([squares[rows, c0], squares[rows, c1]], axis=1)  # (N, 2, 3)
    return decode_snorm(colors)


# ---- Gray code (Codec.hlsl) ----

def _hlsl_round(v):
    return np.floor(v + 0.5)


def decode_snorm(colors):
    """colors: (N, 2, 3) RGB in 0..1 (gamma space, as captured). Port of DecodeVideoSnorm."""
    c = np.asarray(colors, dtype=np.float64) * (RADIX - 1)
    n = c.shape[0]
    x = np.zeros(n); y = np.zeros(n); z = np.zeros(n)
    for i in range(TILE_LEN):
        for ch in (1, 0, 2):  # g, r, b
            v = c[:, i, ch]
            v = np.where(x.astype(np.int64) & 1, RADIX - 1 - v, v)
            rv = _hlsl_round(v)
            x = x * RADIX + rv
            frac = v - rv
            y = np.where(rv == 0, y, frac)
            z = np.where(rv == RADIX - 1, z, frac)
    return _gray_sum(x - HALF, y, z) / HALF


def _gray_sum(x, y, z):
    px = np.maximum(0, 2 * z)
    py = np.maximum(0, -2 * y)
    return (np.minimum(px, py) / np.maximum(np.maximum(px, py) - px * py, 1e-5) * (px - py) + (px - py)) * 0.5 + x


def decode_float(hi, lo, pow_=TILE_POW):
    """Combine a hi/lo slot pair into one high-precision value. Port of ShaderImpl.DecodeVideoFloat."""
    half = (pow_ - 1) // 2
    hi = np.asarray(hi, dtype=np.float64) * half + half
    lo = np.asarray(lo, dtype=np.float64) * half + half
    x = np.round(lo).astype(np.int64)
    y = np.minimum(lo - x, 0)
    z = np.maximum(lo - x, 0)
    r = np.round(hi).astype(np.int64)
    odd = (r & 1) != 0
    x, y, z = np.where(odd, pow_ - 1 - x, x), np.where(odd, -z, y), np.where(odd, -y, z)
    y = y + np.where(x == 0, np.minimum(0, hi - r), 0)
    z = z + np.where(x == pow_ - 1, np.maximum(0, hi - r), 0)
    x = x + r * pow_ - (pow_ * pow_ - 1) // 2
    y = y + 0.5
    z = z - 0.5
    return ((y + z) / np.maximum(np.abs(y), np.abs(z)) * 0.5 + x) / half


# ---- encoder (EncodeVideoSnorm), used by the tests to synthesize frames ----

def encode_snorm(value, hi=False):
    """Returns ((r,g,b), (r,g,b)) in 0..1 for one value, like the recorder shader."""
    big = (TILE_POW * TILE_POW - 1) // 2
    x = min(max(HALF * value, -big), big)
    fl = np.floor(x)
    wt = np.array([1 - (x - fl), x - fl]) / (RADIX - 1)
    state = np.array([int(fl) + big, int(fl) + big + 1], dtype=np.int64)
    c = [[0.0, 0.0, 0.0], [0.0, 0.0, 0.0]]

    def pop():
        nonlocal state
        d = state % RADIX
        state = state // RADIX
        d = np.where(state & 1, RADIX - 1 - d, d)
        return float(np.dot(d, wt))

    for _ in range(2 if hi else 1):
        for i in range(TILE_LEN - 1, -1, -1):
            c[i][2] = pop()  # b
            c[i][0] = pop()  # r
            c[i][1] = pop()  # g
    return c


def render_frame(values, layer=0, px=4):
    """Synthesize a captured frame (uint8, 45*px x 80*px) from {slot: value} or {slot: (value, hi)}."""
    squares = np.zeros((GRID_H, GRID_W, 3))
    zero = encode_snorm(0.0, False)  # the recorder's background quad writes 0 over the whole layer
    squares[:, 0::2], squares[:, 1::2] = zero[0], zero[1]
    for slot, v in values.items():
        v, hi = v if isinstance(v, tuple) else (v, False)
        (row,), (a,), (b,) = slot_squares([slot], layer)
        c = encode_snorm(v, hi)
        squares[row, a], squares[row, b] = c[0], c[1]
    img = np.repeat(np.repeat(squares, px, axis=0), px, axis=1)
    return np.clip(np.round(img * 255), 0, 255).astype(np.uint8)
