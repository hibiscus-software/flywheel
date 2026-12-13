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
| Creative inventory shows three traction engine items | ☐ | ☐ |

## M1. Entity, sizes, place and pick up

| Check | SP | DS |
|---|---|---|
| Each size crafts from iron plates and ingots (small 3+2, medium 4+3, large 6+3) | ☐ | ☐ |
| Right-click a block places the engine with its front (chimney end) facing you | ☐ | ☐ |
| The three sizes are visibly different in scale | ☐ | ☐ |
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
| Rear and front wheels roll **forward** when driving forward (spin sign) | ☐ | ☐ |
| Front axle turns **left** when steering left (steer sign) | ☐ | ☐ |
| Flywheel turns slowly while idling under pressure, faster when driving | ☐ | ☐ |
| Smoke rises from the chimney top while the fire burns, thicker when driving | ☐ | ☐ |
| Steam puffs and chuffs at the cylinder, faster with speed | ☐ | ☐ |
| Fire loop sound plays only while burning, and stops when the engine unloads | ☐ | ☐ |
| B sees A drive smoothly: no rubber-banding, wheels and axle animate | — | ☐ |
| Dismount and remount: no snap-back, driving resumes normally | ☐ | ☐ |
| Large: a second player can ride as passenger and can't drive | ☐ | ☐ |
| Riders stand on the footplate (seat attachment points line up with the model) | ☐ | ☐ |
