/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System.Text;
using Flywheel.Engine;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

namespace Flywheel;

/// <summary>
/// A traction engine in item form. Right-click a block to place it; the engine's water and
/// firebox contents travel in the stack's attributes, so pickup and place are lossless.
/// </summary>
public class ItemTractionEngine : Item
{
    public const string AttrWater = "fw-water";
    public const string AttrFirebox = "fw-firebox";

    /// <summary>"small", "medium" or "large".</summary>
    public string Size => Variant["size"] ?? "small";

    public static void StoreContents(ItemStack stack, float waterL, InventoryBase firebox)
    {
        if (waterL > 0f) stack.Attributes.SetFloat(AttrWater, waterL);
        if (!firebox.Empty)
        {
            var tree = new TreeAttribute();
            firebox.ToTreeAttributes(tree);
            stack.Attributes[AttrFirebox] = tree;
        }
    }

    public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel,
        EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
    {
        if (blockSel == null || byEntity is not EntityPlayer player) return;
        IPlayer plr = byEntity.World.PlayerByUid(player.PlayerUID);
        if (!byEntity.World.Claims.TryAccess(plr, blockSel.Position, EnumBlockAccessFlags.BuildOrBreak)) return;

        handling = EnumHandHandling.PreventDefault;
        if (byEntity.World.Side != EnumAppSide.Server) return;

        var code = new AssetLocation(FlywheelModSystem.Domain, "tractionengine-" + Size);
        EntityProperties type = byEntity.World.GetEntityType(code);
        if (type == null)
        {
            byEntity.World.Logger.Error("[Flywheel] No entity type {0}.", code);
            return;
        }

        Entity entity = byEntity.World.ClassRegistry.CreateEntity(type);
        if (entity == null) return;

        BlockPos pos = blockSel.Position;
        Vec3i n = blockSel.DidOffset ? new Vec3i(0, 0, 0) : blockSel.Face.Normali;
        entity.Pos.SetPos(pos.X + n.X + 0.5, pos.Y + n.Y, pos.Z + n.Z + 0.5);
        // Front faces the player: model front = view direction of the yaw, so turn it around.
        entity.Pos.Yaw = GameMath.Mod(byEntity.Pos.Yaw + GameMath.PI, GameMath.TWOPI);
        entity.PositionBeforeFalling.Set(entity.Pos.X, entity.Pos.Y, entity.Pos.Z);
        entity.Attributes.SetString("origin", "playerplaced");

        // Hand the stored contents to the entity before it initializes.
        ITreeAttribute attrs = slot.Itemstack.Attributes;
        float water = attrs.GetFloat(AttrWater, 0f);
        if (water > 0f) entity.WatchedAttributes.SetFloat(EntityTractionEngine.AttrWater, water);
        if (attrs[AttrFirebox] is ITreeAttribute fire) entity.WatchedAttributes[EntityTractionEngine.AttrFirebox] = fire.Clone();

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
        float water = attrs.GetFloat(AttrWater, 0f);
        if (water > 0f) dsc.AppendLine(Lang.Get("flywheel:item-water", water));
        if (attrs[AttrFirebox] is ITreeAttribute) dsc.AppendLine(Lang.Get("flywheel:item-fuel"));
    }

    public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot) =>
        new[] { new WorldInteraction { ActionLangCode = "heldhelp-place", MouseButton = EnumMouseButton.Right } }
            .Append(base.GetHeldInteractionHelp(inSlot));
}
