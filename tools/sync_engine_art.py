#!/usr/bin/env python3
# Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
# licensed under the terms of the MIT license which can be found in the
# root directory of this project.
"""Copy the traction engine shapes and textures from the art kit into Flywheel.

Usage: python3 tools/sync_engine_art.py <path-to-kit>/V2

The kit generates assets under the `tractionengines` domain. This script copies
the entity shapes and atlases, rewrites texture references to the
`flywheel` domain, separates coplanar faces that would flicker
(tools/dezfight.py), and regenerates Flywheel/Effects/SteamData.cs (port
positions and steam timing). Display blocks, lang and the kit's own C# are not copied.
Run it again whenever the kit is regenerated.
"""
import json, shutil, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import dezfight  # noqa: E402
import walk_profiles  # noqa: E402

SIZES = ("small", "medium", "large")
SRC_DOMAIN, DST_DOMAIN = "tractionengines", "flywheel"

def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__); return 2
    kit = Path(sys.argv[1]).resolve()
    src = kit / "mod" / "assets" / SRC_DOMAIN
    dst = Path(__file__).resolve().parent.parent / "Flywheel" / "assets" / DST_DOMAIN
    for size in SIZES:
        shape_in = src / "shapes/entity/tractionengine" / f"{size}.json"
        tex_in = src / "textures/entity/tractionengine" / f"{size}.png"
        text = shape_in.read_text(encoding="utf8")
        text = text.replace(f'"{SRC_DOMAIN}:', f'"{DST_DOMAIN}:')
        shape = json.loads(text)
        assert SRC_DOMAIN not in text, f"{size}: unexpected {SRC_DOMAIN} reference left"
        assert all(v.startswith(f"{DST_DOMAIN}:") for v in shape["textures"].values())
        out = dst / "shapes/entity/tractionengine" / f"{size}.json"
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(text, encoding="utf8")
        changed, remaining = dezfight.fix_file(out)
        assert remaining == 0, f"{size}: {remaining} elements still z-fight; see tools/dezfight.py"
        tex_out = dst / "textures/entity/tractionengine" / f"{size}.png"
        tex_out.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(tex_in, tex_out)
        print(f"{size}: {out.relative_to(dst.parents[2])} ({changed} elements de-z-fought), {tex_out.name}")
    # Port positions and timing constants are generated alongside the shapes.
    data_in = kit / "mod" / "src" / "SteamData.cs"
    data = data_in.read_text(encoding="utf8")
    assert "namespace TractionEngines {" in data, "SteamData.cs layout changed; update this script"
    data = data.replace("namespace TractionEngines {", "namespace Flywheel.Effects\n{")
    header = "/*\n * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is\n * licensed under the terms of the MIT license which can be found in the\n * root directory of this project.\n */\n\n"
    data_out = dst.parents[1] / "Effects" / "SteamData.cs"
    data_out.parent.mkdir(parents=True, exist_ok=True)
    data_out.write_text(header + data, encoding="utf8")
    print(f"effects: {data_out.relative_to(dst.parents[2])}")
    for size in SIZES:
        m = kit / "integration" / f"{size}.mounts.json"
        if m.exists():
            mdst = dst.parents[2] / "docs" / "art" / f"{size}.mounts.json"
            mdst.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(m, mdst)
    # Optional WalkableEntities collision profiles follow the shapes.
    walk_profiles.main()
    return 0

if __name__ == "__main__":
    sys.exit(main())
