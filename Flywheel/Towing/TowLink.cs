/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;

namespace Flywheel.Towing;

/// <summary>
/// Pin geometry and trailer kinematics for one hitched pair. Pure (no game types), so it's
/// unit-tested and runs identically on the server and every client.
///
/// <para><b>Frames.</b> Each entity has a local frame with +X forward, +Y up, in blocks, origin at
/// the entity's ground centre. A local point (x, z) sits at world offset
/// <see cref="Rotate"/>(yaw, x, z) = (−x·sin yaw + z·cos yaw, −x·cos yaw − z·sin yaw): the
/// renderer's RotY(yaw + 90°) frame, so local +X is <c>EntityTractionEngine.Forward(yaw)</c>.
/// Art coordinates (the kits' ground-centred blocks, forward −X) reach it through the shape's
/// <c>modelYawOffsetDeg</c> turn about Y (<see cref="FromArt"/>); for 180° that just negates X and Z.</para>
///
/// <para><b>Pin constraint.</b> pinWorld = enginePos + Rotate(engineYaw, pin);
/// plowPos = pinWorld − Rotate(plowYaw, eye).</para>
///
/// <para><b>Trailer yaw.</b> A single axle L behind the eye that never slides sideways. Each step
/// the axle moves straight toward the pin's new position (<see cref="Follow"/>): exact for any
/// step length, the discrete form of dθ/dt = (v_pin·n)/L, and it runs backwards for reversing.</para>
/// </summary>
public sealed class TowLink
{
    /// <summary>Drawpin on the engine, engine local frame.</summary>
    public double PinX, PinY, PinZ;
    /// <summary>Hitch eye on the towed implement, its local frame.</summary>
    public double EyeX, EyeY, EyeZ;
    /// <summary>Eye to (mean) axle distance, blocks.</summary>
    public double L = 1.0;
    /// <summary>Largest articulation (implement yaw − engine yaw), radians.</summary>
    public double MaxArticulation = 75.0 * Math.PI / 180.0;

    // =====================================================================
    //  Frames
    // =====================================================================

    /// <summary>Forward unit vector (world X, Z) for a yaw.</summary>
    public static (double X, double Z) Forward(double yaw) => (-Math.Sin(yaw), -Math.Cos(yaw));

    /// <summary>World offset of local point (x, z) at this yaw.</summary>
    public static (double X, double Z) Rotate(double yaw, double x, double z)
    {
        double s = Math.Sin(yaw), c = Math.Cos(yaw);
        return (-x * s + z * c, -x * c - z * s);
    }

    /// <summary>Art (kit) coordinates to the local frame: the shape element RotationY turn the
    /// model is drawn with (Mat4f.RotateY: x' = x·cos + z·sin, z' = −x·sin + z·cos).</summary>
    public static (double X, double Z) FromArt(double x, double z, double offsetDeg)
    {
        double r = offsetDeg * Math.PI / 180.0, s = Math.Sin(r), c = Math.Cos(r);
        return (x * c + z * s, -x * s + z * c);
    }

    /// <summary>Angle wrapped to (−π, π].</summary>
    public static double Wrap(double a)
    {
        a %= 2 * Math.PI;
        if (a <= -Math.PI) a += 2 * Math.PI;
        else if (a > Math.PI) a -= 2 * Math.PI;
        return a;
    }

    /// <summary>Signed implement yaw relative to the engine, (−π, π].</summary>
    public static double Articulation(double engineYaw, double towedYaw) => Wrap(towedYaw - engineYaw);

    // =====================================================================
    //  Pin constraint
    // =====================================================================

    public (double X, double Y, double Z) PinWorld(double ex, double ey, double ez, double engineYaw)
    {
        var (dx, dz) = Rotate(engineYaw, PinX, PinZ);
        return (ex + dx, ey + PinY, ez + dz);
    }

    /// <summary>Where the implement's origin must be so its eye sits on the pin.</summary>
    public (double X, double Y, double Z) TowedOrigin(double px, double py, double pz, double towedYaw)
    {
        var (dx, dz) = Rotate(towedYaw, EyeX, EyeZ);
        return (px - dx, py - EyeY, pz - dz);
    }

    /// <summary>Where the implement's eye is for a given origin and yaw (inverse of <see cref="TowedOrigin"/>).</summary>
    public (double X, double Y, double Z) EyeWorld(double ox, double oy, double oz, double towedYaw)
    {
        var (dx, dz) = Rotate(towedYaw, EyeX, EyeZ);
        return (ox + dx, oy + EyeY, oz + dz);
    }

    // =====================================================================
    //  Kinematics
    // =====================================================================

    /// <summary>
    /// New implement yaw after its eye moves from pin0 to pin1. The axle (L behind the eye) moves
    /// straight toward pin1, so it never slides sideways.
    /// </summary>
    public static double Follow(double towedYaw, double p0x, double p0z, double p1x, double p1z, double l)
    {
        var (fx, fz) = Forward(towedYaw);
        double ax = p0x - l * fx, az = p0z - l * fz;
        double dx = p1x - ax, dz = p1z - az;
        if (dx * dx + dz * dz < 1e-12) return towedYaw;
        return Math.Atan2(-dx, -dz);
    }

    /// <summary>Clamp the implement's yaw to ±<see cref="MaxArticulation"/> of the engine's.</summary>
    public double Clamp(double engineYaw, double towedYaw)
    {
        double a = Articulation(engineYaw, towedYaw);
        if (a > MaxArticulation) a = MaxArticulation;
        else if (a < -MaxArticulation) a = -MaxArticulation;
        return Wrap(engineYaw + a);
    }

    /// <summary>One tow step: the implement yaw after the pin moved, clamped to the limit.</summary>
    public double Step(double engineYaw, double towedYaw, double p0x, double p0z, double p1x, double p1z) =>
        Clamp(engineYaw, Follow(towedYaw, p0x, p0z, p1x, p1z, L));

    /// <summary>Articulation the implement would have after the engine moves <paramref name="speed"/>
    /// (blocks/s along its new heading) and turns <paramref name="yawRate"/> (rad/s) for dt,
    /// unclamped. The engine's yaw changes first, then it moves: the order the entity uses.</summary>
    public double Predict(double engineYaw, double towedYaw, double speed, double yawRate, double dt)
    {
        double y1 = engineYaw + yawRate * dt;
        var (p0x, p0z) = Rotate(engineYaw, PinX, PinZ);
        var (fx, fz) = Forward(y1);
        var (rx, rz) = Rotate(y1, PinX, PinZ);
        double p1x = fx * speed * dt + rx, p1z = fz * speed * dt + rz;
        return Articulation(y1, Follow(towedYaw, p0x, p0z, p1x, p1z, L));
    }

    /// <summary>
    /// The jackknife limit, applied to the engine. Returns the yaw rate (rad/s) the engine may use
    /// this step: the driver's own if it keeps the implement inside the limit or straightens it,
    /// else the largest fraction of it that holds the angle at the limit. When even no turning
    /// would push past the limit while reversing, <paramref name="jackknifed"/> is set: the
    /// engine must stop, because only driving forward straightens a jackknifed pair.
    /// </summary>
    public double LimitYawRate(double engineYaw, double towedYaw, double speed, double yawRate, double dt, out bool jackknifed)
    {
        jackknifed = false;
        if (dt <= 0) return yawRate;
        double now = Math.Abs(Articulation(engineYaw, towedYaw));
        double allowed = Math.Max(MaxArticulation, now) + 1e-6;

        if (Math.Abs(Predict(engineYaw, towedYaw, speed, yawRate, dt)) <= allowed) return yawRate;
        if (Math.Abs(Predict(engineYaw, towedYaw, speed, 0, dt)) > allowed)
        {
            jackknifed = speed < 0;
            return 0;
        }

        double lo = 0, hi = 1;
        for (int i = 0; i < 12; i++)
        {
            double mid = (lo + hi) / 2;
            if (Math.Abs(Predict(engineYaw, towedYaw, speed, yawRate * mid, dt)) <= allowed) lo = mid;
            else hi = mid;
        }
        return yawRate * lo;
    }
}

/// <summary>What a towed implement asks of the engine's drive model.</summary>
public interface ITowConstraint
{
    /// <summary>Top speed multiplier (1 unless the implement is working).</summary>
    float SpeedMult { get; }

    /// <summary>Jackknife limit: the yaw rate (degrees/s) the engine may use this step, and
    /// whether it must stop because it's reversing into the limit. See <see cref="TowLink.LimitYawRate"/>.</summary>
    float LimitYawRateDeg(float dt, float speed, float yawRateDeg, out bool jackknifed);
}
