/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System.Collections.Generic;

namespace Flywheel.Engine;

/// <summary>One whitelisted fuel, with the burn numbers already resolved from the item.</summary>
public class FuelInfo
{
    /// <summary>Full item code, e.g. "game:charcoal".</summary>
    public string Code;
    /// <summary>Item CombustibleProps.BurnDuration, in seconds.</summary>
    public float BurnDuration;
    /// <summary>Item CombustibleProps.BurnTemperature, in °C.</summary>
    public float BurnTemperature;
    /// <summary>Per-fuel multiplier from config/fuels.json.</summary>
    public float BurnMult = 1f;
}

/// <summary>
/// The fuel whitelist. Only codes listed here burn, so logs, sticks and firewood are refused
/// even though they have CombustibleProps. Filled from config/fuels.json once items exist.
/// No game types, so it can be unit-tested.
/// </summary>
public class FuelTable
{
    private readonly Dictionary<string, FuelInfo> byCode = new Dictionary<string, FuelInfo>();

    public int Count => byCode.Count;
    public IEnumerable<FuelInfo> All => byCode.Values;

    public void Add(FuelInfo fuel)
    {
        if (fuel?.Code == null) return;
        byCode[Normalize(fuel.Code)] = fuel;
    }

    public void Clear() => byCode.Clear();

    public bool IsFuel(string code) => code != null && byCode.ContainsKey(Normalize(code));

    public FuelInfo Get(string code)
    {
        if (code == null) return null;
        byCode.TryGetValue(Normalize(code), out var fuel);
        return fuel;
    }

    /// <summary>Codes without a domain mean the base game ("charcoal" == "game:charcoal").</summary>
    public static string Normalize(string code)
    {
        code = code.Trim().ToLowerInvariant();
        return code.Contains(':') ? code : "game:" + code;
    }
}
