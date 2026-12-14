# Smoke test

Run every section in **singleplayer** and on a **dedicated server with two clients** (A drives,
B watches). Tick each box in both columns.

Before each run: if the build added or renamed an entity or item class, install the DLL and the
assets together **with the game fully closed**. Hot-syncing assets that point at an unregistered
class crashes the client.

Useful: `/flywheel info`, `/flywheel boiler water 40`, `/flywheel boiler temp 200`,
`/flywheel boiler fuel 120`, `/flywheel spawn medium`, and `DebugLogging` in
`ModConfig/flywheel.json`.

## 0. Load

| Check | SP | DS |
|---|---|---|
| Log has `[Flywheel] 5 fuels whitelisted: ...` and no Flywheel warnings | ☐ | ☐ |
| Creative inventory shows three traction engine items, each a recognisable small model (GUI, hand and ground transforms are first guesses) | ☐ | ☐ |

## M1. Entity, sizes, place and pick up

| Check | SP | DS |
|---|---|---|
| Each size crafts from iron plates and ingots (small 3+2, medium 4+3, large 6+3) | ☐ | ☐ |
| Right-click a block places the engine with its front (chimney end) pointing the way you look | ☐ | ☐ |
| The three sizes are visibly different models | ☐ | ☐ |
| Placing next to a wall or a tree is refused with a "not enough room" message; on open ground it works | ☐ | ☐ |
| Sneak + left-click an empty engine gives the item back | ☐ | ☐ |
| Sneak + left-click does nothing while someone rides it | ☐ | ☐ |
| Pick up with water and fuel loaded; the item tooltip shows the water; place it again; water and fuel are back | ☐ | ☐ |
| A burning fire is out after pickup and place; the burning item is gone, the rest remain | ☐ | ☐ |
| Two players sneak + left-click at once: only one item appears | ☐ | ☐ |
| Load fuel and water, save and quit, reload: the values match `/flywheel info` from before | ☐ | ☐ |
| Same after a full server restart | — | ☐ |
| Ride the engine, save and quit, reload: still seated (or cleanly dismounted, no crash) | ☐ | ☐ |

## M2. Boiler

| Check | SP | DS |
|---|---|---|
| Right-click with a bucket of water fills the boiler; the bucket empties by what fit | ☐ | ☐ |
| A bucket or jug of water in the GUI's water slot fills the boiler and stays in the slot, emptied | ☐ | ☐ |
| Salt water in the water slot stays in the slot, untouched; fuel and other items don't go in | ☐ | ☐ |
| Shift-click a water bucket from the hotbar with the GUI open: it lands in the water slot | ☐ | ☐ |
| A bucket of salt water or another liquid is refused with a message | ☐ | ☐ |
| A full boiler says it's full | ☐ | ☐ |
| Charcoal or coal in the firebox lights by itself once there's water | ☐ | ☐ |
| Logs, sticks and firewood can't go into the firebox | ☐ | ☐ |
| Temperature climbs (small fastest, large slowest), pressure rises past 100 °C | ☐ | ☐ |
| Water level slowly drops while under pressure, faster while driving | ☐ | ☐ |
| When fuel runs out the temperature falls back toward ambient | ☐ | ☐ |
| Refilling a hot boiler drops the temperature in proportion (never to zero) | ☐ | ☐ |
| `/flywheel boiler water 0.2` with the fire lit: it boils dry, the fire goes out, the rider gets a warning | ☐ | ☐ |
| `/flywheel info` values change over time and look plausible | ☐ | ☐ |

## M3. Boiler GUI

| Check | SP | DS |
|---|---|---|
| Sneak + right-click opens the GUI; plain right-click mounts | ☐ | ☐ |
| Slot count matches the size (1 / 2 / 3) | ☐ | ☐ |
| Fuel goes in and comes out by click, shift-click and drag; other items are refused | ☐ | ☐ |
| Gauges (water, temperature, pressure, fuel and time left) update while open | ☐ | ☐ |
| `B` while riding opens it; `B` on foot does nothing | ☐ | ☐ |
| Walking out of range closes it | ☐ | ☐ |
| A and B open the same engine and move fuel around: both see the same contents, nothing duplicates or vanishes | — | ☐ |
| A picks up the engine while B has the GUI open: B's GUI closes, no items duplicate | — | ☐ |

## M4. Driving

| Check | SP | DS |
|---|---|---|
| Cold engine: W does nothing | ☐ | ☐ |
| Above 25% pressure: W slowly accelerates; top speed grows with pressure | ☐ | ☐ |
| S slows, then reverses at about half speed | ☐ | ☐ |
| Letting go coasts to a stop over a few seconds | ☐ | ☐ |
| A/D at a standstill swings the front axle but doesn't turn the engine | ☐ | ☐ |
| Turning while moving; reversing with left lock swings the nose right | ☐ | ☐ |
| Climbs a one-block step; doesn't climb a two-block wall | ☐ | ☐ |
| Running out of water while driving: the engine coasts to a stop | ☐ | ☐ |
| Small, medium and large feel clearly different (speed, acceleration, turning) | ☐ | ☐ |
| Chuffs come from the chimney on the exhaust beats and speed up with speed; a knock ticks between them | ☐ | ☐ |
| Chuffs bark when pulling hard (uphill, plowing) and soften when coasting | ☐ | ☐ |
| Running gear and wheel rumble rise and fall with revs and speed; drain cocks hiss on start and stop | ☐ | ☐ |
| A boiler in steam simmers; the safety valves roar while blowing off and stop when they reseat | ☐ | ☐ |
| Small engine sounds lighter, large deeper | ☐ | ☐ |
| Fire loop sound plays only while burning, and stops when the engine unloads | ☐ | ☐ |
| B sees A drive smoothly: no rubber-banding, wheels, crank and steering animate | — | ☐ |
| Dismount and remount: no snap-back, driving resumes normally | ☐ | ☐ |

## Out of gear

| Check | SP | DS |
|---|---|---|
| N while moving: "Stop the engine before changing gear", nothing changes | ☐ | ☐ |
| N while stopped: clunk, "Out of gear" chat note; hover info says "Out of gear (idling)" | ☐ | ☐ |
| Out of gear with steam: crank, rods, governor and flywheel tick over slowly, wheels still, exhaust chuffs | ☐ | ☐ |
| Out of gear, hold W (or S): the crank speeds up to full rate over a few seconds, the engine doesn't move; release and it drops back to idle | ☐ | ☐ |
| Out of gear, cold or below 25% pressure: nothing turns | ☐ | ☐ |
| Get off while idling: it keeps ticking over and using water | ☐ | ☐ |
| N again: "In gear", the crank stops, W drives normally | ☐ | ☐ |
| Gear survives save and reload | ☐ | ☐ |
| B sees A's engine idle and rev out of gear | — | ☐ |
| N does nothing for a passenger, or when not on an engine | ☐ | ☐ |

## V2 art

| Check | SP | DS |
|---|---|---|
| All three sizes render with textures, and the chimney end is the steering end | ☐ | ☐ |
| Driving forward moves the engine toward the chimney end | ☐ | ☐ |
| Driving forward rolls the wheels forward, reverse rolls them backward, and the rims don't visibly skid | ☐ | ☐ |
| Steering left turns `Steer` left, and the front wheels go with it | ☐ | ☐ |
| Parked, the wheels keep their angle (no snap back to a rest pose) | ☐ | ☐ |
| The crank, rods, crosshead and governor run only while moving, and reverse with direction; rods stay on their pins | ☐ | ☐ |
| Starting and stopping each give a short burst from both cylinder drains | ☐ | ☐ |
| Four exhaust beats per steam cycle, following speed | ☐ | ☐ |
| Smoke density follows firing. After the fire dies, smoke thins and stops | ☐ | ☐ |
| An idling engine with a full fire reaches relief: both valves vent, water drops, the GUI says "safety valves blowing off", and the valves reseat once the fire is let down | ☐ | ☐ |
| Also note whether relief happens **while driving** (expected with current numbers; see DESIGN.md open decision 5) | ☐ | ☐ |
| Smoke stays on the chimney in all four cardinal headings and in a moving turn | ☐ | ☐ |
| The driver sits on the red seat (not the bunker behind it), body and view facing the chimney, on all three sizes; the large engine has no passenger seat | ☐ | ☐ |
| Another player sees the driver sitting, not standing | — | ☐ |
| On mounting, the camera faces the chimney straight away with no swing or flip, from any approach angle and on the first mount after login | ☐ | ☐ |
| No flickering faces on spokes, hubs, gears or rims, close up and from 20 blocks away | ☐ | ☐ |
| While driving, every wheel, the crank, countershaft, governor and rod spin about their own axles: no wheel bobs or sinks into the ground, nothing floats away (compare the art preview video) | ☐ | ☐ |
| Stopping: the crank, rods and governor stay where they stopped (no snap back to a rest pose), and the drains still burst on stop and on the next start | ☐ | ☐ |
| Pushing against a wall with W held: the road wheels don't spin; wheels never slip visibly against the ground while driving or reversing | ☐ | ☐ |
| Collision matches the visual body (F3 + wireframe entity boxes); players can't walk through the boiler | ☐ | ☐ |
| With WalkableEntities installed: you can't walk through any part of the engine, you can stand on the boiler, and you ride along on it while it drives | ☐ | ☐ |
| Item, entity and handbook names read Small / Medium / Large Traction Engine | ☐ | ☐ |
| The selection outline hugs the body at 0°, 45° and 90° headings; it doesn't select from well off the sides | ☐ | ☐ |
| Right-click help lists "Fill boiler with water" with bucket/jug icons | ☐ | ☐ |
| Beyond 72 blocks no particles spawn. Breaking or picking up the engine stops all particles | ☐ | ☐ |

## M5. Plows, towing and hitching

Useful: `/flywheel info` (shows the towed plow and its articulation), `/flywheel selftest`.

| Check | SP | DS |
|---|---|---|
| Creative shows Small / Medium / Large Plow (P-1 / P-3 / P-5); each crafts from iron plates and planks | ☐ | ☐ |
| Placing a plow puts its hitch eye toward you; a cramped spot is refused with "not enough room" | ☐ | ☐ |
| No flickering faces on the plow wheels, coulters or frame | ☐ | ☐ |
| Back the matching engine up to the eye and press `U`: it hitches ("Hitched P-3", clank), the eye sits on the drawpin, nothing pops | ☐ | ☐ |
| Sneak + right-click the plow on foot does the same hitch / unhitch | ☐ | ☐ |
| A mismatched size is refused ("Size mismatch: P-5 needs a large engine"); so are a moving engine ("Stop the engine first"), a far eye ("Too far from the plow eye: the drawpin is 2.1 blocks away, needs to be within 1.5") and a crooked approach | ☐ | ☐ |
| `U`, `L` and `K` do nothing vanilla (handbook is H, journal is J); rebinding them in the controls menu works | ☐ | ☐ |
| Straight driving: the plow trails straight and its wheels roll at ground speed, no skid | ☐ | ☐ |
| Turning: the plow swings about the drawpin and its tail tracks inside the engine's path | ☐ | ☐ |
| Full lock at speed: the turn widens instead of folding past ~75° (jackknife limit) | ☐ | ☐ |
| Reversing into a jackknife stops the engine with "Jackknifed: drive forward to straighten."; forward straightens it | ☐ | ☐ |
| `L`: the lift lowers in 2 s and raises again; pressing it mid-stroke reverses smoothly | ☐ | ☐ |
| The coulters and shares turn only while cutting | ☐ | ☐ |
| P-5, `K` from Working: it raises fully, then the wings fold (pins withdraw, 95° swing, pins seat) and the chains meet the hooks. `K` again unfolds; `L` only lowers once the wings are out | ☐ | ☐ |
| Plowing grass soil leaves farmland strips 1, 3 and 5 blocks wide; tall grass on top is ploughed under | ☐ | ☐ |
| Stone, sand and gravel are untouched; so is claimed land you can't build on | ☐ | ☐ |
| While cutting the engine slows (×0.75 / 0.65 / 0.55), the exhaust beat labours, and water use rises | ☐ | ☐ |
| Hover info and the boiler GUI's top line read e.g. `P-3 · Working · cutting` | ☐ | ☐ |
| Up and down slopes the plow pitches with the ground (`grade`, within ±6°) | ☐ | ☐ |
| Unhitch on a slope: the plow stays put, doesn't slide or float; `U` again re-hitches | ☐ | ☐ |
| Sneak + left-click picks up an unhitched, raised plow; a hitched, lowered or folded one says why not | ☐ | ☐ |
| Picking up the engine leaves its plow unhitched where it stands | ☐ | ☐ |
| Save and reload while hitched: the pair re-links and drives on. Repeat with the pair across a chunk border | ☐ | ☐ |
| Spectator B sees the plow follow A's engine smoothly, with no yaw jitter in turns | — | ☐ |
| A late joiner sees a folded P-5 already folded and a lowered plow already lowered | — | ☐ |
| `/flywheel selftest` logs `Plow and drill self-test PASS` | ☐ | ☐ |

## M6. Seed drills

| Check | SP | DS |
|---|---|---|
| Creative shows Small / Medium / Large (Folding) Seed Drill; each crafts from iron plates, planks and a chest | ☐ | ☐ |
| Each drill places (eye toward you), hitches to its matching engine (`U`), and trails straight with the wheels rolling at ground speed | ☐ | ☐ |
| No flickering faces on the drills | ☐ | ☐ |
| Sneak + right-click on foot (away from the eye) opens "Seed hopper · S-3"; the lids open while parked and close when the GUI closes or the engine moves | ☐ | ☐ |
| Sneak + right-click at the eye hitches / unhitches instead | ☐ | ☐ |
| Holding seeds and right-clicking pours them in; a second seed type is refused ("Hopper holds Flax: empty it first."); non-seeds can't go in any slot | ☐ | ☐ |
| The grain level in the boxes rises and falls with the count; a thin layer shows when empty | ☐ | ☐ |
| The GUI shows the seed, count, fill bar, "Sows about N blocks of R rows" and the state; the S-5 shows Near / Main / Far boxes | ☐ | ☐ |
| `O` from the engine seat opens the towed drill's hopper | ☐ | ☐ |
| `L` lowers: lids close first if open, then the openers lower over 1.5 s. Driving forward over farmland plants one crop per row cell; the feed shaft and press wheels turn only while sowing | ☐ | ☐ |
| Reversing or stopping plants nothing; grass, sand and claimed farmland are untouched and cost no seed | ☐ | ☐ |
| Running out: the drill stays down, shows "S-3: hopper empty", stops planting | ☐ | ☐ |
| S-5, `K` from sowing: raises, then folds to 3 wide; `K` again unfolds; `L` from folded unfolds then lowers. The GUI buttons do the same; folding while moving is refused | ☐ | ☐ |
| Plowing then drilling: the S-3 plants all of the P-3's 3-wide strip | ☐ | ☐ |
| The engine slows a little (×0.9) and uses a bit more water while sowing; hover info reads e.g. `S-3 · Sowing · Flax seeds · 212 seeds` | ☐ | ☐ |
| Sneak + left-click picks up a parked, unhitched drill with its seed (item tooltip shows it); placing it again restores the hopper | ☐ | ☐ |
| Save and reload while hitched with a part-full hopper: the pair re-links, contents and grain level intact | ☐ | ☐ |
| With WalkableEntities: players can't walk through the drills | ☐ | ☐ |
| Spectator B sees the lids, lift, fold and grain level correctly; a late joiner sees a folded S-5 already folded | — | ☐ |
