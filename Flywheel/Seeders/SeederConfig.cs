/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;

namespace Flywheel.Seeders;

/// <summary>
/// Per-size seed drill tuning, bound from the entity JSON's <c>attributes.flywheel</c>. Pure POCO.
/// Eye, wheel radius, rows and hopper openings come from the generated
/// <see cref="SeederDimensions"/>; the tow length is mirrored here (JSON wins).
/// </summary>
public class SeederConfig
{
    /// <summary>"small", "medium" or "large"; must match the engine's size to hitch.</summary>
    public string Size = "small";
    /// <summary>Display model name, e.g. "S-3".</summary>
    public string Model = "S-1";
    /// <summary>The art faces −X; turned by a yaw pivot at tesselation (not the shape's rotateY).</summary>
    public float ModelYawOffsetDeg = 180f;
    /// <summary>Eye to mean axle, blocks (trailer kinematics). 0 = <see cref="SeederDimensions.TowLength"/>.</summary>
    public float TowLength = 0f;

    // ---- towing ----
    public float MaxArticulationDeg = 75f;
    public float HitchRange = 1.5f;
    public float HitchHeightGap = 1.0f;
    public float HitchAngleDeg = 35f;
    public float HitchMaxSpeed = 0.05f;
    public float HitchHintRange = 3f;

    // ---- hopper and sowing ----
    /// <summary>Hopper slots: 2 / 4 / 6. On the S-5, main 2, near 2, far 2.</summary>
    public int HopperSlots = 2;
    /// <summary>Extra steam load on the engine while sowing (seed drills pull lightly).</summary>
    public float SowLoad = 0.3f;
    /// <summary>Engine top speed multiplier while sowing.</summary>
    public float SowSpeedMult = 0.9f;
    /// <summary>Pin speed along the drill (blocks/s) below which nothing is sown.</summary>
    public float MinSowSpeed = 0.05f;
    /// <summary>Below this engine speed (blocks/s) the drill counts as stopped (refill, fold).</summary>
    public float StoppedSpeed = 0.05f;
    /// <summary>Server publish interval for lid, lift and fold.</summary>
    public int SyncIntervalMs = 250;

    // ---- footprint (art coordinates, raised, lids shut) ----
    /// <summary>boundsRaised from docs/art/seeder-*.json: minX, minY, minZ, maxX, maxY, maxZ.</summary>
    public float[] Bounds = { -1.64f, 0f, -0.72f, 0.88f, 1.76f, 0.72f };
    /// <summary>Peak height with the lids open.</summary>
    public float OpenHeight = 2.4f;
    /// <summary>S-5 width once folded past half way.</summary>
    public float FoldedWidth = 0f;

    // ---- interaction ----
    /// <summary>Sneak + right-click within this many blocks of the eye hitches; further away it
    /// opens the hopper.</summary>
    public float EyeHitchRadius = 1.0f;
    /// <summary>The hopper GUI closes beyond this distance (riders of the towing engine excepted).</summary>
    public float GuiRange = 6f;

    public SeederParts Parts = new SeederParts();

    public int SizeIndex => Size switch { "medium" => 1, "large" => 2, _ => 0 };
    public bool Foldable => SizeIndex == 2;

    public double MinX => Bounds[0];
    public double MaxY => Bounds[4];
    public double MinZ => Bounds[2];
    public double MaxX => Bounds[3];
    public double MaxZ => Bounds[5];

    public SeederConfig Sanitize()
    {
        if (Size != "small" && Size != "medium" && Size != "large") Size = "small";
        if (TowLength <= 0f) TowLength = (float)SeederDimensions.TowLength[SizeIndex];
        HopperSlots = Math.Clamp(HopperSlots, 1, 12);
        if (HitchRange <= 0f) HitchRange = 1.5f;
        if (HitchHeightGap <= 0f) HitchHeightGap = 1.0f;
        if (HitchHintRange < HitchRange) HitchHintRange = HitchRange;
        SowLoad = Math.Clamp(SowLoad, 0f, 1f);
        SowSpeedMult = Math.Clamp(SowSpeedMult, 0.05f, 1f);
        if (SyncIntervalMs < 50) SyncIntervalMs = 50;
        if (Bounds == null || Bounds.Length != 6) Bounds = new[] { -1.64f, 0f, -0.72f, 0.88f, 1.76f, 0.72f };
        if (OpenHeight < Bounds[4]) OpenHeight = Bounds[4];
        if (EyeHitchRadius < 0f) EyeHitchRadius = 0f;
        if (GuiRange < 2f) GuiRange = 2f;
        Parts ??= new SeederParts();
        return this;
    }
}

/// <summary>Clip names in the drill shapes (<c>attributes.flywheel.parts</c>).</summary>
public class SeederParts
{
    public string Open = "open";
    public string Lower = "lower";
    public string Fold = "fold";
    public string Fill = "fill";
    public string Travel = "travel";
    public string Sow = "sow";
    public string Steer = "steer";
    public string Grade = "grade";
    /// <summary>travel wraps here; sow wraps at twice this (the feed shaft turns once per two wheel turns).</summary>
    public double WheelFrames = 60;
    public double SowFrames = 120;
    public double FillFrames = 45;
    public double NeutralFrame = 30;
    public double GradeFramesPerDeg = 5;
    public double GradeMaxDeg = 6;
}
