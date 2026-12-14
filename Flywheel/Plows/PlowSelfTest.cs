/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using Flywheel.Engine;
using Flywheel.Seeders;
using Flywheel.Towing;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace Flywheel.Plows;

/// <summary>
/// Server self-test for the plow and seed drill (ModConfig <c>debugSelfTest</c>, or <c>/flywheel selftest</c>):
/// on a flat grass-soil pad high in the sky, spawn a medium engine and plow, hitch them, lower
/// the plow, drive straight for 20 seconds, then check that a 3-block-wide strip of farmland lies
/// behind and nothing outside it changed. Then the seed drill: swap the plow for a medium drill,
/// put 64 flax seeds in its hopper, lower it and drive the same 20 seconds along the strip; check
/// that three rows of stage-1 crops stand on it, that exactly one seed went per crop (64 seeds run
/// out partway, so it also checks running dry), and that nothing was planted off the farmland.
/// Cleans up after itself and logs the result.
/// </summary>
public sealed class PlowSelfTest
{
    private const string Size = "medium";
    private const int HalfWidth = 4, Ahead = 60, Behind = 10;
    private const float DriveSeconds = 20f;
    private const string SeedCode = "game:seeds-flax";
    private const int SeedLoad = 64;

    private readonly ICoreServerAPI api;
    private readonly Action<string> report;
    private readonly int x0, y0, z0;
    private long listener;
    private float clock;
    private int stage;
    private EntityTractionEngine engine;
    private EntityPlow plow;
    private EntitySeeder drill;
    private double driveStartZ, driveEndZ;
    private string plowDetail;

    private PlowSelfTest(ICoreServerAPI api, int x, int z, Action<string> report)
    {
        this.api = api;
        this.report = report;
        x0 = x;
        z0 = z;
        y0 = api.WorldManager.MapSizeY - 40;
    }

    /// <summary>Start the test at column (x, z). Results go to <paramref name="report"/> and the log.</summary>
    public static void Run(ICoreServerAPI api, int x, int z, Action<string> report)
    {
        var test = new PlowSelfTest(api, x, z, report);
        test.LoadChunks();
        test.listener = api.Event.RegisterGameTickListener(test.Tick, 50);
    }

    private IEnumerable<(int cx, int cz)> Columns()
    {
        int cs = GlobalConstants.ChunkSize;
        for (int x = x0 - HalfWidth; x <= x0 + HalfWidth; x += 1)
        for (int z = z0 - Ahead; z <= z0 + Behind; z += 1)
            yield return (x / cs, z / cs);
    }

    private void LoadChunks()
    {
        foreach (var (cx, cz) in Columns().Distinct())
        {
            api.WorldManager.LoadChunkColumnPriority(cx, cz, new ChunkLoadOptions { KeepLoaded = true });
        }
    }

    private bool ChunksLoaded()
    {
        int cs = GlobalConstants.ChunkSize;
        return Columns().Distinct().All(c => api.WorldManager.GetChunk(c.cx, y0 / cs, c.cz) != null);
    }

    private void Tick(float dt)
    {
        clock += dt;
        try
        {
            switch (stage)
            {
                case 0: // wait for the chunks
                    if (ChunksLoaded()) { BuildPad(); Spawn(); stage = 1; clock = 0; }
                    else if (clock > 60f) Finish(false, "chunks never loaded");
                    break;
                case 1: // let both initialise, then fire up and hitch
                    if (clock < 1f) break;
                    engine.DebugSetWater(engine.Config.WaterCapacityL);
                    engine.DebugSetTemp(engine.Config.WorkingTempC + 5f);
                    engine.DebugSetFuel(600f);
                    if (!HitchIt()) return;
                    plow.SelfTestTiller = true;
                    plow.SetTarget(PlowTarget.Working);
                    stage = 2; clock = 0;
                    break;
                case 2: // lowering takes 2 s
                    if (clock < plow.Config.LowerSeconds + 0.5f) break;
                    if (!plow.Lift.AtWorkingDepth) { Finish(false, $"plow not at working depth: {plow.DescribeState()}"); return; }
                    driveStartZ = plow.Pos.Z;
                    engine.DebugInput = new DriveInput { Forward = true };
                    stage = 3; clock = 0;
                    break;
                case 3: // drive straight
                    if ((int)(clock - dt) != (int)clock)
                    {
                        FlywheelModSystem.Debug(api, "self-test t={0:0}s engine {1} speed {2:0.00}; {3}",
                            clock, engine.Pos.XYZ, engine.Drive.Speed, plow.DescribeState());
                    }
                    if (clock < DriveSeconds) break;
                    engine.DebugInput = new DriveInput();
                    stage = 4; clock = 0;
                    break;
                case 4: // coast to a stop, then check
                    if (Math.Abs(engine.Drive.Speed) > 0.01f && clock < 15f) break;
                    engine.DebugInput = null;
                    driveEndZ = plow.Pos.Z;
                    if (!Check()) break;
                    // Let it go buried half a block in the ground it just tilled: it must climb out,
                    // not fall through (the 0.3.0 "unhitched plow sinks into the ground" bug).
                    plow.Unhitch();
                    plow.Pos.Y -= 0.5;
                    stage = 9; clock = 0;
                    break;
                case 9:
                    if (clock < 2f) break;
                    if (plow.Pos.Y < y0 + 0.9)
                    {
                        Finish(false, $"{plowDetail}; unhitched plow sank to y {plow.Pos.Y - y0:0.00} above the pad");
                        return;
                    }
                    plowDetail += $"; unhitched plow rests at y {plow.Pos.Y - y0:0.00}";
                    SwapToDrill(); stage = 5; clock = 0;
                    break;
                case 5: // let the drill initialise, then hitch and lower
                    if (clock < 1f) break;
                    if (!HitchIt(drill)) return;
                    drill.SelfTestSower = true;
                    drill.SetTarget(SeederTarget.Sow);
                    stage = 6; clock = 0;
                    break;
                case 6: // the openers take 1.5 s
                    if (clock < 2f) break;
                    if (!drill.Mechanism.AtSowPose) { Finish(false, $"drill not down: {drill.DescribeState()}"); return; }
                    engine.DebugInput = new DriveInput { Forward = true };
                    stage = 7; clock = 0;
                    break;
                case 7: // drive along the strip
                    if ((int)(clock - dt) != (int)clock)
                    {
                        FlywheelModSystem.Debug(api, "self-test drill t={0:0}s; {1}", clock, drill.DescribeState());
                    }
                    if (clock < DriveSeconds) break;
                    engine.DebugInput = new DriveInput();
                    stage = 8; clock = 0;
                    break;
                case 8:
                    if (Math.Abs(engine.Drive.Speed) > 0.01f && clock < 15f) break;
                    engine.DebugInput = null;
                    CheckDrill();
                    break;
            }
        }
        catch (Exception e)
        {
            Finish(false, "exception: " + e);
        }
    }

    private Block Soil => api.World.GetBlock(new AssetLocation("game:soil-medium-normal"));

    private void BuildPad()
    {
        IBlockAccessor ba = api.World.BlockAccessor;
        int soil = Soil.BlockId;
        var pos = new BlockPos(0, 0, 0, 0);
        for (int x = x0 - HalfWidth; x <= x0 + HalfWidth; x++)
        for (int z = z0 - Ahead; z <= z0 + Behind; z++)
        {
            pos.Set(x, y0, z);
            ba.SetBlock(soil, pos);
            for (int y = 1; y <= 5; y++) { pos.Set(x, y0 + y, z); ba.SetBlock(0, pos); }
        }
    }

    private void ClearPad()
    {
        IBlockAccessor ba = api.World.BlockAccessor;
        var pos = new BlockPos(0, 0, 0, 0);
        for (int x = x0 - HalfWidth; x <= x0 + HalfWidth; x++)
        for (int z = z0 - Ahead; z <= z0 + Behind; z++)
        for (int y = 0; y <= 5; y++)
        {
            pos.Set(x, y0 + y, z);
            ba.SetBlock(0, pos);
        }
    }

    private void Spawn()
    {
        EntityProperties engineType = api.World.GetEntityType(new AssetLocation(FlywheelModSystem.Domain, "tractionengine-" + Size));
        EntityProperties plowType = api.World.GetEntityType(new AssetLocation(FlywheelModSystem.Domain, "plow-" + Size));
        engine = (EntityTractionEngine)api.World.ClassRegistry.CreateEntity(engineType);
        engine.Pos.SetPos(x0 + 0.5, y0 + 1, z0 + 0.5);
        engine.Pos.Yaw = 0f; // Forward(0) is −Z: drives toward the far end of the pad
        engine.AlwaysActive = true;
        api.World.SpawnEntity(engine);

        plow = (EntityPlow)api.World.ClassRegistry.CreateEntity(plowType);
        plow.Pos.SetPos(x0 + 0.5, y0 + 1, z0 + 4.5); // roughly behind; the hitch snaps it onto the pin
        plow.Pos.Yaw = 0f;
        plow.AlwaysActive = true;
        api.World.SpawnEntity(plow);
    }

    private bool HitchIt() => HitchIt(plow);

    private bool HitchIt(EntityTowable plow)
    {
        // Put the eye on the pin first, then run the same rules a player's hitch runs.
        var (lx, ly, lz) = engine.DrawpinLocal;
        var link = new TowLink { PinX = lx, PinY = ly, PinZ = lz, EyeX = plow.Link.EyeX, EyeY = plow.Link.EyeY, EyeZ = plow.Link.EyeZ };
        var pin = link.PinWorld(engine.Pos.X, engine.Pos.Y, engine.Pos.Z, engine.Pos.Yaw);
        var origin = link.TowedOrigin(pin.X, pin.Y, pin.Z, engine.Pos.Yaw);
        plow.Pos.SetPos(origin.X, origin.Y, origin.Z);
        plow.Pos.Yaw = engine.Pos.Yaw;

        var candidate = new HitchCandidate
        {
            PinToEye = Math.Sqrt(Math.Pow(engine.DrawpinWorld().X - plow.EyeWorld().X, 2) + Math.Pow(engine.DrawpinWorld().Z - plow.EyeWorld().Z, 2)),
            HeightGap = Math.Abs(engine.DrawpinWorld().Y - plow.EyeWorld().Y),
            YawDelta = engine.Pos.Yaw - plow.Pos.Yaw,
            EngineSpeed = engine.Drive.Speed,
            SizesMatch = engine.Size == plow.TowSize,
            EngineLinked = engine.TowingId != 0,
            TowedLinked = plow.IsHitched,
        };
        HitchResult result = HitchRules.Check(candidate, plow.Limits);
        if (result != HitchResult.Ok) { Finish(false, "hitch refused: " + result); return false; }
        plow.Hitch(engine);
        return true;
    }

    /// <summary>The plow strip; false (and the test finished) if it failed.</summary>
    private bool Check()
    {
        IBlockAccessor ba = api.World.BlockAccessor;
        var farmland = new List<(int x, int z)>();
        int stray = 0, changed = 0;
        var pos = new BlockPos(0, 0, 0, 0);
        for (int x = x0 - HalfWidth; x <= x0 + HalfWidth; x++)
        for (int z = z0 - Ahead; z <= z0 + Behind; z++)
        {
            pos.Set(x, y0, z);
            string path = ba.GetBlock(pos).Code?.Path ?? "air";
            if (path.StartsWith("farmland"))
            {
                farmland.Add((x, z));
                if (Math.Abs(x - x0) > 1) stray++;
            }
            else if (path != Soil.Code.Path) changed++;
        }

        string detail;
        bool pass;
        if (farmland.Count == 0)
        {
            pass = false;
            detail = "no farmland at all";
        }
        else
        {
            int zMin = farmland.Min(f => f.z), zMax = farmland.Max(f => f.z);
            int rows = 0, gaps = 0;
            for (int z = zMin + 1; z <= zMax - 1; z++)
            {
                rows++;
                for (int x = x0 - 1; x <= x0 + 1; x++) if (!farmland.Contains((x, z))) gaps++;
            }
            pass = stray == 0 && changed == 0 && gaps == 0 && rows >= 10;
            detail = $"{rows} full rows checked (z {zMin}..{zMax}), {gaps} gaps, {stray} stray farmland, {changed} other changes";
        }
        plowDetail = $"plow: {detail}; moved {driveStartZ - driveEndZ:0.0} blocks, tilled {plow.TilledCount}";
        if (!pass) Finish(false, $"{plowDetail}; {engine.DescribeState()}");
        return pass;
    }

    /// <summary>Unhitch and remove the plow, put the engine back at the start, spawn a medium drill
    /// behind it with <see cref="SeedLoad"/> flax seeds in the hopper.</summary>
    private void SwapToDrill()
    {
        if (plow.IsHitched) plow.Unhitch();
        plow.Die(EnumDespawnReason.Removed);
        plow = null;
        engine.TeleportToDouble(x0 + 0.5, y0 + 1, z0 + 0.5);
        engine.Pos.Yaw = 0f;

        EntityProperties type = api.World.GetEntityType(new AssetLocation(FlywheelModSystem.Domain, "seeder-" + Size));
        drill = (EntitySeeder)api.World.ClassRegistry.CreateEntity(type);
        drill.Pos.SetPos(x0 + 0.5, y0 + 1, z0 + 4.5);
        drill.Pos.Yaw = 0f;
        drill.AlwaysActive = true;
        Item seeds = api.World.GetItem(new AssetLocation(SeedCode));
        if (seeds == null) throw new InvalidOperationException("no item " + SeedCode);
        var hopper = new HopperInventory(4, 0, api);
        hopper[0].Itemstack = new ItemStack(seeds, SeedLoad);
        var tree = new Vintagestory.API.Datastructures.TreeAttribute();
        hopper.ToTreeAttributes(tree);
        drill.WatchedAttributes[EntitySeeder.AttrHopper] = tree;
        api.World.SpawnEntity(drill);
    }

    /// <summary>Rows of stage-1 flax on the strip, one seed per crop, nothing off the farmland.</summary>
    private void CheckDrill()
    {
        IBlockAccessor ba = api.World.BlockAccessor;
        var crops = new HashSet<(int x, int z)>();
        int offFarmland = 0, wrongStage = 0;
        var pos = new BlockPos(0, 0, 0, 0);
        for (int x = x0 - HalfWidth; x <= x0 + HalfWidth; x++)
        for (int z = z0 - Ahead; z <= z0 + Behind; z++)
        {
            pos.Set(x, y0 + 1, z);
            Block block = ba.GetBlock(pos);
            if (block.CropProps == null) continue;
            crops.Add((x, z));
            if (block.Code.Path != "crop-flax-1") wrongStage++;
            pos.Set(x, y0, z);
            if (!(ba.GetBlock(pos).Code?.Path ?? "").StartsWith("farmland")) offFarmland++;
        }

        int left = drill.Inv.SeedCount;
        int used = SeedLoad - left;
        int fullRows = 0, stray = crops.Count(c => Math.Abs(c.x - x0) > 1);
        if (crops.Count > 0)
        {
            int zMin = crops.Min(c => c.z), zMax = crops.Max(c => c.z);
            for (int z = zMin; z <= zMax; z++)
            {
                if (crops.Contains((x0 - 1, z)) && crops.Contains((x0, z)) && crops.Contains((x0 + 1, z))) fullRows++;
            }
        }
        bool pass = crops.Count > 0 && used == crops.Count && used == drill.PlantedCount
            && offFarmland == 0 && wrongStage == 0 && stray == 0 && fullRows >= 10;
        string detail = $"drill: {crops.Count} crops in {fullRows} full rows, {used} seeds used ({left} left), " +
            $"planted count {drill.PlantedCount}, {offFarmland} off farmland, {stray} outside the strip, {wrongStage} not stage 1";
        Finish(pass, $"{plowDetail}; {detail}; {engine.DescribeState()}");
    }

    private void Finish(bool pass, string detail)
    {
        api.Event.UnregisterGameTickListener(listener);
        string line = $"[Flywheel] Plow and drill self-test {(pass ? "PASS" : "FAIL")}: {detail}";
        if (pass) api.Logger.Notification(line); else api.Logger.Error(line);
        report?.Invoke(line);
        try
        {
            if (plow != null && plow.IsHitched) plow.Unhitch();
            plow?.Die(EnumDespawnReason.Removed);
            if (drill != null && drill.IsHitched) drill.Unhitch();
            drill?.Die(EnumDespawnReason.Removed);
            engine?.Die(EnumDespawnReason.Removed);
            ClearPad();
        }
        catch (Exception e)
        {
            api.Logger.Error("[Flywheel] Self-test cleanup failed: {0}", e.Message);
        }
    }
}
