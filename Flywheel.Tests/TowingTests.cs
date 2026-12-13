/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using System.IO;
using Flywheel.Engine;
using Flywheel.Plows;
using Flywheel.Towing;
using Xunit;

namespace Flywheel.Tests;

public class TowLinkTests
{
    private const double Deg = Math.PI / 180.0;

    /// <summary>The medium pair from the art: engine pin 2.28156 behind (art +X), plow eye 2.0 ahead (art −X).</summary>
    private static TowLink Medium()
    {
        var (px, pz) = TowLink.FromArt(2.28156, 0, 180);
        var (ex, ez) = TowLink.FromArt(-2.0, 0, 180);
        return new TowLink { PinX = px, PinY = 0.5675, PinZ = pz, EyeX = ex, EyeY = 0.5675, EyeZ = ez, L = 1.529 };
    }

    [Fact]
    public void Frames_LocalForwardIsEngineForward()
    {
        var (x, z) = TowLink.Rotate(0, 1, 0);
        Assert.Equal(0, x, 9);
        Assert.Equal(-1, z, 9); // Forward(0) = (−sin 0, −cos 0)
        var (ax, az) = TowLink.FromArt(1.5, 0.3, 180);
        Assert.Equal(-1.5, ax, 9);
        Assert.Equal(-0.3, az, 9);
    }

    [Fact]
    public void PinMath_RoundTripsAndMatchesArtOffset()
    {
        TowLink link = Medium();
        double yaw = 0.7;
        var pin = link.PinWorld(10, 64, -5, yaw);
        var origin = link.TowedOrigin(pin.X, pin.Y, pin.Z, yaw);
        var eye = link.EyeWorld(origin.X, origin.Y, origin.Z, yaw);
        Assert.Equal(pin.X, eye.X, 9);
        Assert.Equal(pin.Y, eye.Y, 9);
        Assert.Equal(pin.Z, eye.Z, 9);
        Assert.Equal(64, origin.Y, 9); // pin and eye at the same height per size

        // Straight: the plow's origin is 4.28156 behind the engine's (the kit's "straight origin offset").
        var (fx, fz) = TowLink.Forward(yaw);
        double behind = -((origin.X - 10) * fx + (origin.Z + 5) * fz);
        Assert.Equal(4.28156, behind, 5);
    }

    [Theory]
    [InlineData(0.0, 1.0, 1.00625)]
    [InlineData(90.0, 1.00625, -1.0)]
    [InlineData(180.0, -1.0, -1.00625)]
    public void SharePoint_TransformsWithPlowYaw(double yawDeg, double wantX, double wantZ)
    {
        // Medium soil1 from PlowDimensions: art (1.00625, −1).
        double[,] soil = PlowDimensions.Soil[1];
        var (lx, lz) = TowLink.FromArt(soil[0, 0], soil[0, 1], 180);
        var (wx, wz) = TowLink.Rotate(yawDeg * Deg, lx, lz);
        Assert.Equal(wantX, wx, 6);
        Assert.Equal(wantZ, wz, 6);
    }

    /// <summary>Drive the engine (origin at the no-slip point, as the entity moves) for a while.</summary>
    private static (double plowYaw, double engineYaw, double ex, double ez) Drive(TowLink link, double plowYaw,
        double engineYaw, double ex, double ez, double speed, double yawRate, double seconds, double dt = 1 / 60.0,
        Action<double, double, double, double, double> each = null)
    {
        for (double t = 0; t < seconds; t += dt)
        {
            var p0 = link.PinWorld(ex, 0, ez, engineYaw);
            engineYaw += yawRate * dt;
            var (fx, fz) = TowLink.Forward(engineYaw);
            ex += fx * speed * dt;
            ez += fz * speed * dt;
            var p1 = link.PinWorld(ex, 0, ez, engineYaw);
            plowYaw = link.Step(engineYaw, plowYaw, p0.X, p0.Z, p1.X, p1.Z);
            each?.Invoke(plowYaw, engineYaw, ex, ez, t);
        }
        return (plowYaw, engineYaw, ex, ez);
    }

    [Fact]
    public void Straight_ConvergesToZeroArticulation()
    {
        TowLink link = Medium();
        var r = Drive(link, 40 * Deg, 0, 0, 0, 2.0, 0, 20);
        Assert.True(Math.Abs(TowLink.Articulation(r.engineYaw, r.plowYaw)) < 0.5 * Deg);
    }

    [Fact]
    public void ConstantTurn_SettlesOnTheSteadyStateCircle()
    {
        TowLink link = Medium();
        const double R = 8.0, v = 1.5;
        var r = Drive(link, 0, 0, 0, 0, v, v / R, 60);
        // Engine origin circles a centre R to its left; find it from the final pose.
        var (dfx, dfz) = (-Math.Cos(r.engineYaw), Math.Sin(r.engineYaw)); // dForward/dyaw: the turn side
        double cx = r.ex + R * dfx, cz = r.ez + R * dfz;
        var pin = link.PinWorld(r.ex, 0, r.ez, r.engineYaw);
        double rp = Math.Sqrt((pin.X - cx) * (pin.X - cx) + (pin.Z - cz) * (pin.Z - cz));
        var (pfx, pfz) = TowLink.Forward(r.plowYaw);
        double ax = pin.X - link.L * pfx, az = pin.Z - link.L * pfz;
        double ra = Math.Sqrt((ax - cx) * (ax - cx) + (az - cz) * (az - cz));
        Assert.Equal(Math.Sqrt(rp * rp - link.L * link.L), ra, 2);

        // And it holds still there: the articulation no longer changes.
        double a0 = TowLink.Articulation(r.engineYaw, r.plowYaw);
        var r2 = Drive(link, r.plowYaw, r.engineYaw, r.ex, r.ez, v, v / R, 2);
        Assert.Equal(a0, TowLink.Articulation(r2.engineYaw, r2.plowYaw), 3);
        Assert.True(Math.Abs(a0) > 5 * Deg); // it really is articulated
    }

    [Fact]
    public void Reverse_TracksThePinWithoutSideSlip()
    {
        TowLink link = Medium();
        link.MaxArticulation = 89 * Deg;
        double plowYaw = 2 * Deg, start = Math.Abs(TowLink.Articulation(0, plowYaw));
        double prevAx = double.NaN, prevAz = 0, prevYaw = plowYaw;
        double maxSlip = 0;
        Drive(link, plowYaw, 0, 0, 0, -1.0, 0, 2, 1 / 60.0, (py, ey, ex, ez, t) =>
        {
            var pin = link.PinWorld(ex, 0, ez, ey);
            var (fx, fz) = TowLink.Forward(py);
            double ax = pin.X - link.L * fx, az = pin.Z - link.L * fz;
            if (!double.IsNaN(prevAx))
            {
                // Axle displacement has no component across the plow's heading.
                var (nx, nz) = (-Math.Cos(prevYaw), Math.Sin(prevYaw));
                maxSlip = Math.Max(maxSlip, Math.Abs((ax - prevAx) * nx + (az - prevAz) * nz));
            }
            prevAx = ax; prevAz = az; prevYaw = py;
            plowYaw = py;
        });
        Assert.True(maxSlip < 1e-3, $"side slip {maxSlip}");
        Assert.True(Math.Abs(TowLink.Articulation(0, plowYaw)) > start, "reversing is unstable: the angle grows");
    }

    [Fact]
    public void TightTurn_IsHeldAtTheJackknifeLimit()
    {
        TowLink link = Medium();
        link.MaxArticulation = 30 * Deg; // a turn this tight would settle well past 30°
        double plowYaw = 0, engineYaw = 0, ex = 0, ez = 0, maxArt = 0;
        const double dt = 1 / 60.0, v = 1.0, wanted = 60 * Deg;
        bool trimmed = false;
        for (int i = 0; i < 1200; i++)
        {
            double rate = link.LimitYawRate(engineYaw, plowYaw, v, wanted, dt, out bool jk);
            Assert.False(jk);
            if (rate < wanted - 1e-9) trimmed = true;
            var p0 = link.PinWorld(ex, 0, ez, engineYaw);
            engineYaw += rate * dt;
            var (fx, fz) = TowLink.Forward(engineYaw);
            ex += fx * v * dt; ez += fz * v * dt;
            var p1 = link.PinWorld(ex, 0, ez, engineYaw);
            plowYaw = link.Step(engineYaw, plowYaw, p0.X, p0.Z, p1.X, p1.Z);
            maxArt = Math.Max(maxArt, Math.Abs(TowLink.Articulation(engineYaw, plowYaw)));
        }
        Assert.True(trimmed, "the engine's yaw rate was cut");
        Assert.True(maxArt <= link.MaxArticulation + 1e-6, $"articulation {maxArt / Deg:0.00}°");
    }

    [Fact]
    public void ReversingIntoTheLimit_StopsTheEngine()
    {
        TowLink link = Medium();
        double engineYaw = 0, plowYaw = link.MaxArticulation; // jackknifed already
        double rate = link.LimitYawRate(engineYaw, plowYaw, -0.5, 0, 1 / 30.0, out bool jk);
        Assert.True(jk);
        Assert.Equal(0, rate);

        // Driving forward straightens it: no stop.
        link.LimitYawRate(engineYaw, plowYaw, 0.5, 0, 1 / 30.0, out bool forward);
        Assert.False(forward);
    }

    private sealed class FakeTow : ITowConstraint
    {
        public bool Jackknife;
        public float SpeedMult { get; set; } = 1f;
        public float LimitYawRateDeg(float dt, float speed, float yawRateDeg, out bool jackknifed)
        {
            jackknifed = Jackknife;
            return Jackknife ? 0f : yawRateDeg;
        }
    }

    [Fact]
    public void DriveController_StopsWhenJackknifedInReverse()
    {
        var drive = new DriveController(new EngineConfig().Sanitize()) { Tow = new FakeTow { Jackknife = true } };
        for (int i = 0; i < 30; i++) drive.Step(1 / 30f, new DriveInput { Backward = true }, 1f);
        Assert.Equal(0f, drive.Speed);
        Assert.True(drive.Jackknifed);
    }

    [Fact]
    public void DriveController_CuttingSlowsTopSpeed()
    {
        var tow = new FakeTow { SpeedMult = 0.65f };
        var drive = new DriveController(new EngineConfig().Sanitize()) { Tow = tow };
        Assert.Equal(drive.Config.TopSpeed * 0.65f, drive.TopSpeedAt(1f), 4);
        tow.SpeedMult = 1f;
        Assert.Equal(drive.Config.TopSpeed, drive.TopSpeedAt(1f), 4);
    }
}

public class PlowStateTests
{
    private static void Run(PlowState s, double seconds, double dt = 0.05)
    {
        for (double t = 0; t < seconds - 1e-9; t += dt) s.Tick(dt);
    }

    [Fact]
    public void Lowering_TakesTwoSeconds_AndRaisingToo()
    {
        var s = new PlowState(false) { Target = PlowTarget.Working };
        Run(s, 1.9);
        Assert.InRange(s.Depth, 0.9, 0.99);
        Run(s, 0.1);
        Assert.Equal(1.0, s.Depth);
        s.Target = PlowTarget.Raised;
        Run(s, 2.0);
        Assert.Equal(0.0, s.Depth);
    }

    [Fact]
    public void ReversingMidStroke_RunsTheSameCurveBack()
    {
        var s = new PlowState(false) { Target = PlowTarget.Working };
        Run(s, 1.0);
        Assert.Equal(0.5, s.Depth, 6);
        s.Target = PlowTarget.Raised;
        Run(s, 0.5);
        Assert.Equal(0.25, s.Depth, 6);
        Run(s, 0.5);
        Assert.Equal(0.0, s.Depth, 6);
    }

    [Fact]
    public void Folding_WaitsForTheLiftToRetract()
    {
        var s = new PlowState(true) { Target = PlowTarget.Working };
        Run(s, 2.0);
        s.Target = PlowTarget.Transport;
        Run(s, 1.0);
        Assert.Equal(0.0, s.Winding); // still raising
        Assert.Equal(0.5, s.Depth, 6);
        Run(s, 1.0);
        Assert.Equal(0.0, s.Depth, 6);
        Run(s, 3.5);
        Assert.Equal(1.0, s.Winding, 6);
    }

    [Fact]
    public void Lowering_WaitsForTheWingsToUnfold()
    {
        var s = new PlowState(true) { Target = PlowTarget.Transport };
        Run(s, 3.5);
        Assert.Equal(1.0, s.Winding, 6);
        s.Target = PlowTarget.Working;
        Run(s, 3.0);
        Assert.Equal(0.0, s.Depth); // wings still coming out
        Run(s, 0.5);
        Assert.Equal(0.0, s.Winding, 6);
        Run(s, 2.0);
        Assert.Equal(1.0, s.Depth, 6);
        Assert.True(s.AtWorkingDepth);
    }

    [Fact]
    public void Transport_OnSmallAndMedium_JustRaises()
    {
        var s = new PlowState(false) { Target = PlowTarget.Working };
        Run(s, 2.0);
        s.Target = PlowTarget.Transport;
        Run(s, 6.0);
        Assert.Equal(0.0, s.Depth);
        Assert.Equal(0.0, s.Winding);
        Assert.False(s.WantsFold);
    }

    [Fact]
    public void Reconcile_OnlySnapsBigDrift()
    {
        var s = new PlowState(true) { Depth = 0.5, Winding = 0 };
        s.Reconcile(0.6, 0.1);
        Assert.Equal(0.5, s.Depth);
        Assert.Equal(0.0, s.Winding);
        s.Reconcile(1.0, 1.0);
        Assert.Equal(1.0, s.Depth);
        Assert.Equal(1.0, s.Winding);
    }

    [Fact]
    public void Keys_ToggleAsDocumented()
    {
        var s = new PlowState(true);
        Assert.Equal(PlowTarget.Working, s.NextForLower());
        Assert.Equal(PlowTarget.Transport, s.NextForTransport());
        s.Target = PlowTarget.Working;
        Assert.Equal(PlowTarget.Raised, s.NextForLower());
        Assert.Equal(PlowTarget.Transport, s.NextForTransport());
        s.Target = PlowTarget.Transport;
        Assert.Equal(PlowTarget.Raised, s.NextForTransport());
        Assert.Equal(PlowTarget.Working, s.NextForLower());
    }

    [Theory]
    [InlineData(PlowTarget.Working, 1.0, 0.0, 0.5, true, true)]
    [InlineData(PlowTarget.Working, 0.99, 0.0, 0.5, true, false)]  // not fully down
    [InlineData(PlowTarget.Raised, 1.0, 0.0, 0.5, true, false)]    // raising from depth
    [InlineData(PlowTarget.Working, 1.0, 0.0, 0.04, true, false)]  // too slow
    [InlineData(PlowTarget.Working, 1.0, 0.0, -0.5, true, false)]  // reversing
    [InlineData(PlowTarget.Working, 1.0, 0.0, 0.5, false, false)]  // no share in soil
    [InlineData(PlowTarget.Working, 1.0, 0.2, 0.5, true, false)]   // wings not out
    public void CuttingGate(PlowTarget target, double depth, double winding, double speed, bool soil, bool cuts)
    {
        var s = new PlowState(true) { Target = target, Depth = depth, Winding = winding };
        Assert.Equal(cuts, PlowState.CuttingGate(s, speed, soil));
    }
}

public class HitchRulesTests
{
    private static HitchCandidate Good() => new HitchCandidate
    {
        PinToEye = 0.3, YawDelta = 0.2, EngineSpeed = 0, SizesMatch = true,
    };

    [Fact]
    public void Passes_WhenEverythingLinesUp() =>
        Assert.Equal(HitchResult.Ok, HitchRules.Check(Good(), HitchLimits.Default));

    [Fact]
    public void Range()
    {
        var c = Good(); c.PinToEye = 1.51;
        Assert.Equal(HitchResult.TooFar, HitchRules.Check(c, HitchLimits.Default));
        c.PinToEye = 1.5;
        Assert.Equal(HitchResult.Ok, HitchRules.Check(c, HitchLimits.Default));
        c.HeightGap = 1.1;
        Assert.Equal(HitchResult.TooFar, HitchRules.Check(c, HitchLimits.Default));
    }

    [Fact]
    public void Angle_WrapsAround()
    {
        var c = Good(); c.YawDelta = 36 * Math.PI / 180;
        Assert.Equal(HitchResult.BadAngle, HitchRules.Check(c, HitchLimits.Default));
        c.YawDelta = 2 * Math.PI - 10 * Math.PI / 180; // −10° the long way round
        Assert.Equal(HitchResult.Ok, HitchRules.Check(c, HitchLimits.Default));
    }

    [Fact]
    public void Speed()
    {
        var c = Good(); c.EngineSpeed = -0.06;
        Assert.Equal(HitchResult.Moving, HitchRules.Check(c, HitchLimits.Default));
        Assert.False(HitchRules.CanUnhitch(0.06, HitchLimits.Default));
        Assert.True(HitchRules.CanUnhitch(0.04, HitchLimits.Default));
    }

    [Fact]
    public void Size()
    {
        var c = Good(); c.SizesMatch = false;
        Assert.Equal(HitchResult.SizeMismatch, HitchRules.Check(c, HitchLimits.Default));
    }

    [Fact]
    public void AlreadyLinked()
    {
        var c = Good(); c.EngineLinked = true;
        Assert.Equal(HitchResult.EngineBusy, HitchRules.Check(c, HitchLimits.Default));
        c = Good(); c.TowedLinked = true;
        Assert.Equal(HitchResult.TowedBusy, HitchRules.Check(c, HitchLimits.Default));
    }
}

public class PlowArtTests
{
    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Flywheel.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root");
    }

    [Theory]
    [InlineData("small", 1.171, -1.5625, false)]
    [InlineData("medium", 1.529, -2.0, false)]
    [InlineData("large", 1.883, -2.875, true)]
    public void TrailerLength_ComesFromTheArt(string size, double l, double eyeX, bool foldable)
    {
        string path = Path.Combine(Repo(), "Flywheel", "assets", "flywheel", "config", "plowart", size + ".json");
        PlowArt art = PlowArt.Parse(File.ReadAllText(path));
        Assert.InRange(art.L, l - 0.001, l + 0.001); // the handoff rounds 1.8825 to 1.883
        Assert.Equal(eyeX, art.EyeX, 6);
        Assert.Equal(foldable, art.Foldable);
    }

    [Fact]
    public void RuntimeArt_MatchesDocsArt()
    {
        foreach (string size in new[] { "small", "medium", "large" })
        {
            string runtime = File.ReadAllText(Path.Combine(Repo(), "Flywheel", "assets", "flywheel", "config", "plowart", size + ".json"));
            string docs = File.ReadAllText(Path.Combine(Repo(), "docs", "art", "plow-" + size + ".json"));
            Assert.Equal(docs, runtime);
        }
    }
}
