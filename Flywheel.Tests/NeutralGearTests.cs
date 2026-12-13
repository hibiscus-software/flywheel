/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using Flywheel.Engine;
using Xunit;

namespace Flywheel.Tests;

public class NeutralGearTests
{
    private static EngineConfig Cfg() => new EngineConfig
    {
        TopSpeed = 3f, Accel = 0.6f, CoastDecel = 0.35f, MinDrivePressure = 0.25f, IdleRevs = 0.25f,
    }.Sanitize();

    private static readonly DriveInput W = new DriveInput { Forward = true };

    private static void Run(DriveController d, float seconds, DriveInput input, float pressure)
    {
        for (int i = 0; i < seconds * 20; i++) d.Step(0.05f, input, pressure);
    }

    [Fact]
    public void In_gear_W_drives()
    {
        var d = new DriveController(Cfg());
        Run(d, 10f, W, 1f);
        Assert.Equal(3f, d.Speed, 3);
        Assert.Equal(0f, d.NeutralRevs);
    }

    [Fact]
    public void Out_of_gear_W_revs_up_but_does_not_move()
    {
        var d = new DriveController(Cfg());
        Assert.True(d.SetGear(false));
        Run(d, 10f, W, 1f);
        Assert.Equal(0f, d.Speed);
        Assert.Equal(1f, d.Revs, 3);
        Assert.Equal(1f, d.NeutralRevs, 3);
        Assert.Equal(1f, d.Throttle, 3);
    }

    [Fact]
    public void Out_of_gear_idles_with_throttle_shut()
    {
        var d = new DriveController(Cfg());
        d.SetGear(false);
        Run(d, 2f, DriveInput.None, 1f);
        Assert.Equal(0.25f, d.NeutralRevs, 3);
        Assert.Equal(0.25f, d.Throttle, 3);   // an idling engine still draws steam
    }

    [Fact]
    public void Out_of_gear_without_pressure_stays_still()
    {
        var d = new DriveController(Cfg());
        d.SetGear(false);
        Run(d, 5f, W, 0.1f);
        Assert.Equal(0f, d.NeutralRevs);
        Assert.Equal(0f, d.Revs);
    }

    [Fact]
    public void Revs_are_capped_by_pressure_and_drop_when_released()
    {
        var d = new DriveController(Cfg());
        d.SetGear(false);
        Run(d, 10f, W, 0.5f);
        Assert.Equal(0.5f, d.Revs, 3);
        Run(d, 10f, DriveInput.None, 0.5f);
        Assert.Equal(0f, d.Revs, 3);
        Assert.Equal(0.25f, d.NeutralRevs, 3);
    }

    [Fact]
    public void Cannot_shift_while_moving()
    {
        var d = new DriveController(Cfg());
        Run(d, 3f, W, 1f);
        Assert.False(d.SetGear(false));
        Assert.True(d.InGear);
        Run(d, 20f, DriveInput.None, 1f);
        Assert.True(d.SetGear(false));
        Assert.False(d.InGear);
    }

    [Fact]
    public void Engaging_gear_drops_the_revs_and_drives_normally()
    {
        var d = new DriveController(Cfg());
        d.SetGear(false);
        Run(d, 10f, W, 1f);
        Assert.True(d.SetGear(true));
        Assert.Equal(0f, d.Revs);
        Run(d, 1f, W, 1f);
        Assert.True(d.Speed > 0.5f);
    }
}
