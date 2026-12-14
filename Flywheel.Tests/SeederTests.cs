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
using Xunit;

namespace Flywheel.Tests;

public class SeederStateTests
{
    private static void Run(SeederState s, double seconds, bool refill = false)
    {
        int steps = (int)Math.Round(seconds / 0.05);
        for (int i = 0; i < steps; i++) s.Tick(0.05, refill);
    }

    [Fact]
    public void Lower_takes_one_and_a_half_seconds_and_leaves_the_lids_shut()
    {
        var s = new SeederState(false) { Target = SeederTarget.Sow };
        Run(s, 0.75);
        Assert.Equal(22.5, s.Lift, 6);
        Run(s, 0.75);
        Assert.Equal(SeederState.LiftDown, s.Lift);
        Assert.Equal(0, s.Lid);
        Assert.True(s.AtSowPose);
    }

    [Fact]
    public void Refill_opens_the_lids_only_while_parked()
    {
        var s = new SeederState(false);
        Run(s, 1.0, refill: true);
        Assert.Equal(SeederState.LidOpen, s.Lid);
        Run(s, 1.0, refill: false);
        Assert.Equal(0, s.Lid);

        s.Target = SeederTarget.Sow;
        Run(s, 2.0, refill: true); // the refill flag can't open the lids while sowing
        Assert.Equal(0, s.Lid);
        Assert.Equal(SeederState.LiftDown, s.Lift);
    }

    [Fact]
    public void Sow_from_open_lids_closes_them_before_lowering()
    {
        var s = new SeederState(false) { Lid = SeederState.LidOpen, Target = SeederTarget.Sow };
        Run(s, 0.5);
        Assert.Equal(15, s.Lid, 6);
        Assert.Equal(0, s.Lift);
        Run(s, 0.5);
        Assert.Equal(0, s.Lid);
        Run(s, 1.5);
        Assert.Equal(SeederState.LiftDown, s.Lift);
    }

    [Fact]
    public void RefillWanted_only_parked_stopped_and_open()
    {
        Assert.True(SeederState.RefillWanted(SeederTarget.Park, stopped: true, hopperOpenByAnyone: true));
        Assert.False(SeederState.RefillWanted(SeederTarget.Park, stopped: false, hopperOpenByAnyone: true));
        Assert.False(SeederState.RefillWanted(SeederTarget.Park, stopped: true, hopperOpenByAnyone: false));
        Assert.False(SeederState.RefillWanted(SeederTarget.Sow, stopped: true, hopperOpenByAnyone: true));
        Assert.False(SeederState.RefillWanted(SeederTarget.Transport, stopped: true, hopperOpenByAnyone: true));
    }

    [Fact]
    public void Large_sow_to_transport_raises_then_folds()
    {
        var s = new SeederState(true) { Target = SeederTarget.Sow };
        Run(s, 1.5);
        s.Target = s.NextForTransport();
        Assert.Equal(SeederTarget.Transport, s.Target);
        Run(s, 1.0);
        Assert.Equal(15, s.Lift, 6);   // still raising
        Assert.Equal(0, s.Fold);       // no folding yet
        Run(s, 0.5);
        Assert.Equal(0, s.Lift);
        Run(s, 130 / 30.0 + 0.05);
        Assert.True(s.IsFolded);
    }

    [Fact]
    public void Large_transport_to_sow_unfolds_then_lowers()
    {
        var s = new SeederState(true) { Target = SeederTarget.Transport, Fold = SeederState.FoldFolded };
        s.Target = s.NextForLower();
        Assert.Equal(SeederTarget.Sow, s.Target);
        Run(s, 2.0);
        Assert.Equal(SeederState.FoldFolded - 60, s.Fold, 6);
        Assert.Equal(0, s.Lift);
        Run(s, 130 / 30.0 - 2.0 + 0.05);
        Assert.Equal(0, s.Fold);
        Run(s, 1.5);
        Assert.True(s.AtSowPose);
    }

    [Fact]
    public void Reversal_mid_stroke_runs_back_from_where_it_was()
    {
        var s = new SeederState(false) { Target = SeederTarget.Sow };
        Run(s, 0.75);
        Assert.Equal(22.5, s.Lift, 6);
        s.Target = s.NextForLower(); // Park
        Run(s, 0.5);
        Assert.Equal(7.5, s.Lift, 6);
        Run(s, 0.25);
        Assert.Equal(0, s.Lift);
    }

    [Fact]
    public void Small_and_medium_transport_is_park()
    {
        var s = new SeederState(false) { Target = SeederTarget.Transport };
        Run(s, 5.0, refill: true);
        Assert.Equal(0, s.Fold);
        Assert.Equal(0, s.Lid); // refill is parked-only
        Assert.True(s.IsParked);
    }

    [Fact]
    public void Sowing_gate_needs_everything()
    {
        var s = new SeederState(true) { Target = SeederTarget.Sow, Lift = SeederState.LiftDown };
        Assert.True(SeederState.SowingGate(s, 1.0, hasSeed: true, hitched: true));
        Assert.False(SeederState.SowingGate(s, 0.0, true, true));     // stopped
        Assert.False(SeederState.SowingGate(s, -1.0, true, true));    // reversing
        Assert.False(SeederState.SowingGate(s, 1.0, false, true));    // empty
        Assert.False(SeederState.SowingGate(s, 1.0, true, false));    // unhitched
        s.Lid = 1;
        Assert.False(SeederState.SowingGate(s, 1.0, true, true));     // lids not shut
        s.Lid = 0; s.Fold = 1;
        Assert.False(SeederState.SowingGate(s, 1.0, true, true));     // not unfolded
        s.Fold = 0; s.Lift = 44;
        Assert.False(SeederState.SowingGate(s, 1.0, true, true));     // not fully down
    }

    [Fact]
    public void Reconcile_snaps_beyond_fifteen_percent()
    {
        var s = new SeederState(true) { Lift = 20 };
        s.Reconcile(0, 26, 0);
        Assert.Equal(20, s.Lift); // 6 frames off: within 15% of 45
        s.Reconcile(0, 28, 0);
        Assert.Equal(28, s.Lift);
        s.Reconcile(0, 28, 130);
        Assert.Equal(130, s.Fold);
    }
}

public class SeedPlanterTests
{
    // S-3 row 1 (art x 0.09375, y 0.25, z −1), the 180° art turn, lowered by 0.25.
    [Theory]
    [InlineData(0.0, 11, 20)]
    [InlineData(90.0, 10, 19)]
    [InlineData(180.0, 9, 20)]
    public void Row_cell_follows_the_drill_pose(double yawDeg, int x, int z)
    {
        Cell c = SeedPlanter.FarmlandCell(10.5, 64.0, 20.5, yawDeg * Math.PI / 180.0, 0.09375, 0.25, -1.0, 180, 0.25);
        Assert.Equal(new Cell(x, 63, z), c);
    }

    [Fact]
    public void Row_cell_is_the_farmland_under_the_drill_on_farmland()
    {
        // A drill standing on farmland (15/16 tall) sits at y 4.9375; the farmland block is y 4.
        Cell c = SeedPlanter.FarmlandCell(0.5, 4.9375, 0.5, 0, 0.09375, 0.25, 0, 180, 0.25);
        Assert.Equal(4, c.Y);
    }

    private static List<Cell> Rows(double x, double z, double yaw) =>
        Enumerable.Range(0, 3).Select(i => SeedPlanter.FarmlandCell(x, 64, z, yaw, 0.09375, 0.25, i - 1, 180, 0.25)).ToList();

    [Fact]
    public void Driving_straight_plants_each_cell_once()
    {
        var planter = new SeedPlanter(3);
        var planted = new List<Cell>();
        int seeds = 1000;
        for (double z = 20.5; z > 10.5; z -= 0.07) // forward at yaw 0 is −Z
        {
            planter.Step(Rows(10.5, z, 0), c => { planted.Add(c); return true; }, () => seeds > 0, () => seeds--);
        }
        Assert.Equal(planted.Count, planted.Distinct().Count());
        Assert.Equal(3 * 11, planted.Count); // rows z 10..20, three columns
        Assert.Equal(1000 - planted.Count, seeds);
    }

    [Fact]
    public void A_slow_turn_or_jitter_doesnt_plant_twice()
    {
        var planter = new SeedPlanter(1);
        var a = new Cell(1, 63, 1);
        var b = new Cell(1, 63, 2);
        int planted = 0;
        foreach (Cell c in new[] { a, b, a, b, a, b, a })
        {
            planted += planter.Step(new[] { c }, _ => true, () => true, () => { });
        }
        Assert.Equal(2, planted);
    }

    [Fact]
    public void A_slow_turn_in_place_plants_each_cell_once()
    {
        var planter = new SeedPlanter(3);
        var planted = new List<Cell>();
        for (double yaw = 0; yaw < 0.6; yaw += 0.01) // pivoting about the origin
        {
            planter.Step(Rows(10.5, 20.5, yaw), c => { planted.Add(c); return true; }, () => true, () => { });
        }
        Assert.Equal(planted.Count, planted.Distinct().Count());
    }

    [Fact]
    public void Failed_cells_cost_nothing()
    {
        var planter = new SeedPlanter(3);
        int seeds = 10;
        // Only the middle row's cell is farmland.
        int planted = planter.Step(Rows(10.5, 20.5, 0), c => c.X == 10, () => seeds > 0, () => seeds--);
        Assert.Equal(1, planted);
        Assert.Equal(9, seeds);
    }

    [Fact]
    public void Running_out_stops_planting()
    {
        var planter = new SeedPlanter(3);
        int seeds = 2;
        int planted = planter.Step(Rows(10.5, 20.5, 0), _ => true, () => seeds > 0, () => seeds--);
        Assert.Equal(2, planted);
        Assert.Equal(0, seeds);
    }

    [Fact]
    public void Seeds_come_from_the_emptiest_slot()
    {
        Assert.Equal(2, SeedPlanter.PickSlot(new[] { 64, 30, 5, 0 }));
        Assert.Equal(0, SeedPlanter.PickSlot(new[] { 1, 1 }));
        Assert.Equal(-1, SeedPlanter.PickSlot(new[] { 0, 0 }));
    }

    [Fact]
    public void One_seed_type_and_seeds_only()
    {
        Assert.True(SeedPlanter.Accepts(true, "game:seeds-flax", null));
        Assert.True(SeedPlanter.Accepts(true, "game:seeds-flax", "game:seeds-flax"));
        Assert.False(SeedPlanter.Accepts(true, "game:seeds-rye", "game:seeds-flax"));
        Assert.False(SeedPlanter.Accepts(false, "game:flint", null));
    }

    [Fact]
    public void Fill_fraction()
    {
        Assert.Equal(0.5, SeedPlanter.FillFraction(128, 4, 64), 9);
        Assert.Equal(1.0, SeedPlanter.FillFraction(999, 2, 64), 9);
        Assert.Equal(0.0, SeedPlanter.FillFraction(0, 6, 64), 9);
    }
}

public class SeederConfigTests
{
    [Fact]
    public void Tow_length_falls_back_to_the_generated_dimensions()
    {
        var cfg = new SeederConfig { Size = "large" }.Sanitize();
        Assert.Equal(2.375f, cfg.TowLength);
        Assert.True(cfg.Foldable);
        Assert.False(new SeederConfig { Size = "medium" }.Sanitize().Foldable);
    }

    [Fact]
    public void Rows_are_a_block_apart_and_centred()
    {
        for (int size = 0; size < 3; size++)
        {
            double[,] rows = SeederDimensions.Rows[size];
            int n = rows.GetLength(0);
            Assert.Equal(new[] { 1, 3, 5 }[size], n);
            for (int i = 0; i < n; i++) Assert.Equal(i - (n - 1) / 2.0, rows[i, 2], 9);
        }
    }
}

public class ImplementLoadTests
{
    private sealed class Drag : ITowConstraint
    {
        public float SpeedMult { get; set; } = 1f;
        public float LimitYawRateDeg(float dt, float speed, float yawRateDeg, out bool jackknifed)
        {
            jackknifed = false;
            return yawRateDeg;
        }
    }

    [Fact]
    public void A_sowing_drill_slows_the_engine_to_its_speed_mult()
    {
        var cfg = new EngineConfig { TopSpeed = 2.5f }.Sanitize();
        var d = new DriveController(cfg) { Tow = new Drag { SpeedMult = 0.9f } };
        Assert.Equal(2.25f, d.TopSpeedAt(1f), 4);
        for (int i = 0; i < 400; i++) d.Step(0.05f, new DriveInput { Forward = true }, 1f);
        Assert.Equal(2.25f, d.Speed, 3);
    }

    [Fact]
    public void Work_load_raises_driving_steam_use()
    {
        var cfg = new EngineConfig().Sanitize();
        var light = new Boiler(cfg, 20f) { WaterL = 50f, TempC = cfg.WorkingTempC };
        var loaded = new Boiler(cfg, 20f) { WaterL = 50f, TempC = cfg.WorkingTempC };
        light.Tick(1f, 20f, 1f, () => null, 1f);
        loaded.Tick(1f, 20f, 1f, () => null, 1f + 0.3f);
        Assert.True(loaded.WaterL < light.WaterL);
    }
}
