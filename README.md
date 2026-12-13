# Flywheel

A Vintage Story 1.22.7 code mod that adds drivable steam traction engines in three sizes. They
burn coal or charcoal, run on water, and only move once the boiler has built up pressure.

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
`dotnet test Flywheel.Tests` runs the unit tests for the boiler, fuel whitelist and drive model.
They don't need a game install.

## Placeholder art
`python tools/gen_placeholders.py` regenerates the placeholder engine shape and textures.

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
