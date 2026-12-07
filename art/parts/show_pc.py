"""Builds every part of one described PC, exports each as its own GLB and renders pictures.

Run headless:
    blender --background --factory-startup --python art/parts/show_pc.py -- <layout.json> <output folder> [picture ...]

The layout is a design file in the app's shape (see the AI case spec). Pictures: pc, case, board, card,
radiator; none named means all of them.
"""
import json
import math
import sys
from pathlib import Path

import bpy
from mathutils import Matrix

sys.path.insert(0, str(Path(__file__).resolve().parent))

import case  # noqa: E402
import internals  # noqa: E402
import kit  # noqa: E402
import rgb_fan  # noqa: E402
from kit import join, place, tube  # noqa: E402

ARGS = sys.argv[sys.argv.index("--") + 1:]
DESIGN = json.loads(Path(ARGS[0]).read_text(encoding="utf-8"))
OUT = Path(ARGS[1]).resolve()
WANTED = ARGS[2:] or ["case", "board", "card", "radiator", "pc"]
OUT.mkdir(parents=True, exist_ok=True)

W, H, D = DESIGN["widthMm"], DESIGN["heightMm"], DESIGN["depthMm"]
CHAMBER = DESIGN["rearChamberWidthMm"]
TRAY = W / 2 - CHAMBER
BOARD_W, BOARD_H = internals.BOARD_SIZES[DESIGN["motherboard"]]
BOARD_FACE = TRAY - 7
BOARD_LEFT = -D / 2 + 12
BOARD_TOP = H - 32
BOARD_AT = (BOARD_LEFT + BOARD_W / 2, BOARD_FACE, BOARD_TOP - BOARD_H / 2)
CPU = (BOARD_LEFT + BOARD_W * 0.40, BOARD_FACE, BOARD_TOP - min(88, BOARD_H * 0.34))
SLOT_Z = BOARD_TOP - min(178, BOARD_H - 40)
GPU = DESIGN["gpu"]
RADIATOR = DESIGN["radiator"]


def spot(mount):
    """A design position in the case's own coordinates."""
    return (mount["z"] - D / 2, mount["x"] - W / 2, mount["y"])


def side_mounts():
    return [m for m in DESIGN["mounts"] if m["face"] == "side"]


def radiator_centre():
    mounts = side_mounts()
    x = sum(spot(m)[0] for m in mounts) / len(mounts)
    z = sum(m["y"] for m in mounts) / len(mounts)
    return (x, mounts[0]["x"] - W / 2 + 12.5 + 14, z)


def build_parts():
    """Every part once, modelled around its own origin in millimetres."""
    kit.clear()
    shell, panes, feet = case.build(W, H, D, CHAMBER, BOARD_LEFT + BOARD_W, BOARD_TOP - BOARD_H, BOARD_TOP, DESIGN["glass"])
    parts = {
        "case_shell": join(shell, "case_shell"),
        "case_glass": join(panes, "case_glass"),
        "case_feet": join(feet, "case_feet"),
        "board": join(internals.board(DESIGN["motherboard"]), "board"),
        "ram": join(internals.ram_stick(), "ram"),
        "pump": join(internals.pump_block(), "pump"),
        "gpu": join(internals.graphics_card(GPU["lengthMm"], GPU["heightMm"], GPU["thicknessMm"], GPU["fans"]), "gpu"),
        "radiator": join(internals.radiator(RADIATOR["lengthMm"] + 34, RADIATOR["fanSizeMm"], 27), "radiator"),
    }
    parts["frame"], parts["rotor"] = rgb_fan.finished(lead=False)
    return parts


def export_parts(parts):
    """One GLB per part, in metres, each still around its own origin."""
    for name in ("case_shell", "case_glass", "case_feet", "board", "ram", "pump", "gpu", "radiator"):
        place(parts[name])
        bpy.context.view_layer.update()
        kit.export([parts[name]], OUT / f"{name.replace('_', '-')}.glb")


def fan_turn(face):
    """Turns the standing fan (facing -Y) so that its front looks into the case."""
    if face == "bottom":
        return Matrix.Rotation(math.radians(-90), 4, "X")
    if face == "top":
        return Matrix.Rotation(math.radians(90), 4, "X")
    if face == "rear":
        return Matrix.Rotation(math.radians(90), 4, "Z")
    if face == "front":
        return Matrix.Rotation(math.radians(-90), 4, "Z")
    return Matrix.Identity(4)


def memory_places():
    return [(BOARD_LEFT + u, BOARD_FACE - 4, BOARD_TOP - 18 - min(142, BOARD_H - 40) / 2)
            for u in internals.ram_slots(DESIGN["motherboard"])[:DESIGN["ramSticks"]]]


def cables():
    """Sleeved leads and the cooler's two water tubes, laid between the parts' places."""
    out = []
    sleeve = kit.material("sleeve", (0.006, 0.007, 0.009), rough=0.6)
    braid = kit.material("braided_tube", (0.01, 0.011, 0.014), rough=0.4, metal=0.35)
    rx, ry, rz = radiator_centre()
    top = rz + (RADIATOR["lengthMm"] + 34) / 2
    port_x = rx - RADIATOR["fanSizeMm"] / 2 - 14
    for i, (dz, port, bow) in enumerate(((12, top - 12, -78), (-12, top - 38, -60))):
        start = (CPU[0] + 47, CPU[1] - 24, CPU[2] + dz)
        out.append(tube(f"water_{i}", [start, (start[0] + 55, CPU[1] + bow, CPU[2] + dz + 14),
                                       (port_x - 62, ry + bow * 0.7, port - 4 - 30 * i), (port_x, ry, port)], 6.8, braid, resolution=16, sides=3))

    gx = BOARD_LEFT + BOARD_W + 20
    edge = BOARD_LEFT + BOARD_W - 7
    mid = BOARD_TOP - min(96, BOARD_H * 0.36) - 26
    for i in range(12):
        row, col = divmod(i, 2)
        z = mid + (row - 2.5) * 4.4
        y = BOARD_FACE - 13 - col * 4
        out.append(tube("lead_24pin", [(edge, y, z), (edge + 17, y - 14, z), (gx + 2, y - 5, z + 8), (gx, TRAY + 6, z + 12)], 1.7, sleeve, resolution=8))
    for i in range(4):
        x = BOARD_LEFT + 48 + i * 4.4
        out.append(tube("lead_cpu", [(x, BOARD_FACE - 12, BOARD_TOP - 5), (x, BOARD_FACE - 20, BOARD_TOP + 8), (x + 8, TRAY + 5, BOARD_TOP + 14)], 1.7, sleeve, resolution=8))
    sx = BOARD_LEFT - 4 + GPU["lengthMm"] * 0.58
    sy = BOARD_FACE - GPU["heightMm"] + 2
    for i in range(6):
        x = sx + 4 + i * 4.4
        out.append(tube("lead_gpu", [(x, sy + 6, SLOT_Z + 9), (x + 4, sy - 12, SLOT_Z + 6), (x + 28, sy + 16, SLOT_Z - 46),
                                     (BOARD_LEFT + BOARD_W - 80 + i * 4.4, TRAY - 34, BOARD_TOP - BOARD_H - 30),
                                     (BOARD_LEFT + BOARD_W - 80 + i * 4.4, TRAY + 5, BOARD_TOP - BOARD_H - 34)], 1.7, sleeve, resolution=10))
    return out


def assemble(parts):
    place(parts["case_shell"])
    place(parts["case_glass"])
    place(parts["case_feet"])
    place(parts["board"], BOARD_AT)
    for i, at in enumerate(memory_places()):
        place(kit.copy_of(parts["ram"], f"ram_{i}") if i else parts["ram"], at)
    place(parts["pump"], CPU)
    place(parts["gpu"], (BOARD_LEFT - 4, BOARD_FACE - 3, SLOT_Z))
    place(parts["radiator"], radiator_centre())
    for i, mount in enumerate(DESIGN["mounts"]):
        for name in ("frame", "rotor"):
            twin = kit.copy_of(parts[name], f"{name}_{i}")
            place(twin, spot(mount), fan_turn(mount["face"]))
    for name in ("frame", "rotor"):
        parts[name].hide_render = True
    for o in cables():
        o.matrix_world = kit.MM @ o.matrix_world


def studio(size, lens=70, floor=None, samples=128):
    camera = kit.stage(floor=(-case.FOOT / 1000 - 0.0002) if floor is None else floor, lens=lens, samples=samples, size=size)
    kit.area("key", (-0.7, -1.2, 1.15), 22, 0.6, towards=(0, 0, 0.22))
    kit.area("fill", (1.3, -0.7, 0.4), 6, 0.9, (0.75, 0.83, 1.0), towards=(0, 0, 0.22))
    kit.area("rim", (0.5, 0.9, 0.9), 16, 0.4, (0.8, 0.88, 1.0), towards=(0, 0, 0.25))
    kit.area("top", (0.0, -0.2, 1.3), 9, 0.8, towards=(0, 0, 0.1))
    return camera


COLOURS = {"all": (0.04, 0.5, 1.0), "rgb_ram": (0.35, 0.12, 1.0), "rgb_gpu": (0.35, 0.12, 1.0), "strength": 2.6}


def picture_pc():
    parts = build_parts()
    assemble(parts)
    camera = studio((1600, 1500))
    kit.light(COLOURS)
    # A soft light inside the case, as the app's view has, so the board can be read.
    kit.area("inside", (-0.02, -0.12, H / 1000 - 0.03), 0.9, 0.2, (0.85, 0.9, 1.0), towards=(-0.05, 0.05, 0.2))
    kit.shoot(camera, (0.50, -1.25, 0.58), OUT / "pc-front.png", towards=(0, 0, 0.222))
    kit.shoot(camera, (-0.04, -1.38, 0.30), OUT / "pc-side.png", towards=(0, 0, 0.232))


def picture_case():
    parts = build_parts()
    for name in ("case_shell", "case_glass", "case_feet"):
        place(parts[name])
    for name, o in parts.items():
        if not name.startswith("case_"):
            o.hide_render = True
    camera = studio((1400, 1300))
    kit.light(COLOURS)
    # An empty dark case needs more light than a full, glowing one.
    kit.area("inside", (-0.02, -0.12, H / 1000 - 0.03), 3.5, 0.25, (0.85, 0.9, 1.0), towards=(-0.02, 0.05, 0.1))
    kit.area("front", (-0.15, -0.95, 0.35), 12, 0.7, (0.85, 0.9, 1.0), towards=(0, 0, 0.2))
    kit.shoot(camera, (0.62, -1.18, 0.66), OUT / "part-case.png", towards=(0, 0, 0.218))


def only(names):
    parts = build_parts()
    for name, o in parts.items():
        o.hide_render = name not in names
    return parts


def picture_board():
    parts = only(("board", "ram", "pump"))
    centre = (0, 0, 0)
    place(parts["board"])
    for i, u in enumerate(internals.ram_slots(DESIGN["motherboard"])[:DESIGN["ramSticks"]]):
        place(kit.copy_of(parts["ram"], f"ram_{i}") if i else parts["ram"],
              (u - BOARD_W / 2, -4, BOARD_H / 2 - 18 - min(142, BOARD_H - 40) / 2))
    place(parts["pump"], (BOARD_W * 0.40 - BOARD_W / 2, 0, BOARD_H / 2 - min(88, BOARD_H * 0.34)))
    camera = studio((1400, 1300), floor=-0.17)
    kit.light(COLOURS)
    kit.shoot(camera, (0.34, -0.66, 0.22), OUT / "part-board.png", towards=centre)


def picture_card():
    parts = only(("gpu",))
    place(parts["gpu"], (-GPU["lengthMm"] / 2, GPU["heightMm"] / 2, 20))
    camera = studio((1500, 1000), floor=-0.16)
    kit.light(COLOURS)
    # From below, where the fans are.
    kit.area("under", (-0.12, -0.3, -0.15), 7, 0.3, towards=(0, 0, 0))
    kit.shoot(camera, (0.20, -0.60, -0.14), OUT / "part-card.png", towards=(0, 0, 0))


def picture_radiator():
    parts = only(("radiator",))
    place(parts["radiator"])
    camera = studio((1000, 1400), floor=-0.23)
    kit.light(COLOURS)
    kit.shoot(camera, (-0.46, -0.76, 0.2), OUT / "part-radiator.png", towards=(0, 0, 0))


if __name__ == "__main__":
    export_parts(build_parts())
    for what in WANTED:
        {"pc": picture_pc, "case": picture_case, "board": picture_board, "card": picture_card, "radiator": picture_radiator}[what]()
        print(f"GUST picture={what} done")
