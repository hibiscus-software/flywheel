/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;

namespace Flywheel.Seeders;

/// <summary>What the operator asked the drill to be. Refilling is not a target: the server
/// derives it (see <see cref="SeederState.RefillWanted"/>).</summary>
public enum SeederTarget
{
    /// <summary>Lids shut, openers up, unfolded.</summary>
    Park = 0,
    /// <summary>Openers down, lids shut: sowing whenever it moves forward with seed.</summary>
    Sow = 1,
    /// <summary>For the road: the S-5 folds to 3 wide; the others are the same as Park.</summary>
    Transport = 2,
}

/// <summary>
/// Lid, lift and fold of one drill, ported from the seeder kit's sample driver (SeederDriver.Tick)
/// with its frame units and order of operations. Pure, and ticked on both sides: the server needs
/// it to gate sowing, clients to pose the clips. The server owns <see cref="Target"/> and the
/// refill flag; clients snap to the server's frames when they drift (<see cref="Reconcile"/>).
///
/// Interlock, one mechanism at a time, as in the kit: an unwanted lift goes up first, then
/// unwanted lids close, then the wings unfold or fold, then the lids open, then the lift lowers.
/// Reversing mid-stroke runs the same curve backwards.
/// </summary>
public sealed class SeederState
{
    /// <summary>Clip frames per second for every mechanism.</summary>
    public const double FramesPerSecond = 30;
    /// <summary>Lids fully open (1 s).</summary>
    public const double LidOpen = 30;
    /// <summary>Openers fully down (1.5 s).</summary>
    public const double LiftDown = 45;
    /// <summary>S-5 fully folded (4.3 s).</summary>
    public const double FoldFolded = 130;
    /// <summary>Client drift, as a fraction of a mechanism's range, beyond which the server's value wins.</summary>
    public const double SnapFraction = 0.15;

    /// <summary>Only the S-5 folds.</summary>
    public readonly bool Foldable;

    public SeederTarget Target = SeederTarget.Park;
    /// <summary>0 shut .. 30 open.</summary>
    public double Lid;
    /// <summary>0 raised .. 45 openers in the ground.</summary>
    public double Lift;
    /// <summary>0 open .. 130 folded (S-5).</summary>
    public double Fold;

    public SeederState(bool foldable)
    {
        Foldable = foldable;
    }

    public bool IsDown => Lift >= LiftDown;
    public bool IsFolded => Foldable && Fold >= FoldFolded;
    /// <summary>Down, lids shut, unfolded, and asked to sow: the pose sowing needs.</summary>
    public bool AtSowPose => Target == SeederTarget.Sow && Lift >= LiftDown && Lid <= 0 && Fold <= 0;
    /// <summary>Raised, shut and unfolded: may be picked up.</summary>
    public bool IsParked => Lift <= 0 && Lid <= 0 && Fold <= 0;

    /// <summary>
    /// Advance by <paramref name="dt"/> seconds. <paramref name="refill"/> is the server's derived
    /// refill flag (parked, stopped, hopper open in someone's GUI): it opens the lids.
    /// </summary>
    public void Tick(double dt, bool refill)
    {
        double advance = FramesPerSecond * Math.Clamp(dt, 0, 0.25);
        if (advance <= 0) return;
        bool road = Foldable && Target == SeederTarget.Transport;
        bool load = refill && Target == SeederTarget.Park;
        bool sow = Target == SeederTarget.Sow;

        if (Lift > 0 && !sow) Lift = Step(Lift, 0, advance);
        else if (Lid > 0 && !load) Lid = Step(Lid, 0, advance);
        else if (Fold > 0 && !road) Fold = Step(Fold, 0, advance);
        else if (road) Fold = Step(Fold, FoldFolded, advance);
        else if (load) Lid = Step(Lid, LidOpen, advance);
        else if (sow) Lift = Step(Lift, LiftDown, advance);
    }

    private static double Step(double x, double goal, double delta) => x + Math.Clamp(goal - x, -delta, delta);

    /// <summary>Client: take the server's frames where ours have drifted (late join, lag, a missed toggle).</summary>
    public void Reconcile(double lid, double lift, double fold)
    {
        if (Math.Abs(lid - Lid) > SnapFraction * LidOpen) Lid = Math.Clamp(lid, 0, LidOpen);
        if (Math.Abs(lift - Lift) > SnapFraction * LiftDown) Lift = Math.Clamp(lift, 0, LiftDown);
        if (Math.Abs(fold - Fold) > SnapFraction * FoldFolded) Fold = Foldable ? Math.Clamp(fold, 0, FoldFolded) : 0;
    }

    /// <summary>The lower key: Park ↔ Sow. From Transport it asks to sow, and the interlock
    /// unfolds first.</summary>
    public SeederTarget NextForLower() => Target == SeederTarget.Sow ? SeederTarget.Park : SeederTarget.Sow;

    /// <summary>The transport key: Transport ↔ Park (from Sow it raises, then folds).</summary>
    public SeederTarget NextForTransport() => Target == SeederTarget.Transport ? SeederTarget.Park : SeederTarget.Transport;

    /// <summary>Server: the lids open for refilling only while parked, stopped and someone has the
    /// hopper open. Opening the GUI while sowing or on the road changes nothing.</summary>
    public static bool RefillWanted(SeederTarget target, bool stopped, bool hopperOpenByAnyone) =>
        target == SeederTarget.Park && stopped && hopperOpenByAnyone;

    /// <summary>Server: sowing this tick. All of: the sow pose, moving forward faster than
    /// <paramref name="minSpeed"/> (the pin's speed along the drill's heading), seed in the hopper,
    /// hitched.</summary>
    public static bool SowingGate(SeederState s, double forwardSpeed, bool hasSeed, bool hitched, double minSpeed = 0.05) =>
        s.AtSowPose && forwardSpeed > minSpeed && hasSeed && hitched;
}
