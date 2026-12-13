/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using Flywheel.Effects;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Flywheel.Engine;

/// <summary>
/// Client-only presentation for a traction engine: steering pose, the art's "travel" (road
/// wheels) and "steam" (crank, rods, crosshead, governor) clips, the exhaust chuff sound and the
/// fire loop. Smoke and steam particles belong to <see cref="SteamVehicle"/>.
///
/// Everything here is derived from what every client already has: the interpolated position
/// (ground speed), the published steering, and the gear and revs while out of gear.
/// </summary>
public sealed class EngineVisuals : IDisposable
{
    /// <summary>Below this ground speed (blocks/s) the engine counts as stopped.</summary>
    private const float StopSpeed = 0.02f;
    /// <summary>A bigger jump in one frame (blocks) is a teleport, not travel.</summary>
    private const float MaxStep = 2f;
    /// <summary>How long it must stay below <see cref="StopSpeed"/> before the crank stops, so
    /// interpolation jitter doesn't fire a stop/start drain burst pair.</summary>
    private const float StopDelay = 0.25f;

    private readonly EntityTractionEngine engine;
    private readonly ICoreClientAPI capi;
    private readonly AssetLocation chuffSound, fireSound;

    // Per-engine copies: the type's AnimationMetaData is shared by every engine of that size,
    // and we retune AnimationSpeed live.
    private AnimationMetaData travelMeta, steamMeta, steerMeta;

    private float observedSpeed;
    private double prevX, prevZ;
    private bool havePrev;
    private float stoppedFor;
    private int lastBeat = -1;
    private ILoadedSound fireLoop;

    public EngineVisuals(EntityTractionEngine engine, ICoreClientAPI capi)
    {
        this.engine = engine;
        this.capi = capi;
        var sounds = engine.Properties.Attributes?["flywheelSounds"];
        chuffSound = new AssetLocation(sounds?["chuff"].AsString(null) ?? "game:sounds/effect/extinguish1");
        fireSound = new AssetLocation(sounds?["fire"].AsString(null) ?? "game:sounds/environment/fireplace");
    }

    /// <summary>Signed ground speed along the engine's heading, blocks/s, as this client sees it.</summary>
    public float ObservedSpeed => observedSpeed;

    // =====================================================================
    //  Clips
    // =====================================================================

    /// <summary>"steam" clip speed at top speed in gear: the crank's full rate.</summary>
    private float FullCrankSpeed =>
        engine.Config.TopSpeed * engine.Config.TravelAnimPerBlock * engine.Config.CrankPerTravel;

    private AnimationMetaData MetaFor(string code)
    {
        AnimationMetaData meta = null;
        engine.Properties.Client.AnimationsByMetaCode?.TryGetValue(code, out meta);
        meta = meta?.Clone() ?? new AnimationMetaData { Code = code, Animation = code, BlendMode = EnumAnimationBlendMode.Add };
        // Client-only: the server's animation sync drops anything not flagged ClientSide.
        meta.ClientSide = true;
        return meta.Init();
    }

    private RunningAnimation State(AnimationMetaData meta) =>
        meta == null || engine.AnimManager?.Animator == null ? null : engine.AnimManager.GetAnimationState(meta.Animation);

    /// <summary>Hold a clip at full weight. Speed-0 clips skip the animator's own blending,
    /// and an eased-in crank at partial weight would pull the rods off their pins.</summary>
    private static void FullWeight(RunningAnimation state)
    {
        if (state == null || !state.Active) return;
        state.EasingFactor = 1f;
        state.BlendedWeight = 1f;
    }

    private void EnsureStarted(ref AnimationMetaData meta, string code, float speed)
    {
        meta ??= MetaFor(code);
        meta.AnimationSpeed = speed;
        if (!engine.AnimManager.IsAnimationActive(meta.Animation)) engine.AnimManager.StartAnimation(meta);
    }

    // =====================================================================
    //  Per frame / per tick
    // =====================================================================

    public void OnRenderFrame(float dt)
    {
        if (dt <= 0f || engine.AnimManager?.Animator == null) return;
        EngineParts parts = engine.Config.Parts;

        // Ground distance moved along our heading this frame, after collisions and slopes:
        // works the same for the driver, a passenger and a spectator watching the interpolated
        // position. Its smoothed rate is the observed speed.
        float moved = 0f;
        if (havePrev)
        {
            Vec3f fwd = EntityTractionEngine.Forward(engine.Pos.Yaw);
            moved = (float)((engine.Pos.X - prevX) * fwd.X + (engine.Pos.Z - prevZ) * fwd.Z);
            if (Math.Abs(moved) > MaxStep) moved = 0f; // teleport
            observedSpeed += (moved / dt - observedSpeed) * Math.Min(1f, dt * 8f);
        }
        prevX = engine.Pos.X; prevZ = engine.Pos.Z; havePrev = true;

        bool moving = Math.Abs(observedSpeed) >= StopSpeed;
        // Out of gear the engine runs in place: the crank turns at its revs, the wheels don't.
        float neutralRevs = engine.VisualNeutralRevs;
        bool cranking = moving || neutralRevs > 0f;
        stoppedFor = cranking ? 0f : stoppedFor + dt;

        // Road wheels roll by the distance actually moved (art guide p.5): the clip sits at
        // speed 0 and we advance its frame ourselves, so the rims never slip against the ground,
        // never spin against a wall, and keep their angle while parked. TravelAnimPerBlock is
        // clipFrames / (30 * loop distance), so 30 * it is frames per block.
        EnsureStarted(ref travelMeta, parts.TravelClip, 0f);
        RunningAnimation travel = State(travelMeta);
        if (travel != null)
        {
            travel.CurrentFrame = GameMath.Mod(travel.CurrentFrame + moved * 30f * engine.Config.TravelAnimPerBlock,
                travel.Animation.QuantityFrames);
            FullWeight(travel);
        }

        // Crank: runs while moving, or while idling out of gear; out of gear, full revs turn it
        // as fast as top speed in gear would. On stop it's held where it is at speed 0, never
        // stopped: stopping a clip snaps crank, rods and governor back to frame 0. SteamVehicle
        // counts a zero-speed clip as stopped, so the cylinder drains still fire on start/stop.
        if (cranking)
        {
            float crankSpeed = moving
                ? observedSpeed * engine.Config.TravelAnimPerBlock * engine.Config.CrankPerTravel
                : neutralRevs * FullCrankSpeed;
            EnsureStarted(ref steamMeta, parts.SteamClip, crankSpeed);
        }
        else if (stoppedFor >= StopDelay && steamMeta != null)
        {
            steamMeta.AnimationSpeed = 0f;
        }
        FullWeight(State(steamMeta));

        // Steering pose.
        steerMeta ??= MetaFor(EngineShape.SteerAnim);
        steerMeta.AnimationSpeed = 0f;
        if (!engine.AnimManager.IsAnimationActive(EngineShape.SteerAnim)) engine.AnimManager.StartAnimation(steerMeta);
        RunningAnimation steer = State(steerMeta);
        if (steer != null)
        {
            steer.CurrentFrame = (GameMath.Clamp(engine.VisualSteer, -1f, 1f) * -0.5f + 0.5f) * EngineShape.SteerFrames;
            FullWeight(steer);
        }

        UpdateChuff();
    }

    /// <summary>One exhaust chuff per beat of the steam clip (four per cycle), so the sound
    /// stays on the same frames as SteamVehicle's exhaust puffs.</summary>
    private void UpdateChuff()
    {
        RunningAnimation steam = State(steamMeta);
        if (steam == null || !steam.Active || steamMeta.AnimationSpeed == 0f)
        {
            lastBeat = -1;
            return;
        }
        int beat = (int)(steam.CurrentFrame / SteamData.BeatFrames);
        if (lastBeat >= 0 && beat != lastBeat)
        {
            float work = Math.Min(1f, Math.Max(Math.Abs(observedSpeed) / engine.Config.TopSpeed, engine.VisualNeutralRevs));
            capi.World.PlaySoundAt(chuffSound, engine.Pos.X, engine.Pos.Y + 1, engine.Pos.Z, null,
                0.85f + 0.3f * work, 24f, 0.25f + 0.35f * work);
        }
        lastBeat = beat;
    }

    public void OnGameTick(float dt)
    {
        UpdateFireLoop(engine.IsBurning);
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
