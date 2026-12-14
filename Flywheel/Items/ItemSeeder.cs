/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System.Text;
using Flywheel.Seeders;
using Flywheel.Towing;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;

namespace Flywheel;

/// <summary>
/// A seed drill in item form. Right-click a block to place it with the hitch eye toward you, like
/// the plows. Needs the open-width footprint clear, up to the height of the open lids. The hopper's
/// contents ride along in the item (as an engine's water and fuel do).
/// </summary>
public class ItemSeeder : Item
{
    public const string AttrHopper = "hopper";
    public const string AttrSeedCode = "seedCode";
    public const string AttrSeedCount = "seedCount";

    /// <summary>"small", "medium" or "large".</summary>
    public string Size => Variant["size"] ?? "small";

    /// <summary>Server: put the hopper's contents on a picked-up drill's item.</summary>
    public static void StoreContents(ItemStack stack, HopperInventory hopper)
    {
        if (hopper == null || hopper.SeedCount <= 0) return;
        var tree = new TreeAttribute();
        hopper.ToTreeAttributes(tree);
        stack.Attributes[AttrHopper] = tree;
        stack.Attributes.SetString(AttrSeedCode, hopper.SeedType?.Code.ToString());
        stack.Attributes.SetInt(AttrSeedCount, hopper.SeedCount);
    }

    public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel,
        EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
    {
        if (blockSel == null || byEntity is not EntityPlayer player) return;
        IPlayer plr = byEntity.World.PlayerByUid(player.PlayerUID);
        if (!byEntity.World.Claims.TryAccess(plr, blockSel.Position, EnumBlockAccessFlags.BuildOrBreak)) return;

        handling = EnumHandHandling.PreventDefault;
        if (byEntity.World.Side != EnumAppSide.Server) return;

        var code = new AssetLocation(FlywheelModSystem.Domain, "seeder-" + Size);
        EntityProperties type = byEntity.World.GetEntityType(code);
        if (type == null)
        {
            byEntity.World.Logger.Error("[Flywheel] No entity type {0}.", code);
            return;
        }

        BlockPos pos = blockSel.Position;
        Vec3i n = blockSel.DidOffset ? new Vec3i(0, 0, 0) : blockSel.Face.Normali;
        var at = new Vec3d(pos.X + n.X + 0.5, pos.Y + n.Y, pos.Z + n.Z + 0.5);
        // The eye toward the player, as with the plows.
        float yaw = GameMath.Mod(byEntity.Pos.Yaw, GameMath.TWOPI);

        SeederConfig cfg = (type.Attributes?["flywheel"]?.AsObject<SeederConfig>(null) ?? new SeederConfig()).Sanitize();
        double length = cfg.MaxX - cfg.MinX, width = cfg.MaxZ - cfg.MinZ;
        var (cx, cz) = TowLink.FromArt((cfg.MinX + cfg.MaxX) / 2, (cfg.MinZ + cfg.MaxZ) / 2, cfg.ModelYawOffsetDeg);
        var (wx, wz) = TowLink.Rotate(yaw, cx, cz);
        if (!ItemTractionEngine.FootprintClear(byEntity.World, new Vec3d(at.X + wx, at.Y, at.Z + wz), yaw, length, width, cfg.OpenHeight))
        {
            (plr as IServerPlayer)?.SendIngameError("flywheel-noroom",
                Lang.Get("flywheel:msg-no-room", GetHeldItemName(slot.Itemstack), length, width));
            return;
        }

        Entity entity = byEntity.World.ClassRegistry.CreateEntity(type);
        if (entity == null) return;
        entity.Pos.SetPos(at);
        entity.Pos.Yaw = yaw;
        entity.PositionBeforeFalling.Set(entity.Pos.X, entity.Pos.Y, entity.Pos.Z);
        entity.Attributes.SetString("origin", "playerplaced");
        if (slot.Itemstack.Attributes[AttrHopper] is ITreeAttribute hopper)
        {
            entity.WatchedAttributes[EntitySeeder.AttrHopper] = hopper.Clone();
        }
        byEntity.World.SpawnEntity(entity);

        if (plr?.WorldData.CurrentGameMode != EnumGameMode.Creative)
        {
            slot.TakeOut(1);
            slot.MarkDirty();
        }
    }

    public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
    {
        base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
        ITreeAttribute attrs = inSlot.Itemstack.Attributes;
        int count = attrs.GetInt(AttrSeedCount, 0);
        string code = attrs.GetString(AttrSeedCode, null);
        if (count <= 0 || code == null) return;
        Item seed = world.GetItem(new AssetLocation(code));
        dsc.AppendLine(Lang.Get("flywheel:item-hopper", seed?.GetHeldItemName(new ItemStack(seed)) ?? code, count));
    }

    public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot) =>
        new[] { new WorldInteraction { ActionLangCode = "heldhelp-place", MouseButton = EnumMouseButton.Right } }
            .Append(base.GetHeldInteractionHelp(inSlot));
}
