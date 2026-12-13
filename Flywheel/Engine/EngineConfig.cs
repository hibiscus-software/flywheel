/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

namespace Flywheel.Engine;

/// <summary>
/// Per-size tuning, bound from the entity JSON's <c>attributes.flywheel</c> object.
/// Plain POCO with no game types so the boiler and drive model can be unit-tested.
/// Defaults are the "small" engine values; every size overrides them in JSON.
/// </summary>
public class EngineConfig
{
    // ---- boiler ----
    public float WaterCapacityL = 40f;
    public int FireboxSlots = 1;
    public float FireboxEfficiency = 1.0f;
    /// <summary>°C per second the boiler heats toward the fire's target temperature.</summary>
    public float HeatRate = 6f;
    /// <summary>°C per second the boiler cools toward ambient once the fire is out.</summary>
    public float CoolRate = 2f;
    /// <summary>Temperature at which pressure reaches 1.0.</summary>
    public float WorkingTempC = 180f;
    /// <summary>Cap on the fire's target temperature, whatever the fuel burns at.</summary>
    public float MaxTempC = 250f;
    /// <summary>Litres per second consumed while under pressure, at idle.</summary>
    public float IdleUse = 0.01f;
    /// <summary>Extra litres per second at full throttle.</summary>
    public float DriveUse = 0.05f;

    // ---- driving ----
    /// <summary>Blocks per second at full pressure.</summary>
    public float TopSpeed = 3.0f;
    /// <summary>Blocks per second², used for throttle and braking.</summary>
    public float Accel = 0.6f;
    /// <summary>Blocks per second² lost while coasting (no throttle, or no pressure).</summary>
    public float CoastDecel = 0.35f;
    public float ReverseSpeedMult = 0.5f;
    /// <summary>Degrees per second of yaw at top speed with full lock.</summary>
    public float TurnRate = 45f;
    /// <summary>Pressure (0..1) below which the engine won't drive.</summary>
    public float MinDrivePressure = 0.25f;
    /// <summary>Highest ledge (blocks) the engine climbs on its own.</summary>
    public float StepHeight = 1.0f;

    // ---- visuals ----
    /// <summary>Wheel radii in blocks (before client size scaling), for spin rate.</summary>
    public float RearWheelRadius = 0.5f;
    public float FrontWheelRadius = 0.3125f;
    /// <summary>Front axle visual lock angle in degrees.</summary>
    public float SteerVisualDeg = 25f;
    /// <summary>Flywheel revolutions per second at idle under full pressure.</summary>
    public float FlywheelIdleRps = 0.5f;
    /// <summary>Flywheel revolutions per second added at top speed.</summary>
    public float FlywheelDriveRps = 2.5f;
    /// <summary>Steam chuffs per wheel revolution (two double-acting strokes = 4).</summary>
    public int ChuffsPerRev = 4;

    /// <summary>Reserved for implements (towing strength).</summary>
    public float TowStrength = 1f;

    /// <summary>Clamp nonsense values from hand-edited JSON so the sim can't divide by zero.</summary>
    public EngineConfig Sanitize()
    {
        if (WaterCapacityL < 1f) WaterCapacityL = 1f;
        if (FireboxSlots < 1) FireboxSlots = 1;
        if (FireboxEfficiency <= 0f) FireboxEfficiency = 1f;
        if (WorkingTempC <= 101f) WorkingTempC = 101f;
        if (MaxTempC < WorkingTempC) MaxTempC = WorkingTempC;
        if (TopSpeed <= 0.01f) TopSpeed = 0.01f;
        if (Accel <= 0f) Accel = 0.01f;
        if (CoastDecel <= 0f) CoastDecel = 0.01f;
        if (RearWheelRadius <= 0f) RearWheelRadius = 0.5f;
        if (FrontWheelRadius <= 0f) FrontWheelRadius = 0.3f;
        if (ChuffsPerRev < 1) ChuffsPerRev = 1;
        return this;
    }
}
