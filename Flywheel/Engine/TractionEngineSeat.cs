/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace Flywheel.Engine;

/// <summary>
/// Driver's seat. The position comes from the shape's <c>seat</c> attachment point through the
/// vanilla rideable-seat math, nudged by the seat's <c>riderOffset</c> in the entity JSON onto the
/// front edge of the coal bunker. The rider sits there in the player's "sitflooredge" pose (legs
/// hanging over the footplate), or whatever the seat's <c>animation</c> names. Vanilla only
/// suggests a seat pose for animal rideables, so we start and report it ourselves, as the boat
/// seat does.
/// </summary>
public class TractionEngineSeat : EntityRideableSeat
{
    /// <summary>Mountable class name stored in the rider's save data, so a rider stays
    /// mounted across save/load. Registered in <see cref="FlywheelModSystem"/>.</summary>
    public const string MountableClass = "flywheel-tractionengine";

    public const string DefaultAnimation = "sitflooredge";

    public TractionEngineSeat(IMountable mountable, string seatId, SeatConfig config)
        : base(mountable, seatId, config)
    {
        RideableClassName = MountableClass;
    }

    private string SitAnimation => string.IsNullOrEmpty(config.Animation) ? DefaultAnimation : config.Animation;

    public override AnimationMetaData SuggestedAnimation
    {
        get
        {
            AnimationMetaData meta = null;
            Passenger?.Properties?.Client?.AnimationsByMetaCode?.TryGetValue(SitAnimation, out meta);
            return meta;
        }
    }

    public override void DidMount(EntityAgent entityAgent)
    {
        base.DidMount(entityAgent);
        entityAgent.AnimManager?.StartAnimation(SitAnimation);
    }

    public override void DidUnmount(EntityAgent entityAgent)
    {
        entityAgent.AnimManager?.StopAnimation(SitAnimation);
        base.DidUnmount(entityAgent);
    }
}
