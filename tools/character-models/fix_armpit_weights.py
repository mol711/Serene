"""Smooth the armpit skin weights of a VRM (glTF binary) so the clothes do not tear when the arms come down.

Why: in mogana.vrm (Tripo AI output, rigged afterwards) the sleeve below the shoulder is 100 % upper_arm
and the torso next to it is 100 % chest, with no blend in between at the front, back and underside of the
armpit. When the arm is lowered toward the body, the sleeve swings into the torso and the torso pokes out
through the sleeve as a jagged patch.

What it does: for vertices near each arm root (the shoulder top, which already has a gradient, and the chest
front/back where the suspenders run are left alone), the share of weight on the arm chain (upper_arm and
everything under it) is moved toward a smooth ramp along the arm axis: 0 at |x| = X0, 1 at |x| = X1.
The arm-chain bones and the other bones keep their relative proportions; only the split between the two
groups changes. Only JOINTS_0 / WEIGHTS_0 of the first mesh (the body) are rewritten in place, so every
other byte of the file (VRM meta, MToon, spring bones, expressions) stays the same.

The rest pose (T-pose) looks identical before and after; only bent arms change.

Usage (uv):
    uv run --no-project --with numpy python -I tools/character-models/fix_armpit_weights.py IN.vrm OUT.vrm

Run it on the original model, not on an already-fixed one (running twice moves the weights again).
The original Mogana model (v0.11) is in git history (commit c1645b5). The bundled mogana.vrm is now the
team's v0.15 (v0.14 skirt spring-bone fix + this armpit fix), which already has this fix: do not run it on that.
"""
import json
import struct
import sys

import numpy as np

# Ramp along the arm axis (metres, glTF coordinates; the left arm is +X, the model faces +Z, Y is up).
# Mogana's upper_arm head is at |x| = 0.113, y = 1.29.
X0, X1 = 0.07, 0.17
Y0, Y1 = 1.10, 1.36   # vertical band of the armpit zone
YTOP = 1.30           # fade out above this: the shoulder top already has a gradient
ZLIM = 0.05           # on the torso (|x| < 0.10), only touch |z| < ZLIM (+ 3 cm fade): keeps the suspenders

CT = {5126: np.float32, 5121: np.uint8, 5123: np.uint16, 5125: np.uint32}
NC = {"SCALAR": 1, "VEC3": 3, "VEC4": 4, "MAT4": 16}


def ss(t):
    t = np.clip(t, 0.0, 1.0)
    return t * t * (3 - 2 * t)


class Glb:
    def __init__(self, path):
        self.raw = bytearray(open(path, "rb").read())
        if self.raw[:4] != b"glTF":
            raise SystemExit("not a glTF binary: " + path)
        json_len = struct.unpack_from("<I", self.raw, 12)[0]
        self.j = json.loads(self.raw[20:20 + json_len])
        self.bin = 20 + json_len + 8

    def _loc(self, i):
        a = self.j["accessors"][i]
        bv = self.j["bufferViews"][a["bufferView"]]
        dt = CT[a["componentType"]]
        n = NC[a["type"]]
        if bv.get("byteStride", np.dtype(dt).itemsize * n) != np.dtype(dt).itemsize * n:
            raise SystemExit("interleaved accessors are not supported")
        return self.bin + bv.get("byteOffset", 0) + a.get("byteOffset", 0), dt, a["count"], n

    def read(self, i):
        start, dt, count, n = self._loc(i)
        size = count * n * np.dtype(dt).itemsize
        return np.frombuffer(bytes(self.raw[start:start + size]), dtype=dt).reshape(count, n).copy()

    def write(self, i, arr):
        start, dt, count, n = self._loc(i)
        data = np.ascontiguousarray(arr.astype(dt)).reshape(count, n).tobytes()
        self.raw[start:start + len(data)] = data


def subtree(j, root):
    out, stack = [root], [root]
    while stack:
        for c in j["nodes"][stack.pop()].get("children", []):
            out.append(c)
            stack.append(c)
    return out


def main(src, dst):
    g = Glb(src)
    j = g.j
    joints = j["skins"][0]["joints"]
    jidx = {node: k for k, node in enumerate(joints)}
    human = j["extensions"]["VRMC_vrm"]["humanoid"]["humanBones"]
    nj = len(joints)

    prims = j["meshes"][j["nodes"][next(i for i, n in enumerate(j["nodes"]) if n.get("name") == "Body")]["mesh"]]["primitives"]
    pos, dense, sizes = [], [], []
    for pr in prims:
        at = pr["attributes"]
        p = g.read(at["POSITION"]).astype(float)
        jj = g.read(at["JOINTS_0"]).astype(int)
        ww = g.read(at["WEIGHTS_0"]).astype(float)
        d = np.zeros((len(p), nj))
        np.add.at(d, (np.arange(len(p))[:, None].repeat(4, 1), jj), ww)
        pos.append(p)
        dense.append(d)
        sizes.append(len(p))
    P = np.vstack(pos)
    D = np.vstack(dense)

    changed = 0
    for side, sign in (("left", 1), ("right", -1)):
        ua_node = human[side + "UpperArm"]["node"]
        sh_node = human[side + "Shoulder"]["node"]
        arm = [jidx[n] for n in subtree(j, ua_node) if n in jidx]
        ua, sh = jidx[ua_node], jidx[sh_node]
        nonarm = np.ones(nj, bool)
        nonarm[arm] = False

        x = P[:, 0] * sign
        y = P[:, 1]
        z = np.abs(P[:, 2])
        f = ss((y - Y0) / 0.04) * ss((Y1 - y) / 0.04) * ss((x - 0.02) / 0.03) * ss((0.26 - x) / 0.04)
        f *= ss((YTOP + 0.03 - y) / 0.05)
        zf = ss((ZLIM - z) / 0.03)
        f *= zf + (1 - zf) * ss((x - 0.10) / 0.03)

        A = D[:, arm].sum(1)
        T = D[:, nonarm].sum(1)
        target = ss((x - X0) / (X1 - X0))
        newA = A + (target - A) * f
        for v in np.where(np.abs(newA - A) > 1e-6)[0]:
            a, na = A[v], newA[v]
            if a > 1e-6:
                D[v, arm] *= na / a
            else:
                D[v, ua] = na
            if T[v] > 1e-6:
                D[v, nonarm] *= (1 - na) / T[v]
            else:
                D[v, sh] = 1 - na
            changed += 1

    offset = 0
    for pr, n in zip(prims, sizes):
        d = D[offset:offset + n]
        offset += n
        jj = np.argsort(-d, axis=1)[:, :4]
        ww = np.take_along_axis(d, jj, 1)
        ww[ww < 1e-4] = 0
        ww /= ww.sum(1, keepdims=True)
        jj[ww == 0] = 0
        g.write(pr["attributes"]["JOINTS_0"], jj)
        g.write(pr["attributes"]["WEIGHTS_0"], ww)

    open(dst, "wb").write(bytes(g.raw))
    print(f"changed {changed} vertices; wrote {dst}")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit(__doc__)
    main(sys.argv[1], sys.argv[2])
