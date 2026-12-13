/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;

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
    /// <summary>Out of gear with the throttle shut, the crank ticks over at this fraction (0..1)
    /// of its full-speed rate.</summary>
    public float IdleRevs = 0.25f;
    /// <summary>Highest ledge (blocks) the engine climbs on its own.</summary>
    public float StepHeight = 1.0f;

    // ---- relief valves ----
    /// <summary>The safety valves lift here: the boiler can't get hotter, and blows off
    /// <see cref="ReliefWaterUse"/> on top of normal steam use. 0 = WorkingTempC + 15.</summary>
    public float ReliefTempC = 0f;
    /// <summary>Litres per second lost through the open safety valves.</summary>
    public float ReliefWaterUse = 0.02f;

    // ---- model and visuals ----
    /// <summary>Degrees the shape is turned so its front lines up with Flywheel's +X forward.
    /// The V2 art faces -X, so 180. Applied to the shape itself at tesselation.</summary>
    public float ModelYawOffsetDeg = 0f;
    /// <summary>Footprint in blocks, along (length) and across (width) the engine. Drives the
    /// selection box, the push-out volume and the placement clearance check.</summary>
    public float Length = 3.2f;
    public float Width = 1.6f;
    /// <summary>Height of the solid body (boiler top, not chimney) for push-out and clearance.</summary>
    public float BodyHeight = 1.3f;
    /// <summary>"travel" clip AnimationSpeed per block/s of ground speed (no wheel skid).</summary>
    public float TravelAnimPerBlock = 0.5f;
    /// <summary>"steam" clip speed relative to the "travel" clip speed.</summary>
    public float CrankPerTravel = 2.15f;
    /// <summary>Pitch of every engine sound: a smaller engine sounds lighter and quicker, a
    /// bigger one deeper (shorter or longer chimney and cylinders).</summary>
    public float SoundPitch = 1f;
    /// <summary>Front steering visual lock angle in degrees.</summary>
    public float SteerVisualDeg = 25f;
    /// <summary>Element, attachment point and clip names in the shape.</summary>
    public EngineParts Parts = new EngineParts();

    /// <summary>Reserved for implements (towing strength).</summary>
    public float TowStrength = 1f;
    /// <summary>Drawpin in art coordinates (the kit's ground-centred blocks, forward −X), as in
    /// docs/art/plow-engine-pins.json. Turned by <see cref="ModelYawOffsetDeg"/> into the local frame.</summary>
    public float[] Drawpin = { 1.55659f, 0.36465f, 0f };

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
        if (ReliefTempC <= WorkingTempC) ReliefTempC = WorkingTempC + 15f;
        if (ReliefWaterUse < 0f) ReliefWaterUse = 0f;
        IdleRevs = Math.Clamp(IdleRevs, 0f, 1f);
        SoundPitch = Math.Clamp(SoundPitch, 0.5f, 2f);
        if (Length < 0.5f) Length = 0.5f;
        if (Width < 0.5f) Width = 0.5f;
        if (BodyHeight < 0.5f) BodyHeight = 0.5f;
        Parts ??= new EngineParts();
        if (Drawpin == null || Drawpin.Length != 3) Drawpin = new[] { Length / 2f, 0.4f, 0f };
        return this;
    }
}

/// <summary>
/// Names in the engine shape, from <c>attributes.flywheel.parts</c>. The art is re-imported by
/// tools/sync_engine_art.py and must not be renamed, so the code reads names from here.
/// </summary>
public class EngineParts
{
    /// <summary>Element turned about Y for steering; parents the front wheels.</summary>
    public string Steer = "Steer";
    /// <summary>Clip for crank, rods, crosshead and governor; runs while moving or idling out of gear.</summary>
    public string SteamClip = "steam";
    /// <summary>Clip for the four road wheels; speed follows ground speed.</summary>
    public string TravelClip = "travel";
}
