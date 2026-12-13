/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace Flywheel.Engine;

/// <summary>
/// The boiler's inventory: <c>fireboxSlots</c> fuel slots that accept whitelisted fuel only
/// (config/fuels.json), then one water slot that takes a liquid container. The engine pours a
/// container of water from that slot into the boiler and leaves the emptied container there.
/// The water slot is last so saves from before it existed load unchanged.
/// </summary>
public class FireboxInventory : InventoryGeneric
{
    public const string InvClassName = "flywheelfirebox";

    /// <summary>Number of fuel slots; they come first.</summary>
    public int FuelSlotCount { get; }

    /// <summary>Index of the water slot (the last one).</summary>
    public int WaterSlotId => FuelSlotCount;

    public ItemSlot WaterSlot => this[WaterSlotId];

    public FireboxInventory(int fuelSlots, long entityId, ICoreAPI api)
        : base(fuelSlots + 1, InvClassName, entityId.ToString(), api,
            (id, inv) => id == fuelSlots ? new ItemSlotBoilerWater(inv) : new ItemSlotFirebox(inv))
    {
        FuelSlotCount = fuelSlots;
    }

    public FuelTable Fuels => Api?.ModLoader.GetModSystem<FlywheelModSystem>()?.Fuels;

    public bool IsFuel(ItemStack stack) =>
        stack?.Collectible?.Code != null && Fuels?.IsFuel(stack.Collectible.Code.ToString()) == true;

    public static bool IsLiquidContainer(ItemStack stack) => stack?.Collectible is ILiquidSource;

    /// <summary>Remove one fuel item, first slot first. Server only; returns the burn info or null.</summary>
    public FuelInfo TakeOneFuel()
    {
        var fuels = Fuels;
        if (fuels == null) return null;
        for (int i = 0; i < FuelSlotCount; i++)
        {
            ItemSlot slot = this[i];
            if (slot.Empty) continue;
            FuelInfo fuel = fuels.Get(slot.Itemstack.Collectible.Code.ToString());
            if (fuel == null) continue;
            slot.TakeOut(1);
            slot.MarkDirty();
            return fuel;
        }
        return null;
    }

    /// <summary>Shift-clicks from the player's inventory only target this inventory for fuel
    /// and liquid containers; each slot's CanHold then picks the right one.</summary>
    public override float GetSuitability(ItemSlot sourceSlot, ItemSlot targetSlot, bool isMerge)
    {
        ItemStack stack = sourceSlot?.Itemstack;
        if (!IsFuel(stack) && !IsLiquidContainer(stack)) return 0f;
        return base.GetSuitability(sourceSlot, targetSlot, isMerge) + 1f;
    }
}

/// <summary>Slot that refuses anything not on the fuel whitelist.</summary>
public class ItemSlotFirebox : ItemSlot
{
    public ItemSlotFirebox(InventoryBase inventory) : base(inventory) { }

    public override bool CanHold(ItemSlot sourceSlot) =>
        (inventory as FireboxInventory)?.IsFuel(sourceSlot?.Itemstack) == true && base.CanHold(sourceSlot);

    public override bool CanTakeFrom(ItemSlot sourceSlot, EnumMergePriority priority = EnumMergePriority.AutoMerge) =>
        (inventory as FireboxInventory)?.IsFuel(sourceSlot?.Itemstack) == true && base.CanTakeFrom(sourceSlot, priority);
}

/// <summary>Water filler: one liquid container (bucket, jug, ...) at a time, since stacked
/// containers share a single content attribute.</summary>
public class ItemSlotBoilerWater : ItemSlot
{
    public ItemSlotBoilerWater(InventoryBase inventory) : base(inventory) { }

    public override int MaxSlotStackSize => 1;

    public override bool CanHold(ItemSlot sourceSlot) =>
        FireboxInventory.IsLiquidContainer(sourceSlot?.Itemstack) && base.CanHold(sourceSlot);

    public override bool CanTakeFrom(ItemSlot sourceSlot, EnumMergePriority priority = EnumMergePriority.AutoMerge) =>
        FireboxInventory.IsLiquidContainer(sourceSlot?.Itemstack) && base.CanTakeFrom(sourceSlot, priority);
}
