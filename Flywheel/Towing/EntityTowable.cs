/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using Flywheel.Engine;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace Flywheel.Towing;

/// <summary>
/// Base for anything a traction engine tows (plows and seed drills now; harvesters and carts
/// later). This is also the implement interface the engine and hotkeys use (the handoff's
/// IImplement): <see cref="Model"/> (label), <see cref="StatusText"/>, <see cref="ToggleImplement"/>
/// (lower and transport keys), <see cref="OpenImplementGui"/>, <see cref="WorkLoad"/> and
/// <see cref="SpeedMult"/>, so nothing outside special-cases one kind of implement.
/// Owns the hitch state, the trailer kinematics (<see cref="TowLink"/>), physics on/off and the
/// lazy re-linking of a saved pair.
///
/// <para><b>Who simulates what.</b> The towed pose is computed on every side from the engine's
/// pose (which the driver's client simulates and everyone else interpolates) plus the
/// implement's yaw. The server is authoritative for that yaw and sends it in the normal entity
/// position packets; clients integrate the same kinematics every frame and blend the server's
/// yaw in over <see cref="CorrectionSeconds"/> when they drift past <see cref="DeadbandRad"/>.</para>
///
/// <para><b>Persistence.</b> <see cref="AttrTowedBy"/> here and
/// <see cref="EntityTractionEngine.AttrTowing"/> on the engine. Both re-link on the first tick
/// both are loaded. If the partner is still missing <see cref="PartnerTimeoutSec"/> seconds after
/// every chunk around us is loaded, the server unhitches cleanly.</para>
/// </summary>
public abstract class EntityTowable : Entity, IRenderer, ITowConstraint
{
    /// <summary>Long: EntityId of the engine towing this. 0 = unhitched. Saved and synced.</summary>
    public const string AttrTowedBy = "flywheel:towedBy";

    public const float PartnerTimeoutSec = 5f;
    /// <summary>A pin jump longer than this (blocks) is a teleport: snap instead of following.</summary>
    private const double MaxPinJump = 3.0;
    private const float CorrectionSeconds = 0.15f;
    /// <summary>Server yaw differences below this are lag, not drift: the server's yaw is a
    /// little older than ours, so chasing it would make the implement trail its own pin.</summary>
    private const double DeadbandRad = 2.0 * Math.PI / 180.0;
    /// <summary>Larger differences snap at once.</summary>
    private const double SnapRad = 20.0 * Math.PI / 180.0;
    /// <summary>Seconds over which the pin's forward speed is smoothed (position updates are lumpy).</summary>
    private const float SpeedSmoothing = 0.3f;

    protected ICoreClientAPI capi;
    protected ICoreServerAPI sapi;

    /// <summary>Pin and eye geometry; the pin is set from the engine when the pair links.</summary>
    public TowLink Link { get; protected set; } = new TowLink();

    /// <summary>Size class; only the same size hitches (the pin heights only line up per size).</summary>
    public abstract string TowSize { get; }
    /// <summary>Model name for messages ("P-3").</summary>
    public abstract string Model { get; }
    /// <summary>One line for the engine's hover info and boiler GUI ("P-3 · Working · cutting").</summary>
    public abstract string StatusText { get; }
    public abstract HitchLimits Limits { get; }
    /// <summary>Blocks from the drawpin within which a failed hitch explains why.</summary>
    public virtual double HitchHintRange => 3.0;

    /// <summary>Extra steam load on the engine (0..1) while working.</summary>
    public virtual float WorkLoad => 0f;
    /// <summary>Engine top speed multiplier while working.</summary>
    public virtual float SpeedMult => 1f;

    /// <summary>Degrees the shape is turned so its front is +X (the kits' art faces −X: 180).</summary>
    protected virtual float ModelYawOffsetDeg => 0f;

    /// <summary>Server: the lower key (<paramref name="lower"/>) or the transport key, from the
    /// driver's seat or the implement's own GUI. Implementations check their own rules and tell
    /// <paramref name="by"/> when they refuse.</summary>
    public abstract void ToggleImplement(bool lower, IServerPlayer by);

    /// <summary>Both sides: open this implement's own GUI for <paramref name="player"/>, if it has one.</summary>
    public virtual bool OpenImplementGui(EntityPlayer player) => false;

    public long TowedById => WatchedAttributes.GetLong(AttrTowedBy, 0);
    public bool IsHitched => TowedById != 0;
    /// <summary>The engine, once both ends are loaded and linked; null otherwise.</summary>
    public EntityTractionEngine Tractor { get; private set; }

    /// <summary>Signed blocks the eye moved along the implement's heading in the last tow step.</summary>
    public double LastForwardBlocks { get; private set; }
    /// <summary>Smoothed pin speed along the implement's heading, blocks/s (negative reversing).</summary>
    public double PinForwardSpeed { get; private set; }
    /// <summary>Bumped whenever the motion history breaks (hitch change, teleport) so animators reset.</summary>
    public int MotionEpoch { get; private set; }

    private double towYaw;
    private bool havePin;
    private double pinX, pinY, pinZ;
    private double correction;
    private float correctionLeft;
    private float partnerMissing;

    public override bool IsInteractable => true;
    public double RenderOrder => 0.5; // after the engine moves (its renderer and interpolation are 0)
    public int RenderRange => 999;

    // =====================================================================
    //  Lifecycle
    // =====================================================================

    public override void Initialize(EntityProperties properties, ICoreAPI api, long inChunkIndex3d)
    {
        base.Initialize(properties, api, inChunkIndex3d);
        capi = api as ICoreClientAPI;
        sapi = api as ICoreServerAPI;
        towYaw = Pos.Yaw;
        if (IsHitched) SetPhysics(false);
        capi?.Event.RegisterRenderer(this, EnumRenderStage.Before, "flywheel-towable");
    }

    public override void OnEntityDespawn(EntityDespawnData despawn)
    {
        base.OnEntityDespawn(despawn);
        Tractor?.DetachTowed(this);
        Tractor = null;
        capi?.Event.UnregisterRenderer(this, EnumRenderStage.Before);
    }

    public void Dispose() { }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Shape, Shape> ShapeCache = new();

    /// <summary>
    /// Turn the model by <see cref="ModelYawOffsetDeg"/> with a pivot element, as the engines do
    /// (<see cref="EngineShape"/>). Not the JSON <c>shape.rotateY</c>: the 1.22 renderer applies
    /// that both when tesselating and in the model matrix, so 180 became 360 and the implement was
    /// drawn back to front, its eye where the code puts the tail.
    /// </summary>
    protected override void OnTesselation(ref Shape entityShape, string shapePathForLogging, ref bool shapeIsCloned)
    {
        if (entityShape != null && ModelYawOffsetDeg != 0f)
        {
            Shape source = entityShape;
            Shape prepared;
            lock (ShapeCache)
            {
                if (!ShapeCache.TryGetValue(source, out prepared))
                {
                    prepared = source.Clone();
                    EngineShape.AddYawPivot(prepared, ModelYawOffsetDeg);
                    ShapeCache.Add(source, prepared);
                }
            }
            entityShape = prepared;
            shapeIsCloned = true;
        }
        base.OnTesselation(ref entityShape, shapePathForLogging, ref shapeIsCloned);
    }

    /// <summary>Warn when the client shape sets rotateY (see <see cref="OnTesselation"/>).</summary>
    protected void WarnShapeRotation(EntityProperties properties)
    {
        float shapeRot = properties.Client?.Shape?.rotateY ?? 0f;
        if (Math.Abs(shapeRot) > 0.01f)
        {
            Api.Logger.Warning("[Flywheel] {0}: shape rotateY {1} should be 0 (the 1.22 renderer applies it twice; " +
                "modelYawOffsetDeg turns the model instead). It will be drawn turned from where it works.",
                Code, shapeRot);
        }
    }

    /// <summary>Whether a click at <paramref name="hitPosition"/> (as OnInteract gets it: relative to
    /// our position) landed within <paramref name="radius"/> blocks of the hitch eye, horizontally.</summary>
    protected bool NearEye(Vec3d hitPosition, double radius)
    {
        if (hitPosition == null) return false;
        Vec3d eye = EyeWorld();
        double hx = Pos.X + hitPosition.X, hz = Pos.Z + hitPosition.Z;
        return (hx - eye.X) * (hx - eye.X) + (hz - eye.Z) * (hz - eye.Z) <= radius * radius;
    }

    public override void OnGameTick(float dt)
    {
        base.OnGameTick(dt);
        ResolveTractor(dt);
        if (sapi != null)
        {
            if (Tractor != null) TowStep(dt);
            else if (!IsHitched)
            {
                Unstick();
                if (OnGround) { Pos.Motion.X = 0; Pos.Motion.Z = 0; } // parked: don't slide
            }
            OnServerTick(dt);
        }
        else
        {
            OnClientTick(dt);
        }
    }

    /// <summary>Client: follow the engine every frame (after it has moved), then animate.</summary>
    public void OnRenderFrame(float dt, EnumRenderStage stage)
    {
        if (capi == null || capi.IsGamePaused) return;
        if (Tractor != null) TowStep(dt);
        OnClientFrame(dt);
    }

    protected virtual void OnServerTick(float dt) { }
    protected virtual void OnClientTick(float dt) { }
    protected virtual void OnClientFrame(float dt) { }
    /// <summary>Both sides, when the pair links or unlinks (load, hitch, unhitch).</summary>
    protected virtual void OnLinkChanged() { }

    // =====================================================================
    //  Linking
    // =====================================================================

    private static bool Gone(Entity e) => e == null || !e.Alive || e.State == EnumEntityState.Despawned;

    private void ResolveTractor(float dt)
    {
        long id = TowedById;
        if (id == 0)
        {
            if (Tractor != null) Unlink();
            return;
        }
        if (Tractor != null && Tractor.EntityId == id && !Gone(Tractor) && Tractor.TowingId == EntityId)
        {
            partnerMissing = 0;
            return;
        }
        if (Tractor != null) Unlink();

        if (World.GetEntityById(id) is EntityTractionEngine engine && !Gone(engine) && engine.TowingId == EntityId)
        {
            LinkTo(engine);
            return;
        }

        // Server: only a partner that is really gone (its area is loaded and it isn't there)
        // ends the hitch; an unloaded neighbouring chunk just waits.
        if (sapi != null && NeighbourhoodLoaded())
        {
            partnerMissing += dt;
            if (partnerMissing >= PartnerTimeoutSec)
            {
                World.Logger.Notification("[Flywheel] {0} {1} at {2}: engine {3} is missing; unhitched.",
                    Code, EntityId, Pos.AsBlockPos, id);
                WatchedAttributes.SetLong(AttrTowedBy, 0);
                partnerMissing = 0;
                SetPhysics(true);
            }
        }
    }

    /// <summary>Every chunk within 8 blocks is loaded (the partner is never further away).</summary>
    protected bool NeighbourhoodLoaded()
    {
        var ba = World.BlockAccessor;
        for (int dx = -8; dx <= 8; dx += 16)
        for (int dz = -8; dz <= 8; dz += 16)
        {
            if (ba.GetChunkAtBlockPos(new BlockPos((int)Pos.X + dx, (int)Pos.Y, (int)Pos.Z + dz, Pos.Dimension)) == null) return false;
        }
        return true;
    }

    private void LinkTo(EntityTractionEngine engine)
    {
        Tractor = engine;
        var (px, py, pz) = engine.DrawpinLocal;
        Link.PinX = px; Link.PinY = py; Link.PinZ = pz;
        engine.AttachTowed(this);
        partnerMissing = 0;
        havePin = false;
        correction = 0; correctionLeft = 0;
        MotionEpoch++;
        SetPhysics(false);
        OnLinkChanged();
    }

    private void Unlink()
    {
        Tractor?.DetachTowed(this);
        Tractor = null;
        havePin = false;
        PinForwardSpeed = 0;
        LastForwardBlocks = 0;
        MotionEpoch++;
        if (!IsHitched) SetPhysics(true);
        OnLinkChanged();
    }

    /// <summary>Server: hitch to <paramref name="engine"/> (validated by the caller). The implement
    /// snaps onto the pin, keeping its yaw if that's inside the articulation limit.</summary>
    public void Hitch(EntityTractionEngine engine)
    {
        if (sapi == null || engine == null) return;
        WatchedAttributes.SetLong(AttrTowedBy, engine.EntityId);
        engine.WatchedAttributes.SetLong(EntityTractionEngine.AttrTowing, EntityId);
        if (Tractor != null) Unlink();
        towYaw = Pos.Yaw;
        LinkTo(engine);
        towYaw = Link.Clamp(engine.Pos.Yaw, towYaw);
        TowStep(0f);
    }

    /// <summary>Server: unhitch where it stands and go back on physics.</summary>
    public void Unhitch()
    {
        if (sapi == null) return;
        EntityTractionEngine engine = Tractor ?? World.GetEntityById(TowedById) as EntityTractionEngine;
        if (engine != null && engine.TowingId == EntityId) engine.WatchedAttributes.SetLong(EntityTractionEngine.AttrTowing, 0);
        WatchedAttributes.SetLong(AttrTowedBy, 0);
        Unlink();
        Pos.Motion.Set(0, 0, 0);
        Unstick();
    }

    /// <summary>Highest an embedded implement is lifted in one go, blocks.</summary>
    private const double MaxUnstick = 2.0;
    private const double UnstickStep = 1.0 / 16;

    /// <summary>
    /// Server: lift an unhitched implement out of terrain its collision box overlaps. Hitched, it
    /// rides at the drawpin's height, which is the engine's: on 15/16-tall farmland, or with the
    /// engine on higher ground, that leaves the box a little inside the soil when it's let go, and
    /// vanilla collision never pushes an entity out of a block it already overlaps, so gravity took
    /// it straight down through the ground. Also frees implements that sank before this fix.
    /// </summary>
    protected void Unstick()
    {
        if (CollisionBox == null) return;
        var tester = World.CollisionTester;
        IBlockAccessor ba = World.BlockAccessor;
        var at = new Vec3d(Pos.X, Pos.Y, Pos.Z);
        if (!tester.IsColliding(ba, CollisionBox, at, false)) return;
        for (double lift = UnstickStep; lift <= MaxUnstick + 1e-9; lift += UnstickStep)
        {
            at.Y = Pos.Y + lift;
            if (tester.IsColliding(ba, CollisionBox, at, false)) continue;
            Pos.Y = at.Y;
            Pos.Motion.Y = 0;
            PositionBeforeFalling.Set(Pos.X, Pos.Y, Pos.Z);
            return;
        }
    }

    /// <summary>Hitched implements ride the pin: no gravity, no collisions of their own.</summary>
    protected void SetPhysics(bool on)
    {
        foreach (var behavior in SidedProperties?.Behaviors ?? new System.Collections.Generic.List<EntityBehavior>())
        {
            if (behavior is EntityBehaviorPassivePhysics physics) physics.Ticking = on;
        }
        Pos.Motion.Set(0, 0, 0);
    }

    // =====================================================================
    //  Kinematics
    // =====================================================================

    /// <summary>The engine moved: follow it. Sets our position and yaw from the pin.</summary>
    private void TowStep(float dt)
    {
        EntityTractionEngine engine = Tractor;
        double engineYaw = engine.Pos.Yaw;
        var (px, py, pz) = Link.PinWorld(engine.Pos.X, engine.Pos.Y, engine.Pos.Z, engineYaw);

        double moved = 0;
        double jump2 = (px - pinX) * (px - pinX) + (pz - pinZ) * (pz - pinZ);
        if (!havePin || jump2 > MaxPinJump * MaxPinJump)
        {
            towYaw = Link.Clamp(engineYaw, towYaw);
            if (havePin) MotionEpoch++;
            havePin = true;
        }
        else
        {
            double yaw = Link.Step(engineYaw, towYaw, pinX, pinZ, px, pz);
            if (correctionLeft > 0f && dt > 0f)
            {
                double part = correction * Math.Min(1f, dt / correctionLeft);
                yaw = Link.Clamp(engineYaw, yaw + part);
                correction -= part;
                correctionLeft -= dt;
            }
            var (fx, fz) = TowLink.Forward(yaw);
            moved = (px - pinX) * fx + (pz - pinZ) * fz;
            towYaw = yaw;
        }
        pinX = px; pinY = py; pinZ = pz;
        LastForwardBlocks = moved;
        if (dt > 0f) PinForwardSpeed += (moved / dt - PinForwardSpeed) * Math.Min(1f, dt / SpeedSmoothing);
        ApplyPose();
    }

    private void ApplyPose()
    {
        var (ox, oy, oz) = Link.TowedOrigin(pinX, pinY, pinZ, towYaw);
        Pos.SetPos(ox, oy, oz);
        Pos.Yaw = (float)towYaw;
        Pos.Motion.Set(0, 0, 0);
    }

    /// <summary>Client: a position packet just overwrote our pose. Take the server's yaw as a
    /// correction (blended, past the dead band), then put our own pose back.</summary>
    public override void OnReceivedServerPos(bool isTeleport)
    {
        double serverYaw = Pos.Yaw;
        base.OnReceivedServerPos(isTeleport);
        if (Tractor == null || !havePin)
        {
            towYaw = serverYaw;
            return;
        }
        double d = TowLink.Wrap(serverYaw - towYaw);
        if (isTeleport || Math.Abs(d) > SnapRad)
        {
            towYaw = serverYaw;
            correction = 0; correctionLeft = 0;
        }
        else if (Math.Abs(d) > DeadbandRad)
        {
            correction = d - Math.Sign(d) * DeadbandRad;
            correctionLeft = CorrectionSeconds;
        }
        ApplyPose();
    }

    // =====================================================================
    //  ITowConstraint (read by the engine's DriveController)
    // =====================================================================

    public float LimitYawRateDeg(float dt, float speed, float yawRateDeg, out bool jackknifed)
    {
        jackknifed = false;
        if (Tractor == null || !havePin) return yawRateDeg;
        double rate = Link.LimitYawRate(Tractor.Pos.Yaw, towYaw, speed, yawRateDeg * GameMath.DEG2RAD, dt, out jackknifed);
        return (float)(rate * GameMath.RAD2DEG);
    }

    /// <summary>Current articulation (our yaw − the engine's), degrees; 0 unhitched.</summary>
    public double ArticulationDeg => Tractor == null ? 0 : TowLink.Articulation(Tractor.Pos.Yaw, towYaw) * GameMath.RAD2DEG;

    /// <summary>World position of this implement's hitch eye.</summary>
    public Vec3d EyeWorld()
    {
        var (x, y, z) = Link.EyeWorld(Pos.X, Pos.Y, Pos.Z, Pos.Yaw);
        return new Vec3d(x, y, z);
    }

    public override bool CanCollect(Entity byEntity) => false;
    public override bool ReceiveDamage(DamageSource damageSource, float damage) => false;
}
