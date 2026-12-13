#!/usr/bin/env python3
# Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
# licensed under the terms of the MIT license which can be found in the
# root directory of this project.
"""
Generates the placeholder traction engine shape and textures.

The shape follows the contract in docs/DESIGN.md: model forward is +X, element and
attachment point names are fixed, every rotation origin sits at its real pivot. It is
plain cuboids for testing only; the real model replaces it with the same names.

Usage: python tools/gen_placeholders.py   (from the repo root)
"""
import json
import os
import struct
import zlib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ASSETS = os.path.join(ROOT, "Flywheel", "assets", "flywheel")

# All coordinates in model units (16 = one block), absolute, before centring.
# The model is laid out from x = -26 (back of the footplate) to x = 20 (chimney front);
# SHIFT_X recentres it on the entity origin (model x = 8).
SHIFT_X = 11
FACES = ["north", "east", "south", "west", "up", "down"]


def faces(tex):
    return {f: {"texture": "#" + tex, "uv": [0, 0, 16, 16]} for f in FACES}


def box(name, frm, to, tex, origin=None, children=None, aps=None, parent_from=(0, 0, 0)):
    """frm/to/origin are absolute; converted to parent-relative as VS expects."""
    frm = [frm[0] + SHIFT_X, frm[1], frm[2]]
    to = [to[0] + SHIFT_X, to[1], to[2]]
    origin = origin or [(a + b) / 2 for a, b in zip(frm, to)]
    pf = parent_from
    el = {
        "name": name,
        "from": [frm[i] - pf[i] for i in range(3)],
        "to": [to[i] - pf[i] for i in range(3)],
        "rotationOrigin": [origin[i] - pf[i] for i in range(3)],
        "faces": faces(tex),
    }
    if aps:
        el["attachmentpoints"] = [
            {"code": code, "posX": p[0] + SHIFT_X - frm[0], "posY": p[1] - frm[1], "posZ": p[2] - frm[2],
             "rotationX": 0, "rotationY": 0, "rotationZ": 0}
            for code, p in aps
        ]
    if children:
        el["children"] = [c(frm) for c in children]
    return el


def child(name, frm, to, tex, origin):
    """Deferred child: resolved against the parent's absolute 'from'."""
    def make(parent_from):
        o = [origin[0] + SHIFT_X, origin[1], origin[2]]
        return box(name, frm, to, tex, origin=o, parent_from=parent_from)
    return make


def shape():
    elements = [
        # Boiler barrel and smokebox. Root element; carries the attachment points.
        box("body", [-12, 10, 3], [16, 20, 13], "body", aps=[
            ("ap-seat-driver", [-21, 8, 5]),
            ("ap-seat-passenger", [-21, 8, 11]),
            ("ap-smoke", [18, 36, 8]),
            ("ap-steam", [16, 22, 8]),
            ("ap-hitch", [-26, 6, 8]),
        ]),
        box("smokebox", [16, 9, 2.5], [20, 21, 13.5], "metal"),
        box("chimney", [16.5, 21, 6.5], [19.5, 36, 9.5], "metal"),
        box("firebox", [-16, 6, 2], [-12, 22, 14], "metal"),
        box("firebox_door", [-16.5, 10, 5], [-16, 16, 11], "brass", origin=[-16.5 + SHIFT_X, 10, 5]),
        box("footplate", [-26, 6, 0], [-16, 7, 16], "metal"),
        box("cab_rail", [-26, 7, 0], [-25, 16, 16], "metal"),
        box("cylinder", [6, 20, 5], [14, 24, 11], "brass"),
        box("rear_axle", [-14, 7, -1], [-12, 9, 17], "metal"),
        # Flywheel on the right-hand (+Z) side, spinning about Z around its hub.
        box("flywheel", [-6, 14, 14], [6, 26, 15], "wheel", origin=[0 + SHIFT_X, 20, 14.5]),
        # Rear driving wheels, radius 8 (0.5 block), spin about Z.
        box("wheel_rear_l", [-21, 0, -3], [-5, 16, -1], "wheel", origin=[-13 + SHIFT_X, 8, -2]),
        box("wheel_rear_r", [-21, 0, 17], [-5, 16, 19], "wheel", origin=[-13 + SHIFT_X, 8, 18]),
        # Front axle steers about Y; its wheels (radius 5) spin about Z.
        box("front_axle", [13, 4, -2], [15, 6, 18], "metal", origin=[14 + SHIFT_X, 5, 8], children=[
            child("wheel_front_l", [9, 0, -3], [19, 10, -1], "wheel", [14, 5, -2]),
            child("wheel_front_r", [9, 0, 17], [19, 10, 19], "wheel", [14, 5, 18]),
        ]),
    ]
    return {
        "editor": {"allAngles": False, "entityTextureMode": True},
        "textureWidth": 16,
        "textureHeight": 16,
        "textures": {
            "body": "flywheel:entity/tractionengine/body",
            "metal": "flywheel:entity/tractionengine/metal",
            "wheel": "flywheel:entity/tractionengine/wheel",
            "brass": "flywheel:entity/tractionengine/brass",
        },
        "elements": elements,
        "animations": [],
    }


def png(path, w, h, pixel):
    raw = b"".join(b"\x00" + b"".join(struct.pack("BBBB", *pixel(x, y)) for x in range(w)) for y in range(h))

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    data = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)) \
        + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        f.write(data)


def textured(base, line):
    def pixel(x, y):
        shade = 12 if (x * 7 + y * 13) % 5 == 0 else 0
        r, g, b = (min(255, c + shade) for c in base)
        if x in (0, 15) or y in (0, 15):
            r, g, b = line
        return (r, g, b, 255)
    return pixel


def wheel_pixel(x, y):
    # Spokes make the spin visible on a cuboid placeholder.
    if x in (7, 8) or y in (7, 8) or x == y or x + y == 15:
        return (150, 40, 30, 255)
    if x in (0, 15) or y in (0, 15):
        return (40, 40, 40, 255)
    return (70, 60, 50, 255)


def main():
    shape_path = os.path.join(ASSETS, "shapes", "entity", "tractionengine.json")
    os.makedirs(os.path.dirname(shape_path), exist_ok=True)
    with open(shape_path, "w", newline="\n") as f:
        json.dump(shape(), f, indent=2)
        f.write("\n")

    tex = os.path.join(ASSETS, "textures", "entity", "tractionengine")
    png(os.path.join(tex, "body.png"), 16, 16, textured((40, 70, 45), (25, 40, 28)))
    png(os.path.join(tex, "metal.png"), 16, 16, textured((55, 55, 60), (30, 30, 32)))
    png(os.path.join(tex, "brass.png"), 16, 16, textured((185, 150, 70), (120, 95, 40)))
    png(os.path.join(tex, "wheel.png"), 16, 16, wheel_pixel)
    print("wrote", shape_path, "and textures in", tex)


if __name__ == "__main__":
    main()
