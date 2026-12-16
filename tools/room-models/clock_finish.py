"""Make the clock's pendulum readable in Unity's RoomClock.glb, in place (2026-12-16, user feedback).

The pendulum shared the clock's bright "Brass" (metallic 0.8, roughness 0.35, white base colour). The room has
no reflection probe, so in Unity it mirrors the default sky and, behind the pale case glass, reads as a white
disc. This gives the pendulum its own darker, less polished brass and thins the glass in front of it.

Only the materials change; the meshes and textures stay. Running it again gives the same file.

    python tools/room-models/clock_finish.py unity/Assets/3Dmodels/Team/Room/RoomClock.glb
"""
import json
import struct
import sys

PENDULUM = {
    "name": "PendulumBrass",
    "doubleSided": True,
    "pbrMetallicRoughness": {
        "baseColorFactor": [0.62, 0.38, 0.12, 1.0],   # aged brass, like the case trim (Clock_AgedBrass)
        "metallicFactor": 0.5,
        "roughnessFactor": 0.55,
    },
}
GLASS_ALPHA = 0.05
GLASS_ROUGHNESS = 0.7


def main(path):
    data = open(path, 'rb').read()
    json_len = struct.unpack_from('<I', data, 12)[0]
    doc = json.loads(data[20:20 + json_len])

    pendulum = next(n for n in doc['nodes'] if n.get('name') == 'Clock_Pendulum')
    users = [n for n in doc['nodes'] if n.get('mesh') == pendulum['mesh']]
    if len(users) != 1:
        raise ValueError('the pendulum mesh is shared')
    names = [m.get('name') for m in doc['materials']]
    if PENDULUM['name'] in names:
        index = names.index(PENDULUM['name'])
        doc['materials'][index] = dict(PENDULUM)
    else:
        doc['materials'].append(dict(PENDULUM))
        index = len(doc['materials']) - 1
    for prim in doc['meshes'][pendulum['mesh']]['primitives']:
        prim['material'] = index

    glass = next(m for m in doc['materials'] if m.get('name') == 'ClockGlass')
    glass['pbrMetallicRoughness']['baseColorFactor'][3] = GLASS_ALPHA
    glass['pbrMetallicRoughness']['roughnessFactor'] = GLASS_ROUGHNESS

    text = json.dumps(doc, separators=(',', ':'), ensure_ascii=False).encode('utf-8')
    text += b' ' * (-len(text) % 4)
    out = bytearray(data[:12]) + struct.pack('<I4s', len(text), b'JSON') + text + data[20 + json_len:]
    struct.pack_into('<I', out, 8, len(out))
    open(path, 'wb').write(out)
    print(f'CLOCK_FINISH_OK {path}')


if __name__ == '__main__':
    main(sys.argv[1])
