"""Rug (240 x 160 x 1 cm): a wine-red field, a cream border with a dark band, and a centre medallion.

The pattern is built from flat shapes for now; the spec says to paste an image for the border pattern later.
Origin: bottom centre. Lies flat on the floor; no front.
"""
from roomlib import box, join, material, turned
from spec import RUG as R

NAME = "Rug"


def build():
    field = material("RugField", "#6e2f3a", roughness=0.95)
    border = material("RugBorder", "#c9b48a", roughness=0.95)
    band = material("RugBand", "#3d2a3a", roughness=0.95)
    medallion = material("RugMedallion", "#b08a40", roughness=0.95)

    W, D, H = R["W"], R["D"], R["H"]
    b, k = 14.0, 3.0              # border width, dark band width inside the border
    parts = [
        # Border ring (four strips around the field) and the dark band inside it.
        box("BorderN", (W, b, H), (0, D / 2 - b / 2, H / 2), border),
        box("BorderS", (W, b, H), (0, -D / 2 + b / 2, H / 2), border),
        box("BorderW", (b, D - 2 * b, H), (-W / 2 + b / 2, 0, H / 2), border),
        box("BorderE", (b, D - 2 * b, H), (W / 2 - b / 2, 0, H / 2), border),
        box("BandN", (W - 2 * b, k, H), (0, D / 2 - b - k / 2, H / 2), band),
        box("BandS", (W - 2 * b, k, H), (0, -D / 2 + b + k / 2, H / 2), band),
        box("BandW", (k, D - 2 * b - 2 * k, H), (-W / 2 + b + k / 2, 0, H / 2), band),
        box("BandE", (k, D - 2 * b - 2 * k, H), (W / 2 - b - k / 2, 0, H / 2), band),
        box("Field", (W - 2 * b - 2 * k, D - 2 * b - 2 * k, H), (0, 0, H / 2), field),
    ]
    # Centre medallion: a flat lozenge (an eight-sided disc squashed along Y), a hair above the field.
    med = turned("Medallion", (0, 0, H), (0, 0, H + 0.08), [(0, 22.0), (1, 22.0)], medallion, 8)
    med.data.transform(__import__("mathutils").Matrix.Diagonal((1.3, 0.75, 1.0, 1.0)))
    parts.append(med)
    inner = turned("MedallionCore", (0, 0, H + 0.08), (0, 0, H + 0.14), [(0, 10.0), (1, 10.0)], field, 8)
    inner.data.transform(__import__("mathutils").Matrix.Diagonal((1.3, 0.75, 1.0, 1.0)))
    parts.append(inner)
    # Corner motifs in the field.
    for sx in (-1, 1):
        for sy in (-1, 1):
            parts.append(turned(f"Corner{sx}{sy}", (sx * (W / 2 - b - k - 12), sy * (D / 2 - b - k - 10), H),
                                (sx * (W / 2 - b - k - 12), sy * (D / 2 - b - k - 10), H + 0.08), [(0, 5.0), (1, 5.0)],
                                medallion, 4))
    return [join(NAME, parts)]
