/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using Flywheel.Towing;

namespace Flywheel.Engine;

/// <summary>Driver input for one step, read from the controlling seat.</summary>
public struct DriveInput
{
    public bool Forward, Backward, Left, Right;
    public static readonly DriveInput None = default;
}

/// <summary>
/// Speed and steering model. Pure (no game types): the entity feeds it seat controls and
/// boiler pressure, then turns <see cref="Speed"/> and <see cref="YawRateDeg"/> into motion.
/// Runs on both sides; the controlling client's copy drives the actual movement.
/// </summary>
public class DriveController
{
    public EngineConfig Config;

    /// <summary>Signed blocks per second along the engine's forward axis.</summary>
    public float Speed;
    /// <summary>Yaw rate this step, degrees per second (positive = turning left).</summary>
    public float YawRateDeg;
    /// <summary>-1..1 steering input, eased so the front axle swings instead of snapping.</summary>
    public float Steer;

    /// <summary>False = out of gear: the engine runs (crank, flywheel, governor turn) but the road
    /// wheels are free, so it idles in place. W or S opens the throttle and revs it up.</summary>
    public bool InGear = true;
    /// <summary>0..1 throttle opening while out of gear, eased like speed.</summary>
    public float Revs;
    /// <summary>Whether the boiler had driving pressure at the last step.</summary>
    public bool Powered { get; private set; }

    /// <summary>The towed implement's limits (jackknife, working speed); null when towing nothing.</summary>
    public ITowConstraint Tow;
    /// <summary>Set by the last step when reversing ran into the jackknife limit and the engine
    /// was stopped. Only driving forward straightens the pair.</summary>
    public bool Jackknifed { get; private set; }

    /// <summary>Below this speed (blocks/s) the gears can be changed.</summary>
    public const float ShiftSpeed = 0.1f;

    public DriveController(EngineConfig config) { Config = config; }

    public bool CanDrive(float pressure) => pressure > 0f && pressure >= Config.MinDrivePressure;

    /// <summary>Speed ceiling at this pressure: pressure is the throttle limit.</summary>
    public float TopSpeedAt(float pressure) => CanDrive(pressure) ? Config.TopSpeed * pressure * (Tow?.SpeedMult ?? 1f) : 0f;

    /// <summary>0..1 steam demand on the boiler: |speed| / top speed in gear, the engine's revs out
    /// of gear (an idling engine still uses steam).</summary>
    public float Throttle => InGear ? Math.Min(1f, Math.Abs(Speed) / Config.TopSpeed) : NeutralRevs;

    /// <summary>Out of gear: crank speed as a fraction of its full-speed rate. Ticks over at
    /// <see cref="EngineConfig.IdleRevs"/> with the throttle shut, up to 1 wide open; 0 in gear
    /// or without driving pressure.</summary>
    public float NeutralRevs => InGear || !Powered ? 0f : Config.IdleRevs + (1f - Config.IdleRevs) * Revs;

    /// <summary>Gears only change with the engine (nearly) stopped.</summary>
    public bool CanShift => Math.Abs(Speed) < ShiftSpeed;

    /// <summary>Put the engine in or out of gear. Refused (false) while moving.</summary>
    public bool SetGear(bool inGear)
    {
        if (inGear == InGear) return true;
        if (!CanShift) return false;
        InGear = inGear;
        Revs = 0f;
        return true;
    }

    public void Step(float dt, DriveInput input, float pressure)
    {
        if (dt <= 0f) return;
        var c = Config;
        float top = TopSpeedAt(pressure);
        bool powered = CanDrive(pressure);
        Powered = powered;
        Jackknifed = false;

        if (!InGear)
        {
            // Out of gear: W or S opens the throttle (pressure caps it, like top speed); the
            // wheels roll free, so any speed left coasts away and steering still follows it.
            bool open = powered && (input.Forward || input.Backward);
            float revTarget = open ? Math.Min(1f, pressure) : 0f;
            Revs = MoveToward(Revs, revTarget, c.Accel / c.TopSpeed * dt);
            Speed = MoveToward(Speed, 0f, c.CoastDecel * dt);
            UpdateSteering(dt, input);
            ApplyTow(dt);
            return;
        }

        float target;
        bool throttling;
        if (powered && input.Forward && !input.Backward) { target = top; throttling = true; }
        else if (powered && input.Backward && !input.Forward) { target = -top * c.ReverseSpeedMult; throttling = true; }
        else { target = 0f; throttling = false; }

        if (throttling)
        {
            // Throttle (or reverse throttle) ramps slowly; above the ceiling (pressure fell)
            // the engine bleeds speed at the coasting rate rather than braking hard.
            bool overCeiling = Math.Abs(Speed) > Math.Abs(target) && Math.Sign(Speed) == Math.Sign(target);
            Speed = MoveToward(Speed, target, (overCeiling ? c.CoastDecel : c.Accel) * dt);
        }
        else
        {
            Speed = MoveToward(Speed, 0f, c.CoastDecel * dt);
        }

        UpdateSteering(dt, input);
        ApplyTow(dt);
    }

    /// <summary>Hold the towed implement inside its jackknife limit: trim the yaw rate, or stop
    /// the engine when reversing would fold the pair further.</summary>
    private void ApplyTow(float dt)
    {
        if (Tow == null) return;
        YawRateDeg = Tow.LimitYawRateDeg(dt, Speed, YawRateDeg, out bool jackknifed);
        if (jackknifed && Speed < 0f)
        {
            Speed = 0f;
            YawRateDeg = 0f;
            Jackknifed = true;
        }
    }

    /// <summary>Eased steering input; yaw rate proportional to speed, so no turning in place.
    /// Signed speed means reversing with left lock swings the nose right, like a real axle.</summary>
    private void UpdateSteering(float dt, DriveInput input)
    {
        float steerTarget = (input.Left ? 1f : 0f) - (input.Right ? 1f : 0f);
        Steer = MoveToward(Steer, steerTarget, 3f * dt);
        YawRateDeg = Config.TurnRate * Steer * (Speed / Config.TopSpeed);
    }

    public void Stop()
    {
        Speed = 0f;
        YawRateDeg = 0f;
    }

    private static float MoveToward(float value, float target, float maxDelta)
    {
        if (Math.Abs(target - value) <= maxDelta) return target;
        return value + Math.Sign(target - value) * maxDelta;
    }
}
