"""Decode the images from UnityPlayersTest with the Blender add-on's code and compare with the poses Unity had.
Run:  python Tests~/check_players.py <project>/PlayersTest      (needs numpy and pillow)"""
import json, os, sys
import numpy as np
from PIL import Image
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Blender~"))
import shadermotion_import as smi  # noqa: E402
from shadermotion_import import solve  # noqa: E402

fails = 0
for scene in json.load(open(os.path.join(sys.argv[1], "truth.json")))["scenes"]:
    name = os.path.basename(scene["image"])[:-4]
    img = Image.open(scene["image"]).convert("RGB").resize((320, 180), Image.BOX)
    frames = [np.asarray(img)]
    headers = {}
    solo = solve.Manifest.load(scene["truths"][0]["manifest"])
    smi.decode_frames(solo, frames, 0, headers=headers)
    players = smi.find_players(headers)
    print(f"== {name}: found " + ", ".join(f"{smi.player_name(k)} {v['fingerprint']:03X} {v['width']} columns" for k, v in players.items()))
    for t in scene["truths"]:
        want = (0, 1, 38, 39)[t["player"]]
        m = solve.Manifest.load(t["manifest"])
        clash = smi.overlap_message(want, players)
        v = smi.decode_frames(m, frames, want)
        shape_err = np.abs(m.decode_shapes(v)[0] * 100 - np.array(t["weights"])).max()
        local, _, _ = m.decode(v)
        q = np.array(t["rotations"]).reshape(-1, 4)[:, [3, 0, 1, 2]]
        got = local[0][[m.paths.index(p) for p in t["paths"]]]
        bone_err = np.degrees(2 * np.arccos(np.clip(np.abs((q * got).sum(1)), 0, 1))).max()
        ok = m.check_header(v)[0] and shape_err < 1 and bone_err < 1.5 and not clash
        fails += not ok
        print(f"  {'ok  ' if ok else 'FAIL'} P{t['player'] + 1} {os.path.basename(t['manifest']).split('Recorder')[0]}: worst face weight"
              f" off by {shape_err:.2f}%, worst bone off by {bone_err:.2f} deg" + (f" [{clash[:44]}...]" if clash else ""))
print("ALL PASSED" if not fails else f"{fails} FAILED")
sys.exit(bool(fails))
