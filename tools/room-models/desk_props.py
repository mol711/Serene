"""Fix the small props on the room desk in Unity's RoomDesk.glb, in place (2026-12-16, user feedback).

1. The three books lying on the desk ("Books" node) were mapped like books standing on a shelf: their big
   covers got the page strip of the library atlas and the spine faced the chair, so from the camera they read
   as a stack of paper. This remaps each book box: spine on the -Z face (the camera side; Unity's model front
   is -Z and the desk stands at yaw 180), leather covers on top and bottom, the page strip on the fore-edge (+Z)
   and on both ends (+-X).
2. The sheet of paper ("Papers" node) moves to the middle of the desk top.

Only TEXCOORD_0 of the book primitives and the Papers translation change; the mesh, the materials and the
textures stay. Running it again gives the same file.

    python tools/room-models/desk_props.py unity/Assets/3Dmodels/Team/Room/RoomDesk.glb
"""
import json
import math
import struct
import sys

# Library atlas (tools/room-textures build.py book_uv): 8 binding columns; the leather of each column spans
# v 0.01-0.86 and the page strip v 0.89-0.98.
PAPER_CENTRE = (0.0, 0.0)   # desk space x, z (m); y keeps the desk top


def main(path):
    data = bytearray(open(path, 'rb').read())
    json_len = struct.unpack_from('<I', data, 12)[0]
    doc = json.loads(data[20:20 + json_len])
    bin_start = 20 + json_len + 8

    def view(index):
        a = doc['accessors'][index]
        v = doc['bufferViews'][a['bufferView']]
        width = {'VEC2': 2, 'VEC3': 3}[a['type']]
        if a['componentType'] != 5126 or 'sparse' in a:
            raise ValueError('expected dense floats')
        offset = bin_start + v.get('byteOffset', 0) + a.get('byteOffset', 0)
        return offset, v.get('byteStride', width * 4), width, a['count']

    def read(index):
        offset, stride, width, count = view(index)
        return [struct.unpack_from('<' + 'f' * width, data, offset + k * stride) for k in range(count)]

    books = next(n for n in doc['nodes'] if n.get('name') == 'Books')
    for prim in doc['meshes'][books['mesh']]['primitives']:
        material = doc['materials'][prim['material']]['name']
        binding = int(material[4:])
        pos = read(prim['attributes']['POSITION'])
        nrm = read(prim['attributes']['NORMAL'])
        if len(pos) != 24:
            raise ValueError(f'{material}: expected one box of 24 corners, got {len(pos)}')
        # The box's own frame from its first corner (same corner order as build.py book_uv).
        edges = [[pos[k][i] - pos[0][i] for i in range(3)] for k in (12, 3, 6)]
        lengths = [math.sqrt(sum(c * c for c in e)) for e in edges]
        axes = [[c / l for c in e] for e, l in zip(edges, lengths)]
        uv = []
        for p, n in zip(pos, nrm):
            d = [p[i] - pos[0][i] for i in range(3)]
            x, y, z = (sum(d[i] * axes[a][i] for i in range(3)) / lengths[a] for a in range(3))
            if any(abs(c - round(c)) > 1e-3 or round(c) not in (0, 1) for c in (x, y, z)):
                raise ValueError(f'{material}: corner order changed')
            x, y, z = round(x), round(y), round(z)   # x along the length, y across the thickness, z across the depth
            if n[2] < -0.9:        # spine, toward the camera
                s, v = y, 0.01 + 0.85 * x
            elif n[2] > 0.9:       # fore-edge
                s, v = x, 0.89 + 0.09 * y
            elif abs(n[0]) > 0.7:  # head and tail
                s, v = z, 0.89 + 0.09 * y
            else:                  # covers
                s, v = z, 0.01 + 0.85 * x
            uv.append(((binding + 0.05 + 0.90 * s) / 8, v))
        offset, stride, width, count = view(prim['attributes']['TEXCOORD_0'])
        for k, (u, v) in enumerate(uv):
            struct.pack_into('<ff', data, offset + k * stride, u, v)

    papers = next(n for n in doc['nodes'] if n.get('name') == 'Papers')
    papers['translation'] = [PAPER_CENTRE[0], papers['translation'][1], PAPER_CENTRE[1]]

    text = json.dumps(doc, separators=(',', ':'), ensure_ascii=False).encode('utf-8')
    text += b' ' * (-len(text) % 4)
    rest = data[20 + json_len:]
    out = bytearray(data[:12]) + struct.pack('<I4s', len(text), b'JSON') + text + rest
    struct.pack_into('<I', out, 8, len(out))
    open(path, 'wb').write(out)
    print(f'DESK_PROPS_OK {path}')


if __name__ == '__main__':
    main(sys.argv[1])
