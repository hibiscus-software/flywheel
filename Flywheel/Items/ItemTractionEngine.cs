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
using Vintagestory.API.Server;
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

        BlockPos pos = blockSel.Position;
        Vec3i n = blockSel.DidOffset ? new Vec3i(0, 0, 0) : blockSel.Face.Normali;
        var at = new Vec3d(pos.X + n.X + 0.5, pos.Y + n.Y, pos.Z + n.Z + 0.5);
        // Front (chimney) points the way the player looks, footplate toward them, so they can
        // climb on and drive off. A player's Pos.Yaw looks along (sin, cos) (level pitch is pi in
        // GetViewVector), while our Forward(yaw) is (-sin, -cos); hence the half turn.
        float yaw = GameMath.Mod(byEntity.Pos.Yaw + GameMath.PI, GameMath.TWOPI);

        EngineConfig cfg = (type.Attributes?["flywheel"]?.AsObject<EngineConfig>(null) ?? new EngineConfig()).Sanitize();
        if (!FootprintClear(byEntity.World, at, yaw, cfg))
        {
            (plr as IServerPlayer)?.SendIngameError("flywheel-noroom",
                Lang.Get("flywheel:msg-no-room", GetHeldItemName(slot.Itemstack), cfg.Length, cfg.Width));
            return;
        }

        Entity entity = byEntity.World.ClassRegistry.CreateEntity(type);
        if (entity == null) return;

        entity.Pos.SetPos(at);
        entity.Pos.Yaw = yaw;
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

    /// <summary>
    /// True when nothing solid stands in the engine's footprint (the oriented
    /// <see cref="EngineConfig.Length"/> × <see cref="EngineConfig.Width"/> rectangle, inset 0.1)
    /// from a quarter block up (snow layers and carpets don't count) to the boiler top. Probed with
    /// thin columns every ≤ 0.25 blocks.
    /// </summary>
    public static bool FootprintClear(IWorldAccessor world, Vec3d at, float yaw, EngineConfig cfg) =>
        FootprintClear(world, at, yaw, cfg.Length, cfg.Width, cfg.BodyHeight);

    /// <summary>The same probe for any oriented length × width × height footprint centred on
    /// <paramref name="at"/> (length along Forward(yaw)).</summary>
    public static bool FootprintClear(IWorldAccessor world, Vec3d at, float yaw, double length, double width, double height)
    {
        const double inset = 0.1, step = 0.25;
        Vec3f fwd = EntityTractionEngine.Forward(yaw);
        var column = new Cuboidf(-0.05f, 0.25f, -0.05f, 0.05f, (float)height, 0.05f);
        double halfL = length / 2.0 - inset, halfW = width / 2.0 - inset;
        int nl = (int)System.Math.Ceiling(2 * halfL / step), nw = (int)System.Math.Ceiling(2 * halfW / step);
        var probe = new Vec3d();
        for (int i = 0; i <= nl; i++)
        {
            double along = -halfL + 2 * halfL * i / nl;
            for (int j = 0; j <= nw; j++)
            {
                double across = -halfW + 2 * halfW * j / nw;
                probe.Set(at.X + fwd.X * along - fwd.Z * across, at.Y, at.Z + fwd.Z * along + fwd.X * across);
                if (world.CollisionTester.IsColliding(world.BlockAccessor, column, probe, false)) return false;
            }
        }
        return true;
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
