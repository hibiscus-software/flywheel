/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using Vintagestory.API.Common;

namespace Flywheel.Engine;

/// <summary>Firebox inventory: every slot accepts whitelisted fuel only (config/fuels.json).</summary>
public class FireboxInventory : InventoryGeneric
{
    public const string InvClassName = "flywheelfirebox";

    public FireboxInventory(int slots, long entityId, ICoreAPI api)
        : base(slots, InvClassName, entityId.ToString(), api, (id, inv) => new ItemSlotFirebox(inv))
    {
    }

    public FuelTable Fuels => Api?.ModLoader.GetModSystem<FlywheelModSystem>()?.Fuels;

    public bool IsFuel(ItemStack stack) =>
        stack?.Collectible?.Code != null && Fuels?.IsFuel(stack.Collectible.Code.ToString()) == true;

    /// <summary>Remove one fuel item, first slot first. Server only; returns the burn info or null.</summary>
    public FuelInfo TakeOneFuel()
    {
        var fuels = Fuels;
        if (fuels == null) return null;
        foreach (ItemSlot slot in this)
        {
            if (slot.Empty) continue;
            FuelInfo fuel = fuels.Get(slot.Itemstack.Collectible.Code.ToString());
            if (fuel == null) continue;
            slot.TakeOut(1);
            slot.MarkDirty();
            return fuel;
        }
        return null;
    }

    /// <summary>Fuel never goes into the player's inventory by shift-click from here unless it fits;
    /// shift-clicks from the player's inventory only target this firebox for fuel.</summary>
    public override float GetSuitability(ItemSlot sourceSlot, ItemSlot targetSlot, bool isMerge)
    {
        if (!IsFuel(sourceSlot?.Itemstack)) return 0f;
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
