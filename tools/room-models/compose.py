"""Place the built GLBs in the room by the spec layout and render a check image (run inside Blender).

Usage (PowerShell, from the repository root, after build.py):
  & "C:\\Program Files\\Blender Foundation\\Blender 5.2\\blender.exe" -b --factory-startup `
      -P tools/room-models/compose.py -- --dir artifacts/room-models

Writes <dir>/room-composed.png and <dir>/room-composed.blend. Items whose GLB is missing are skipped.
"""
import math
import sys
from pathlib import Path

import bpy
from mathutils import Vector

sys.path.insert(0, str(Path(__file__).resolve().parent))
from spec import ROOM  # noqa: E402

# Spec layout (room cm): centre of the footprint and which way the item's front faces in the room.
# Front directions: "+z" toward the door, "-z" toward the window wall, "-x" toward the left wall.
LAYOUT = {
    "desk": ((355.0, 27.5), "+z"),
    "chair": ((355.5, 92.5), "-z"),
    "bookshelf": ((480.0, 145.0), "-x"),
}
# Models face Blender -Y. Room +z is Blender -Y, room -x is Blender -X.
ROTATION_DEG = {"+z": 0.0, "-z": 180.0, "-x": -90.0, "+x": 90.0}
HIDE = ["Room_Ceiling", "Room_Wall_Door", "Room_Wall_Right"]


def to_blender(x, z):
    return Vector(((x - ROOM["W"] / 2) * 0.01, (ROOM["D"] / 2 - z) * 0.01, 0.0))


def import_glb(path):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=str(path))
    return [o for o in bpy.data.objects if o not in before]


def main():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    folder = Path(argv[argv.index("--dir") + 1] if "--dir" in argv else "artifacts/room-models").resolve()
    for o in list(bpy.data.objects):
        bpy.data.objects.remove(o)
    room = import_glb(folder / "room.glb")
    for o in room:
        if any(o.name.startswith(h) for h in HIDE):
            o.hide_render = True
    for item, ((x, z), facing) in LAYOUT.items():
        path = folder / f"{item}.glb"
        if not path.exists():
            print("SKIP", item)
            continue
        root = bpy.data.objects.new(f"Place_{item}", None)
        bpy.context.scene.collection.objects.link(root)
        for o in import_glb(path):
            if o.parent is None:
                o.parent = root
        root.location = to_blender(x, z)
        root.rotation_euler = (0, 0, math.radians(ROTATION_DEG[facing]))
        print("PLACED", item, tuple(round(v, 3) for v in root.location), facing)

    scene = bpy.context.scene
    cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam"))
    cam.data.lens = 24
    scene.collection.objects.link(cam)
    # From behind the (hidden) door wall, right side, looking at the window wall and the desk corner.
    cam.location = Vector((2.2, -3.6, 2.3))
    cam.rotation_euler = (Vector((0.6, 0.6, 0.9)) - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.camera = cam
    sun = bpy.data.objects.new("Sun", bpy.data.lights.new("Sun", "SUN"))
    sun.data.energy = 3.0
    sun.rotation_euler = (math.radians(55), math.radians(15), math.radians(20))
    scene.collection.objects.link(sun)
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.resolution_x, scene.render.resolution_y = 1280, 800
    scene.render.filepath = str(folder / "room-composed.png")
    bpy.ops.render.render(write_still=True)
    bpy.ops.wm.save_as_mainfile(filepath=str(folder / "room-composed.blend"), compress=True)


if __name__ == "__main__":
    main()
