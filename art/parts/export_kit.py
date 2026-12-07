"""Writes every fixed-size part the app ships, as Draco-compressed GLB in metres.

Run headless, from the repository:
    blender --background --factory-startup --python art/parts/export_kit.py -- src/Gust/Ai/Web/parts

The case itself is not here: it has to fit any measurements, so the app builds it from them
(src/Gust/Ai/Web/case.js, which follows the rules in case.py).
"""
import sys
from pathlib import Path

import bpy
from mathutils import Matrix, Vector

sys.path.insert(0, str(Path(__file__).resolve().parent))

import internals  # noqa: E402
import kit  # noqa: E402
import rgb_fan  # noqa: E402

OUT = Path(sys.argv[sys.argv.index("--") + 1]).resolve()
OUT.mkdir(parents=True, exist_ok=True)


def save(name, build):
    """build() makes the objects in a fresh scene; they are scaled to metres around their own origin and written."""
    kit.clear()
    objects = build()
    for o in objects:
        kit.place(o)
    bpy.context.view_layer.update()
    kit.export(objects, OUT / f"{name}.glb")


save("fan", lambda: rgb_fan.finished(lead=False))
for size in internals.BOARD_SIZES:
    save(f"board-{size}", lambda size=size: [kit.join(internals.board(size), "board")])
save("ram", lambda: [kit.join(internals.ram_stick(), "ram")])
save("pump", lambda: [kit.join(internals.pump_block(), "pump")])
for length in (120, 140, 240, 280, 360, 420):
    wide = 140 if length % 140 == 0 else 120
    save(f"radiator-{length}", lambda length=length, wide=wide: [kit.join(internals.radiator(length + 34, wide, 27), "radiator")])

def card(fans, length=304, high=137, thick=40):
    """The card as one body, plus each fan's turning part (hub, cap and blades) as its own object, rotor_0 onwards,
    with its origin on the fan's axis so the app can spin it."""
    parts = internals.graphics_card(length, high, thick, fans)
    rotors = []
    for i in range(fans):
        turning = [o for o in parts if o.name.startswith(f"card_fan_{i}_") and not o.name.endswith("_rim")]
        parts = [o for o in parts if o not in turning]
        rotor = kit.join(turning, f"rotor_{i}")
        centre = Vector((length / fans * (i + 0.5), -high / 2, -thick + 6))
        rotor.data.transform(Matrix.Translation(-centre))
        rotors.append((rotor, centre))
    kit.place(kit.join(parts, "gpu"))
    for rotor, centre in rotors:
        kit.place(rotor, at=centre)
    return [bpy.data.objects["gpu"], *(r for r, _ in rotors)]


for fans in range(4):
    kit.clear()
    objects = card(fans)
    bpy.context.view_layer.update()
    kit.export(objects, OUT / f"gpu-{fans}.glb")
