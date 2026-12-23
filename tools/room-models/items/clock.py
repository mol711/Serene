"""Wall-hung pendulum clock (40 x 18 x 80 cm): arched top, a turned column on each side, a dial with hour marks
(no numerals or lettering), and a pendulum behind a glass door in the lower case.

Origin (KEEP_ORIGIN): bottom centre of the back face (the side against the wall). Front is Blender -Y.

Moving parts, each with its origin on its axis:
- Clock_Pendulum: hangs from a point under the dial and swings left and right.
- Clock_HourHand / Clock_MinuteHand: turn around the dial centre. Modelled pointing straight up (12 o'clock).
"""
import math

from roomlib import box, extruded_xz, join, material, set_pivot, sphere, turned
from spec import PALETTE, WALL_CLOCK as C

NAME = "Clock"
KEEP_ORIGIN = True

DIAL_Z = 58.0          # dial centre height above the bottom
DIAL_R = 11.0
PENDULUM_Z = 44.0      # pendulum hinge height
PENDULUM_LEN = 26.0


def build():
    wood = material("Wood", PALETTE["wood"], roughness=0.4)
    wood_dark = material("WoodDark", PALETTE["wood_dark"], roughness=0.45)
    brass = material("Brass", PALETTE["brass"], roughness=0.35, metallic=0.8)
    iron = material("Iron", PALETTE["iron"], roughness=0.5, metallic=0.6)
    dial_mat = material("Dial", "#f1e9d6", roughness=0.6)
    # Rough enough not to mirror the sky: inside a room there is no reflection probe, so a smooth pane shows the
    # default skybox instead of the pendulum.
    glass = material("ClockGlass", "#d8e2e4", roughness=0.5, alpha=0.12)

    W, Dp, H = C["W"], C["D"], C["H"]
    hw = W / 2 - 3.0           # case half width inside the columns
    front = -Dp + 2.0          # case front plane (y); the columns stand 2 cm further out
    case = [
        box("Back", (2 * hw, 1.5, H - 8), (0, -0.75, (H - 8) / 2), wood_dark),
        box("Plinth", (W - 2, Dp, 6.0), (0, -Dp / 2, 3.0), wood, bevel_cm=0.6),
        box("PlinthLip", (W, Dp + 1, 1.5), (0, -Dp / 2 - 0.5, 6.0), wood, bevel_cm=0.4),
        box("SideL", (1.5, Dp - 2, 66), (-hw + 0.75, (front - 1.5) / 2, 6 + 33), wood),
        box("SideR", (1.5, Dp - 2, 66), (hw - 0.75, (front - 1.5) / 2, 6 + 33), wood),
        # Ledge between the lower case and the dial section.
        box("Ledge", (W - 1, Dp, 3.0), (0, -Dp / 2, 46.5), wood, bevel_cm=0.5),
        # Dial section front board (around the dial) and the head.
        box("DialBoard", (2 * hw, 1.5, 24), (0, front + 0.75, 48 + 12), wood),
        box("Cornice", (W, Dp + 1, 2.0), (0, -Dp / 2 - 0.5, 73.0), wood, bevel_cm=0.4),
    ]
    # Arched crest over the cornice: a half disc seen from the front, extruded through the depth.
    arch = [(-hw, 74.0)] + [(hw * math.cos(a), 74.0 + (H - 74.0) * math.sin(a))
                            for a in [math.pi * k / 12 for k in range(12, -1, -1)]] + [(hw, 74.0)]
    arch = [(-x, z) for x, z in arch]
    case.append(extruded_xz("Crest", arch, front - 0.5, -1.5, wood))
    case.append(sphere("CrestKnob", (0, front - 0.5, H - 1.5), 1.6, brass, segments=10, rings=6))
    # Turned columns at the front corners, from the plinth to the cornice.
    for sx in (-1, 1):
        x = sx * (hw + 1.0)
        case.append(turned(f"Column{sx}", (x, front - 1.5, 7.0), (x, front - 1.5, 72.0),
                           [(0, 1.6), (0.05, 1.2), (0.1, 1.5), (0.5, 1.2), (0.9, 1.5), (0.95, 1.2), (1, 1.6)], wood, 10))
    # Lower case door: a frame with glass, in front of the pendulum.
    door_z0, door_z1 = 8.0, 44.0
    case += [
        box("DoorTop", (2 * hw - 3, 1.2, 2.5), (0, front, door_z1 - 1.25), wood),
        box("DoorBottom", (2 * hw - 3, 1.2, 2.5), (0, front, door_z0 + 1.25), wood),
        box("DoorL", (2.5, 1.2, door_z1 - door_z0), (-hw + 2.75, front, (door_z0 + door_z1) / 2), wood),
        box("DoorR", (2.5, 1.2, door_z1 - door_z0), (hw - 2.75, front, (door_z0 + door_z1) / 2), wood),
        box("DoorGlass", (2 * hw - 8, 0.3, door_z1 - door_z0 - 5), (0, front + 0.2, (door_z0 + door_z1) / 2), glass),
        box("DoorKnob", (0.8, 1.2, 0.8), (hw - 2.75, front - 1.0, (door_z0 + door_z1) / 2), brass),
    ]
    # Dial: brass bezel, cream face, twelve hour marks (longer at 12, 3, 6 and 9), centre cap.
    dy = front - 0.2
    case.append(turned("Bezel", (0, dy + 0.6, DIAL_Z), (0, dy - 0.4, DIAL_Z), [(0, DIAL_R + 1.2), (1, DIAL_R + 1.0)], brass, 32))
    case.append(turned("Face", (0, dy - 0.4, DIAL_Z), (0, dy - 0.6, DIAL_Z), [(0, DIAL_R), (1, DIAL_R)], dial_mat, 32))
    for k in range(12):
        a = 2 * math.pi * k / 12
        r0 = DIAL_R - (2.2 if k % 3 == 0 else 1.4)
        mx, mz = math.sin(a), math.cos(a)
        case.append(turned(f"Mark{k}", (mx * r0, dy - 0.65, DIAL_Z + mz * r0),
                           (mx * (DIAL_R - 0.6), dy - 0.65, DIAL_Z + mz * (DIAL_R - 0.6)),
                           [(0, 0.35 if k % 3 == 0 else 0.22), (1, 0.35 if k % 3 == 0 else 0.22)], iron, 4))
    case.append(turned("Arbor", (0, dy - 0.6, DIAL_Z), (0, dy - 2.0, DIAL_Z), [(0, 0.5), (1, 0.5)], brass, 8))
    # Pendulum hanger bracket on the back board.
    case.append(box("Hanger", (3.0, 4.0, 2.0), (0, -3.0, PENDULUM_Z + 1.0), brass))
    parts = [join(NAME, case)]

    # Hands (pointing up = 12 o'clock), just in front of the face; origin at the dial centre.
    hy = dy - 0.9
    hour = join("Clock_HourHand", [
        box("HourShaft", (0.9, 0.25, 6.0), (0, hy, DIAL_Z + 3.0), iron),
        box("HourTip", (1.6, 0.25, 1.6), (0, hy, DIAL_Z + 5.8), iron),
        box("HourTail", (0.9, 0.25, 1.6), (0, hy, DIAL_Z - 0.8), iron),
    ])
    minute = join("Clock_MinuteHand", [
        box("MinuteShaft", (0.6, 0.25, 9.0), (0, hy - 0.35, DIAL_Z + 4.5), iron),
        box("MinuteTip", (1.1, 0.25, 1.2), (0, hy - 0.35, DIAL_Z + 8.6), iron),
        box("MinuteTail", (0.6, 0.25, 2.0), (0, hy - 0.35, DIAL_Z - 1.0), iron),
    ])
    parts.append(set_pivot(hour, (0, hy, DIAL_Z)))
    parts.append(set_pivot(minute, (0, hy - 0.35, DIAL_Z)))

    # Pendulum: rod and a brass bob facing the front, hanging from the bracket.
    py = -6.0
    bob_z = PENDULUM_Z - PENDULUM_LEN
    pendulum = join("Clock_Pendulum", [
        box("Rod", (0.6, 0.3, PENDULUM_LEN - 3.5), (0, py, PENDULUM_Z - (PENDULUM_LEN - 3.5) / 2), brass),
        turned("Bob", (0, py + 0.6, bob_z), (0, py - 0.6, bob_z), [(0, 4.2), (0.5, 4.6), (1, 4.2)], brass, 24),
    ])
    parts.append(set_pivot(pendulum, (0, py, PENDULUM_Z)))
    return parts
