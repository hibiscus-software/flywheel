/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using Flywheel.Engine;
using Xunit;

namespace Flywheel.Tests;

public class BoilerTests
{
    private const float Ambient = 15f;

    private static EngineConfig Small() => new EngineConfig
    {
        WaterCapacityL = 40, FireboxSlots = 1, FireboxEfficiency = 1.0f,
        HeatRate = 6, CoolRate = 2, WorkingTempC = 180, MaxTempC = 250,
        IdleUse = 0.01f, DriveUse = 0.05f, ReliefTempC = 195, ReliefWaterUse = 0.02f,
    }.Sanitize();

    private static FuelInfo Charcoal => new FuelInfo { Code = "game:charcoal", BurnDuration = 40, BurnTemperature = 1300, BurnMult = 1f };

    /// <summary>A firebox with <paramref name="count"/> items of charcoal.</summary>
    private static Func<FuelInfo> Firebox(int count)
    {
        int left = count;
        return () => left-- > 0 ? Charcoal : null;
    }

    private static void Run(Boiler b, float seconds, Func<FuelInfo> fuel, float throttle = 0f, float step = 0.05f)
    {
        int steps = (int)Math.Round(seconds / step);
        for (int i = 0; i < steps; i++) b.Tick(step, Ambient, throttle, fuel);
    }

    [Fact]
    public void Heats_toward_fuel_temperature_capped_at_relief()
    {
        var b = new Boiler(Small(), Ambient) { WaterL = 40 };
        b.Tick(1f, Ambient, 0f, Firebox(1));

        Assert.True(b.IsBurning);
        Assert.Equal(250f, b.TargetTempC);          // 1300 °C charcoal, capped by MaxTempC
        Assert.Equal(Ambient + 6f, b.TempC, 3);     // HeatRate 6 °C/s for 1 s

        Run(b, 30f, Firebox(0));
        Assert.Equal(Math.Min(195f, Ambient + 6f * 31f), b.TempC, 1);  // the valves hold it at 195
    }

    [Fact]
    public void Relief_temperature_defaults_to_working_plus_15()
    {
        var cfg = new EngineConfig { WorkingTempC = 190f }.Sanitize();
        Assert.Equal(205f, cfg.ReliefTempC);

        var bad = new EngineConfig { WorkingTempC = 190f, ReliefTempC = 150f }.Sanitize();
        Assert.Equal(205f, bad.ReliefTempC);    // a relief below working pressure is ignored
    }

    [Fact]
    public void Over_fired_idle_engine_lifts_its_valves_and_holds_there()
    {
        var b = new Boiler(Small(), Ambient) { WaterL = 40 };
        Run(b, 60f, Firebox(5));

        Assert.True(b.IsBurning);
        Assert.Equal(195f, b.TempC, 3);
        Assert.True(b.ReliefOpen);
        Assert.Equal(1f, Boiler.ReliefFraction(b.TempC, b.WaterL, 195f), 4);
    }

    [Fact]
    public void Open_valves_blow_off_relief_water_on_top_of_steam_use()
    {
        var atRelief = new Boiler(Small(), Ambient) { WaterL = 40, TempC = 195f };
        var below = new Boiler(Small(), Ambient) { WaterL = 40, TempC = 190f };

        atRelief.Tick(10f, 195f, 0f, null);     // ambient 195 keeps it at the cap with no fire
        below.Tick(10f, 190f, 0f, null);

        Assert.Equal(40f - 10f * (0.01f + 0.02f), atRelief.WaterL, 4);
        Assert.Equal(40f - 10f * 0.01f, below.WaterL, 4);
        Assert.False(below.ReliefOpen);
    }

    [Fact]
    public void Valves_reseat_when_the_fire_is_let_down()
    {
        var b = new Boiler(Small(), Ambient) { WaterL = 40, TempC = 195f };
        Assert.True(b.ReliefOpen);
        b.Tick(1f, Ambient, 0f, Firebox(0));     // no fire: cools at CoolRate 2 °C/s
        Assert.Equal(193f, b.TempC, 3);
        Assert.False(b.ReliefOpen);
    }

    [Fact]
    public void A_dry_boiler_never_reports_open_valves()
    {
        var b = new Boiler(Small(), Ambient) { WaterL = 0f, TempC = 195f };
        Assert.False(b.ReliefOpen);
        Assert.Equal(0f, Boiler.ReliefFraction(195f, 0f, 195f));
    }

    [Theory]
    [InlineData(100f, 0f)]
    [InlineData(50f, 0f)]                       // never negative
    [InlineData(195f, 1f)]                      // valves lift (SteamData.OpenAt)
    [InlineData(186.45f, 0.91f)]                // valves reseat (SteamData.CloseAt)
    public void Relief_fraction_feeds_the_valve_effects(float temp, float expected)
    {
        Assert.Equal(expected, Boiler.ReliefFraction(temp, 40f, 195f), 3);
    }

    [Fact]
    public void Burn_duration_uses_multiplier_and_efficiency()
    {
        var cfg = Small();
        cfg.FireboxEfficiency = 1.2f;
        var b = new Boiler(cfg, Ambient) { WaterL = 40 };
        var fuel = new FuelInfo { Code = "game:coke", BurnDuration = 40, BurnTemperature = 1340, BurnMult = 1.5f };
        bool taken = false;
        b.Tick(0.01f, Ambient, 0f, () => { if (taken) return null; taken = true; return fuel; });

        Assert.Equal(40f * 1.5f * 1.2f, b.FuelTimerTotal, 3);
    }

    [Fact]
    public void Cools_toward_ambient_once_fire_is_out()
    {
        var b = new Boiler(Small(), Ambient) { WaterL = 40, TempC = 150f };
        b.Tick(1f, Ambient, 0f, Firebox(0));

        Assert.False(b.IsBurning);
        Assert.Equal(148f, b.TempC, 3);             // CoolRate 2 °C/s

        Run(b, 200f, Firebox(0));
        Assert.Equal(Ambient, b.TempC, 3);          // never below ambient
    }

    [Fact]
    public void Fire_goes_out_when_last_item_burns_down()
    {
        var b = new Boiler(Small(), Ambient) { WaterL = 40 };
        var events = BoilerEvents.None;
        var fuel = Firebox(1);
        for (int i = 0; i < 1000; i++) events |= b.Tick(0.05f, Ambient, 0f, fuel);

        Assert.True(events.HasFlag(BoilerEvents.FuelLit));
        Assert.True(events.HasFlag(BoilerEvents.FireOut));
        Assert.False(b.IsBurning);
        Assert.Null(b.CurrentFuelCode);
    }

    [Fact]
    public void Next_item_is_pulled_without_a_gap()
    {
        var b = new Boiler(Small(), Ambient) { WaterL = 40 };
        var fuel = Firebox(2);
        Run(b, 41f, fuel, step: 0.5f);

        Assert.True(b.IsBurning);                   // second item took over at 40 s
        Assert.InRange(b.FuelTimer, 38f, 40f);
    }

    [Theory]
    [InlineData(200f, 20f, 15f, 20f, 107.5f)]   // half refill of a hot boiler
    [InlineData(200f, 10f, 15f, 30f, 61.25f)]
    [InlineData(120f, 0f, 15f, 10f, 15f)]       // empty boiler takes the water's temperature
    [InlineData(150f, 39f, 15f, 1f, 146.625f)]  // small top-up barely quenches
    public void Quench_is_volume_weighted(float temp, float water, float ambient, float added, float expected)
    {
        Assert.Equal(expected, Boiler.QuenchedTemp(temp, water, ambient, added), 3);
    }

    [Fact]
    public void Partial_refill_does_not_zero_temperature()
    {
        // The VehiclesLib bug was int/int division; make sure fractions survive.
        var b = new Boiler(Small(), Ambient) { WaterL = 13.3f, TempC = 190f };
        float added = b.AddWater(3.7f, Ambient);

        Assert.Equal(3.7f, added, 4);
        Assert.Equal(17f, b.WaterL, 4);
        Assert.Equal((190f * 13.3f + Ambient * 3.7f) / 17f, b.TempC, 3);
        Assert.True(b.TempC > 100f);
    }

    [Fact]
    public void Refill_stops_at_capacity()
    {
        var b = new Boiler(Small(), Ambient) { WaterL = 35f, TempC = Ambient };
        Assert.Equal(5f, b.AddWater(10f, Ambient), 4);
        Assert.Equal(40f, b.WaterL, 4);
        Assert.Equal(0f, b.AddWater(1f, Ambient));
    }

    [Theory]
    [InlineData(15f, 40f, 0f)]
    [InlineData(100f, 40f, 0f)]
    [InlineData(140f, 40f, 0.5f)]
    [InlineData(180f, 40f, 1f)]
    [InlineData(250f, 40f, 1f)]                 // clamped
    [InlineData(180f, 0f, 0f)]                  // no water, no pressure
    public void Pressure_curve(float temp, float water, float expected)
    {
        Assert.Equal(expected, Boiler.PressureFor(temp, water, 180f), 4);
    }

    [Fact]
    public void Steam_use_scales_with_pressure_and_throttle()
    {
        var idle = new Boiler(Small(), Ambient) { WaterL = 40, TempC = 180f };
        var driving = new Boiler(Small(), Ambient) { WaterL = 40, TempC = 180f };
        var cold = new Boiler(Small(), Ambient) { WaterL = 40, TempC = 90f };

        idle.Tick(10f, 180f, 0f, null);       // ambient 180 keeps temp (and pressure 1) steady
        driving.Tick(10f, 180f, 1f, null);
        cold.Tick(10f, 90f, 1f, null);

        Assert.Equal(40f - 10f * 0.01f, idle.WaterL, 4);
        Assert.Equal(40f - 10f * (0.01f + 0.05f), driving.WaterL, 4);
        Assert.Equal(40f, cold.WaterL, 4);     // below boiling: no steam, no use
    }

    [Fact]
    public void Dry_boiler_puts_the_fire_out()
    {
        var b = new Boiler(Small(), Ambient) { WaterL = 0.02f, TempC = 200f };
        var fuel = Firebox(5);
        b.Tick(0.05f, Ambient, 0f, fuel);       // lights
        Assert.True(b.IsBurning);

        var events = BoilerEvents.None;
        for (int i = 0; i < 200 && !events.HasFlag(BoilerEvents.BoiledDry); i++) events |= b.Tick(0.05f, Ambient, 1f, fuel);

        Assert.True(events.HasFlag(BoilerEvents.BoiledDry));
        Assert.Equal(0f, b.WaterL);
        Assert.False(b.IsBurning);
        Assert.Equal(0f, b.Pressure);

        // It stays out while dry, and the temperature falls.
        float before = b.TempC;
        b.Tick(1f, Ambient, 0f, fuel);
        Assert.False(b.IsBurning);
        Assert.True(b.TempC < before);
    }

    [Fact]
    public void Dry_boiler_does_not_light()
    {
        var b = new Boiler(Small(), Ambient) { WaterL = 0f };
        int pulled = 0;
        b.Tick(1f, Ambient, 0f, () => { pulled++; return Charcoal; });

        Assert.False(b.IsBurning);
        Assert.Equal(0, pulled);                // fuel stays in the firebox
    }
}

public class FuelTableTests
{
    private static FuelTable Table()
    {
        var t = new FuelTable();
        t.Add(new FuelInfo { Code = "game:charcoal", BurnDuration = 40, BurnTemperature = 1300 });
        t.Add(new FuelInfo { Code = "game:ore-anthracite", BurnDuration = 196, BurnTemperature = 1200 });
        return t;
    }

    [Theory]
    [InlineData("game:charcoal", true)]
    [InlineData("charcoal", true)]              // no domain means the base game
    [InlineData("GAME:Charcoal", true)]
    [InlineData("game:ore-anthracite", true)]
    [InlineData("game:firewood", false)]        // combustible, but not whitelisted
    [InlineData("game:log-placed-oak-ud", false)]
    [InlineData("game:stick", false)]
    [InlineData("othermod:charcoal", false)]
    [InlineData(null, false)]
    public void Only_whitelisted_codes_are_fuel(string code, bool expected)
    {
        Assert.Equal(expected, Table().IsFuel(code));
    }

    [Fact]
    public void Get_returns_burn_info()
    {
        Assert.Equal(196f, Table().Get("game:ore-anthracite").BurnDuration);
        Assert.Null(Table().Get("game:firewood"));
    }
}

public class DriveControllerTests
{
    private static EngineConfig Cfg() => new EngineConfig
    {
        TopSpeed = 3f, Accel = 0.6f, CoastDecel = 0.4f, ReverseSpeedMult = 0.5f,
        TurnRate = 45f, MinDrivePressure = 0.25f,
    }.Sanitize();

    private static void Hold(DriveController d, DriveInput input, float pressure, float seconds)
    {
        int steps = (int)Math.Round(seconds / 0.05f);
        for (int i = 0; i < steps; i++) d.Step(0.05f, input, pressure);
    }

    [Fact]
    public void Throttle_ramps_to_pressure_limited_top_speed()
    {
        var d = new DriveController(Cfg());
        Hold(d, new DriveInput { Forward = true }, 1f, 1f);
        Assert.Equal(0.6f, d.Speed, 2);              // slow ramp

        Hold(d, new DriveInput { Forward = true }, 0.5f, 20f);
        Assert.Equal(1.5f, d.Speed, 3);              // topSpeed × pressure
    }

    [Fact]
    public void No_drive_below_minimum_pressure()
    {
        var d = new DriveController(Cfg());
        Hold(d, new DriveInput { Forward = true }, 0.2f, 5f);
        Assert.Equal(0f, d.Speed);
        Hold(d, new DriveInput { Forward = true }, 0f, 5f);
        Assert.Equal(0f, d.Speed);
    }

    [Fact]
    public void Reverse_is_limited()
    {
        var d = new DriveController(Cfg());
        Hold(d, new DriveInput { Backward = true }, 1f, 20f);
        Assert.Equal(-1.5f, d.Speed, 3);
    }

    [Fact]
    public void Coasting_decays_gradually()
    {
        var d = new DriveController(Cfg()) { Speed = 3f };
        d.Step(1f, DriveInput.None, 1f);
        Assert.Equal(2.6f, d.Speed, 3);              // not an instant stop
        Hold(d, DriveInput.None, 1f, 10f);
        Assert.Equal(0f, d.Speed);
    }

    [Fact]
    public void Losing_pressure_coasts_instead_of_braking()
    {
        var d = new DriveController(Cfg()) { Speed = 3f };
        d.Step(1f, new DriveInput { Forward = true }, 0.1f);
        Assert.Equal(2.6f, d.Speed, 3);
    }

    [Fact]
    public void No_turning_in_place()
    {
        var d = new DriveController(Cfg());
        Hold(d, new DriveInput { Left = true }, 1f, 2f);
        Assert.Equal(0f, d.YawRateDeg);
        Assert.Equal(1f, d.Steer, 3);                // the axle still swings
    }

    [Fact]
    public void Yaw_rate_scales_with_speed()
    {
        var d = new DriveController(Cfg()) { Speed = 1.5f, Steer = 1f };
        d.Step(0.0001f, new DriveInput { Forward = true, Left = true }, 0.5f);
        Assert.Equal(45f * 0.5f, d.YawRateDeg, 1);
    }
}
