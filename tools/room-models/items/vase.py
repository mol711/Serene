"""Enamel jug used as a flower vase (body about 20 cm across, 40 cm tall), handle on the right, a small plate on the
front. The flowers are not modelled here (the spec leaves the bouquet to an image-to-3D tool).

Origin: bottom centre. Front is Blender -Y. It stands on the night table (RoomModelPrefabs puts it there).
"""
import math

from roomlib import box, join, material, swept, turned
from spec import VASE as V

NAME = "Vase"


def build():
    enamel = material("Enamel", "#eef0ee", roughness=0.25)
    rim = material("EnamelRim", "#2c3e6b", roughness=0.3)
    plate = material("Brass", "#b08a40", roughness=0.35, metallic=0.8)

    r, H = V["diameter"] / 2, V["H"]
    body = turned("Body", (0, 0, 0), (0, 0, H),
                  [(0, r * 0.72), (0.02, r * 0.85), (0.25, r * 1.0), (0.55, r * 0.92), (0.75, r * 0.62),
                   (0.9, r * 0.55), (0.97, r * 0.66), (0.975, r * 0.70)], enamel, 24)
    # A blue rolled rim (a ring, so the jug stays open on top) and a dark inside just below it.
    ring = [(r * 0.72 * math.cos(2 * math.pi * k / 24), r * 0.72 * math.sin(2 * math.pi * k / 24), H) for k in range(25)]
    lip = swept("Rim", ring, [0.55] * len(ring), rim, 8)
    inside = turned("Inside", (0, 0, H - 1.0), (0, 0, H - 0.2), [(0, r * 0.68), (1, r * 0.68)], material("EnamelInside", "#3a3a40", 0.6), 24)
    base = turned("Foot", (0, 0, 0), (0, 0, 0.8), [(0, r * 0.74), (1, r * 0.74)], rim, 24)
    # Spout: a short lip pulled out toward the front-left at the rim.
    spout = swept("Spout", [(-r * 0.45, -r * 0.45, H - 2.0), (-r * 0.7, -r * 0.7, H), (-r * 0.9, -r * 0.9, H + 1.0)],
                  [1.6, 1.4, 0.9], enamel, 10)
    # Handle on the right (+X).
    handle = swept("Handle", [(r * 0.62, 0, H - 4), (r * 1.25, 0, H - 6), (r * 1.45, 0, H * 0.6), (r * 1.25, 0, H * 0.35),
                              (r * 0.95, 0, H * 0.25)], [1.0, 1.0, 1.0, 1.0, 1.0], enamel, 10)
    tag = box("Plate", (5.0, 0.3, 3.0), (0, -r * 0.98, H * 0.3), plate, bevel_cm=0.3)
    return [join(NAME, [body, lip, inside, base, spout, handle, tag])]
