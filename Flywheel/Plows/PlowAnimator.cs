/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using System.Collections.Generic;
using Flywheel.Towing;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Flywheel.Plows;

/// <summary>
/// Client: poses the plow's clips by absolute frame from its <see cref="PlowState"/> and motion
/// (refactored from the plow kit's sample PlowDriver). Each clip is started once at speed 0 and
/// then only has its CurrentFrame set; clips are never restarted per frame.
///
/// <list type="bullet">
/// <item>lower = 60·Depth; fold = 105·Winding (large only).</item>
/// <item>travel: a phase wrapping at 60, advanced by 60·forward/(2π·wheel radius), from the signed
/// ground distance along the plow's heading since last frame. Reset on teleports and hitch changes.</item>
/// <item>work: advances like travel, but only while cutting; otherwise holds.</item>
/// <item>steer: always neutral (30). The entity's own yaw follows the drawbar; turning the
/// Carrier as well would swing the tail twice as far.</item>
/// <item>grade: 30 + 5·pitch, pitch = the ground's slope from eye to axle, clamped to ±6°.</item>
/// </list>
/// The kit's showcase, raise and unfold clips are whole-action playback for its displays: unused.
/// </summary>
public sealed class PlowAnimator
{
    private const float GradeSampleSeconds = 0.1f;
    private const double TeleportBlocks = 2.0;

    private readonly EntityPlow plow;
    private readonly ICoreClientAPI capi;
    private readonly Dictionary<string, AnimationMetaData> metas = new Dictionary<string, AnimationMetaData>();

    private double road, cut;
    private double prevX, prevZ;
    private bool havePrev;
    private int epoch = -1;
    private float grade, gradeTarget, gradeTimer;

    public PlowAnimator(EntityPlow plow, ICoreClientAPI capi)
    {
        this.plow = plow;
        this.capi = capi;
    }

    public void Frame(float dt)
    {
        if (dt <= 0f || plow.AnimManager?.Animator == null) return;
        PlowParts parts = plow.Config.Parts;

        double forward = 0;
        if (!havePrev || epoch != plow.MotionEpoch)
        {
            havePrev = true;
            epoch = plow.MotionEpoch;
        }
        else
        {
            double dx = plow.Pos.X - prevX, dz = plow.Pos.Z - prevZ;
            if (dx * dx + dz * dz <= TeleportBlocks * TeleportBlocks)
            {
                var (fx, fz) = TowLink.Forward(plow.Pos.Yaw);
                forward = dx * fx + dz * fz;
            }
        }
        prevX = plow.Pos.X;
        prevZ = plow.Pos.Z;

        double radius = PlowDimensions.Radius[plow.Config.SizeIndex];
        double frames = parts.WheelFrames * forward / (2 * Math.PI * radius);
        road = Wrap(road + frames, parts.WheelFrames);
        if (plow.IsCutting) cut = Wrap(cut + frames, parts.WheelFrames);

        gradeTimer -= dt;
        if (gradeTimer <= 0f)
        {
            gradeTimer = GradeSampleSeconds;
            gradeTarget = (float)GameMath.Clamp(GroundPitchDeg(), -parts.GradeMaxDeg, parts.GradeMaxDeg);
        }
        grade += (gradeTarget - grade) * Math.Min(1f, dt * 6f);

        PlowState state = plow.Lift;
        Pose(parts.Lower, parts.LowerFrames * state.Depth);
        Pose(parts.Travel, road);
        Pose(parts.Work, cut);
        Pose(parts.Steer, parts.NeutralFrame);
        Pose(parts.Grade, parts.NeutralFrame + parts.GradeFramesPerDeg * grade);
        if (state.Foldable) Pose(parts.Fold, parts.FoldFrames * state.Winding);
    }

    private static double Wrap(double f, double period) => ((f % period) + period) % period;

    /// <summary>Slope of the ground from the hitch eye back to the axle, degrees (positive = the
    /// ground under the axle is higher, which lifts the tail). Engines don't pitch, so it's the
    /// plow's pitch relative to the engine too.</summary>
    private double GroundPitchDeg()
    {
        PlowArt art = plow.Art;
        var (ax, az) = TowLink.FromArt(art.AxleX, 0, plow.Config.ModelYawOffsetDeg);
        var (wx, wz) = TowLink.Rotate(plow.Pos.Yaw, ax, az);
        Vec3d eye = plow.EyeWorld();
        double gAxle = GroundTop(plow.Pos.X + wx, plow.Pos.Y, plow.Pos.Z + wz);
        double gEye = GroundTop(eye.X, plow.Pos.Y, eye.Z);
        return Math.Atan2(gAxle - gEye, art.L) * GameMath.RAD2DEG;
    }

    /// <summary>Top of the highest solid block in the column near <paramref name="y"/>.</summary>
    private double GroundTop(double x, double y, double z)
    {
        IBlockAccessor ba = capi.World.BlockAccessor;
        int bx = (int)Math.Floor(x), bz = (int)Math.Floor(z), by0 = (int)Math.Floor(y + 0.5);
        var pos = new BlockPos(bx, by0, bz, plow.Pos.Dimension);
        for (int by = by0 + 1; by >= by0 - 2; by--)
        {
            pos.Y = by;
            Cuboidf[] boxes = ba.GetBlock(pos).GetCollisionBoxes(ba, pos);
            if (boxes == null || boxes.Length == 0) continue;
            float top = 0f;
            foreach (var box in boxes) top = Math.Max(top, box.Y2);
            return by + top;
        }
        return y;
    }

    /// <summary>Start a clip once (speed 0, full weight, additive), then just set its frame.</summary>
    private void Pose(string code, double frame)
    {
        if (string.IsNullOrEmpty(code)) return;
        var manager = plow.AnimManager;
        if (!metas.TryGetValue(code, out AnimationMetaData meta))
        {
            AnimationMetaData typeMeta = null;
            plow.Properties.Client.AnimationsByMetaCode?.TryGetValue(code, out typeMeta);
            meta = typeMeta?.Clone() ?? new AnimationMetaData { Code = code, Animation = code };
            meta.AnimationSpeed = 0f;
            meta.Weight = 1f;
            meta.BlendMode = EnumAnimationBlendMode.Add;
            // Client-only: the server's animation sync drops anything not flagged ClientSide.
            meta.ClientSide = true;
            meta.EaseInSpeed = 120f;
            meta.EaseOutSpeed = 120f;
            meta = meta.Init();
            metas[code] = meta;
        }
        if (!manager.IsAnimationActive(meta.Animation)) manager.StartAnimation(meta);

        RunningAnimation state = manager.GetAnimationState(meta.Animation);
        if (state == null || !state.Active) return;
        if (state.meta != null) state.meta.AnimationSpeed = 0f;
        state.CurrentFrame = (float)frame;
        // Speed-0 clips skip the animator's own blending; hold them at full weight.
        state.EasingFactor = 1f;
        state.BlendedWeight = 1f;
    }
}
