"""Build room models with Blender in the background.

Usage (PowerShell, from the repository root):
  & "C:\\Program Files\\Blender Foundation\\Blender 5.2\\blender.exe" -b --factory-startup `
      -P tools/room-models/build.py -- --only chair --out artifacts/room-models [--preview]

Writes, per item: <out>/<item>.glb, <out>/<item>.blend, <out>/<item>.json (size and triangle count),
and with --preview a front-three-quarter PNG render.
"""
import argparse
import importlib
import json
import math
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE / "items"))

import bpy  # noqa: E402
from mathutils import Vector  # noqa: E402

import roomlib  # noqa: E402

ITEMS = ["chair", "desk", "bookshelf", "room", "window", "door", "curtain", "nightstand", "dresser", "bed", "clock", "painting", "rug", "vase",
         "gramophone", "wall_shelf", "ceiling_lamp"]


def render_preview(objects, path):
    scene = bpy.context.scene
    pts = [o.matrix_world @ Vector(c) for o in objects for c in o.bound_box]
    hi = max(max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts))
    centre = Vector((0, 0, max(p.z for p in pts) / 2))
    dist = hi * 2.4
    cam_data = bpy.data.cameras.new("PreviewCam")
    cam_data.lens = 50
    cam = bpy.data.objects.new("PreviewCam", cam_data)
    scene.collection.objects.link(cam)
    # Front three-quarter view: the front is -Y, so the camera stands at -Y (and a little to the right).
    cam.location = centre + Vector((dist * 0.55, -dist * 0.85, dist * 0.35))
    cam.rotation_euler = (centre - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.camera = cam
    sun_data = bpy.data.lights.new("Sun", "SUN")
    sun_data.energy = 3.0
    sun = bpy.data.objects.new("Sun", sun_data)
    sun.rotation_euler = (math.radians(50), math.radians(10), math.radians(30))
    scene.collection.objects.link(sun)
    world = bpy.data.worlds.new("World")
    world.color = (0.8, 0.8, 0.82)
    scene.world = world
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.resolution_x = 640
    scene.render.resolution_y = 640
    scene.render.filepath = str(path)
    bpy.ops.render.render(write_still=True)
    for o in (cam, sun):
        bpy.data.objects.remove(o, do_unlink=True)


def main():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    ap = argparse.ArgumentParser()
    ap.add_argument("--only", nargs="*", default=ITEMS)
    ap.add_argument("--out", default="artifacts/room-models")
    ap.add_argument("--preview", action="store_true")
    args = ap.parse_args(argv)
    out = Path(args.out).resolve()
    out.mkdir(parents=True, exist_ok=True)
    for item in args.only:
        roomlib.reset_scene()
        module = importlib.import_module(item)
        objects = module.build()
        if not getattr(module, "KEEP_ORIGIN", False):
            roomlib.origin_to_bottom_center(objects)
        info = roomlib.report(objects)
        info["item"] = item
        roomlib.export_glb(out / f"{item}.glb", objects)
        if args.preview:
            hidden = [o for o in objects if o.name in getattr(module, "PREVIEW_HIDE", [])]
            for o in hidden:
                o.hide_render = True
            render_preview([o for o in objects if o not in hidden], out / f"{item}-preview.png")
            for o in hidden:
                o.hide_render = False
        roomlib.save_blend(out / f"{item}.blend")
        (out / f"{item}.json").write_text(json.dumps(info, ensure_ascii=False, indent=2), encoding="utf-8")
        print("BUILT", json.dumps(info))


if __name__ == "__main__":
    main()
