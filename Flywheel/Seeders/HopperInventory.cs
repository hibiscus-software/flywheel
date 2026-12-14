/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace Flywheel.Seeders;

/// <summary>
/// A seed drill's hopper: <c>hopperSlots</c> slots (on the S-5: main 2, near 2, far 2, one shared
/// inventory) that take plantable crop seed only, and only one kind at a time: once any slot holds
/// a seed, the others take only that seed, until the hopper is empty again. That keeps every row
/// on the same crop.
/// </summary>
public class HopperInventory : InventoryGeneric
{
    public const string InvClassName = "flywheelhopper";

    public HopperInventory(int slots, long entityId, ICoreAPI api)
        : base(slots, InvClassName, entityId.ToString(), api, (id, inv) => new ItemSlotHopper(inv))
    {
    }

    /// <summary>
    /// The crop a seed plants, by the same test the game's seed uses (ItemPlantableSeed.
    /// OnHeldInteractStart): an ItemPlantableSeed whose "type" isn't bellpepper and whose
    /// <c>crop-&lt;type&gt;-1</c> block, in the seed's own domain, exists with crop properties.
    /// Null for anything else.
    /// </summary>
    public static Block CropFor(IWorldAccessor world, CollectibleObject collectible)
    {
        if (world == null || collectible is not ItemPlantableSeed) return null;
        string type = collectible.Variant?["type"];
        if (type == null || type == "bellpepper") return null;
        Block crop = world.GetBlock(collectible.CodeWithPath("crop-" + type + "-1"));
        return crop?.CropProps != null ? crop : null;
    }

    public bool IsSeed(ItemStack stack) => stack != null && CropFor(Api?.World, stack.Collectible) != null;

    /// <summary>The seed in the hopper, or null when empty.</summary>
    public CollectibleObject SeedType
    {
        get
        {
            foreach (ItemSlot slot in this)
            {
                if (!slot.Empty) return slot.Itemstack.Collectible;
            }
            return null;
        }
    }

    /// <summary>Whether <paramref name="stack"/> may go in, given what's already there (the slot
    /// it would replace, if any, doesn't count: swapping the last stack for another seed is fine).</summary>
    public bool Accepts(ItemStack stack, ItemSlot replacing = null)
    {
        string hopper = null;
        foreach (ItemSlot slot in this)
        {
            if (slot.Empty || slot == replacing) continue;
            hopper = slot.Itemstack.Collectible.Code.ToString();
            break;
        }
        return SeedPlanter.Accepts(IsSeed(stack), stack?.Collectible?.Code?.ToString(), hopper);
    }

    public int SeedCount
    {
        get
        {
            int n = 0;
            foreach (ItemSlot slot in this) n += slot.StackSize;
            return n;
        }
    }

    /// <summary>Remove one seed, from the slot with the fewest. Server only.</summary>
    public bool TakeOne()
    {
        var counts = new List<int>(Count);
        foreach (ItemSlot slot in this) counts.Add(slot.StackSize);
        int i = SeedPlanter.PickSlot(counts);
        if (i < 0) return false;
        this[i].TakeOut(1);
        this[i].MarkDirty();
        return true;
    }

    /// <summary>The first slot holding seed (the stack passed to the crop's OnPlanted behaviours).</summary>
    public ItemSlot FirstSeedSlot()
    {
        foreach (ItemSlot slot in this)
        {
            if (!slot.Empty) return slot;
        }
        return null;
    }

    /// <summary>Shift-clicks from the player's inventory only target the hopper for seed it accepts.</summary>
    public override float GetSuitability(ItemSlot sourceSlot, ItemSlot targetSlot, bool isMerge)
    {
        if (!Accepts(sourceSlot?.Itemstack)) return 0f;
        return base.GetSuitability(sourceSlot, targetSlot, isMerge) + 1f;
    }
}

/// <summary>Slot that refuses anything but the hopper's seed.</summary>
public class ItemSlotHopper : ItemSlot
{
    public ItemSlotHopper(InventoryBase inventory) : base(inventory) { }

    private HopperInventory Hopper => inventory as HopperInventory;

    public override bool CanHold(ItemSlot sourceSlot) =>
        Hopper?.Accepts(sourceSlot?.Itemstack, this) == true && base.CanHold(sourceSlot);

    public override bool CanTakeFrom(ItemSlot sourceSlot, EnumMergePriority priority = EnumMergePriority.AutoMerge) =>
        Hopper?.Accepts(sourceSlot?.Itemstack, this) == true && base.CanTakeFrom(sourceSlot, priority);
}
