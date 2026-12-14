# Flywheel — Handoff: Seed Drills (S-1 / S-3 / S-5) with Seed Hopper GUI

This milestone adds three towed seed drills. Players load seeds through a hopper GUI, opened the same way as the engine's boiler GUI. While sowing, a drill plants one crop per row into farmland as it's towed.

**Prerequisite:** HANDOFF-PLOWS.md must be implemented first. Drills reuse its towing, hitching, hotkeys, persistence and load hooks. The repo on `main` (0.1.9) has engines only, so do the plows first, then this.

The license stays MIT and the code is clean-room.

## 0. Correction to HANDOFF-PLOWS §4

The plow handoff says to compute the tow length `L` from `docs/art/plow-*.json` at load. **`docs/` isn't shipped with the mod**, so that can't work in game. Put `towLength` in each implement's entity JSON instead:

| Plow | `towLength` |
|---|---|
| P-1 | 1.171 |
| P-3 | 1.529 |
| P-5 | 1.883 |

For drills, the values come from the generated `SeederDimensions.TowLength`, mirrored into the JSON. Keep JSON as the source of truth, the same as the engines.

## 1. Overlay contents

Copy these into the repo root.

| Path | What |
|---|---|
| `Flywheel/assets/flywheel/shapes/entity/seeder/{small,medium,large}.json` | Drill shapes. Clips: `open`, `close`, `fill`, `lower`, `raise`, `travel`, `sow`, `steer`, `grade`, `showcase`, and `fold`/`unfold` on the large |
| `Flywheel/assets/flywheel/textures/entity/seeder/materials.png` | **One shared** 256×128 sheet for all three sizes (texture code `all`, logical 128×64) |
| `Flywheel/Seeders/SeederDimensions.cs` | **Generated** eye, wheel radius, tow length, row contacts and hopper openings. Don't edit it by hand |
| `Flywheel/Seeders/SeederDriver.cs` | Kit sample driver, **reference copy**. Refactor it per §3 |
| `tools/sync_seeder_art.py` | Re-imports the art and regenerates the dimensions (`python3 tools/sync_seeder_art.py <kit>`) |
| `docs/art/seeder-{size}.json` | Attachment points (`hitch`, wheels, `fill*`, `outletN`, `soilN`, `pressN`), bounds, joint lists |

Read the kit's `README.md` "Motion reference" and "Client driver" sections first. Its frame conventions are authoritative.

**Art facts:**
- Forward is **−X** and up is +Y. The root pivots on the eye.
- `steer` and `grade` rotate the whole rig about the eye (neutral at frame 30). As with the plows, keep `steer` at neutral.
- Rows are 1 block apart at local Z = 0 (S-1), Z = −1, 0, 1 (S-3) and Z = −2 … 2 (S-5).

| Drill | Eye X | Engine pin | Wheel radius | Tow length | Width open / transport |
|---|---|---|---|---|---|
| S-1 | −1.5625 | small | 0.375 | 1.000 | 1.43 / 1.43 |
| S-3 | −2.0 | medium | 0.5 | 1.125 | 2.97 / 2.97 |
| S-5 | −2.5625 | large | 0.5 | 2.375 | 4.97 / 3.00 |

The S-5's eye differs from the P-5's (−2.5625 vs −2.875). The towing code must take the eye position from each implement's own JSON or dimensions, never a shared constant.

## 2. Architecture

```
Flywheel/Seeders/
  EntitySeeder.cs          # : EntityTowable — hopper inventory, targets, sowing, GUI open
  SeederState.cs           # pure lid/lift/fold state machine, both sides (unit-tested)
  SeederAnimator.cs        # client: absolute-frame posing (refactored SeederDriver)
  HopperInventory.cs       # InventoryGeneric, seed-only slots, single seed type
  SeedPlanter.cs           # server: row projection, dedupe, plant, consume (planting rule unit-tested)
  SeederDimensions.cs      # generated
  ItemSeeder.cs            # place / pick up (carries hopper contents)
Flywheel/Gui/
  GuiDialogHopper.cs
```

The plow handoff's `EntityTowable`, `HitchSystem` and `TowConstraint` are reused unchanged. Add a small interface that both implements satisfy, so the engine and hotkeys don't special-case plows:

```csharp
interface IImplement {
    string Label { get; }                 // "S-3"
    string StateText { get; }             // "Sowing · wheat · 212 seeds"
    void RequestLowerToggle(IPlayer by);  // J
    void RequestTransportToggle(IPlayer by); // K
    float Load { get; }                   // 0..1 → engine flywheelSteamLoad / water use
    float SpeedMult { get; }              // ≤ 1 → engine top speed
}
```

## 3. State and animations

**`SeederState`** is pure and ticked on both sides. Port it from `SeederDriver.Tick`, keeping its frame-unit state and order of operations:

| Field | Range | Time | Meaning |
|---|---|---|---|
| `Lid` | 0–30 | 1 s | hopper lids |
| `Lift` | 0–45 | 1.5 s | openers down at 45 |
| `Fold` | 0–130 | 4.3 s | S-5 only |

All three advance at 30 frames per second.
- Interlock order, as in the kit: a lift that isn't wanted goes up first, then lids close, then the wings unfold or fold, then the lids open, then the lift lowers.
- `Target` is one of `Park`, `Sow` or `Transport`, owned by the server and synced.
- **Refill is not a player target.** The server derives an effective `Refill` (lids open) only while `Target == Park`, the drill is stopped, and at least one player has the hopper inventory open. Sync it as a bool `fw-hopperOpen`. Opening the GUI while the drill is sowing or in transport does **not** change the pose.
- Sync `Target`, `Lid`, `Lift` and `Fold` at about 4 Hz. Clients tick locally and snap if they drift by more than 15% of the range.

**`SeederAnimator`** is client-only, refactored from `SeederDriver`:
- Use the same absolute-frame `Pose()` pattern as the plows: start each clip once with `AnimationSpeed = 0`, then set `CurrentFrame` every tick.

| Clip | Frame |
|---|---|
| `open` | `Lid` |
| `lower` | `Lift` |
| `fold` | `Fold` (S-5) |
| `fill` | `45 × fillFraction` (fraction synced from the server, see §4) |
| `travel` | wraps at 60, advanced by `60·d / (2π·Radius)` for signed travel `d` along −X |
| `sow` | wraps at **120**, advanced by the same amount, but only while `IsSowing`. Otherwise it holds |
| `steer` | 30 always |
| `grade` | from terrain, as with the plows |

- Don't use `close`, `raise`, `unfold` or `showcase`.
- Register the clips from the kit's `integration/<size>.entity-fragment.json`.

## 4. Hopper inventory

| Drill | Hopper slots | Boxes |
|---|---|---|
| S-1 | 2 | main |
| S-3 | 4 | main |
| S-5 | 6 | main 2 + near 2 + far 2 (one shared inventory) |

Put the slot counts in JSON as `hopperSlots`.

- **Seed only.** A slot accepts a collectible only if it's a plantable crop seed. Decompile VSSurvivalMod with `ilspycmd` and use the same test the game uses: the `ItemPlantableSeed` class, and the crop block lookup in its `OnHeldInteractStart`. If no crop block resolves for an item, reject it.
- **One seed type at a time.** Once any slot holds seed X, other slots only accept X. The type clears when the hopper empties. This keeps every row on the same crop.
- **Serialization:** follow `FireboxInventory` / `fw-firebox`. Use a watched tree `fw-hopper`, publish on slot change, and mirror the engine's `HasOpened` packet routing.
- **Synced display values:**
  - `fw-seedCode`
  - `fw-seedCount` (total)
  - `fw-fill` = count / (slots × the seed's MaxStackSize), clamped 0..1. This drives the `fill` clip; 0 still shows the kit's residual layer.

## 5. Interaction and GUI

Mirror the engine's `OnInteract` structure.

| Input | Result |
|---|---|
| Sneak + right-click | Open the hopper GUI (on foot) |
| Right-click holding seeds | Pour the held stack into the hopper. It merges into slots, and the remainder stays in the hand. A wrong type gets a message: "Hopper holds Flax: empty it first" |
| Sneak + right-click near the eye | Hitch toggle (from the plow handoff). Resolve the overlap: **within 1 block of the eye, hitch wins**, and anywhere else opens the GUI. |
| Sneak + left-click | Pick up. Only when unhitched, `Park`, unfolded and stopped. Hopper contents ride along in the item's attributes, as the engine does with fuel and water |
| `flywheel.implement.gui` (default `L`, check against vanilla binds) | While mounted on an engine that's towing a drill, open that drill's hopper GUI. The boiler stays on `B` |

**`GuiDialogHopper`** follows `GuiDialogBoiler`'s layout code:
- Title: "Seed hopper · S-3".
- Slot grid with `hopperSlots` slots, laid out 2 per box column on the S-5, labeled Near / Main / Far.
- Fill gauge, the seed name, and the count.
- An estimated row length remaining: `count ÷ rows` blocks.
- A state line: Parked / Refilling / Sowing / Raised for road / Folded.
- Two buttons, **Lower/Raise** and **Fold** (the latter only on the S-5). They send the same server requests as `J` and `K`, so players on foot can operate a drill too. The server checks the same rules as the hotkeys. Folding requires the drill to be stopped, and lowering requires it to be unfolded. A refusal comes back as a message.
- Close the GUI when the player is more than 6 blocks away, or the drill is picked up or despawns. Close the inventory for every opener on despawn, the same as the engine does.

**Hotkeys** (from the plow handoff, now going through `IImplement`):
- `J` toggles Park ↔ Sow.
- `K` toggles Transport ↔ Park. On the S-1 and S-3, Transport is the same as Park.
- `H` hitches and unhitches.
- If the hopper is empty when the player presses `J`, the drill still lowers, but shows "Hopper empty" and nothing is sown.

## 6. Sowing (server)

`IsSowing` is computed on the server from `SeederState`. It's true when all of these hold:
- `Target == Sow`, `Lift == 45`, `Lid == 0` and `Fold == 0`;
- the pin's forward speed is above 0.05;
- the hopper has seeds;
- the drill is hitched.

`SeedPlanter`, each server tick while sowing:
1. **Rows:** for each row in `SeederDimensions.Rows[size]`, take the contact point (raised Y − `LiftTravel` = ground level) and transform it by the drill pose.
2. **Target cell:** the farmland is the block containing `contact − 0.05 Y`. The crop goes in the block directly above it.
3. **Dedupe:** keep the last planted cell per row, and also a short ring of the last 8 cells per row so slow turns don't double-plant.
4. **Plant:** decompile `ItemPlantableSeed.OnHeldInteractStart` and mirror it exactly, rather than guessing. That covers:
   - the `BlockEntityFarmland` check and its own plant call (it rejects farmland that already has a crop);
   - the crop block lookup;
   - claim access for the driving player (`BuildOrBreak`). With no driver online, nothing is planted;
   - the planting sound, played once per tick at most, not once per row.
5. **Consume:** take one seed per planted cell, from the slot with the fewest seeds first, and publish. Cells that fail the farmland or claim check cost nothing.
6. **Running out:** when the last seed is used, keep `Target` at `Sow` (the drill stays down) and show the driver "Hopper empty" once.

**Load on the engine**, through `IImplement`:
- While sowing: `Load = 0.3` and `SpeedMult = 0.9`. Seed drills pull lightly.
- Otherwise: `Load = 0` and `SpeedMult = 1`.
- Put both values in JSON.

**Particles (client, optional):** a few seed-colored particles at the moving `outletN` attachment points while the local `IsSowing` is true. They're visual only.

## 7. Items, placement, collision

- `ItemSeeder-{size}`: place and pick up like the plows. Placement requires the open-width footprint (from `boundsRaised`) to be clear:

  | Drill | L × W × H |
  |---|---|
  | S-1 | 2.52 × 1.43 × 1.76 |
  | S-3 | 3.02 × 2.97 × 1.88 |
  | S-5 | 3.58 × 4.97 × 1.95 |

  The peak height while the lids are open is about 2.35–2.48. Leave head clearance for that.
- On the S-5, collision switches between the open-width box and a 3.0-wide transport box when `Fold` crosses 65.
- Lang names come from the kit: "Flywheel S-1 Single Row Seed Drill", "S-3 Three Row Seed Drill", "S-5 Folding Seed Drill". Use them for the item and entity names.
- Use a placeholder grid recipe (iron + boards + a chest-like hopper part). Use a shape icon until Cody supplies icons.

## 8. Tests

**Unit tests:**
- `SeederState`: every interlock path, including Sow→Transport on the S-5 (raise, then fold) and Transport→Sow (unfold, then lower). Reversal mid-stroke. Refill only being derived when parked and stopped.
- `HopperInventory`: single seed type, rejecting non-seeds, the fill fraction.
- `SeedPlanter` (planting rule extracted pure): row transform at 0°, 90° and 180° yaw. Dedupe while driving straight and in a slow turn. One seed per planted cell. No consumption on failed cells.
- `IImplement` load and speed applied to the engine.

**Server self-test extension:** after the plow strip from HANDOFF-PLOWS §8:
1. Swap to a medium drill.
2. Fill it with 64 of a known seed.
3. Lower the drill and drive 20 simulated seconds along the plowed strip.
4. Assert that there are 3 rows of stage-1 crops on that strip, that the seed count dropped by exactly the number of crops planted, and that nothing was planted outside the farmland.

## 9. Smoke test additions (docs/SMOKE_TEST.md)

- [ ] Each drill places, hitches to its matching engine (`H`), and trails straight with the wheels rolling at ground speed.
- [ ] Sneak + right-click on foot opens the hopper. The lids open while the drill is parked, and close when the GUI closes or the engine moves.
- [ ] Holding seeds and right-clicking pours them in. A second seed type is refused with a message. Non-seeds can't be put in any slot.
- [ ] The grain level in the boxes rises and falls with the count, and a thin layer stays visible when empty.
- [ ] `L` from the engine seat opens the hopper GUI of the drill being towed.
- [ ] `J` lowers the drill: the lids close first if open, then the openers lower over 1.5 s. Driving forward over farmland plants one crop per row cell, and the feed shaft and press wheels turn only while sowing.
- [ ] Reversing or stopping plants nothing. Grass, sand and claimed farmland are untouched, and no seed is used for them.
- [ ] The hopper runs out: the drill stays down, shows "Hopper empty", and stops planting.
- [ ] S-5, `K` from sowing: it raises, then the slides extend and the boxes pivot in, finishing at 3.0 wide. `K` again unfolds it, and `J` lowers it only after it's unfolded. The GUI buttons do the same things.
- [ ] Plowing followed by drilling: the drill plants into all of the P-3's 3-wide strip.
- [ ] Save and reload while hitched, with a partly full hopper: the pair re-links, and the contents and fill level are intact.
- [ ] Dedicated server with two clients: a spectator sees the lids, lift, fold and grain level correctly. A late joiner sees a folded S-5 already folded.

## 10. Open decisions (ask Cody; don't guess)

1. **One seed type for the whole drill** (the default), or a separate crop per box on the S-5, with main feeding the centre rows and near/far feeding the wing rows.
2. **Hopper size:** 2 / 4 / 6 slots is a starting guess.
3. **Empty hopper:** stay lowered and show a message (the default), or raise automatically.
4. **Hitch vs GUI on sneak + right-click:** split by distance from the eye (the default here), or move hitching on foot to a different input.
