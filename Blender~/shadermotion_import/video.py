"""Read video frames through an ffmpeg executable, downscaled so every grid square is 4x4 pixels."""
import os
import re
import shutil
import subprocess
import tempfile

import numpy as np

from . import codec

FRAME_W, FRAME_H = codec.GRID_W * 4, codec.GRID_H * 4  # 320 x 180


def find_ffmpeg(preferred=""):
    """The preference path, then ffmpeg on PATH, then the imageio-ffmpeg package if installed."""
    if preferred:
        p = os.path.expanduser(preferred.strip().strip('"'))
        if os.path.isdir(p):
            p = os.path.join(p, "ffmpeg.exe" if os.name == "nt" else "ffmpeg")
        if os.path.isfile(p):
            return p
    found = shutil.which("ffmpeg")
    if found:
        return found
    try:
        import imageio_ffmpeg
        return imageio_ffmpeg.get_ffmpeg_exe()
    except Exception:
        return None


def _popen_kwargs():
    return {"creationflags": 0x08000000} if os.name == "nt" else {}  # CREATE_NO_WINDOW


def probe_duration(ffmpeg, path):
    """Video duration in seconds, or None. Parsed from ffmpeg's banner (no ffprobe needed)."""
    try:
        r = subprocess.run([ffmpeg, "-hide_banner", "-nostdin", "-i", path], capture_output=True,
                           text=True, errors="replace", timeout=30, **_popen_kwargs())
    except Exception:
        return None
    m = re.search(r"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", r.stderr)
    return int(m.group(1)) * 3600 + int(m.group(2)) * 60 + float(m.group(3)) if m else None


def iter_frames(ffmpeg, path, fps, start=0.0, duration=0.0):
    """Yield (180, 320, 3) uint8 frames resampled to `fps`."""
    cmd = [ffmpeg, "-v", "error", "-nostdin"]
    if start > 0:
        cmd += ["-ss", f"{start:.3f}"]
    cmd += ["-i", path]
    if duration > 0:
        cmd += ["-t", f"{duration:.3f}"]
    # area scaling averages each square; RGB conversion honours the video's range/matrix tags
    cmd += ["-an", "-vf", f"fps={fps:.6f},scale={FRAME_W}:{FRAME_H}:flags=area",
            "-f", "rawvideo", "-pix_fmt", "rgb24", "-"]
    size = FRAME_W * FRAME_H * 3
    with tempfile.TemporaryFile() as err:
        proc = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=err, **_popen_kwargs())
        try:
            while True:
                buf = proc.stdout.read(size)
                if len(buf) < size:
                    break
                yield np.frombuffer(buf, dtype=np.uint8).reshape(FRAME_H, FRAME_W, 3)
        finally:
            proc.stdout.close()
            code = proc.wait()
        if code != 0:
            err.seek(0)
            raise RuntimeError("ffmpeg failed: " + err.read().decode(errors="replace").strip()[-500:])
