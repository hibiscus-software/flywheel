/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;

namespace Flywheel.Engine;

/// <summary>What happened during one <see cref="Boiler.Tick"/>; the entity turns these into messages.</summary>
[Flags]
public enum BoilerEvents
{
    None = 0,
    /// <summary>A new fuel item was pulled from the firebox.</summary>
    FuelLit = 1,
    /// <summary>The current fuel item finished and nothing replaced it.</summary>
    FireOut = 2,
    /// <summary>The water ran out while the fire was lit; the fire was put out.</summary>
    BoiledDry = 4,
}

/// <summary>
/// Pure boiler simulation: water, temperature, fire and pressure. Holds no game types; the
/// entity supplies fuel through a callback and reads the state back. Server-authoritative:
/// only the server ticks it, clients see the published gauge values.
/// </summary>
public class Boiler
{
    public const float BoilingC = 100f;

    public EngineConfig Config;

    public float WaterL;
    public float TempC;
    /// <summary>Seconds left on the fuel item that's burning now; 0 means the fire is out.</summary>
    public float FuelTimer;
    /// <summary>Full burn time of the current fuel item, for the GUI's progress display.</summary>
    public float FuelTimerTotal;
    /// <summary>Item code burning now, or null.</summary>
    public string CurrentFuelCode;
    /// <summary>Temperature the current fire pushes toward (already capped at MaxTempC).</summary>
    public float TargetTempC;

    public Boiler(EngineConfig config, float ambientC)
    {
        Config = config;
        TempC = ambientC;
    }

    public bool IsBurning => FuelTimer > 0f;

    /// <summary>0..1. Zero at or below boiling, 1 at the working temperature, and zero with no water.</summary>
    public float Pressure => PressureFor(TempC, WaterL, Config.WorkingTempC);

    /// <summary>The safety valves are lifting: at the relief temperature with water in the boiler.</summary>
    public bool ReliefOpen => WaterL > 0f && TempC >= Config.ReliefTempC;

    /// <summary>Steam pressure as the effects see it: 0 at boiling, 1 where the safety valves lift
    /// (they reseat below 0.91). Unlike <see cref="Pressure"/> this isn't clamped at the top.</summary>
    public static float ReliefFraction(float tempC, float waterL, float reliefTempC)
    {
        if (waterL <= 0f) return 0f;
        float p = (tempC - BoilingC) / (reliefTempC - BoilingC);
        return p < 0f ? 0f : p;
    }

    public static float PressureFor(float tempC, float waterL, float workingTempC)
    {
        if (waterL <= 0f) return 0f;
        float p = (tempC - BoilingC) / (workingTempC - BoilingC);
        return p < 0f ? 0f : (p > 1f ? 1f : p);
    }

    /// <summary>
    /// Advance the boiler by <paramref name="dt"/> seconds.
    /// </summary>
    /// <param name="ambientC">Ambient temperature at the engine.</param>
    /// <param name="throttle">0..1, how hard the engine is working (|speed| / top speed).</param>
    /// <param name="takeFuel">Removes one whitelisted fuel item from the firebox and returns its
    /// burn info, or returns null when the firebox has no fuel.</param>
    /// <param name="driveUseMult">Multiplies the throttle's share of steam use (at least 1): a
    /// cutting plow makes it 1 + cutLoad.</param>
    public BoilerEvents Tick(float dt, float ambientC, float throttle, Func<FuelInfo> takeFuel, float driveUseMult = 1f)
    {
        if (dt <= 0f) return BoilerEvents.None;
        var events = BoilerEvents.None;
        throttle = throttle < 0f ? 0f : (throttle > 1f ? 1f : throttle);

        // Fire: burn down the current item, and pull the next one when it runs out.
        // A dry boiler never relights; the fire waits until there's water again.
        if (FuelTimer > 0f)
        {
            FuelTimer -= dt;
            if (FuelTimer <= 0f)
            {
                FuelTimer = 0f;
                if (!TryLight(takeFuel)) { Extinguish(); events |= BoilerEvents.FireOut; }
                else events |= BoilerEvents.FuelLit;
            }
        }
        else if (WaterL > 0f && TryLight(takeFuel))
        {
            events |= BoilerEvents.FuelLit;
        }

        // Temperature eases toward the fire's target, or toward ambient with no fire.
        float target = IsBurning ? TargetTempC : ambientC;
        float rate = IsBurning && target > TempC ? Config.HeatRate : Config.CoolRate;
        TempC = MoveToward(TempC, target, rate * dt);

        // The safety valves hold the boiler at the relief temperature and blow off water while
        // they're open. An over-fired idling engine loses water this way until the fire drops.
        if (TempC > Config.ReliefTempC) TempC = Config.ReliefTempC;

        // Steam use, only once there's pressure to use.
        if (TempC > BoilingC && WaterL > 0f)
        {
            float use = dt * (Config.IdleUse + throttle * Config.DriveUse * Math.Max(1f, driveUseMult)) * Pressure;
            if (ReliefOpen) use += dt * Config.ReliefWaterUse;
            WaterL -= use;
            if (WaterL <= 0f)
            {
                WaterL = 0f;
                if (IsBurning)
                {
                    // TODO(explosion): a dry boiler with a lit fire is where an explosion would go.
                    Extinguish();
                    events |= BoilerEvents.BoiledDry;
                }
            }
        }

        return events;
    }

    private bool TryLight(Func<FuelInfo> takeFuel)
    {
        FuelInfo fuel = takeFuel?.Invoke();
        if (fuel == null) return false;
        float duration = fuel.BurnDuration * fuel.BurnMult * Config.FireboxEfficiency;
        if (duration <= 0f) return false;
        FuelTimer = duration;
        FuelTimerTotal = duration;
        CurrentFuelCode = fuel.Code;
        TargetTempC = Math.Min(fuel.BurnTemperature, Config.MaxTempC);
        return true;
    }

    /// <summary>Put the fire out. The item that was burning is lost.</summary>
    public void Extinguish()
    {
        FuelTimer = 0f;
        FuelTimerTotal = 0f;
        CurrentFuelCode = null;
        TargetTempC = 0f;
    }

    /// <summary>
    /// Pour in up to <paramref name="litres"/> of water at ambient temperature. Cold water
    /// quenches the boiler: the result is the volume-weighted mean temperature.
    /// Returns the litres actually accepted.
    /// </summary>
    public float AddWater(float litres, float ambientC)
    {
        if (litres <= 0f) return 0f;
        float space = Config.WaterCapacityL - WaterL;
        if (space <= 0f) return 0f;
        float added = Math.Min(litres, space);
        float before = WaterL;
        TempC = QuenchedTemp(TempC, before, ambientC, added);
        WaterL = before + added;
        return added;
    }

    /// <summary>(T·W + Tambient·w) / (W + w), in float math so partial refills don't zero the temperature.</summary>
    public static float QuenchedTemp(float tempC, float waterL, float ambientC, float addedL)
    {
        float total = waterL + addedL;
        if (total <= 0f) return tempC;
        return (tempC * waterL + ambientC * addedL) / total;
    }

    private static float MoveToward(float value, float target, float maxDelta)
    {
        if (Math.Abs(target - value) <= maxDelta) return target;
        return value + Math.Sign(target - value) * maxDelta;
    }
}
