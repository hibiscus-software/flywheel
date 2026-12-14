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

namespace Flywheel.Seeders;

/// <summary>
/// Client: poses the drill's clips by absolute frame (refactored from the seeder kit's sample
/// SeederDriver, the same pattern as the plows). Each clip is started once at speed 0 and then only
/// has its CurrentFrame set.
///
/// <list type="bullet">
/// <item>open = Lid, lower = Lift, fold = Fold (S-5): from <see cref="SeederState"/>.</item>
/// <item>fill = 45 × the server's synced fill fraction (0 still shows the kit's residual layer).</item>
/// <item>travel: wraps at 60, advanced by 60·d/(2π·wheel radius) for the signed ground distance d
/// along the drill's heading. Reset on teleports and hitch changes.</item>
/// <item>sow (feed shaft, press wheels): wraps at 120, advanced the same way, only while sowing.</item>
/// <item>steer: always neutral (30); the entity's own yaw follows the drawbar.</item>
/// <item>grade: 30 + 5·pitch from the ground's slope eye to axle, clamped to ±6°.</item>
/// </list>
/// close, raise, unfold and showcase are the kit's whole-action playback clips: unused.
/// </summary>
public sealed class SeederAnimator
{
    private const float GradeSampleSeconds = 0.1f;
    private const double TeleportBlocks = 2.0;

    private readonly EntitySeeder seeder;
    private readonly ICoreClientAPI capi;
    private readonly Dictionary<string, AnimationMetaData> metas = new Dictionary<string, AnimationMetaData>();

    private double road, work;
    private double prevX, prevZ;
    private bool havePrev;
    private int epoch = -1;
    private float grade, gradeTarget, gradeTimer;

    public SeederAnimator(EntitySeeder seeder, ICoreClientAPI capi)
    {
        this.seeder = seeder;
        this.capi = capi;
    }

    public void Frame(float dt)
    {
        if (dt <= 0f || seeder.AnimManager?.Animator == null) return;
        SeederParts parts = seeder.Config.Parts;

        double forward = 0;
        if (!havePrev || epoch != seeder.MotionEpoch)
        {
            havePrev = true;
            epoch = seeder.MotionEpoch;
        }
        else
        {
            double dx = seeder.Pos.X - prevX, dz = seeder.Pos.Z - prevZ;
            if (dx * dx + dz * dz <= TeleportBlocks * TeleportBlocks)
            {
                var (fx, fz) = TowLink.Forward(seeder.Pos.Yaw);
                forward = dx * fx + dz * fz;
            }
        }
        prevX = seeder.Pos.X;
        prevZ = seeder.Pos.Z;

        double radius = SeederDimensions.Radius[seeder.Config.SizeIndex];
        double frames = parts.WheelFrames * forward / (2 * Math.PI * radius);
        road = Wrap(road + frames, parts.WheelFrames);
        if (seeder.IsSowing) work = Wrap(work + frames, parts.SowFrames);

        gradeTimer -= dt;
        if (gradeTimer <= 0f)
        {
            gradeTimer = GradeSampleSeconds;
            gradeTarget = (float)GameMath.Clamp(GroundPitchDeg(), -parts.GradeMaxDeg, parts.GradeMaxDeg);
        }
        grade += (gradeTarget - grade) * Math.Min(1f, dt * 6f);

        SeederState state = seeder.Mechanism;
        Pose(parts.Open, state.Lid);
        Pose(parts.Lower, state.Lift);
        Pose(parts.Fill, parts.FillFrames * GameMath.Clamp(seeder.Fill, 0f, 1f));
        Pose(parts.Travel, road);
        Pose(parts.Sow, work);
        Pose(parts.Steer, parts.NeutralFrame);
        Pose(parts.Grade, parts.NeutralFrame + parts.GradeFramesPerDeg * grade);
        if (state.Foldable) Pose(parts.Fold, state.Fold);
    }

    private static double Wrap(double f, double period) => ((f % period) + period) % period;

    /// <summary>Slope of the ground from the hitch eye back to the axle, degrees (positive = the
    /// ground under the axle is higher).</summary>
    private double GroundPitchDeg()
    {
        int i = seeder.Config.SizeIndex;
        double towLength = seeder.Config.TowLength;
        var (ax, az) = TowLink.FromArt(SeederDimensions.EyeX[i] + towLength, 0, seeder.Config.ModelYawOffsetDeg);
        var (wx, wz) = TowLink.Rotate(seeder.Pos.Yaw, ax, az);
        Vec3d eye = seeder.EyeWorld();
        double gAxle = GroundTop(seeder.Pos.X + wx, seeder.Pos.Y, seeder.Pos.Z + wz);
        double gEye = GroundTop(eye.X, seeder.Pos.Y, eye.Z);
        return Math.Atan2(gAxle - gEye, towLength) * GameMath.RAD2DEG;
    }

    /// <summary>Top of the highest solid block in the column near <paramref name="y"/>.</summary>
    private double GroundTop(double x, double y, double z)
    {
        IBlockAccessor ba = capi.World.BlockAccessor;
        int bx = (int)Math.Floor(x), bz = (int)Math.Floor(z), by0 = (int)Math.Floor(y + 0.5);
        var pos = new BlockPos(bx, by0, bz, seeder.Pos.Dimension);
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
        var manager = seeder.AnimManager;
        if (!metas.TryGetValue(code, out AnimationMetaData meta))
        {
            AnimationMetaData typeMeta = null;
            seeder.Properties.Client.AnimationsByMetaCode?.TryGetValue(code, out typeMeta);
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
