/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Flywheel.Engine;

/// <summary>
/// Client-only presentation for a traction engine: code-built animations on the contract's
/// named elements (wheel spin, front-axle steer, flywheel), smoke and steam particles at the
/// shape's attachment points, the fire loop and the steam chuffs.
///
/// Animations are generated at tesselation from element names only, so a replacement model
/// works without code changes as long as it keeps the names and pivots in docs/DESIGN.md.
/// Each animation is a 360° (or full-lock) sweep with speed 0; we place the frame directly.
/// </summary>
public sealed class EngineVisuals : IDisposable
{
    // Contract names (docs/DESIGN.md §Shape contract).
    public const string WheelRearL = "wheel_rear_l", WheelRearR = "wheel_rear_r";
    public const string WheelFrontL = "wheel_front_l", WheelFrontR = "wheel_front_r";
    public const string FrontAxle = "front_axle", FlywheelElem = "flywheel";
    public const string ApSmoke = "ap-smoke", ApSteam = "ap-steam";

    private const string AnimRear = "fw-rearwheels", AnimFront = "fw-frontwheels";
    private const string AnimSteer = "fw-steer", AnimFlywheel = "fw-flywheel";
    private const int SpinFrames = 40;   // 4 keyframes, 90° apart
    private const int SteerFrames = 20;  // full left .. full right

    private readonly EntityTractionEngine engine;
    private readonly ICoreClientAPI capi;
    private readonly AssetLocation chuffSound, fireSound;
    private readonly List<string> animCodes = new List<string>();

    private float rearAngle, frontAngle, flywheelAngle;
    private float observedSpeed;
    private double prevX, prevZ;
    private bool havePrev;
    private int lastChuffIndex;
    private ILoadedSound fireLoop;
    private float smokeAccum;

    private Vec3d smokePos, steamPos;

    private static readonly SimpleParticleProperties Smoke = new SimpleParticleProperties(
        1, 1, ColorUtil.ToRgba(140, 40, 40, 40), new Vec3d(), new Vec3d(),
        new Vec3f(-0.15f, 0.6f, -0.15f), new Vec3f(0.15f, 1.0f, 0.15f), 3.5f, -0.04f, 0.6f, 1.4f,
        EnumParticleModel.Quad)
    {
        SizeEvolve = new EvolvingNatFloat(EnumTransformFunction.LINEAR, 1.5f),
        OpacityEvolve = new EvolvingNatFloat(EnumTransformFunction.LINEAR, -100f),
        SelfPropelled = true,
        WindAffected = true,
        WindAffectednes = 0.6f,
    };

    private static readonly SimpleParticleProperties Steam = new SimpleParticleProperties(
        6, 10, ColorUtil.ToRgba(110, 235, 235, 235), new Vec3d(), new Vec3d(),
        new Vec3f(-0.6f, 0.1f, -0.6f), new Vec3f(0.6f, 0.6f, 0.6f), 0.9f, -0.02f, 0.4f, 0.9f,
        EnumParticleModel.Quad)
    {
        SizeEvolve = new EvolvingNatFloat(EnumTransformFunction.LINEAR, 1.2f),
        OpacityEvolve = new EvolvingNatFloat(EnumTransformFunction.LINEAR, -120f),
    };

    public EngineVisuals(EntityTractionEngine engine, ICoreClientAPI capi)
    {
        this.engine = engine;
        this.capi = capi;
        var sounds = engine.Properties.Attributes?["flywheelSounds"];
        chuffSound = new AssetLocation(sounds?["chuff"].AsString(null) ?? "game:sounds/effect/extinguish1");
        fireSound = new AssetLocation(sounds?["fire"].AsString(null) ?? "game:sounds/environment/fireplace");
    }

    // =====================================================================
    //  Animations
    // =====================================================================

    /// <summary>Append our generated animations to the shape and rebuild the animator from it.
    /// The base tesselation loaded the animator from the unmodified shape, so without the
    /// reload the new animations wouldn't exist.</summary>
    public void AfterTesselation(ref Shape shape)
    {
        if (shape?.Elements == null) return;
        var extra = new List<Animation>();

        var rear = Present(shape, WheelRearL, WheelRearR);
        if (rear.Count > 0) extra.Add(SpinAnimation(AnimRear, rear));
        var front = Present(shape, WheelFrontL, WheelFrontR);
        if (front.Count > 0) extra.Add(SpinAnimation(AnimFront, front));
        var fly = Present(shape, FlywheelElem);
        if (fly.Count > 0) extra.Add(SpinAnimation(AnimFlywheel, fly));
        var axle = Present(shape, FrontAxle);
        if (axle.Count > 0) extra.Add(SteerAnimation(axle, engine.Config.SteerVisualDeg));

        animCodes.Clear();
        if (extra.Count == 0) return;
        foreach (var a in extra) animCodes.Add(a.Code);

        // Shallow copy: never mutate the shared, cached shape other engines use.
        var anims = new List<Animation>(shape.Animations ?? Array.Empty<Animation>());
        anims.AddRange(extra);
        shape = new Shape
        {
            Elements = shape.Elements,
            Textures = shape.Textures,
            TextureSizes = shape.TextureSizes,
            TextureWidth = shape.TextureWidth,
            TextureHeight = shape.TextureHeight,
            JointsById = shape.JointsById,
            Animations = anims.ToArray(),
            AnimationsByCrc32 = shape.AnimationsByCrc32,
        };

        engine.AnimManager.LoadAnimator(capi, engine, shape, engine.AnimManager.Animator?.Animations, false, null, Array.Empty<string>());
        foreach (string code in animCodes)
        {
            engine.AnimManager.StartAnimation(new AnimationMetaData { Code = code, Animation = code, AnimationSpeed = 0f, Weight = 1f }.Init());
        }
    }

    private static List<string> Present(Shape shape, params string[] names)
    {
        var found = new List<string>();
        foreach (string n in names)
        {
            if (shape.GetElementByName(n, StringComparison.InvariantCultureIgnoreCase) != null) found.Add(n);
        }
        return found;
    }

    /// <summary>Full turn about Z (the axle axis: the model's forward is +X).
    /// Every rotation axis is set explicitly; the keyframe lerp reads all three.</summary>
    private static Animation SpinAnimation(string code, List<string> elements)
    {
        var frames = new AnimationKeyFrame[4];
        for (int i = 0; i < 4; i++)
        {
            var elems = new Dictionary<string, AnimationKeyFrameElement>();
            foreach (string e in elements)
            {
                elems[e] = new AnimationKeyFrameElement
                {
                    RotationX = 0.0, RotationY = 0.0, RotationZ = i * 90.0,
                    RotShortestDistanceZ = true,
                };
            }
            frames[i] = new AnimationKeyFrame { Frame = i * SpinFrames / 4, Elements = elems };
        }
        return NewAnimation(code, SpinFrames, frames, EnumEntityAnimationEndHandling.Repeat);
    }

    /// <summary>Frame 0 = full left lock, frame <see cref="SteerFrames"/> = full right.</summary>
    private static Animation SteerAnimation(List<string> elements, float lockDeg)
    {
        AnimationKeyFrame Pose(int frame, double yDeg)
        {
            var elems = new Dictionary<string, AnimationKeyFrameElement>();
            foreach (string e in elements) elems[e] = new AnimationKeyFrameElement { RotationX = 0.0, RotationY = yDeg, RotationZ = 0.0 };
            return new AnimationKeyFrame { Frame = frame, Elements = elems };
        }
        return NewAnimation(AnimSteer, SteerFrames + 1,
            new[] { Pose(0, lockDeg), Pose(SteerFrames, -lockDeg) }, EnumEntityAnimationEndHandling.Hold);
    }

    private static Animation NewAnimation(string code, int quantity, AnimationKeyFrame[] frames, EnumEntityAnimationEndHandling end)
    {
        return new Animation
        {
            Code = code,
            Name = code,
            QuantityFrames = quantity,
            KeyFrames = frames,
            OnAnimationEnd = end,
            OnActivityStopped = EnumEntityActivityStoppedHandling.Stop,
        };
    }

    private void SetFrame(string code, float frame)
    {
        if (!animCodes.Contains(code)) return;
        RunningAnimation state = engine.AnimManager.GetAnimationState(code);
        if (state == null) return;
        state.CurrentFrame = frame;
        state.BlendedWeight = 1f;
        state.EasingFactor = 1f;
    }

    private static float SpinFrame(float angleDeg)
    {
        float a = angleDeg % 360f;
        if (a < 0f) a += 360f;
        return a / 360f * SpinFrames;
    }

    // =====================================================================
    //  Per frame / per tick
    // =====================================================================

    public void OnRenderFrame(float dt)
    {
        if (dt <= 0f) return;
        var cfg = engine.Config;
        float size = engine.Properties.Client.Size;

        // Observed ground speed along our heading: works the same for the driver, a passenger
        // and a spectator watching the interpolated position.
        if (havePrev)
        {
            Vec3f fwd = EntityTractionEngine.Forward(engine.Pos.Yaw);
            float v = (float)(((engine.Pos.X - prevX) * fwd.X + (engine.Pos.Z - prevZ) * fwd.Z) / dt);
            if (Math.Abs(v) > 20f) v = 0f; // teleport
            observedSpeed += (v - observedSpeed) * Math.Min(1f, dt * 8f);
        }
        prevX = engine.Pos.X; prevZ = engine.Pos.Z; havePrev = true;

        // Rolling forward turns the wheel's top toward +X, a negative rotation about Z.
        float metres = observedSpeed * dt;
        rearAngle -= metres / (cfg.RearWheelRadius * size) * GameMath.RAD2DEG;
        frontAngle -= metres / (cfg.FrontWheelRadius * size) * GameMath.RAD2DEG;

        float pressure = engine.Pressure;
        float rps = pressure * cfg.FlywheelIdleRps + Math.Min(1f, Math.Abs(observedSpeed) / cfg.TopSpeed) * cfg.FlywheelDriveRps;
        if (pressure <= 0f && Math.Abs(observedSpeed) < 0.05f) rps = 0f;
        flywheelAngle -= rps * 360f * dt;

        SetFrame(AnimRear, SpinFrame(rearAngle));
        SetFrame(AnimFront, SpinFrame(frontAngle));
        SetFrame(AnimFlywheel, SpinFrame(flywheelAngle));
        SetFrame(AnimSteer, (GameMath.Clamp(engine.VisualSteer, -1f, 1f) * -0.5f + 0.5f) * SteerFrames);

        // One chuff per stroke, timed off the flywheel, so the rhythm follows speed.
        int chuffIndex = (int)Math.Floor(-flywheelAngle / 360f * cfg.ChuffsPerRev);
        if (chuffIndex != lastChuffIndex)
        {
            lastChuffIndex = chuffIndex;
            if (rps > 0f) Chuff();
        }
    }

    public void OnGameTick(float dt)
    {
        smokePos = AttachmentPointWorldPos(ApSmoke) ?? smokePos;
        steamPos = AttachmentPointWorldPos(ApSteam) ?? steamPos;

        bool burning = engine.IsBurning;
        if (burning && smokePos != null)
        {
            // Rate follows the fire: a lazy plume when idle, thicker when working hard.
            float rate = 3f + 12f * Math.Min(1f, Math.Abs(observedSpeed) / engine.Config.TopSpeed);
            smokeAccum += dt * rate;
            while (smokeAccum >= 1f)
            {
                smokeAccum -= 1f;
                Smoke.MinPos.Set(smokePos.X - 0.1, smokePos.Y, smokePos.Z - 0.1);
                Smoke.AddPos.Set(0.2, 0.1, 0.2);
                capi.World.SpawnParticles(Smoke);
            }
        }

        UpdateFireLoop(burning);
    }

    private void Chuff()
    {
        if (steamPos != null)
        {
            Steam.MinPos.Set(steamPos.X - 0.05, steamPos.Y, steamPos.Z - 0.05);
            Steam.AddPos.Set(0.1, 0.05, 0.1);
            capi.World.SpawnParticles(Steam);
        }
        // One-shot, self-disposing. Pitch and volume rise a little with speed.
        float work = Math.Min(1f, Math.Abs(observedSpeed) / engine.Config.TopSpeed);
        capi.World.PlaySoundAt(chuffSound, engine.Pos.X, engine.Pos.Y + 1, engine.Pos.Z, null,
            0.85f + 0.3f * work, 24f, 0.25f + 0.35f * work);
    }

    /// <summary>The one looping sound per engine: the fire, while it's lit.</summary>
    private void UpdateFireLoop(bool burning)
    {
        if (burning && fireLoop == null)
        {
            fireLoop = capi.World.LoadSound(new SoundParams
            {
                Location = fireSound,
                ShouldLoop = true,
                DisposeOnFinish = false,
                Position = engine.Pos.XYZ.ToVec3f(),
                Range = 16f,
                Volume = 0f,
                SoundType = EnumSoundType.Sound,
            });
            fireLoop?.Start();
            fireLoop?.FadeTo(0.4, 1f, null);
        }
        else if (!burning && fireLoop != null)
        {
            var loop = fireLoop;
            fireLoop = null;
            loop.FadeOut(1f, s => { s.Stop(); s.Dispose(); });
        }
        fireLoop?.SetPosition(engine.Pos.XYZ.ToVec3f());
    }

    /// <summary>World position of a shape attachment point, using the same model transform the
    /// entity renderer applies (yaw + 90°, client size, centred on the block). Main thread only.</summary>
    public Vec3d AttachmentPointWorldPos(string code)
    {
        AttachmentPointAndPose pose = engine.AnimManager?.Animator?.GetAttachmentPointPose(code);
        if (pose == null) return null;

        var m = new Matrixf();
        m.Identity();
        m.RotateY(engine.Pos.Yaw + GameMath.PIHALF);
        float size = engine.Properties.Client.Size;
        m.Scale(size, size, size);
        m.Translate(-0.5f, 0f, -0.5f);
        pose.MulUncentered(m);
        Vec4f v = m.TransformVector(new Vec4f(0f, 0f, 0f, 1f));
        return new Vec3d(engine.Pos.X + v.X, engine.Pos.Y + v.Y, engine.Pos.Z + v.Z);
    }

    public void Dispose()
    {
        if (fireLoop != null)
        {
            fireLoop.Stop();
            fireLoop.Dispose();
            fireLoop = null;
        }
    }
}
