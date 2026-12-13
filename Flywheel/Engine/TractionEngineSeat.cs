/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace Flywheel.Engine;

/// <summary>
/// Footplate seat. Positions come from the shape's attachment points (ap-seat-driver,
/// ap-seat-passenger) through the vanilla rideable-seat math, so no AP-less overrides are
/// needed as long as the shape follows the contract in docs/DESIGN.md.
/// </summary>
public class TractionEngineSeat : EntityRideableSeat
{
    /// <summary>Mountable class name stored in the rider's save data, so a rider stays
    /// mounted across save/load. Registered in <see cref="FlywheelModSystem"/>.</summary>
    public const string MountableClass = "flywheel-tractionengine";

    public TractionEngineSeat(IMountable mountable, string seatId, SeatConfig config)
        : base(mountable, seatId, config)
    {
        RideableClassName = MountableClass;
    }

    // Drivers stand on the footplate: the vanilla rideable's AngleMode is fine,
    // and no seated animation is suggested (SuggestedAnimation resolves to null).
}
