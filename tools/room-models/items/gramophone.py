"""Gramophone (the sketch's "record player"): a wooden case with a turntable and a record, a tone arm, and a
brass horn rising from the back and flaring toward the front. It stands in the bookshelf's display compartment
(RoomModelPrefabs puts it there).

Origin: bottom centre. Front is Blender -Y.
"""
import math

from roomlib import box, join, material, sphere, swept, turned
from spec import GRAMOPHONE as G, PALETTE

NAME = "Gramophone"


def build():
    wood = material("Wood", PALETTE["wood"], roughness=0.4)
    wood_dark = material("WoodDark", PALETTE["wood_dark"], roughness=0.45)
    brass = material("Brass", PALETTE["brass"], roughness=0.35, metallic=0.8)
    record = material("Record", "#141216", roughness=0.25)
    label = material("RecordLabel", "#8a2c32", roughness=0.6)
    horn_inside = material("HornInside", "#3a2a1c", roughness=0.5, metallic=0.4)

    w, d, bh = G["W"], G["D"], G["box_h"]
    parts = [
        box("Plinth", (w + 2, d + 2, 2.0), (0, 0, 1.0), wood_dark, bevel_cm=0.4),
        box("Case", (w, d, bh - 2.0), (0, 0, 2.0 + (bh - 2.0) / 2), wood, bevel_cm=0.6),
        box("CaseLip", (w + 1, d + 1, 1.0), (0, 0, bh - 0.5), wood_dark, bevel_cm=0.3),
        # Winding crank on the right side.
        swept("Crank", [(w / 2, 2, bh * 0.5), (w / 2 + 3, 2, bh * 0.5), (w / 2 + 3, 2, bh * 0.5 - 4)], [0.4, 0.4, 0.4], brass, 6),
        sphere("CrankKnob", (w / 2 + 3, 2, bh * 0.5 - 4.8), 0.9, wood_dark),
    ]
    # Feet at the corners.
    for sx in (-1, 1):
        for sy in (-1, 1):
            parts.append(sphere(f"Foot{sx}{sy}", (sx * (w / 2 - 1), sy * (d / 2 - 1), 0.9), 1.1, brass, squash=0.8))
    # Turntable and record, a little toward the front.
    cx, cy, top = 0.0, -2.0, bh
    parts += [
        turned("Platter", (cx, cy, top), (cx, cy, top + 0.8), [(0, 11.5), (1, 11.5)], wood_dark, 32),
        turned("Record", (cx, cy, top + 0.8), (cx, cy, top + 1.0), [(0, 11.0), (1, 11.0)], record, 32),
        turned("Label", (cx, cy, top + 1.0), (cx, cy, top + 1.05), [(0, 3.5), (1, 3.5)], label, 20),
        turned("Spindle", (cx, cy, top + 1.0), (cx, cy, top + 2.0), [(0, 0.25), (1, 0.2)], brass, 8),
    ]
    # Tone arm from the back right to the record's outer groove, with the horn's neck behind it.
    base = (w / 2 - 4, d / 2 - 4, top)
    parts += [
        turned("ArmBase", base, (base[0], base[1], top + 3.0), [(0, 1.6), (1, 1.2)], brass, 12),
        swept("Arm", [(base[0], base[1], top + 3.0), (base[0] - 3, base[1] - 6, top + 3.6), (cx + 6.5, cy - 4.5, top + 3.0)],
              [0.7, 0.6, 0.5], brass, 8),
        turned("SoundBox", (cx + 6.5, cy - 4.5, top + 1.4), (cx + 6.5, cy - 4.5, top + 3.4), [(0, 1.8), (1, 1.8)], brass, 14),
    ]
    # Horn: a neck from the arm base up behind the record, then a bell flaring forward and up.
    neck = [(base[0], base[1], top + 3.0), (base[0] - 2, base[1] + 1, top + 9), (0, d / 2 - 2, top + 16)]
    parts.append(swept("HornNeck", neck, [1.2, 1.4, 1.8], brass, 12))
    p0 = (0, d / 2 - 2, top + 16)
    p1 = (0, -6.0, G["H"] - 4.0)
    r = G["horn_r"]
    profile = [(t, 1.8 + (r - 1.8) * (math.exp(3.2 * t) - 1) / (math.exp(3.2) - 1)) for t in (0, 0.2, 0.4, 0.55, 0.7, 0.8, 0.9, 0.96, 1.0)]
    parts.append(turned("Horn", p0, p1, profile, brass, 24))
    # Dark throat seen inside the mouth: a thin disc just behind the rim.
    ax = [p1[i] - p0[i] for i in range(3)]
    n = math.sqrt(sum(a * a for a in ax))
    u = [a / n for a in ax]
    q0 = tuple(p1[i] - u[i] * 0.6 for i in range(3))
    q1 = tuple(p1[i] + u[i] * 0.05 for i in range(3))
    parts.append(turned("HornThroat", q0, q1, [(0, r * 0.93), (1, r * 0.93)], horn_inside, 24))
    return [join(NAME, parts)]
