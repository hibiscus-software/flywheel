# Flywheel design

Drivable steam traction engines for Vintage Story 1.22.x. This file records the decisions the
code depends on. Keep it in step with the code when a decision changes.

Status: milestones M1 to M4 (engines only) are implemented. Implements, hitching, explosions,
power take-off and final art are out of scope for now.

## Licensing

Flywheel is MIT (see `LICENSE`). Tillerworks (GPL-3.0) was used only to learn the 1.22 patterns;
no code was copied from it. VehiclesLib has no license and was read for concepts only. Keep it
that way unless the license changes.

## Code map

| File | Role |
|---|---|
| `Flywheel/FlywheelModSystem.cs` | Registration, fuel whitelist loading, `flywheel` network channel, boiler hotkey, `/flywheel` commands, `ModConfig/flywheel.json` |
| `Flywheel/Engine/EngineConfig.cs` | Per-size tuning POCO, bound from `attributes.flywheel` |
| `Flywheel/Engine/Boiler.cs` | Pure boiler simulation (unit-tested) |
| `Flywheel/Engine/FuelTable.cs` | Pure fuel whitelist (unit-tested) |
| `Flywheel/Engine/DriveController.cs` | Pure speed and steering model (unit-tested) |
| `Flywheel/Engine/EntityTractionEngine.cs` | The entity: seats, interaction, server boiler tick, driving, persistence |
| `Flywheel/Engine/EngineVisuals.cs` | Client only: code-built animations, particles, sounds |
| `Flywheel/Engine/FireboxInventory.cs` | Firebox inventory and slot that only accept whitelisted fuel |
| `Flywheel/Engine/TractionEngineSeat.cs` | Seat; positions come from shape attachment points |
| `Flywheel/Gui/GuiDialogBoiler.cs` | Firebox slots and gauges |
| `Flywheel/Items/ItemTractionEngine.cs` | Places the engine; carries water and fuel when picked up |
| `Flywheel.Tests/` | `dotnet test`; links the pure files, no game install needed |
| `tools/gen_placeholders.py` | Regenerates the placeholder shape and textures |

The handoff suggested `src/` and `mod/` folders. The repo already had a `Flywheel/` project with
assets beside the code and CI wired to it, so that layout was kept.

## One class, three sizes

`entities/tractionengine.json` has a `size` variant group (`small`, `medium`, `large`). All tuning
lives under `attributes.flywheelByType` and resolves to `attributes.flywheel`. There are no
size-specific code paths. The size name is only read to pick the matching item on pickup.

Starting values (all placeholders, expect retuning after playtests):

| Key | Small | Medium | Large |
|---|---|---|---|
| `waterCapacityL` | 40 | 80 | 150 |
| `fireboxSlots` | 1 | 2 | 3 |
| `fireboxEfficiency` | 1.0 | 1.1 | 1.2 |
| `heatRate` °C/s | 6 | 4 | 2.5 |
| `coolRate` °C/s | 2 | 1.5 | 1 |
| `workingTempC` | 180 | 190 | 200 |
| `maxTempC` | 250 | 260 | 270 |
| `topSpeed` blocks/s | 3.0 | 2.5 | 2.0 |
| `accel` blocks/s² | 0.6 | 0.45 | 0.3 |
| `coastDecel` blocks/s² | 0.4 | 0.3 | 0.2 |
| `turnRate` °/s | 45 | 35 | 25 |
| `idleUse` / `driveUse` L/s | 0.01 / 0.05 | 0.015 / 0.08 | 0.02 / 0.12 |
| `minDrivePressure` | 0.25 | 0.25 | 0.25 |
| `stepHeight` blocks | 1 | 1 | 1 |
| `towStrength` (reserved) | 1 | 2 | 3 |
| Seats | driver | driver | driver + passenger |
| `client.size` | 0.8 | 1.0 | 1.25 |

`maxTempC` and `coastDecel` were not in the handoff table; they are new keys with starting values.

## Authority and sync

- **Boiler:** server only. The server ticks `Boiler` every game tick and copies the gauges into
  WatchedAttributes (`fw-water`, `fw-temp`, `fw-fueltimer`, `fw-fueltotal`, `fw-fuelcode`,
  `fw-targettemp`). It publishes at most every 250 ms and only when a value moved, plus
  immediately when the fire lights, goes out or boils dry, and when water is added.
- **Persistence:** everything is in WatchedAttributes, which save with the entity. `ToBytes`
  publishes the live state first, so a save never holds a stale 4 Hz snapshot.
- **Firebox:** an `InventoryGeneric` serialized into the `fw-firebox` watched tree on every slot
  change (server), read back on clients. Slot clicks arrive as entity packets (id < 1000).
- **Driving:** both sides run `DriveController` from the controlling seat's controls. The engine
  sets `EntityBehaviorSeatable.Controller` on every sim pass. The controlling client moves the
  engine (client-authoritative while controlled) and streams its position; the server skips
  physics integration while controlled. Horizontal motion is set, never added. The client
  reads pressure from the synced gauges.
- **Steering visual:** the driver sees their own input; everyone else sees `fw-steer`, published
  by the server when it changes by more than 0.05.

## Boiler rules

- Fuel: only codes in `config/fuels.json`. Each must resolve to an item or block with
  `combustibleProps`; anything else is logged and skipped. Verified against 1.22.7 assets:
  `game:charcoal`, `game:coke`, `game:ore-lignite`, `game:ore-bituminouscoal`,
  `game:ore-anthracite`. All `burnMult` are 1.0 until the fuel balance is decided.
- Burn: one item at a time. Duration = `burnDuration × burnMult × fireboxEfficiency`.
  Target = `min(burnTemperature, maxTempC)`. The fire lights by itself when there's fuel and
  water, and never lights in a dry boiler.
- Heating at `heatRate` toward the target; cooling at `coolRate` toward ambient (climate
  temperature at the engine, refreshed every 5 s).
- Refill quench: `T = (T·W + Tambient·w) / (W + w)`, float math.
- Pressure: `clamp((T − 100) / (workingTempC − 100), 0, 1)`, and 0 with no water.
- Steam use: `water −= dt · (idleUse + throttle · driveUse) · pressure` while above 100 °C.
  Throttle is `|speed| / topSpeed`.
- Dry boiler: the fire goes out, the temperature falls, riders get a chat warning.
  `TODO(explosion)` in `Boiler.Tick` marks where an explosion would go.
- Water: interacting while holding any `ILiquidSource` that contains `game:waterportion` fills up
  to capacity. Other liquids (salt water included) are refused with a message. Stacked
  containers are refused, because they share one content attribute.

## Driving rules

- Drives only at `pressure ≥ minDrivePressure`. Top speed = `topSpeed × pressure`.
- W/S ramp toward the target at `accel`. Reverse is capped at `reverseSpeedMult × top`.
  With no throttle or no pressure, speed falls at `coastDecel`; it never stops instantly.
  If pressure drops below the current speed, the engine bleeds speed at `coastDecel`.
- Yaw rate = `turnRate × steer × speed / topSpeed`, so there's no turning in place. Speed is
  signed, so reversing with left lock swings the nose right, as a real steered axle does.
  (The handoff wrote `|speed|`; the magnitude is the same.)
- Step-up: passive physics has no step height. When the collision boxes hit something
  0.15 blocks ahead, the engine lifts by the smallest step (1/16 block increments) up to
  `stepHeight` that clears it. Only the authoritative side does this.
- `groundDragFactor` is 0 so driving speed is exact. A parked, driverless engine has its
  horizontal motion zeroed while on the ground instead.

## Shape contract (bridge to the art track)

Code addresses only these names. The final models must keep them.

**Model forward is +X.** Up is +Y. The model's left side is −Z, its right side is +Z.
The model is centred on x = 8, z = 8 (model units, 16 per block), and sits on y = 0.

| Name | Type | Code does |
|---|---|---|
| `wheel_rear_l`, `wheel_rear_r` | element | spins about **Z** |
| `wheel_front_l`, `wheel_front_r` | element, children of `front_axle` | spins about **Z** |
| `front_axle` | element | rotates about **Y** to steer (positive = left) |
| `flywheel` | element | spins about **Z** |
| `firebox_door` | element | nothing yet (reserved) |
| `ap-seat-driver`, `ap-seat-passenger` | attachment point | rider feet position |
| `ap-smoke` | attachment point | smoke at the stack top |
| `ap-steam` | attachment point | chuff puffs at the cylinder |
| `ap-hitch` | attachment point | nothing yet (reserved for implements) |

- The handoff said wheels spin "about local X". With forward on +X the axles run along Z, so
  the wheels and the flywheel spin about **Z**. This is the convention the code uses.
- Every rotation origin must sit at the real pivot (wheel hubs, the axle's kingpin centre, the
  flywheel hub). Animated elements must not sit below a non-uniformly scaled parent, and the
  shape must not use `offsetX/Y/Z` (the offset is applied after skinning, so pivots would drift).
- Texture codes: `body`, `metal`, `wheel`, `brass`.
- Wheel radii for the spin rate come from `rearWheelRadius` and `frontWheelRadius` (blocks, at
  `client.size` 1). Update them if the real wheels differ from 0.5 and 0.3125.
- The animations are generated in code at tesselation (`EngineVisuals`), from the element names
  alone. The model needs no animations of its own for these parts.
- All sizes share one placeholder shape and differ only by `client.size`. When per-size models
  exist, switch `client.shape` to `shapeByType`.
- Physics collision boxes (`passivephysicsmultibox.collisionBoxes`) use a different frame: the
  game rotates them by yaw + 180°, so in that JSON **forward is +Z**. Box extents don't rotate,
  only their centres, so keep the boxes roughly square and chain them along Z.

## Sounds

Placeholders use vanilla sounds and are set in the entity JSON under
`attributes.flywheelSounds` (`chuff`, `fire`), so real sounds drop in without code changes.
Each engine has at most one looping sound (the fire, while lit). Chuffs are self-disposing
one-shots timed from the flywheel: `chuffsPerRev` per revolution, so their rhythm follows speed.

## Controls

| Action | Input |
|---|---|
| Mount | right-click |
| Open boiler | sneak + right-click, or `B` while riding (hotkey `flywheel.boiler`) |
| Add water | right-click holding a container of water |
| Pick up | sneak + left-click an engine nobody is riding |
| Place | right-click a block with the item; the engine faces you |

## Dev tooling

- `/flywheel info`: state of the engine you ride, look at, or the nearest within 10 blocks.
- `/flywheel boiler <water|temp|fuel> <value>`: set state directly (`controlserver` privilege).
  `fuel` sets the seconds of fire left, lighting it with charcoal if it was out.
- `/flywheel spawn <size>`: spawns an engine 4 blocks ahead (`controlserver` privilege).
- `ModConfig/flywheel.json`: `DebugLogging: true` logs the boiler and drive state every server
  tick, prefixed `[Flywheel]`.

## Open decisions (for Cody)

1. **License.** The repo ships MIT and the code is clean-room. Confirm MIT, or switch to GPL-3.0
   if direct Tillerworks reuse is wanted later.
2. **Dry boiler explosions.** Whether to add them (a config toggle, off by default?).
3. **Fuel list and multipliers.** The five codes above are verified; all multipliers are 1.0.
   Coal contamination (`game:coal-contaminated`) is not on the list.
4. **Recipe tiers.** All three sizes use iron plates and ingots for now.
