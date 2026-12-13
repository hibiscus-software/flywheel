/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;

namespace Flywheel.Plows;

/// <summary>What the driver asked the plow to be.</summary>
public enum PlowTarget
{
    /// <summary>Lift up, wings out: ready to work or to drive a short way.</summary>
    Raised = 0,
    /// <summary>Lift down: shares in the ground.</summary>
    Working = 1,
    /// <summary>For the road: the large plow folds its wings; the others just stay raised.</summary>
    Transport = 2,
}

/// <summary>
/// Lift depth and wing winding of one plow, from the plow kit's driver logic. Pure, and ticked on
/// both sides: the server needs it to gate tilling, clients to pose the clips. The server owns
/// <see cref="Target"/>; clients snap <see cref="Depth"/> and <see cref="Winding"/> to the server's
/// values when they drift (<see cref="Reconcile"/>).
///
/// Interlock: the lift retracts fully before the wings fold, and the wings unfold fully before the
/// lift lowers. Reversing mid-stroke runs the same curve backwards.
/// </summary>
public sealed class PlowState
{
    /// <summary>Only the large plow has wings.</summary>
    public readonly bool Foldable;
    /// <summary>Seconds for a full lower or raise.</summary>
    public readonly double LowerSeconds;
    /// <summary>Seconds for a full fold or unfold.</summary>
    public readonly double FoldSeconds;

    public PlowTarget Target = PlowTarget.Raised;
    /// <summary>0 = raised, 1 = shares at working depth.</summary>
    public double Depth;
    /// <summary>0 = wings out, 1 = folded for transport (large only).</summary>
    public double Winding;

    /// <summary>Client drift beyond which the server's value replaces the local one.</summary>
    public const double SnapDrift = 0.25;

    public PlowState(bool foldable, double lowerSeconds = 2.0, double foldSeconds = 3.5)
    {
        Foldable = foldable;
        LowerSeconds = lowerSeconds > 0 ? lowerSeconds : 2.0;
        FoldSeconds = foldSeconds > 0 ? foldSeconds : 3.5;
    }

    /// <summary>The wings should end up folded: large plow, transport asked for.</summary>
    public bool WantsFold => Foldable && Target == PlowTarget.Transport;

    /// <summary>Lift fully down, wings fully out, and the driver asked for work.</summary>
    public bool AtWorkingDepth => Target == PlowTarget.Working && Depth >= 1.0 && Winding <= 0.0;

    /// <summary>Fully raised and unfolded, or fully folded: the plow may be picked up or left.</summary>
    public bool IsStowed => Depth <= 0.0 && (Winding <= 0.0 || Winding >= 1.0);

    public void Tick(double dt)
    {
        dt = Math.Clamp(dt, 0.0, 0.25);
        if (dt == 0) return;
        bool fold = WantsFold;
        if (Winding > 0 || (fold && Depth <= 0))
        {
            Winding = Step(Winding, fold ? 1 : 0, dt / FoldSeconds);
        }
        else
        {
            Depth = Step(Depth, Target == PlowTarget.Working ? 1 : 0, dt / LowerSeconds);
        }
    }

    /// <summary>Client: take the server's value where ours has drifted (late join, lag, a missed toggle).</summary>
    public void Reconcile(double serverDepth, double serverWinding)
    {
        if (Math.Abs(serverDepth - Depth) > SnapDrift) Depth = Math.Clamp(serverDepth, 0, 1);
        if (Math.Abs(serverWinding - Winding) > SnapDrift) Winding = Math.Clamp(serverWinding, 0, 1);
    }

    /// <summary>The driver's lower key: Raised ↔ Working. From Transport it asks for work, and the
    /// interlock unfolds first.</summary>
    public PlowTarget NextForLower() => Target == PlowTarget.Working ? PlowTarget.Raised : PlowTarget.Working;

    /// <summary>The driver's transport key: Transport ↔ Raised (from Working it raises, then folds).</summary>
    public PlowTarget NextForTransport() => Target == PlowTarget.Transport ? PlowTarget.Raised : PlowTarget.Transport;

    /// <summary>
    /// Whether the plow cuts this tick (server). All of: at working depth with the wings out,
    /// moving forward faster than <paramref name="minSpeed"/> (the pin's speed along the plow's
    /// heading), and at least one share in soil.
    /// </summary>
    public static bool CuttingGate(PlowState s, double forwardSpeed, bool shareInSoil, double minSpeed = 0.05) =>
        s.AtWorkingDepth && forwardSpeed > minSpeed && shareInSoil;

    /// <summary>Move toward target by at most rate, landing on it exactly (the gates test == 1 and == 0).</summary>
    private static double Step(double x, double target, double rate) =>
        Math.Abs(target - x) <= rate ? target : x + Math.Sign(target - x) * rate;
}
