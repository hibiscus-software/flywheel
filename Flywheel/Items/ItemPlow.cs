/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using Flywheel.Plows;
using Flywheel.Towing;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;

namespace Flywheel;

/// <summary>
/// A plow in item form. Right-click a block to place it with the hitch eye toward you and the
/// body stretching away, ready for an engine to back up to. Needs the raised footprint clear.
/// </summary>
public class ItemPlow : Item
{
    /// <summary>"small", "medium" or "large".</summary>
    public string Size => Variant["size"] ?? "small";

    public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel,
        EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
    {
        if (blockSel == null || byEntity is not EntityPlayer player) return;
        IPlayer plr = byEntity.World.PlayerByUid(player.PlayerUID);
        if (!byEntity.World.Claims.TryAccess(plr, blockSel.Position, EnumBlockAccessFlags.BuildOrBreak)) return;

        handling = EnumHandHandling.PreventDefault;
        if (byEntity.World.Side != EnumAppSide.Server) return;

        var code = new AssetLocation(FlywheelModSystem.Domain, "plow-" + Size);
        EntityProperties type = byEntity.World.GetEntityType(code);
        if (type == null)
        {
            byEntity.World.Logger.Error("[Flywheel] No entity type {0}.", code);
            return;
        }

        BlockPos pos = blockSel.Position;
        Vec3i n = blockSel.DidOffset ? new Vec3i(0, 0, 0) : blockSel.Face.Normali;
        var at = new Vec3d(pos.X + n.X + 0.5, pos.Y + n.Y, pos.Z + n.Z + 0.5);
        // The plow's front (the eye) toward the player: a player's Pos.Yaw looks along (sin, cos)
        // and our Forward(yaw) is (-sin, -cos), so the player's own yaw points the eye back at them.
        float yaw = GameMath.Mod(byEntity.Pos.Yaw, GameMath.TWOPI);

        if (!FootprintClear(byEntity.World, type, at, yaw, out double length, out double width))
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
        byEntity.World.SpawnEntity(entity);

        if (plr?.WorldData.CurrentGameMode != EnumGameMode.Creative)
        {
            slot.TakeOut(1);
            slot.MarkDirty();
        }
    }

    /// <summary>The raised bounds from the art JSON, centred where they really sit.</summary>
    private static bool FootprintClear(IWorldAccessor world, EntityProperties type, Vec3d at, float yaw, out double length, out double width)
    {
        PlowConfig cfg = (type.Attributes?["flywheel"]?.AsObject<PlowConfig>(null) ?? new PlowConfig()).Sanitize();
        IAsset file = world.Api.Assets.TryGet(new AssetLocation(cfg.ArtAsset));
        if (file == null) { length = width = 0; return true; }
        PlowArt art = PlowArt.Parse(file.ToText());
        length = art.MaxX - art.MinX;
        width = art.MaxZ - art.MinZ;
        var (cx, cz) = TowLink.FromArt((art.MinX + art.MaxX) / 2, (art.MinZ + art.MaxZ) / 2, cfg.ModelYawOffsetDeg);
        var (wx, wz) = TowLink.Rotate(yaw, cx, cz);
        return ItemTractionEngine.FootprintClear(world, new Vec3d(at.X + wx, at.Y, at.Z + wz), yaw, length, width, art.MaxY);
    }

    public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot) =>
        new[] { new WorldInteraction { ActionLangCode = "heldhelp-place", MouseButton = EnumMouseButton.Right } }
            .Append(base.GetHeldInteractionHelp(inSlot));
}
