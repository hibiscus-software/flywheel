/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Flywheel.Plows;

/// <summary>
/// Per-size plow tuning, bound from the entity JSON's <c>attributes.flywheel</c>. Pure POCO.
/// Geometry (eye, axles, bounds) comes from the art JSON instead: see <see cref="PlowArt"/>.
/// </summary>
public class PlowConfig
{
    /// <summary>"small", "medium" or "large"; must match the engine's size to hitch.</summary>
    public string Size = "small";
    /// <summary>Display model name, e.g. "P-3".</summary>
    public string Model = "P-1";
    /// <summary>Art JSON (docs/art/plow-*.json, copied into assets by tools/sync_plow_art.py).</summary>
    public string ArtAsset = "flywheel:config/plowart/small.json";
    /// <summary>The shape's turn about Y. Must equal the client shape's rotateY (the art faces −X).</summary>
    public float ModelYawOffsetDeg = 180f;

    // ---- towing ----
    public float MaxArticulationDeg = 75f;
    /// <summary>Horizontal drawpin to eye distance, blocks, within which a hitch succeeds.</summary>
    public float HitchRange = 1.5f;
    /// <summary>Largest pin/eye height difference, blocks, for hitching.</summary>
    public float HitchHeightGap = 1.0f;
    /// <summary>Largest engine-to-plow yaw difference, degrees, for hitching.</summary>
    public float HitchAngleDeg = 35f;
    /// <summary>Engine speed (blocks/s) above which hitching and unhitching are refused.</summary>
    public float HitchMaxSpeed = 0.05f;
    /// <summary>Blocks from the drawpin within which a failed hitch explains itself.</summary>
    public float HitchHintRange = 3f;

    // ---- plow ----
    public float LowerSeconds = 2f;
    public float FoldSeconds = 3.5f;
    /// <summary>Pin speed along the plow's heading (blocks/s) needed to cut.</summary>
    public float MinCutSpeed = 0.05f;
    /// <summary>Large plow folded: width and peak height, blocks (selection box, pickup).</summary>
    public float FoldedWidth = 0f;
    public float FoldedHeight = 0f;
    /// <summary>Milliseconds between state publishes (target, depth, winding, cutting).</summary>
    public int SyncIntervalMs = 250;

    /// <summary>Clip names and frame counts in the shape.</summary>
    public PlowParts Parts = new PlowParts();

    public PlowConfig Sanitize()
    {
        if (MaxArticulationDeg < 5f) MaxArticulationDeg = 5f;
        if (MaxArticulationDeg > 89f) MaxArticulationDeg = 89f;
        if (HitchRange <= 0f) HitchRange = 1.5f;
        if (HitchHeightGap <= 0f) HitchHeightGap = 1.0f;
        if (HitchAngleDeg <= 0f) HitchAngleDeg = 35f;
        if (HitchMaxSpeed < 0f) HitchMaxSpeed = 0.05f;
        if (LowerSeconds <= 0f) LowerSeconds = 2f;
        if (FoldSeconds <= 0f) FoldSeconds = 3.5f;
        if (SyncIntervalMs < 50) SyncIntervalMs = 50;
        Parts ??= new PlowParts();
        return this;
    }

    /// <summary>Index into the generated <see cref="PlowDimensions"/> arrays.</summary>
    public int SizeIndex => Size switch { "medium" => 1, "large" => 2, _ => 0 };
}

/// <summary>Clips the plow animator poses by absolute frame (see the plow kit README).</summary>
public class PlowParts
{
    public string Lower = "lower";
    public string Fold = "fold";
    public string Travel = "travel";
    public string Work = "work";
    public string Steer = "steer";
    public string Grade = "grade";
    /// <summary>"lower" frame at full depth; "fold" frame fully folded; frames per wheel turn.</summary>
    public float LowerFrames = 60f, FoldFrames = 105f, WheelFrames = 60f;
    /// <summary>Neutral frame of "steer" and "grade", and "grade" frames per degree (±GradeMaxDeg).</summary>
    public float NeutralFrame = 30f, GradeFramesPerDeg = 5f, GradeMaxDeg = 6f;
}

/// <summary>Draught a plow puts on the engine while cutting, by the art's resistance class.</summary>
public class PlowResistance
{
    /// <summary>Steam load while cutting: the exhaust labours at max(throttle, CutLoad), and
    /// water use becomes driveUse·(1 + CutLoad).</summary>
    public float CutLoad = 0.5f;
    /// <summary>Engine top speed multiplier while cutting.</summary>
    public float CutSpeedMult = 0.75f;
}

/// <summary>
/// The plow kit's per-size art description (integration/&lt;size&gt;.json): hitch eye, wheel attachment
/// points and raised bounds, in the kit's frame (forward −X, ground-centred blocks). Pure.
/// </summary>
public sealed class PlowArt
{
    public double EyeX, EyeY, EyeZ;
    /// <summary>Mean X of the wheel attachment points (the axle, or the middle of two axles).</summary>
    public double AxleX;
    public double MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
    public double WheelRadius;
    public int WorkWidthBlocks;
    public string Resistance = "low";
    public bool Foldable;

    /// <summary>Eye to axle, blocks: the trailer length for <c>TowLink</c>.</summary>
    public double L => Math.Abs(AxleX - EyeX);

    public static PlowArt Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        JsonElement aps = root.GetProperty("attachments");

        double[] eye = Vec(aps.GetProperty("hitch").GetProperty("raisedBlocks"));
        var wheels = root.GetProperty("wheelJoints").EnumerateArray()
            .Select(j => Vec(aps.GetProperty(j.GetString().ToLowerInvariant()).GetProperty("raisedBlocks")))
            .ToList();
        if (wheels.Count == 0) throw new FormatException("art JSON lists no wheelJoints");
        JsonElement bounds = root.GetProperty("boundsRaised");
        double[] lo = Vec(bounds[0]), hi = Vec(bounds[1]);

        return new PlowArt
        {
            EyeX = eye[0], EyeY = eye[1], EyeZ = eye[2],
            AxleX = wheels.Average(w => w[0]),
            MinX = lo[0], MinY = lo[1], MinZ = lo[2],
            MaxX = hi[0], MaxY = hi[1], MaxZ = hi[2],
            WheelRadius = root.TryGetProperty("wheelRadius", out var r) ? r.GetDouble() : 0.4,
            WorkWidthBlocks = root.TryGetProperty("workWidthBlocks", out var w) ? w.GetInt32() : 1,
            Resistance = root.TryGetProperty("resistance", out var res) ? res.GetString() : "low",
            Foldable = root.TryGetProperty("foldable", out var f) && f.GetBoolean(),
        };
    }

    private static double[] Vec(JsonElement e) => e.EnumerateArray().Select(v => v.GetDouble()).ToArray();
}

/// <summary>Resistance table, from the entity JSON's <c>attributes.flywheelResistance</c>.</summary>
public class PlowResistanceTable : Dictionary<string, PlowResistance>
{
    public PlowResistance For(string resistance) =>
        resistance != null && TryGetValue(resistance, out var r) ? r : new PlowResistance();
}
