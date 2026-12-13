/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;

namespace Flywheel.Towing;

/// <summary>Why a hitch attempt passed or failed, in the order the checks run.</summary>
public enum HitchResult
{
    Ok,
    /// <summary>The engine already tows something (one implement per engine).</summary>
    EngineBusy,
    /// <summary>The implement is already hitched to an engine.</summary>
    TowedBusy,
    /// <summary>The engine is moving faster than <see cref="HitchLimits.MaxSpeed"/>.</summary>
    Moving,
    /// <summary>Pin heights only line up per size.</summary>
    SizeMismatch,
    /// <summary>The drawpin is further than <see cref="HitchLimits.Range"/> from the eye.</summary>
    TooFar,
    /// <summary>The engine faces more than <see cref="HitchLimits.MaxAngleDeg"/> away from the implement.</summary>
    BadAngle,
}

/// <summary>Tuning for <see cref="HitchRules"/>, from the implement's JSON.</summary>
public struct HitchLimits
{
    public double Range;
    public double MaxAngleDeg;
    public double MaxSpeed;

    public static HitchLimits Default => new HitchLimits { Range = 0.75, MaxAngleDeg = 35, MaxSpeed = 0.05 };
}

/// <summary>One engine/implement pair as the server sees it at the moment of the attempt.</summary>
public struct HitchCandidate
{
    /// <summary>Blocks from the engine's drawpin to the implement's eye (horizontal and vertical).</summary>
    public double PinToEye;
    /// <summary>Engine yaw − implement yaw, radians (any range).</summary>
    public double YawDelta;
    /// <summary>|engine speed|, blocks/s.</summary>
    public double EngineSpeed;
    public bool SizesMatch;
    public bool EngineLinked;
    public bool TowedLinked;
}

/// <summary>Server-side hitch validation. Pure, so the rules are unit-tested.</summary>
public static class HitchRules
{
    public static HitchResult Check(in HitchCandidate c, in HitchLimits limits)
    {
        if (c.EngineLinked) return HitchResult.EngineBusy;
        if (c.TowedLinked) return HitchResult.TowedBusy;
        if (Math.Abs(c.EngineSpeed) > limits.MaxSpeed) return HitchResult.Moving;
        if (!c.SizesMatch) return HitchResult.SizeMismatch;
        if (c.PinToEye > limits.Range) return HitchResult.TooFar;
        if (Math.Abs(TowLink.Wrap(c.YawDelta)) > limits.MaxAngleDeg * Math.PI / 180.0) return HitchResult.BadAngle;
        return HitchResult.Ok;
    }

    /// <summary>Unhitching only needs the engine (nearly) stopped.</summary>
    public static bool CanUnhitch(double engineSpeed, in HitchLimits limits) => Math.Abs(engineSpeed) <= limits.MaxSpeed;
}
