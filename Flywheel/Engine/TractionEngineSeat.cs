/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using System.Reflection;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Flywheel.Engine;

/// <summary>
/// Driver's seat. The position comes from the shape's <c>seat</c> attachment point, which the art
/// puts on top of the seat cushion, through the vanilla rideable-seat math (<c>riderOffset</c> is
/// zero). The rider sits there in the player's "sitboatidle" pose, or whatever the seat's
/// <c>animation</c> names. Vanilla only suggests a seat pose for animal rideables, so we start
/// and report it ourselves, as the boat seat does.
///
/// Not "sitflooredge": it plays the "sitidle" clip, which the player's own floor-sitting logic
/// stops every tick unless the player is sitting on a block edge, so the rider would stand.
///
/// Facing: vanilla takes the rider's yaw from entity yaw plus the attachment point's own
/// RotationY. The point was authored in the art's native frame, which doesn't include the yaw
/// pivot <see cref="EngineShape"/> wraps the model in, so we add that turn here or the rider
/// sits facing backwards. A player's Pos.Yaw looks along (sin, cos), the opposite of the engine's
/// Forward(yaw), so entity yaw plus that half turn faces the chimney.
///
/// On mount the local player's camera is turned to face forward too (see <see cref="DidMount"/>).
/// </summary>
public class TractionEngineSeat : EntityRideableSeat
{
    /// <summary>Mountable class name stored in the rider's save data, so a rider stays
    /// mounted across save/load. Registered in <see cref="FlywheelModSystem"/>.</summary>
    public const string MountableClass = "flywheel-tractionengine";

    public const string DefaultAnimation = "sitboatidle";

    public TractionEngineSeat(IMountable mountable, string seatId, SeatConfig config)
        : base(mountable, seatId, config)
    {
        RideableClassName = MountableClass;
    }

    private string SitAnimation => string.IsNullOrEmpty(config.Animation) ? DefaultAnimation : config.Animation;

    public override EntityPos SeatPosition
    {
        get
        {
            // The base getter rebuilds the pose (yaw included) on every call, so adding is safe.
            EntityPos pos = base.SeatPosition;
            if (Entity is EntityTractionEngine engine)
            {
                pos.Yaw += engine.Config.ModelYawOffsetDeg * GameMath.DEG2RAD;
            }
            return pos;
        }
    }

    public override AnimationMetaData SuggestedAnimation
    {
        get
        {
            AnimationMetaData meta = null;
            Passenger?.Properties?.Client?.AnimationsByMetaCode?.TryGetValue(SitAnimation, out meta);
            return meta;
        }
    }

    /// <summary>Fallback only: how long the vanilla mount push needs to settle.</summary>
    private const int FaceForwardDelayMs = 400;

    /// <summary>ClientMain's private last-mount-angles field (see <see cref="DidMount"/>).</summary>
    private static readonly FieldInfo PrevMountAnglesField =
        Type.GetType("Vintagestory.Client.NoObf.ClientMain, VintagestoryLib")
            ?.GetField("prevMountAngles", BindingFlags.Instance | BindingFlags.NonPublic);

    public override void DidMount(EntityAgent entityAgent)
    {
        base.DidMount(entityAgent);
        entityAgent.AnimManager?.StartAnimation(SitAnimation);

        // In first person the client keeps your camera yaw on mount, then turns it by the
        // difference between the seat yaw and the mount angle it last remembered (zero on a fresh
        // login), so you'd land looking anywhere and then get swung around. Reset that memory to
        // the seat yaw and look ahead now, so there's no swing at all. It's a private field: if a
        // game update renames it, fall back to looking ahead once the swing has settled.
        if (entityAgent.World.Api is ICoreClientAPI capi && capi.World.Player?.Entity == entityAgent)
        {
            if (PrevMountAnglesField?.GetValue(capi.World) is Vec3f prev)
            {
                prev.Y = SeatPosition.Yaw;
                FaceForward(capi, entityAgent);
            }
            else
            {
                capi.Event.RegisterCallback(_ => FaceForward(capi, entityAgent), FaceForwardDelayMs);
            }
        }
    }

    private void FaceForward(ICoreClientAPI capi, EntityAgent rider)
    {
        if (Passenger != rider && Passenger != null) return;
        float yaw = SeatPosition.Yaw;
        capi.Input.MouseYaw = yaw;
        rider.Pos.Yaw = yaw;
        rider.BodyYaw = yaw;
    }

    public override void DidUnmount(EntityAgent entityAgent)
    {
        entityAgent.AnimManager?.StopAnimation(SitAnimation);
        base.DidUnmount(entityAgent);
    }

    /// <summary>Clearance from the engine's side to the rider's centre, blocks: the player's
    /// half width (0.3) plus a margin, so the WalkableEntities hull can't catch them.</summary>
    private const double StepOffClearance = 0.55;

    /// <summary>
    /// Vanilla puts the rider 1 block left or right of the entity's centre, which is inside the
    /// hull of the medium (2.3 wide) and large (3.2 wide) engines: with WalkableEntities collision
    /// the player is then stuck in the model. Step off beside the footplate instead, clear of the
    /// footprint, on the side the player is looking toward; then the other side, then behind and
    /// in front. Each spot is tried at the engine's height and a block up or down.
    /// </summary>
    protected override void tryTeleportToFreeLocation()
    {
        if (Entity is not EntityTractionEngine engine || Passenger == null)
        {
            base.tryTeleportToFreeLocation();
            return;
        }

        IWorldAccessor world = Passenger.World;
        IBlockAccessor ba = world.BlockAccessor;
        EngineConfig cfg = engine.Config;
        double yaw = engine.Pos.Yaw;
        var (fx, fz) = Flywheel.Towing.TowLink.Forward(yaw);
        double lx = -fz, lz = fx; // one side; the other is its negation

        // How far along the engine the seat sits (the footplate), so you step off next to it.
        EntityPos seat = SeatPosition;
        double along = (seat.X - engine.Pos.X) * fx + (seat.Z - engine.Pos.Z) * fz;
        double side = cfg.Width / 2.0 + StepOffClearance;
        double end = cfg.Length / 2.0 + StepOffClearance;

        Vec3d look = EntityPos.GetViewVector(0f, Passenger.Pos.Yaw).ToVec3d();
        double first = look.X * lx + look.Z * lz >= 0 ? 1 : -1;

        var spots = new (double Along, double Lateral)[]
        {
            (along, first * side), (along, -first * side),
            (0, first * side), (0, -first * side),
            (-end, 0), (end, 0),
        };
        foreach (var (a, l) in spots)
        {
            foreach (double dy in new[] { 0.0, 1.0, -1.0 })
            {
                var at = new Vec3d(
                    engine.Pos.X + fx * a + lx * l,
                    Math.Floor(engine.Pos.Y + 0.5) + dy + 0.01,
                    engine.Pos.Z + fz * a + lz * l);
                Block below = ba.GetBlockRaw((int)Math.Floor(at.X), (int)Math.Floor(at.Y - 0.1), (int)Math.Floor(at.Z), BlockLayersAccess.MostSolid);
                if (!below.SideSolid[BlockFacing.UP.Index]) continue;
                if (world.CollisionTester.IsColliding(ba, Passenger.CollisionBox, at, false)) continue;
                Passenger.TeleportTo(at);
                return;
            }
        }
        base.tryTeleportToFreeLocation();
    }
}
