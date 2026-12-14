#!/usr/bin/env python3
# Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
# licensed under the terms of the MIT license which can be found in the
# root directory of this project.
"""Remove z-fighting from the traction engine shapes.

Usage: python3 tools/dezfight.py [--check] [shape.json ...]
       (no files: the three Flywheel engine shapes, rewritten in place;
        --check only reports, and exits 1 if anything still z-fights)

The art builds round parts (spokes, hub bosses, cogs, collars) from copies of
one box turned about the axle. Neighbouring copies share their flat side
planes and overlap near the hub, so the GPU alternates between their faces and
they flicker. This script finds every coplanar, overlapping, same-facing pair
and pulls faces in along their own normals by a small step (graph colouring, so
overlapping faces always end up at different depths). The step is far below
what the eye sees but well above depth-buffer precision at driving distances.

Elements with attachment points or keyframes never move (version-1 clips
rotate an element about its `from` corner). When a parent's `from` moves, its
children are shifted back by the same amount so they stay put. Names, UVs and
everything else are left alone; only the numbers in `from`/`to` change, as a
text edit, so the art kit's formatting survives. It repeats until nothing is left
(a pulled-in face can land near another plane), and running it again on fixed
shapes changes nothing.
"""
import json, math, re, sys
from collections import defaultdict
from pathlib import Path

STEP_PX = 0.05          # px per colour step; 1 px = 1/16 block
PLANE_TOL = 0.02        # px: faces closer than this count as coplanar (the kit offsets some
                        # copies by ~0.005 px, far below depth-buffer precision)
MIN_OVERLAP = 0.05      # px: overlaps thinner than this are just touching edges

FACES = {"east": (0, 1), "west": (0, 0), "up": (1, 1), "down": (1, 0), "south": (2, 1), "north": (2, 0)}


def _mul(a, b):
    return [[sum(a[i][k] * b[k][j] for k in range(4)) for j in range(4)] for i in range(4)]


def _t(x, y, z):
    return [[1, 0, 0, x], [0, 1, 0, y], [0, 0, 1, z], [0, 0, 0, 1]]


def _rot(axis, deg):
    c, s = math.cos(math.radians(deg)), math.sin(math.radians(deg))
    if axis == 0: return [[1, 0, 0, 0], [0, c, -s, 0], [0, s, c, 0], [0, 0, 0, 1]]
    if axis == 1: return [[c, 0, s, 0], [0, 1, 0, 0], [-s, 0, c, 0], [0, 0, 0, 1]]
    return [[c, -s, 0, 0], [s, c, 0, 0], [0, 0, 1, 0], [0, 0, 0, 1]]


def _apply(m, p):
    return [sum(m[i][k] * p[k] for k in range(3)) + m[i][3] for i in range(3)]


def _faces(shape):
    """Yield (element, face axis, high side, world corners, world normal) for every enabled face.
    Same transform chain as ShapeElement.GetLocalTransformMatrix: T(origin) R T(from - origin)."""
    out = []

    def walk(elements, parent):
        for e in elements or []:
            o = e.get("rotationOrigin", [0, 0, 0])
            f, t = e["from"], e["to"]
            m = _mul(parent, _t(*o))
            for ax, key in enumerate(("rotationX", "rotationY", "rotationZ")):
                m = _mul(m, _rot(ax, e.get(key, 0)))
            m = _mul(m, _t(f[0] - o[0], f[1] - o[1], f[2] - o[2]))
            size = [t[i] - f[i] for i in range(3)]
            for name, (ax, hi) in FACES.items():
                face = (e.get("faces") or {}).get(name)
                if face is None or face.get("enabled", True) is False:
                    continue
                if hi and size[ax] == 0:
                    continue  # a flat plane: one face is enough
                u, v = [i for i in range(3) if i != ax]
                corners = []
                for a, b in ((0, 0), (1, 0), (1, 1), (0, 1)):
                    p = [0.0, 0.0, 0.0]
                    p[ax] = size[ax] if hi else 0.0
                    p[u], p[v] = size[u] * a, size[v] * b
                    corners.append(_apply(m, p))
                n = [0.0, 0.0, 0.0]
                n[ax] = 1.0 if hi else -1.0
                normal = [sum(m[i][k] * n[k] for k in range(3)) for i in range(3)]
                out.append((e, ax, hi, corners, normal))
            walk(e.get("children"), m)

    walk(shape["elements"], [[1, 0, 0, 0], [0, 1, 0, 0], [0, 0, 1, 0], [0, 0, 0, 1]])
    return out


def _project(corners, n):
    a = [1, 0, 0] if abs(n[0]) < 0.9 else [0, 1, 0]
    u = [n[1] * a[2] - n[2] * a[1], n[2] * a[0] - n[0] * a[2], n[0] * a[1] - n[1] * a[0]]
    length = math.sqrt(sum(x * x for x in u))
    u = [x / length for x in u]
    v = [n[1] * u[2] - n[2] * u[1], n[2] * u[0] - n[0] * u[2], n[0] * u[1] - n[1] * u[0]]
    return [(sum(p[i] * u[i] for i in range(3)), sum(p[i] * v[i] for i in range(3))) for p in corners]


def _overlap(a, b):
    """Separating-axis test for two convex quads; True if they overlap by more than MIN_OVERLAP."""
    for poly in (a, b):
        for i in range(4):
            (x1, y1), (x2, y2) = poly[i], poly[(i + 1) % 4]
            axis = (y1 - y2, x2 - x1)
            length = math.hypot(*axis) or 1.0
            pa = [(p[0] * axis[0] + p[1] * axis[1]) / length for p in a]
            pb = [(p[0] * axis[0] + p[1] * axis[1]) / length for p in b]
            if min(max(pa), max(pb)) - max(min(pa), min(pb)) < MIN_OVERLAP:
                return False
    return True


def plan(shape):
    """Return {element name: {"from"/"to"/"rotationOrigin": new values}} edits that separate every coplanar overlapping pair.

    Faces that face the same way, lie within PLANE_TOL of one plane and overlap form a graph.
    Colour it greedily so no two overlapping faces share a colour, then pull each face in along
    its normal by colour * STEP_PX. A ring of spoke or rim copies only touches its neighbours, so
    it needs two or three colours and the offsets stay tiny."""
    faces = _faces(shape)

    # Version-1 clips turn an element about its `from` corner, so animated ones stay put too.
    animated = {name for a in shape.get("animations") or [] for kf in a.get("keyframes") or []
                for name in (kf.get("elements") or {})}

    def movable(i):
        e, ax, hi = faces[i][0], faces[i][1], faces[i][2]
        if e.get("attachmentpoints") or e["name"] in animated:
            return False
        if hi and e["from"][ax] != e["to"][ax]:
            return True  # moving `to` never touches children
        # Moving `from` shifts the children's frame; we shift them back, which needs each turned
        # child to carry its own pivot (a default [0,0,0] pivot would not move with it).
        return all("rotationOrigin" in c or not any(c.get(k, 0) for k in ("rotationX", "rotationY", "rotationZ"))
                   for c in e.get("children") or [])

    by_normal = defaultdict(list)
    for i, (e, ax, hi, corners, n) in enumerate(faces):
        d = sum(corners[0][k] * n[k] for k in range(3))
        by_normal[tuple(round(x, 2) + 0.0 for x in n)].append((d, i))

    edges = defaultdict(set)
    for items in by_normal.values():
        items.sort()
        quads = {}
        for x, (dx, i) in enumerate(items):
            for dy, j in items[x + 1:]:
                if dy - dx > PLANE_TOL:
                    break
                if faces[i][0] is faces[j][0]:
                    continue
                qi = quads.setdefault(i, _project(faces[i][3], faces[i][4]))
                qj = quads.setdefault(j, _project(faces[j][3], faces[j][4]))
                if _overlap(qi, qj):
                    edges[i].add(j)
                    edges[j].add(i)

    colour = {}
    # Fixed faces keep colour 0; then movable ones, most-connected first, deterministic by name.
    order = sorted(edges, key=lambda i: (movable(i), -len(edges[i]), faces[i][0]["name"], faces[i][1], faces[i][2]))
    for i in order:
        if not movable(i):
            colour[i] = 0
            continue
        used = {colour[j] for j in edges[i] if j in colour}
        c = 0
        while c in used:
            c += 1
        colour[i] = c

    edits = {}

    def edit(e):
        return edits.setdefault(e["name"], {k: list(e[k]) for k in ("from", "to", "rotationOrigin") if k in e})

    for i, c in colour.items():
        if c == 0:
            continue
        e, ax, hi, _, _ = faces[i]
        d = STEP_PX * c
        thick = e["to"][ax] - e["from"][ax]
        if thick == 0:                     # flat plane: move it whole
            sign = -1 if hi else 1
            shift = sign * d
            edit(e)["from"][ax] += shift
            edit(e)["to"][ax] += shift
            moved_from = shift
        elif hi:
            edit(e)["to"][ax] -= min(d, thick * 0.4)
            moved_from = 0.0
        else:
            moved_from = min(d, thick * 0.4)
            edit(e)["from"][ax] += moved_from
        if moved_from:
            for child in e.get("children") or []:
                ce = edit(child)
                for k in ce:
                    ce[k][ax] -= moved_from
    return edits


def _fmt(values):
    return ", ".join(("%.4f" % v).rstrip("0").rstrip(".") if v != int(v) else str(int(v)) for v in values)


def apply_to_text(text, edits):
    """Rewrite just the changed coordinate arrays, leaving the kit's formatting alone. Element
    names are unique, and each element lists name, from, to, faces, rotationOrigin, then children,
    so a key is found after its name and before the next name."""
    for name, keys in edits.items():
        for key, values in keys.items():
            pattern = re.compile(r'("name": "' + re.escape(name) + r'",(?:(?!"name": ).)*?"' + key + r'": \[)[^\]]*(\])', re.S)
            text, count = pattern.subn(lambda m: m.group(1) + _fmt(values) + m.group(2), text)
            assert count == 1, f"{name}.{key} matched {count} times"
    return text


def fix_file(path, max_passes=8):
    """Nudge, re-check and repeat: a pulled-in face can land near another plane. Returns
    (elements changed, elements still z-fighting)."""
    text = Path(path).read_text(encoding="utf8")
    names = []

    def collect(es):
        for e in es or []:
            names.append(e["name"])
            collect(e.get("children"))

    collect(json.loads(text)["elements"])
    assert len(names) == len(set(names)), f"{path}: element names are not unique"
    changed = set()
    for _ in range(max_passes):
        nudged = plan(json.loads(text))
        if not nudged:
            break
        changed.update(nudged)
        text = apply_to_text(text, nudged)
    Path(path).write_text(text, encoding="utf8")
    return len(changed), len(plan(json.loads(text)))


def main():
    check = "--check" in sys.argv
    args = [a for a in sys.argv[1:] if a != "--check"]
    shapes = Path(__file__).resolve().parent.parent / "Flywheel/assets/flywheel/shapes/entity"
    paths = args or [shapes / kind / f"{s}.json"
                     for kind in ("tractionengine", "plow", "seeder") for s in ("small", "medium", "large")]
    left = 0
    for p in paths:
        if check:
            n = len(plan(json.loads(Path(p).read_text(encoding="utf8"))))
            left += n
            print(f"{Path(p).name}: {n} elements still z-fighting")
        else:
            changed, remaining = fix_file(p)
            left += remaining
            print(f"{Path(p).name}: separated {changed} elements, {remaining} still z-fighting")
    return 1 if left else 0


if __name__ == "__main__":
    sys.exit(main())
