/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;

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

    public DriveController(EngineConfig config) { Config = config; }

    public bool CanDrive(float pressure) => pressure > 0f && pressure >= Config.MinDrivePressure;

    /// <summary>Speed ceiling at this pressure: pressure is the throttle limit.</summary>
    public float TopSpeedAt(float pressure) => CanDrive(pressure) ? Config.TopSpeed * pressure : 0f;

    /// <summary>|speed| / configured top speed, 0..1. Used as the boiler's steam demand.</summary>
    public float Throttle => Math.Min(1f, Math.Abs(Speed) / Config.TopSpeed);

    public void Step(float dt, DriveInput input, float pressure)
    {
        if (dt <= 0f) return;
        var c = Config;
        float top = TopSpeedAt(pressure);
        bool powered = CanDrive(pressure);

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

        // Steering: eased input, yaw rate proportional to speed, so no turning in place.
        // Signed speed means reversing with left lock swings the nose right, like a real axle.
        float steerTarget = (input.Left ? 1f : 0f) - (input.Right ? 1f : 0f);
        Steer = MoveToward(Steer, steerTarget, 3f * dt);
        YawRateDeg = c.TurnRate * Steer * (Speed / c.TopSpeed);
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
