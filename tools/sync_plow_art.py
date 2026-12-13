#!/usr/bin/env python3
# Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
# licensed under the terms of the MIT license which can be found in the
# root directory of this project.
"""Copy the plow shapes, atlases and generated dimensions from the plow kit.

Usage: python3 tools/sync_plow_art.py <path-to-Flywheel_Plows-kit>

The kit already uses the `flywheel` domain. Copied: entity shapes and atlases,
mod/src/PlowDimensions.cs (generated; MIT header added) and integration/*.json
into docs/art/ and into assets/flywheel/config/plowart/ (read at runtime for the
hitch eye, axle positions and bounds). Shapes then go through tools/dezfight.py. Not copied: display blocks, lang, PlowDisplay.cs, PlowDriver.cs
(Flywheel keeps its own refactored copy), modinfo. Re-run after regenerating.
"""
import shutil, sys, json
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import dezfight  # noqa: E402
import walk_profiles  # noqa: E402

SIZES = ("small", "medium", "large")
HEADER = ("/*\n * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is\n"
          " * licensed under the terms of the MIT license which can be found in the\n"
          " * root directory of this project.\n */\n\n")

def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__); return 2
    kit = Path(sys.argv[1]).resolve()
    repo = Path(__file__).resolve().parent.parent
    src = kit / "mod" / "assets" / "flywheel"
    dst = repo / "Flywheel" / "assets" / "flywheel"
    for size in SIZES:
        for rel in (f"shapes/entity/plow/{size}.json", f"textures/entity/plow/{size}.png"):
            out = dst / rel
            out.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(src / rel, out)
        shape = json.loads((dst / f"shapes/entity/plow/{size}.json").read_text(encoding="utf8"))
        assert shape["textures"] == {"all": f"flywheel:entity/plow/{size}"}, shape["textures"]
        art = repo / "docs" / "art" / f"plow-{size}.json"
        art.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(kit / "integration" / f"{size}.json", art)
        runtime = dst / "config" / "plowart" / f"{size}.json"
        runtime.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(art, runtime)
        changed, remaining = dezfight.fix_file(dst / f"shapes/entity/plow/{size}.json")
        assert remaining == 0, f"{size}: {remaining} elements still z-fight; see tools/dezfight.py"
        print(f"{size}: shape ({changed} elements de-z-fought), atlas, docs/art/{art.name}, config/plowart/{size}.json")
    shutil.copyfile(kit / "integration" / "engine-pins.json", repo / "docs" / "art" / "plow-engine-pins.json")
    dims = (kit / "mod" / "src" / "PlowDimensions.cs").read_text(encoding="utf8")
    assert "namespace Flywheel.Plows" in dims, "PlowDimensions.cs layout changed; update this script"
    out = repo / "Flywheel" / "Plows" / "PlowDimensions.cs"
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(HEADER + dims, encoding="utf8")
    print("dims: Flywheel/Plows/PlowDimensions.cs")
    walk_profiles.main()
    return 0

if __name__ == "__main__":
    sys.exit(main())
