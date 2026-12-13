# Flywheel design

Drivable steam traction engines for Vintage Story 1.22.x. This file records the decisions the
code depends on. Keep it in step with the code when a decision changes.

Status: milestones M1 to M4 (engines only) are implemented and the final (V2) art is wired in.
Implements, hitching, explosions and power take-off are out of scope for now.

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
| `Flywheel/Engine/EntityTractionEngine.cs` | The entity: seats, interaction, server boiler tick, driving, persistence, footprint |
| `Flywheel/Engine/EngineShape.cs` | Prepares the loaded shape: yaw pivot and steering clip |
| `Flywheel/Engine/EngineVisuals.cs` | Client only: drives the `travel`, `steam` and steering clips; chuff and fire sounds |
| `Flywheel/Effects/` | Client only: smoke and steam particles from the art kit (`flywheelsteam` behavior) |
| `Flywheel/Engine/FireboxInventory.cs` | Firebox inventory and slot that only accept whitelisted fuel |
| `Flywheel/Engine/TractionEngineSeat.cs` | Seat; positions come from shape attachment points |
| `Flywheel/Gui/GuiDialogBoiler.cs` | Firebox slots and gauges |
| `Flywheel/Items/ItemTractionEngine.cs` | Places the engine; carries water and fuel when picked up |
| `Flywheel.Tests/` | `dotnet test`; links the pure files, no game install needed |
| `tools/sync_engine_art.py` | Re-imports shapes, atlases, `Effects/SteamData.cs` and `docs/art/` from the art kit |
| `docs/art/{size}.mounts.json` | Attachment points (blocks), wheel radii and clip turns, from the art kit |

The handoff suggested `src/` and `mod/` folders. The repo already had a `Flywheel/` project with
assets beside the code and CI wired to it, so that layout was kept.

## One class, three sizes

`entities/tractionengine.json` has a `size` variant group (`small`, `medium`, `large`). All tuning
lives under `attributes.flywheelByType` and resolves to `attributes.flywheel`. There are no
size-specific code paths. The size name is only read to pick the matching item on pickup.

Starting values (gameplay numbers are placeholders, expect retuning after playtests):

| Key | Small | Medium | Large |
|---|---|---|---|
| `waterCapacityL` | 50 | 100 | 200 |
| `fireboxSlots` | 1 | 2 | 3 |
| `fireboxEfficiency` | 1.0 | 1.1 | 1.2 |
| `heatRate` °C/s | 6 | 4 | 2.5 |
| `coolRate` °C/s | 2 | 1.5 | 1 |
| `workingTempC` | 180 | 190 | 200 |
| `maxTempC` | 250 | 260 | 270 |
| `reliefTempC` (= working + 15) | 195 | 205 | 215 |
| `reliefWaterUse` L/s | 0.02 | 0.03 | 0.05 |
| `topSpeed` blocks/s | 3.0 | 2.5 | 2.0 |
| `accel` blocks/s² | 0.6 | 0.45 | 0.3 |
| `coastDecel` blocks/s² | 0.4 | 0.3 | 0.2 |
| `turnRate` °/s | 45 | 35 | 25 |
| `idleUse` / `driveUse` L/s | 0.01 / 0.05 | 0.015 / 0.08 | 0.02 / 0.12 |
| `minDrivePressure` | 0.25 | 0.25 | 0.25 |
| `stepHeight` blocks | 1 | 1 | 1 |
| `towStrength` (reserved) | 1 | 2 | 3 |
| Seats | driver | driver | driver |
| `length` × `width` blocks | 3.21 × 1.57 | 4.69 × 2.31 | 6.24 × 3.19 |
| `bodyHeight` (boiler top) blocks | 1.3 | 1.8 | 2.3 |
| `travelAnimPerBlock` | 0.580 | 0.407 | 0.351 |
| `crankPerTravel` | 2.15 | 2.15 | 2.15 |
| `modelYawOffsetDeg` | 180 | 180 | 180 |

`maxTempC` and `coastDecel` were not in the original handoff table; they are new keys with
starting values. The art kit's own water capacities (50 / 100 / 200 L) are ignored: this table
is the source of truth. The art is modelled at final size, so `client.size` is 1 for all sizes.
The large engine is driver-only until the art adds a passenger attachment point.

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
- **Effects inputs:** the server publishes three floats for `SteamVehicle` with the gauges (same
  250 ms throttle, sent only when changed):

  | Key | Value |
  |---|---|
  | `flywheelSteamFire` | burning ? `clamp(targetTemp / maxTempC, 0, 1)` : 0 |
  | `flywheelSteamLoad` | moving (speed above 0.02 blocks/s) ? `throttle` : 0 (tow load joins later) |
  | `flywheelSteamPressure` | water > 0 ? `max(0, (T − 100) / (reliefTempC − 100))` : 0 |

- **Clips:** client-side only, derived from the interpolated position and the synced state, with
  no extra network traffic (see Engine art).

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
- Relief: the temperature is capped at `reliefTempC`. While it's there with water in the boiler,
  the safety valves are open and blow off `reliefWaterUse` L/s on top of normal steam use. The
  effects lift the valves at relief fraction 1.0 and reseat them at 0.91 (`SteamData.OpenAt` and
  `CloseAt`), and the boiler GUI says when they're blowing off.
- **Known gap:** every whitelisted fuel burns hotter than `maxTempC`, and the boiler's
  temperature doesn't depend on throttle, so any lit engine reaches relief eventually, driving or
  not. The art handoff expected normal driving to stay below relief; that needs a tuning decision
  (see Open decisions).
- Dry boiler: the fire goes out, the temperature falls, riders get a chat warning.
  `TODO(explosion)` in `Boiler.Tick` marks where an explosion would go.
- Water: interacting while holding any `ILiquidSource` that contains `game:waterportion` fills up
  to capacity. Other liquids (salt water included) are refused with a message. Stacked
  containers are refused, because they share one content attribute.
- Water slot: the boiler GUI has one slot after the fuel slots that takes a single liquid
  container. When a container of water lands there the server pours what fits and leaves the
  emptied container in the slot. It's the last slot of the `fw-firebox` inventory, so saves from
  before it existed load with it empty.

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

## Engine art (V2)

The models come from the art kit through `tools/sync_engine_art.py` (shapes, one 256×256 atlas
per size with texture code `all`, `Effects/SteamData.cs`, `docs/art/*.mounts.json`). The kit
itself stays out of the repo. **Never rename anything in the shapes**: the sync script would
overwrite it. The code reads every name it needs from `attributes.flywheel.parts`.

### Frame and yaw

The art faces **−X** (chimney and steering at −X, footplate at +X), up +Y, axles along Z, and
is centred on the block (8, 0, 8) in shape units. Flywheel's own convention stays +X forward:
`EntityTractionEngine.Forward(yaw) = (−sin yaw, 0, −cos yaw)`, which is where the renderer's
`RotateY(yaw + 90°)` sends model +X.

`EngineShape.Prepare` clones the shape once per size and parents everything to an invisible
element `flywheel-yaw-pivot`, turned `modelYawOffsetDeg` (180) about the block centre. The
animator, attachment points, vanilla seats and renderer then all see a +X-forward model, and
nothing else needs an offset. The JSON `shape.rotateY` can't be used instead: the 1.22
renderer applies it twice (in tesselation and in the model matrix), and seats ignore it.

The particle emitter wants "yaw = rotation from the model's native −X, radians about +Y". A
native point therefore reaches the world through the renderer's `RotateY(yaw + 90°)` after the
pivot's `RotateY(modelYawOffsetDeg)`, a total of `RotateY(yaw + 90° + 180°)`. So
`flywheelsteam.yawOffsetDegrees = 90 + modelYawOffsetDeg = 270` (the same as −90). Check: the
stack at native (−1.23, 2.39, 0) on the small engine lands at `1.23 · Forward(yaw)`, ahead of
the engine, and so at the steering end.

### Parts and clips

| Name | Where | Use |
|---|---|---|
| `Steer` (`parts.steer`) | element; pivot on the turntable, parents both front wheels | turned about +Y by code (`fw-steer` pose clip, positive = left, ±`steerVisualDeg`) |
| `travel` (`parts.travelClip`) | clip: `RearNear`, `RearFar`, `FrontNear`, `FrontFar` | road wheels |
| `steam` (`parts.steamClip`) | clip: crankshaft (flywheel is its child), rods, crossheads, governor, countershaft | crank |
| `seat` | attachment point | driver seat (`creaturecarrier`), on top of the `Seat` cushion (see Seat) |
| `exhaust`, `drainnear`/`drainfar`, `valvenear`/`valvefar` | attachment points | mirrored in `SteamData.cs`; the effects use those copies |
| `drawpin` | attachment point | reserved for implements |
| `fill`, `firedoor`, `steer`, `driveaxle` | attachment points | not used yet |

Both clips are registered in `client.animations` as `Add` blends with `clientSide: true` (the
server's animation sync drops client-started clips that lack it). Each engine clones the
metadata before retuning `AnimationSpeed`: the type's copy is shared by every engine of that size.
The animator advances frames at `30 × dt × AnimationSpeed`; negative plays backwards.

- **`travel`:** rolled by distance, as the 2.1 animation guide (p.5) prescribes. The clip sits
  at speed 0 and `EngineVisuals` advances `CurrentFrame` by the signed distance actually moved
  along the heading this frame × 30 × `travelAnimPerBlock`, wrapped to the clip length. This is
  measured from the (interpolated) position, so it's after collisions and slopes, and a
  spectator's wheels match too. `travelAnimPerBlock` = frames ÷ (30 × 2π × rear radius × rear
  turns), so the rims don't skid, don't spin against a wall, and keep their angle while parked.
  Jumps over 2 blocks in a frame are teleports and are ignored.
- **`steam`:** started the first time the crank turns (moving, or out of gear with steam),
  with `AnimationSpeed = smoothed ground speed × travelAnimPerBlock × crankPerTravel`, signed (or
  the out-of-gear revs). When the engine stops (0.25 s below 0.02 blocks/s, so interpolation
  jitter can't fire stop and start bursts back to back) the clip is **held at speed 0**, never
  stopped: stopping retires the state and snaps crank, rods and governor back to frame 0. The
  2.1 `SteamVehicle` counts an active clip at speed 0 as stopped, so the cylinder drains still
  fire on every start and stop.
- Both clips are held at full weight (no ease-in) for the same linkage reason.
- Exhaust beats (particles) and chuffs (sound) both come from the `steam` clip's frame: one
  per 16 frames, four per 64-frame cycle.

### Seat

The `seat` point is on top of the `Seat` cushion element in every size: small (0.90, 1.314),
cushion x 0.76–1.04, top 1.314. `riderOffset` is therefore zero. Beware its frame: it's applied
after `RotateY(yaw + π/2)`, where +X is the art's native −X, so the pivot doesn't flip it. The
0.1.2 offsets (x −0.19…−0.25) assumed the opposite and pushed the rider back onto the bunker lip.
The rider sits in the player's `sitboatidle` pose, with the butt at the entity origin, facing
the chimney. `TractionEngineSeat` starts that animation and reports it as the seat's suggested
animation, because vanilla only does that for animal rideables. Don't use `sitflooredge`: it plays
the `sitidle` clip, which the player's floor-sitting logic stops every tick unless the player is
sitting on a block edge.

Vanilla sets the rider's yaw to entity yaw plus the point's own `rotationY`. That doesn't include
the yaw pivot, so `TractionEngineSeat.SeatPosition` adds `modelYawOffsetDeg`. Without it the
rider's body faces the footplate. (A player's `Pos.Yaw` looks along (sin, cos): level pitch is π
in `GetViewVector`. That's the opposite of the engine's `Forward(yaw)` = (−sin, −cos), so entity
yaw plus the half turn faces the chimney. Placement uses the same half turn: player yaw + π puts
the chimney where you look.)

In first person the client keeps your camera yaw on mount, then pushes it by the difference
between the seat yaw and the last mount angle it remembered (`ClientMain.prevMountAngles`, zero on
a fresh login). You'd land looking somewhere arbitrary and then get swung around.
`TractionEngineSeat.DidMount` sets that field to the seat yaw (by reflection) and points the local
player's camera and body ahead immediately, so there's no swing. If the field ever disappears, it
falls back to pointing ahead after 0.4 s, once the swing has settled.

### Yaw pivot and animation

`EngineShape` wraps the model in a pivot element. `Shape.Clone()` copies each element's cached
inverse bind matrix (`inverseModelTransform`), and the source shape's were computed without the
pivot. The animator multiplies each animated joint by that inverse, so stale matrices apply the
pivot turn twice, and every moving part (wheels, crank, steering) lands in a mirrored spot in the
air. `EngineShape` clears the caches after wrapping, and `InitForAnimations` rebuilds them.

### Animation version

The kit's clips say `version: 1`. In version 1 the game applies a keyframe rotation about the
element's `from` corner, not its `rotationOrigin`. The art puts every pivot at `rotationOrigin`
(hub centres, crank axis, crosshead pin), as its own preview does. Played as version 1, the hubs
orbited their corners: the rear wheels by 0.21 blocks and the front by 0.15 blocks a turn, so
wheels sank into the ground and the linkage swung. `EngineShape` sets every clip, and the code-built
steering clip, to version 0, which rotates about `rotationOrigin`. For parts that aren't animated
both versions build the same matrix (base rotations and scale 1), so the static model, the yaw
pivot and the attachment points don't move. The animator uses the highest version among running
clips for the whole skeleton, so all clips must agree.

### Motion kit 2.1 review

The kit (`Traction_Engines_2.1_Motion_Kit.zip`, `Animation_Guide.pdf`) was checked against this
integration:

- **Shapes:** identical to V2 except both clips are `version: 0`. Same elements, keyframes and
  textures. `EngineShape` already forces version 0 at runtime, so the result is the same; a
  re-sync with `sync_engine_art.py` would only change that number in the files.
- **Linkage:** with version 0 and the de-z-fought shapes, the rod big ends stay on their
  crankpins at every steam keyframe on all sizes (gap 0, matching the kit's "< 0.000001 at
  keys"), and the wheel hubs don't drift.
- **Rates:** `travelAnimPerBlock` matches the guide's frames ÷ (30 × D) for all sizes (0.580,
  0.407, 0.351). `crankPerTravel` 2.15 matches the Running preset (steam 0.86 ÷ travel 0.40).
- **Clip setup:** both clips are `blendMode: Add`, as in the kit's entity fragments. The
  emitter's `yawOffsetDegrees` 270 equals the kit's −90.
- **Adopted from 2.1:** a speed-0 clip counts as stopped (`SteamVehicle`); the crank is held,
  not stopped; wheels roll by distance.
- **Water:** the fragments' capacities of 50/100/200 L are used. The kit README's different
  size table is not; the dimensions come from the measured model.

### Z-fighting

The kit builds round parts (spokes, hub bosses, cogs, rim lips) from copies of one box turned about
the axle. Neighbouring copies share their side planes and overlap, so their faces flicker; the
kit's own ~0.005 px offsets are below depth-buffer precision. `tools/dezfight.py` (run by
`sync_engine_art.py`) finds coplanar, overlapping, same-facing faces and pulls them apart along
their normals in 0.05 px steps (graph colouring, at most 0.3 px). Only `from`/`to` numbers change:
no renames, no UV changes. Animated elements and elements with attachment points never move, and
when a parent's `from` moves its children are shifted back so they stay put.
`python3 tools/dezfight.py --check` exits 1 if anything still z-fights.

### Collision, selection, push-out, placement

- **Physics:** two `passivephysicsmultibox` boxes per size from the measured model, inset about
  0.1, up to the boiler top (not the chimney). The game rotates box centres by yaw + 180° (so
  forward is +Z in that JSON) but never their extents, so the boxes are near-square and chained
  along the length.
- **Selection:** the JSON size is square (`length`), and the code resets the box on every yaw
  change to the bounding box of the `length × width` footprint at that heading.
- **Solid collision (WalkableEntities):** vanilla Vintage Story has no solid player-vs-entity
  collision, so without help players walk through the model. Flywheel ships optional profiles for
  the WalkableEntities mod in `assets/walkableentities/config/platforms/`. That mod reads them
  only when installed, and then players collide with the engine and can stand on it.
  `tools/walk_profiles.py` builds them from the shapes. Every element is put through the yaw pivot
  and the renderer's frame (local +X is forward, `RotY(yaw + 90°)`, as in WalkableEntities'
  `BoatAdapter`), then rasterised into 0.25-block columns. Each column rises from the ground to
  its tallest element, rounded up to 1/8, and equal neighbours are merged into boxes. Profiles
  match by entity code plus `requiredClass`. Re-run after art changes; `--check` exits 1 if a
  profile is stale.
- **Push-out:** vanilla `ellipsoidalrepulseagents` (as the sailed boat uses), an ellipse of half
  the footprint that turns with yaw, with `movable: false` so players can't shove the engine.
- **Placement:** refused, with a message, unless thin probe columns every ≤ 0.25 blocks across
  the oriented footprint (inset 0.1) are clear from a quarter block up (snow layers and
  carpets don't count) to `bodyHeight`.
- **Item icons:** the item renders the entity shape with per-size transforms (GUI scale
  0.22 / 0.16 / 0.12) until real icons exist.

## Sounds

Placeholders use vanilla sounds and are set in the entity JSON under
`attributes.flywheelSounds` (`chuff`, `fire`), so real sounds drop in without code changes.
Each engine has at most one looping sound (the fire, while lit). Chuffs are self-disposing
one-shots on the `steam` clip's exhaust beats, so they follow speed and match the puffs.

## Out of gear (idling)

`N` (hotkey `flywheel.gear`) takes the engine out of gear, or puts it back. It only works from the
driver's seat, and only below 0.1 blocks/s, since gears change with the engine standing. The
client sends `ToggleGearPacket`; the server checks the sender is the controller and the speed,
then sets the saved, synced `fw-ingear` attribute. A clunk sounds and the driver gets a chat note.

Out of gear, `DriveController` doesn't drive: any speed coasts away, and steering still follows
it. W or S opens the throttle (`Revs`, eased at the same rate as speed, capped by pressure). With
driving pressure the crank turns at `NeutralRevs` = `idleRevs` (0.25) + 0.75 · `Revs` of its
full rate, the rate it has at top speed in gear. So the steam clip (crank, rods, crosshead,
countershaft, governor) plays, the exhaust chuffs and puffs follow it, and the road-wheel clip
holds still. Below driving pressure it stops. `NeutralRevs` is also the boiler's throttle (steam
demand) and the smoke work load, so an idling engine burns steam. It keeps idling with nobody
aboard. The server publishes the revs as `fw-revs` for other players' animation; the driver
animates from their own simulation.

## Controls

| Action | Input |
|---|---|
| Mount | right-click |
| Open boiler | sneak + right-click, or `B` while riding (hotkey `flywheel.boiler`) |
| In / out of gear | `N` while driving, only when stopped (hotkey `flywheel.gear`) |
| Add water | right-click holding a container of water, or put it in the boiler GUI's water slot |
| Pick up | sneak + left-click an engine nobody is riding |
| Place | right-click a block with the item; the chimney points the way you look; needs a clear footprint |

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
5. **Relief versus driving.** With the current numbers every lit engine reaches relief and
   loses `reliefWaterUse`, even while driving (see Boiler rules). Options: let steam draw cool
   the boiler, lower `maxTempC` toward `reliefTempC`, or accept it as "don't over-fire".
6. **Art follow-ups.** A passenger attachment point for the large engine, item icons, and
   whether `fill` and `firedoor` should become targeted interactions (they'd need per-point
   selection boxes).
