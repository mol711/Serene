"""Check an exported GLB without Blender or Unity (plain Python 3).

Prints the size in Unity terms (UniGLTF's runtime import flips glTF +Z to Unity -Z) and where the
tallest part sits, so you can confirm the front direction: for a chair the back rest must be at
Unity +Z, meaning the sitter faces Unity -Z (FurnitureSeat's default facing).

Usage: python tools/room-models/check_glb.py artifacts/room-models/chair.glb
"""
import json
import struct
import sys

COMPONENTS = {5126: ("f", 4)}


def read_glb(path):
    data = open(path, "rb").read()
    magic, version, _ = struct.unpack_from("<4sII", data, 0)
    if magic != b"glTF" or version != 2:
        raise SystemExit("not a glTF 2.0 binary")
    offset = 12
    doc = None
    binary = b""
    while offset < len(data):
        length, kind = struct.unpack_from("<I4s", data, offset)
        chunk = data[offset + 8: offset + 8 + length]
        if kind == b"JSON":
            doc = json.loads(chunk)
        elif kind == b"BIN\x00":
            binary = chunk
        offset += 8 + length
    return doc, binary


def positions(doc, binary):
    """Vertex positions of every mesh node, moved by the node's translation (moving parts keep their pivot
    as a translation; the generators never rotate or scale nodes)."""
    pts = []
    for node in doc.get("nodes", []):
        if "mesh" not in node:
            continue
        tx, ty, tz = node.get("translation", (0.0, 0.0, 0.0))
        mesh = doc["meshes"][node["mesh"]]
        for prim in mesh["primitives"]:
            acc = doc["accessors"][prim["attributes"]["POSITION"]]
            view = doc["bufferViews"][acc["bufferView"]]
            fmt, size = COMPONENTS[acc["componentType"]]
            stride = view.get("byteStride", size * 3)
            base = view.get("byteOffset", 0) + acc.get("byteOffset", 0)
            for i in range(acc["count"]):
                x, y, z = struct.unpack_from("<3" + fmt, binary, base + i * stride)
                pts.append((x + tx, y + ty, z + tz))
    return pts


def main(path):
    doc, binary = read_glb(path)
    nodes = doc.get("nodes", [])
    moved = [n for n in nodes if any(k in n for k in ("translation", "rotation", "scale", "matrix"))]
    pts = positions(doc, binary)
    # glTF -> Unity (UniGLTF default InvertAxis = Z): (x, y, z) -> (x, y, -z)
    unity = [(x, y, -z) for x, y, z in pts]
    lo = [min(p[i] for p in unity) for i in range(3)]
    hi = [max(p[i] for p in unity) for i in range(3)]
    size_cm = [round((hi[i] - lo[i]) * 100, 1) for i in range(3)]
    top = [p for p in unity if p[1] > hi[1] - 0.05]
    top_z = sum(p[2] for p in top) / len(top)
    tris = sum(doc["accessors"][prim["indices"]]["count"] // 3
               for m in doc.get("meshes", []) for prim in m["primitives"] if "indices" in prim)
    print(f"file: {path}")
    turned = [n.get("name") for n in moved if any(k in n for k in ("rotation", "scale", "matrix"))]
    pivots = [n.get("name") for n in moved if n.get("name") not in turned]
    print(f"moving parts with a pivot (translation only): {pivots or 'none'}")
    print(f"nodes rotated or scaled: {turned or 'none'} (none expected)")
    print(f"Unity size cm (x width, y height, z depth): {size_cm}")
    print(f"Unity bounds min y: {lo[1]:.4f} (0 expected = origin at the feet)")
    print(f"Unity centre x/z: {(lo[0] + hi[0]) / 2:.4f} / {(lo[2] + hi[2]) / 2:.4f} (0 expected)")
    # Only meaningful for items whose tall part is at the back (chair back rest, desk hutch).
    print(f"tallest 5 cm sits at Unity z = {top_z:+.3f} -> if the tall part is the back, front faces Unity "
          f"{'-Z' if top_z > 0 else '+Z'} (check the preview for other items)")
    print(f"triangles: {tris}, materials: {[m.get('name') for m in doc.get('materials', [])]}")


if __name__ == "__main__":
    main(sys.argv[1])
