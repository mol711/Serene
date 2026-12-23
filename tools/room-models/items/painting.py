"""Framed painting (60 x 5 x 50 cm), hung on the door wall.

Origin (KEEP_ORIGIN): bottom centre of the back face (against the wall). Front is Blender -Y.

The spec wants the night scene from the design sheet on the canvas. The sheet is AI-generated and its terms
are not checked yet, so the canvas is a stand-in: a night sky with a moon, stars and a row of roofs,
made of shapes. Replace it with the image once its use is cleared.
"""
import random

from roomlib import box, join, material, sphere, turned
from spec import PAINTING as P, PALETTE

NAME = "Painting"
KEEP_ORIGIN = True


def build():
    gold = material("Gilt", "#b8943f", roughness=0.35, metallic=0.85)
    frame_mat = material("WoodDark", PALETTE["wood_dark"], roughness=0.45)
    sky = material("NightSky", "#1d2546", roughness=0.9)
    sky_low = material("NightSkyLow", "#2f3a66", roughness=0.9)
    moon = material("Moon", "#f2e6b8", roughness=0.7)
    roofs = material("Roofs", "#121528", roughness=0.9)
    lit = material("LitWindow", "#f0c76a", roughness=0.7)

    W, D, H = P["W"], P["D"], P["H"]
    f = 6.0                       # outer frame width
    lip = 1.5                     # gilt inner lip
    yb = -D                       # front of the frame
    parts = [
        box("FrameTop", (W, D, f), (0, -D / 2, H - f / 2), frame_mat, bevel_cm=1.2),
        box("FrameBottom", (W, D, f), (0, -D / 2, f / 2), frame_mat, bevel_cm=1.2),
        box("FrameL", (f, D, H - 2 * f), (-W / 2 + f / 2, -D / 2, H / 2), frame_mat, bevel_cm=1.2),
        box("FrameR", (f, D, H - 2 * f), (W / 2 - f / 2, -D / 2, H / 2), frame_mat, bevel_cm=1.2),
        box("LipTop", (W - 2 * f, 1.5, lip), (0, yb + 1.6, H - f - lip / 2), gold, bevel_cm=0.3),
        box("LipBottom", (W - 2 * f, 1.5, lip), (0, yb + 1.6, f + lip / 2), gold, bevel_cm=0.3),
        box("LipL", (lip, 1.5, H - 2 * f), (-W / 2 + f + lip / 2, yb + 1.6, H / 2), gold, bevel_cm=0.3),
        box("LipR", (lip, 1.5, H - 2 * f), (W / 2 - f - lip / 2, yb + 1.6, H / 2), gold, bevel_cm=0.3),
    ]
    # Gilt corner blocks standing in for the carved corner ornaments.
    for sx in (-1, 1):
        for sz in (0, 1):
            parts.append(sphere(f"Corner{sx}{sz}", (sx * (W / 2 - f / 2), yb + 0.3, f / 2 if sz == 0 else H - f / 2), 2.2, gold,
                                squash=0.6, segments=10, rings=6))
    cw, ch = W - 2 * f - 2 * lip, H - 2 * f - 2 * lip
    cy = yb + 2.6                 # canvas plane
    cz0 = f + lip
    parts.append(box("Canvas", (cw, 0.6, ch * 0.55), (0, cy, cz0 + ch * 0.725), sky))
    parts.append(box("CanvasLow", (cw, 0.6, ch * 0.45), (0, cy, cz0 + ch * 0.225), sky_low))
    parts.append(turned("Moon", (cw * 0.28, cy - 0.3, cz0 + ch * 0.75), (cw * 0.28, cy - 0.5, cz0 + ch * 0.75), [(0, 3.2), (1, 3.2)], moon, 20))
    rng = random.Random(7)
    for k in range(14):
        x = rng.uniform(-cw / 2 + 2, cw / 2 - 2)
        z = cz0 + rng.uniform(ch * 0.5, ch - 2)
        parts.append(box(f"Star{k}", (0.5, 0.2, 0.5), (x, cy - 0.35, z), moon))
    # A row of roofs and chimneys along the bottom, with a few lit windows.
    x = -cw / 2
    k = 0
    while x < cw / 2 - 1:
        w = rng.uniform(4, 7)
        h = rng.uniform(ch * 0.18, ch * 0.38)
        w = min(w, cw / 2 - x)
        parts.append(box(f"House{k}", (w, 0.3, h), (x + w / 2, cy - 0.4, cz0 + h / 2), roofs))
        if rng.random() < 0.6:
            parts.append(box(f"Window{k}", (0.9, 0.2, 1.1), (x + w / 2, cy - 0.6, cz0 + h * 0.6), lit))
        x += w
        k += 1
    return [join(NAME, parts)]
