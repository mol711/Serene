"""Ceiling lamp (the sketch's three hanging lights): a canopy on the ceiling, a rod down to a hub, three curved
arms, and a small lantern hanging from the end of each arm.

Origin (KEEP_ORIGIN): the centre of the canopy's top, which touches the ceiling. Everything hangs below it
(negative Z). Front is Blender -Y (one arm points to the front).
"""
import math

from roomlib import box, join, material, sphere, swept, turned
from spec import CEILING_LAMP as C

NAME = "CeilingLamp"
KEEP_ORIGIN = True


def _lantern(i, x, y, top, metal, glass):
    w, h = C["lantern_w"], C["lantern_h"]
    hw = w / 2
    out = [
        turned(f"Cap{i}", (x, y, top - 4.0), (x, y, top), [(0, hw * 1.25), (0.5, hw * 0.7), (1, 0.6)], metal, 4),
        box(f"Bottom{i}", (w + 1, w + 1, 1.2), (x, y, top - h + 0.6), metal),
        box(f"Glass{i}", (w - 1, w - 1, h - 5.2), (x, y, top - 4.0 - (h - 5.2) / 2), glass),
        sphere(f"Finial{i}", (x, y, top - h - 1.2), 1.3, metal),
    ]
    for sx in (-1, 1):
        for sy in (-1, 1):
            out.append(box(f"Post{i}{sx}{sy}", (0.8, 0.8, h - 4.0), (x + sx * hw, y + sy * hw, top - 2.0 - (h - 4.0) / 2), metal))
    # The cap is turned with 4 segments: rotate it 45 degrees so its edges line up with the box.
    cap = out[0]
    from mathutils import Matrix
    centre = (x * 0.01, y * 0.01, 0)
    cap.data.transform(Matrix.Translation(centre) @ Matrix.Rotation(math.radians(45), 4, "Z") @ Matrix.Translation(tuple(-c for c in centre)))
    return out


def build():
    metal = material("LampMetal", "#2e2a26", roughness=0.45, metallic=0.7)
    brass = material("Brass", "#b08a40", roughness=0.35, metallic=0.8)
    glass = material("LampGlass", "#f6e2b8", roughness=0.3)

    drop, span = C["drop"], C["span"]
    hub_z = -30.0
    parts = [
        turned("Canopy", (0, 0, -4.0), (0, 0, 0), [(0, 3.0), (0.6, 6.5), (1, 7.0)], brass, 20),
        turned("Rod", (0, 0, -4.0), (0, 0, hub_z), [(0, 0.6), (1, 0.6)], metal, 8),
        sphere("Hub", (0, 0, hub_z), 3.0, brass),
    ]
    lantern_top = -(drop - C["lantern_h"] - 2.5)
    for i in range(C["arms"]):
        a = -math.pi / 2 + 2 * math.pi * i / C["arms"]   # the first arm points to the front (-Y)
        cx, cy = math.cos(a), math.sin(a)
        path = [(cx * 2, cy * 2, hub_z), (cx * span * 0.45, cy * span * 0.45, hub_z + 7), (cx * span * 0.85, cy * span * 0.85, hub_z + 6),
                (cx * span, cy * span, hub_z + 1)]
        parts.append(swept(f"Arm{i}", path, [0.7, 0.6, 0.6, 0.6], metal, 8))
        x, y = cx * span, cy * span
        parts.append(turned(f"Hanger{i}", (x, y, hub_z + 1), (x, y, lantern_top), [(0, 0.3), (1, 0.3)], metal, 6))
        parts += _lantern(i, x, y, lantern_top, metal, glass)
    return [join(NAME, parts)]
