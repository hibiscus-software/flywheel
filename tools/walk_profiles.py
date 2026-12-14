#
# Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
# licensed under the terms of the MIT license which can be found in the
# root directory of this project.
#
"""Generate WalkableEntities collision profiles from the engine, plow and seed drill shapes.

Vanilla Vintage Story has no solid player-vs-entity collision. The optional
WalkableEntities mod adds it from per-entity box lists, read from
assets/walkableentities/config/platforms/*.json. This tool builds those lists
from the real model: every element is transformed into the entity frame and
rasterised into columns on a grid, then columns of equal height are merged
into boxes.

Frame (from WalkableEntities' BoatAdapter.GetPose and the vanilla
EntityShapeRenderer): a local point p sits at entity pos + RotY(yaw + 90deg) p,
and the renderer draws shape point s (in pixels) at s/16 - (0.5, 0, 0.5) in
that same rotated frame. EngineShape (engines) and EntityTowable.OnTesselation
(plows, seed drills) wrap the art in a yaw pivot that turns it modelYawOffsetDeg about
(8, 0, 8), so that turn is applied here too. Neither uses the JSON shape
rotateY, which WalkableEntities would add to the pose.

Profiles are static: an implement's is its raised, unfolded art pose.

Usage: python tools/walk_profiles.py [--check]
"""
import json
import math
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "Flywheel" / "assets"
SHAPES = ASSETS / "flywheel" / "shapes" / "entity"
OUT = ASSETS / "walkableentities" / "config" / "platforms"
SIZES = ["small", "medium", "large"]
# (entity code prefix, shape folder, entity class)
KINDS = [
    ("tractionengine", "tractionengine", "Flywheel.Engine.EntityTractionEngine"),
    ("plow", "plow", "Flywheel.Plows.EntityPlow"),
    ("seeder", "seeder", "Flywheel.Seeders.EntitySeeder"),
]
YAW_OFFSET_DEG = 180.0  # modelYawOffsetDeg in entities/tractionengine.json, plow.json and seeder.json
CELL = 0.25             # grid step in blocks
HEIGHT_STEP = 0.125     # heights rounded up to this
MIN_COVER = 0.35        # fraction of a cell that must be covered to count
SKIP = ("smoke", "steam", "flame", "fire", "glow")  # effect-only elements


def mat_identity():
    return [[1.0 if i == j else 0.0 for j in range(4)] for i in range(4)]


def mat_mul(a, b):
    return [[sum(a[i][k] * b[k][j] for k in range(4)) for j in range(4)] for i in range(4)]


def translate(x, y, z):
    m = mat_identity()
    m[0][3], m[1][3], m[2][3] = x, y, z
    return m


def rot(axis, deg):
    r = math.radians(deg)
    c, s = math.cos(r), math.sin(r)
    m = mat_identity()
    if axis == "x":
        m[1][1], m[1][2], m[2][1], m[2][2] = c, -s, s, c
    elif axis == "y":
        m[0][0], m[0][2], m[2][0], m[2][2] = c, s, -s, c
    else:
        m[0][0], m[0][1], m[1][0], m[1][1] = c, -s, s, c
    return m


def apply(m, p):
    return tuple(sum(m[i][k] * v for k, v in enumerate((*p, 1.0))) for i in range(3))


def local_matrix(el):
    """Mirror of ShapeElement.GetLocalTransformMatrix (animation version 0), in pixels."""
    o = el.get("rotationOrigin") or [0, 0, 0]
    f = el["from"]
    m = translate(*o)
    m = mat_mul(m, rot("x", el.get("rotationX", 0)))
    m = mat_mul(m, rot("y", el.get("rotationY", 0)))
    m = mat_mul(m, rot("z", el.get("rotationZ", 0)))
    return mat_mul(m, translate(f[0] - o[0], f[1] - o[1], f[2] - o[2]))


def collect(elements, parent, out):
    for el in elements:
        m = mat_mul(parent, local_matrix(el))
        name = el.get("name", "").lower()
        if not any(word in name for word in SKIP):
            size = [el["to"][i] - el["from"][i] for i in range(3)]
            pts = [apply(m, (x, y, z)) for x in (0, size[0]) for y in (0, size[1]) for z in (0, size[2])]
            out.append(pts)
        collect(el.get("children") or [], m, out)


def boxes_for(shape):
    pivot = mat_mul(mat_mul(translate(8, 0, 8), rot("y", YAW_OFFSET_DEG)), translate(-8, 0, -8))
    corners = []
    collect(shape["elements"], pivot, corners)

    # Each element becomes an axis-aligned box in blocks, entity frame.
    parts = []
    for pts in corners:
        xs = [p[0] / 16 - 0.5 for p in pts]
        ys = [p[1] / 16 for p in pts]
        zs = [p[2] / 16 - 0.5 for p in pts]
        parts.append((min(xs), min(ys), min(zs), max(xs), max(ys), max(zs)))

    x0 = math.floor(min(p[0] for p in parts) / CELL)
    x1 = math.ceil(max(p[3] for p in parts) / CELL)
    z0 = math.floor(min(p[2] for p in parts) / CELL)
    z1 = math.ceil(max(p[5] for p in parts) / CELL)

    # Column height per cell: the top of the tallest element covering enough of it.
    heights = {}
    for i in range(x0, x1):
        for k in range(z0, z1):
            cx0, cz0 = i * CELL, k * CELL
            cover, top = 0.0, 0.0
            for p in parts:
                ox = min(p[3], cx0 + CELL) - max(p[0], cx0)
                oz = min(p[5], cz0 + CELL) - max(p[2], cz0)
                if ox > 0 and oz > 0:
                    cover = max(cover, ox * oz / (CELL * CELL))
                    if ox * oz / (CELL * CELL) >= MIN_COVER * 0.5:
                        top = max(top, p[4])
            if cover >= MIN_COVER and top > 0:
                heights[(i, k)] = math.ceil(top / HEIGHT_STEP - 1e-6) * HEIGHT_STEP

    # Greedy merge: grow runs along X, then extend down Z while identical.
    used, boxes = set(), []
    for k in range(z0, z1):
        for i in range(x0, x1):
            h = heights.get((i, k))
            if h is None or (i, k) in used:
                continue
            ie = i
            while heights.get((ie + 1, k)) == h and (ie + 1, k) not in used:
                ie += 1
            ke = k
            while all(heights.get((x, ke + 1)) == h and (x, ke + 1) not in used for x in range(i, ie + 1)):
                ke += 1
            for x in range(i, ie + 1):
                for z in range(k, ke + 1):
                    used.add((x, z))
            boxes.append([round(i * CELL, 4), 0.0, round(k * CELL, 4),
                          round((ie + 1) * CELL, 4), h, round((ke + 1) * CELL, 4)])
    return boxes


def profile(kind, size):
    code, folder, cls = kind
    shape = json.loads((SHAPES / folder / f"{size}.json").read_text(encoding="utf-8"))
    return {
        "schemaVersion": 1,
        "entityPrefix": "",
        "entityCodes": [f"flywheel:{code}-{size}"],
        "sourceShape": f"flywheel:entity/{folder}/{size}",
        "requiredClass": cls,
        "editedCollisionModel": False,
        "authorEditedAfterCompaction": False,
        "boxes": boxes_for(shape),
        "dryInteriorBoxes": [],
        "attachmentBoxes": {},
    }


def render(data):
    lines = ["{"]
    items = list(data.items())
    for n, (key, value) in enumerate(items):
        comma = "," if n < len(items) - 1 else ""
        if key == "boxes":
            lines.append('\t"boxes": [')
            for b, box in enumerate(value):
                sep = "," if b < len(value) - 1 else ""
                lines.append("\t\t[" + ", ".join(f"{v:g}" for v in box) + "]" + sep)
            lines.append("\t]" + comma)
        else:
            lines.append(f"\t{json.dumps(key)}: {json.dumps(value)}{comma}")
    lines.append("}")
    return "\n".join(lines) + "\n"


def main():
    check = "--check" in sys.argv[1:]
    stale = False
    OUT.mkdir(parents=True, exist_ok=True)
    for kind, size in ((k, z) for k in KINDS for z in SIZES):
        path = OUT / f"flywheel-{kind[0]}-{size}.json"
        text = render(profile(kind, size))
        old = path.read_text(encoding="utf-8") if path.exists() else None
        if old == text:
            continue
        if check:
            print(f"stale: {path.relative_to(ROOT)}")
            stale = True
        else:
            path.write_text(text, encoding="utf-8", newline="\n")
            print(f"wrote {path.relative_to(ROOT)} ({len(json.loads(text)['boxes'])} boxes)")
    return 1 if stale else 0


if __name__ == "__main__":
    sys.exit(main())
