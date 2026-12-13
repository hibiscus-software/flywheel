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
/// Client-only sound for one traction engine. The sounds are synthesized by
/// tools/make_sounds.py (see there for what each is made of).
///
/// One-shots follow the crank, so they line up with the exhaust puffs and the motion on screen:
/// a chuff up the chimney on every beat of the "steam" clip, hard when working and soft when
/// coasting, and a knock from the motion between beats. Loops follow what every client already
/// has: the running gear with the crank's revs, the wheels with ground speed, the boiler's simmer
/// with pressure, the safety valves' roar while they're lifted, and the fire while it's lit. The
/// drain cocks blow when the crank starts or stops. Every pitch is scaled by
/// <see cref="EngineConfig.SoundPitch"/>: small engines sound lighter, large ones deeper.
/// </summary>
public sealed class EngineAudio : IDisposable
{
    private const string Dir = "flywheel:sounds/engine/";
    private const int ChuffVariants = 4, ClankVariants = 3;

    private readonly EntityTractionEngine engine;
    private readonly ICoreClientAPI capi;
    private readonly Random rand = new Random();
    private readonly float pitch;

    private readonly Loop fire, simmer, motion, roll, safety;
    private bool reliefOpen;
    private int lastChuff = -1, lastClank = -1;

    public EngineAudio(EntityTractionEngine engine, ICoreClientAPI capi, AssetLocation fireSound)
    {
        this.engine = engine;
        this.capi = capi;
        pitch = engine.Config.SoundPitch;
        fire = new Loop(capi, fireSound, 16f);
        simmer = new Loop(capi, new AssetLocation(Dir + "simmer"), 16f);
        motion = new Loop(capi, new AssetLocation(Dir + "motion"), 24f);
        roll = new Loop(capi, new AssetLocation(Dir + "roll"), 20f);
        safety = new Loop(capi, new AssetLocation(Dir + "safety"), 48f);
    }

    private float Pressure => engine.WatchedAttributes.GetFloat(SteamVehicle.PressureKey, 0f);
    private float Load => GameMath.Clamp(engine.WatchedAttributes.GetFloat(SteamVehicle.LoadKey, 0f), 0f, 1f);

    /// <summary>Where the exhaust leaves: the chimney top, near the front.</summary>
    private Vec3d Chimney()
    {
        Vec3f fwd = EntityTractionEngine.Forward(engine.Pos.Yaw);
        double ahead = engine.Config.Length * 0.3;
        return new Vec3d(engine.Pos.X + fwd.X * ahead, engine.Pos.Y + engine.Config.BodyHeight + 0.6, engine.Pos.Z + fwd.Z * ahead);
    }

    private int Pick(int count, ref int last)
    {
        if (last < 0)
        {
            last = rand.Next(count);
            return last + 1;
        }
        int n = rand.Next(count - 1);
        if (n >= last) n++; // never the same variant twice running
        last = n;
        return n + 1;
    }

    private float Jitter(float amount) => 1f + (float)(rand.NextDouble() * 2 - 1) * amount;

    /// <summary>One exhaust beat. <paramref name="revs"/> is the crank rate, 0..1 of full.</summary>
    public void Chuff(float revs)
    {
        // Working hard, the beat barks; coasting with the regulator shut it's a soft sigh.
        // Weak steam makes a weak beat whatever the load.
        float steam = 0.35f + 0.65f * GameMath.Clamp(Pressure, 0f, 1f);
        float work = Math.Max(Load, 0.15f);
        float volume = GameMath.Clamp((0.3f + 0.7f * work) * steam, 0.05f, 1f);
        // Faster beats are a touch sharper (shorter cut-off, less time to swell).
        float p = pitch * (0.97f + 0.08f * GameMath.Clamp(revs, 0f, 1f)) * Jitter(0.03f);
        Vec3d at = Chimney();
        capi.World.PlaySoundAt(new AssetLocation(Dir + "chuff" + Pick(ChuffVariants, ref lastChuff)),
            at.X, at.Y, at.Z, null, p, 48f, volume);
    }

    /// <summary>The motion's knock at a dead centre, between beats.</summary>
    public void Knock(float revs)
    {
        float volume = 0.18f + 0.17f * GameMath.Clamp(revs, 0f, 1f);
        capi.World.PlaySoundAt(new AssetLocation(Dir + "clank" + Pick(ClankVariants, ref lastClank)),
            engine.Pos.X, engine.Pos.Y + engine.Config.BodyHeight * 0.6, engine.Pos.Z, null, pitch * Jitter(0.05f), 20f, volume);
    }

    /// <summary>Drain cocks blowing as the crank starts (longer) or stops (shorter).</summary>
    public void Drain(bool starting)
    {
        float p = Pressure;
        if (p < 0.2f) return;
        Vec3d at = Chimney();
        capi.World.PlaySoundAt(new AssetLocation(Dir + "drain"), at.X, at.Y - engine.Config.BodyHeight * 0.6, at.Z, null,
            pitch * (starting ? 1f : 1.12f) * Jitter(0.04f), 24f, (starting ? 0.55f : 0.4f) * GameMath.Clamp(p, 0f, 1f));
    }

    /// <summary>Every frame. <paramref name="speed"/> is ground speed as a fraction of top speed,
    /// <paramref name="revs"/> the crank rate as a fraction of full (in or out of gear).</summary>
    public void Update(float dt, float speed, float revs)
    {
        Vec3f pos = engine.Pos.XYZ.ToVec3f();
        Vec3d chimney = Chimney();
        var top = new Vec3f((float)chimney.X, (float)chimney.Y, (float)chimney.Z);
        float pressure = Pressure;
        speed = GameMath.Clamp(Math.Abs(speed), 0f, 1f);
        revs = GameMath.Clamp(revs, 0f, 1f);

        if (pressure >= SteamData.OpenAt) reliefOpen = true;
        else if (pressure <= SteamData.CloseAt) reliefOpen = false;

        fire.Update(dt, engine.IsBurning ? 0.35f : 0f, 1f, pos, 1f);
        // Below a third of working pressure the water just steams quietly.
        simmer.Update(dt, GameMath.Clamp((pressure - 0.3f) / 0.7f, 0f, 1f) * 0.22f, pitch * (0.9f + 0.15f * pressure), pos, 1.5f);
        motion.Update(dt, revs > 0.005f ? 0.12f + 0.38f * revs : 0f, pitch * (0.7f + 0.6f * revs), pos, 4f);
        roll.Update(dt, speed > 0.005f ? 0.1f + 0.4f * speed : 0f, 0.8f + 0.4f * speed, pos, 4f);
        safety.Update(dt, reliefOpen ? 0.75f : 0f, pitch * (0.95f + 0.1f * GameMath.Clamp((pressure - 1f) * 3f, 0f, 1f)), top, reliefOpen ? 2.5f : 1.2f);
    }

    public void Dispose()
    {
        fire.Dispose();
        simmer.Dispose();
        motion.Dispose();
        roll.Dispose();
        safety.Dispose();
    }

    /// <summary>A looping sound that is only loaded while audible, gliding to its target volume
    /// and pitch rather than stepping.</summary>
    private sealed class Loop : IDisposable
    {
        private readonly ICoreClientAPI capi;
        private readonly AssetLocation location;
        private readonly float range;
        private ILoadedSound sound;
        private float volume, pitch = 1f;

        public Loop(ICoreClientAPI capi, AssetLocation location, float range)
        {
            this.capi = capi;
            this.location = location;
            this.range = range;
        }

        /// <param name="rate">How fast the volume follows its target, per second.</param>
        public void Update(float dt, float targetVolume, float targetPitch, Vec3f position, float rate)
        {
            volume += (targetVolume - volume) * Math.Min(1f, dt * rate);
            pitch += (targetPitch - pitch) * Math.Min(1f, dt * 4f);
            if (sound == null)
            {
                if (targetVolume < 0.01f) return;
                sound = capi.World.LoadSound(new SoundParams
                {
                    Location = location,
                    ShouldLoop = true,
                    DisposeOnFinish = false,
                    Position = position,
                    Range = range,
                    Volume = 0f,
                    Pitch = targetPitch,
                    SoundType = EnumSoundType.Sound,
                });
                if (sound == null) return;
                pitch = targetPitch;
                // Start each engine's loops at a random point so two engines don't phase.
                sound.Start();
                sound.PlaybackPosition = (float)(capi.World.Rand.NextDouble() * Math.Max(0f, sound.SoundLengthSeconds - 0.05f));
            }
            if (targetVolume < 0.01f && volume < 0.01f)
            {
                Dispose();
                return;
            }
            sound.SetVolume(volume);
            sound.SetPitch(pitch);
            sound.SetPosition(position);
        }

        public void Dispose()
        {
            if (sound == null) return;
            sound.Stop();
            sound.Dispose();
            sound = null;
            volume = 0f;
        }
    }
}
