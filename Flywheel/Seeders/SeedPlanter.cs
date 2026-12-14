/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using System.Collections.Generic;
using Flywheel.Towing;

namespace Flywheel.Seeders;

/// <summary>A block cell.</summary>
public readonly record struct Cell(int X, int Y, int Z);

/// <summary>
/// The pure half of sowing: where each row's opener is, which cells are new, and the one-seed-
/// per-planted-cell bookkeeping. The game half (the farmland check, claims, the crop block)
/// comes in as a callback, so this is unit-tested without a world.
/// </summary>
public sealed class SeedPlanter
{
    /// <summary>Cells remembered per row, so a slow turn doesn't plant a cell twice.</summary>
    public const int RingSize = 8;

    private readonly Queue<Cell>[] rings;

    public SeedPlanter(int rows)
    {
        rings = new Queue<Cell>[rows];
        for (int i = 0; i < rows; i++) rings[i] = new Queue<Cell>(RingSize + 1);
    }

    public int Rows => rings.Length;

    /// <summary>Forget the rows' history (stopped sowing, hitch change, teleport).</summary>
    public void Reset()
    {
        foreach (var ring in rings) ring.Clear();
    }

    /// <summary>
    /// The farmland cell under one row: the soil contact (art coordinates, raised pose) lowered by
    /// <paramref name="liftTravel"/> to ground level, turned into the drill's local frame, then by
    /// its yaw about its origin; the cell holding the point 0.05 below it.
    /// </summary>
    public static Cell FarmlandCell(double ox, double oy, double oz, double yaw,
        double artX, double artY, double artZ, double yawOffsetDeg, double liftTravel)
    {
        var (lx, lz) = TowLink.FromArt(artX, artZ, yawOffsetDeg);
        var (wx, wz) = TowLink.Rotate(yaw, lx, lz);
        return new Cell(
            (int)Math.Floor(ox + wx),
            (int)Math.Floor(oy + artY - liftTravel - 0.05),
            (int)Math.Floor(oz + wz));
    }

    /// <summary>
    /// One tick of sowing. <paramref name="cells"/> holds each row's farmland cell. A cell seen
    /// recently by its row is skipped; a new one is remembered and offered to
    /// <paramref name="tryPlant"/> while <paramref name="haveSeed"/> says there's seed left. Every
    /// cell that plants costs one seed (<paramref name="consumeOne"/>); a cell that fails costs
    /// nothing. Returns how many were planted.
    /// </summary>
    public int Step(IReadOnlyList<Cell> cells, Func<Cell, bool> tryPlant, Func<bool> haveSeed, Action consumeOne)
    {
        int planted = 0;
        for (int i = 0; i < cells.Count && i < rings.Length; i++)
        {
            Cell cell = cells[i];
            Queue<Cell> ring = rings[i];
            if (ring.Contains(cell)) continue;
            if (!haveSeed()) break;
            ring.Enqueue(cell);
            while (ring.Count > RingSize) ring.Dequeue();
            if (!tryPlant(cell)) continue;
            consumeOne();
            planted++;
        }
        return planted;
    }

    /// <summary>The slot to take the next seed from: the one with the fewest (but some), so the
    /// boxes drain evenly from the top. -1 when all are empty.</summary>
    public static int PickSlot(IReadOnlyList<int> counts)
    {
        int best = -1;
        for (int i = 0; i < counts.Count; i++)
        {
            if (counts[i] <= 0) continue;
            if (best < 0 || counts[i] < counts[best]) best = i;
        }
        return best;
    }

    /// <summary>Hopper fill, 0..1: seeds over what the slots could hold.</summary>
    public static double FillFraction(int count, int slots, int maxStack) =>
        slots <= 0 || maxStack <= 0 ? 0 : Math.Clamp(count / (double)(slots * maxStack), 0, 1);

    /// <summary>One seed type per hopper: a stack goes in only if it's a plantable seed and the
    /// hopper is empty or already holds that seed.</summary>
    public static bool Accepts(bool isPlantableSeed, string code, string hopperCode) =>
        isPlantableSeed && code != null && (hopperCode == null || hopperCode == code);
}
