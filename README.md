# Flywheel

A Vintage Story 1.22.7 code mod that adds drivable steam traction engines in three sizes. They
burn coal or charcoal, run on water, and only move once the boiler has built up pressure. Each
size tows a matching plow (P-1 / P-3 / P-5) that turns grass soil into farmland behind it, and a
matching seed drill (S-1 / S-3 / S-5) that sows one crop per row into farmland from its hopper.

- [docs/DESIGN.md](docs/DESIGN.md): how it works, tuning, controls and the shape contract for models.
- [docs/SMOKE_TEST.md](docs/SMOKE_TEST.md): the in-game checklist.

## Requirements
- .NET 10 SDK (Vintage Story 1.22 runs on .NET 10)
- Vintage Story 1.22.7. The project defaults to `C:\Vintage Story\1.22.3\Vintagestory`;
  set the `VINTAGE_STORY` environment variable to use a different install.

## Build
- `dotnet build` builds into `Flywheel/bin/Debug/Mods/flywheel/`.
- `dotnet build -c Release` also writes `Releases/flywheel_<version>.zip`.

## Test
`dotnet test Flywheel.Tests` runs the unit tests for the boiler, fuel whitelist, drive model,
towing kinematics, hitch rules and plow state. They don't need a game install. For a check in a
real server, `/flywheel selftest` (or `DebugSelfTest` in the mod config) plows a test pad and logs
PASS or FAIL; see [docs/DESIGN.md](docs/DESIGN.md#dev-tooling).

## Engine art
The engine shapes, atlases and `Flywheel/Effects/SteamData.cs` come from the art kit, which is kept out of this repo.
After the kit is regenerated, run `python tools/sync_engine_art.py <path-to-kit>/V2` to re-import them. It also runs `tools/dezfight.py`, which separates the overlapping faces that would otherwise flicker. It then rebuilds the optional WalkableEntities collision profiles with `tools/walk_profiles.py` (vanilla has no solid entity collision; with that mod installed, players can't walk through the engines or plows).
The plows come from the plow kit: `python tools/sync_plow_art.py <path-to-plow-kit>` re-imports
their shapes, atlases, `Flywheel/Plows/PlowDimensions.cs` and the art JSON (into `docs/art/` and
`Flywheel/assets/flywheel/config/plowart/`, which the game reads for the hitch geometry), and
de-z-fights the shapes and rebuilds the collision profiles.
The seed drills come from the seeder kit: `python tools/sync_seeder_art.py <path-to-seeder-kit>`
re-imports their shapes and shared atlas, regenerates `Flywheel/Seeders/SeederDimensions.cs`,
copies the art JSON into `docs/art/`, de-z-fights and rebuilds the collision profiles. Mirror any
changed tow length into `entities/seeder.json` (`towLength`).
Don't rename anything in the shapes by hand: the next sync overwrites it. See [docs/DESIGN.md](docs/DESIGN.md#engine-art-v2).

## Run / debug
`Flywheel/Properties/launchSettings.json` has **Client** and **Server** profiles that start the game with
`--addModPath` pointing at the build output, so you don't need to copy the mod into your Mods folder.

## CI and releases
- **Build** (`.github/workflows/build.yml`) runs on pushes to `main`, on pull requests, and on demand. It uploads the
  mod zip as a workflow artifact.
- **Release** (`.github/workflows/release.yml`) runs when a `v*` tag is pushed. It builds the mod, checks the tag
  matches the `VERSION` file, and publishes a GitHub release with the zip attached. Versions with a
  suffix (for example `0.2.0-rc.1`) are marked as pre-releases.

CI gets the game assemblies by downloading the official Linux server package for the version in
`modinfo.json` → `dependencies.game`, and caches it per game version.

To release:
1. Update the `VERSION` file in the repository root and commit. The build inserts it into `modinfo.json`; do not add a `"version"` field there yourself (the build fails if you do).
2. `git tag v<version>` and `git push origin v<version>`.
