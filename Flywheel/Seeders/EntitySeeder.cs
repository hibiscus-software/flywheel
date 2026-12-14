/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using Flywheel.Gui;
using Flywheel.Towing;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Flywheel.Seeders;

/// <summary>
/// A towed seed drill (S-1 / S-3 / S-5): a seed hopper, opener lift and (S-5) folding wings.
/// Tuning from <c>attributes.flywheel</c> (<see cref="SeederConfig"/>), geometry from the generated
/// <see cref="SeederDimensions"/>.
///
/// The server owns <see cref="SeederState.Target"/>, derives refilling (lids open while parked,
/// stopped and someone has the hopper open) and decides sowing; it publishes the target, lid, lift
/// and fold at about 4 Hz. Clients tick the same <see cref="SeederState"/> every frame and snap to
/// the server when they drift. While sowing, each row plants one crop per farmland cell, exactly as
/// the game's own seed does, for one seed each (<see cref="SeedPlanter"/>).
/// </summary>
public class EntitySeeder : EntityTowable
{
    public const string AttrTarget = "fw-seederTarget";
    public const string AttrLid = "fw-lid";
    public const string AttrLift = "fw-lift";
    public const string AttrFold = "fw-fold";
    /// <summary>Bool: the derived refill pose (lids open). Server-owned.</summary>
    public const string AttrHopperOpen = "fw-hopperOpen";
    public const string AttrSowing = "fw-sowing";
    public const string AttrHopper = "fw-hopper";
    public const string AttrSeedCode = "fw-seedCode";
    public const string AttrSeedCount = "fw-seedCount";
    public const string AttrFill = "fw-fill";

    private static readonly AssetLocation PlantSound = new AssetLocation("game:sounds/block/plant");
    private static readonly AssetLocation ClankSound = new AssetLocation("game:sounds/block/heavymetal-hit");

    public SeederConfig Config { get; private set; }
    /// <summary>Lid, lift, fold and target (named Mechanism: Entity.State is taken).</summary>
    public SeederState Mechanism { get; private set; }
    public HopperInventory Inv { get; private set; }

    private SeedPlanter planter;
    private SeederAnimator animator;
    private GuiDialogHopper dialog;
    private long lastPublishMs;
    private double pubLid = -1, pubLift = -1, pubFold = -1;
    private bool emptyTold;

    /// <summary>Server self-test only: sow with no driver and no claim check.</summary>
    internal bool SelfTestSower;
    /// <summary>Crops this drill has planted since it was spawned (self-test, debug).</summary>
    public int PlantedCount { get; private set; }

    public override string TowSize => Config.Size;
    public override string Model => Config.Model;
    public override HitchLimits Limits => new HitchLimits
    {
        Range = Config.HitchRange, MaxHeightGap = Config.HitchHeightGap,
        MaxAngleDeg = Config.HitchAngleDeg, MaxSpeed = Config.HitchMaxSpeed,
    };
    public override double HitchHintRange => Config.HitchHintRange;
    protected override float ModelYawOffsetDeg => Config.ModelYawOffsetDeg;

    /// <summary>Sowing this tick: decided by the server, synced.</summary>
    public bool IsSowing => WatchedAttributes.GetBool(AttrSowing, false);
    /// <summary>The refill pose is on: decided by the server, synced.</summary>
    public bool Refilling => WatchedAttributes.GetBool(AttrHopperOpen, false);
    public override float WorkLoad => IsSowing ? Config.SowLoad : 0f;
    public override float SpeedMult => IsSowing ? Config.SowSpeedMult : 1f;

    public int SeedCount => WatchedAttributes.GetInt(AttrSeedCount, 0);
    public string SeedCode => WatchedAttributes.GetString(AttrSeedCode, null);
    public float Fill => WatchedAttributes.GetFloat(AttrFill, 0f);
    public int RowCount => SeederDimensions.Rows[Config.SizeIndex].GetLength(0);

    public override double FrustumSphereRadius => Math.Max(3.0, (Config.MaxX - Config.MinX + Config.MaxZ - Config.MinZ) / 2.0 + 1.0);

    // =====================================================================
    //  Lifecycle
    // =====================================================================

    public override void Initialize(EntityProperties properties, ICoreAPI api, long inChunkIndex3d)
    {
        Config = (properties.Attributes?["flywheel"]?.AsObject<SeederConfig>(null) ?? new SeederConfig()).Sanitize();
        int i = Config.SizeIndex;
        var (ex, ez) = TowLink.FromArt(SeederDimensions.EyeX[i], 0, Config.ModelYawOffsetDeg);
        Link = new TowLink
        {
            EyeX = ex, EyeY = SeederDimensions.EyeY[i], EyeZ = ez,
            L = Config.TowLength,
            MaxArticulation = Config.MaxArticulationDeg * GameMath.DEG2RAD,
        };

        var wa = WatchedAttributes;
        Mechanism = new SeederState(Config.Foldable)
        {
            Target = (SeederTarget)GameMath.Clamp(wa.GetInt(AttrTarget, 0), 0, 2),
            Lid = GameMath.Clamp(wa.GetDouble(AttrLid, 0), 0, SeederState.LidOpen),
            Lift = GameMath.Clamp(wa.GetDouble(AttrLift, 0), 0, SeederState.LiftDown),
            Fold = Config.Foldable ? GameMath.Clamp(wa.GetDouble(AttrFold, 0), 0, SeederState.FoldFolded) : 0,
        };
        planter = new SeedPlanter(RowCount);

        base.Initialize(properties, api, inChunkIndex3d);
        WarnShapeRotation(properties);

        Inv = new HopperInventory(Config.HopperSlots, EntityId, api);
        if (wa[AttrHopper] is ITreeAttribute tree) Inv.FromTreeAttributes(tree);

        if (sapi != null)
        {
            Inv.SlotModified += _ => PublishHopper();
            PublishHopper();
        }
        else
        {
            wa.RegisterModifiedListener(AttrHopper, () =>
            {
                if (WatchedAttributes[AttrHopper] is ITreeAttribute t) Inv.FromTreeAttributes(t);
            });
            wa.RegisterModifiedListener(AttrTarget, () =>
                Mechanism.Target = (SeederTarget)GameMath.Clamp(WatchedAttributes.GetInt(AttrTarget, 0), 0, 2));
            wa.RegisterModifiedListener(AttrLid, Reconcile);
            wa.RegisterModifiedListener(AttrLift, Reconcile);
            wa.RegisterModifiedListener(AttrFold, Reconcile);
            animator = new SeederAnimator(this, capi);
        }
        UpdateSelectionBox();
    }

    private void Reconcile() => Mechanism.Reconcile(
        WatchedAttributes.GetDouble(AttrLid, Mechanism.Lid),
        WatchedAttributes.GetDouble(AttrLift, Mechanism.Lift),
        WatchedAttributes.GetDouble(AttrFold, Mechanism.Fold));

    public override void OnEntityDespawn(EntityDespawnData despawn)
    {
        CloseForEveryone();
        base.OnEntityDespawn(despawn);
        if (capi != null) dialog?.TryClose();
    }

    /// <summary>Server: close every open view of the hopper (before the entity goes away).</summary>
    private void CloseForEveryone()
    {
        if (sapi == null || Inv == null) return;
        foreach (var opener in Inv.openedByPlayerGUIds.ToArray())
        {
            World.PlayerByUid(opener)?.InventoryManager.CloseInventory(Inv);
        }
    }

    // =====================================================================
    //  Server
    // =====================================================================

    /// <summary>The towing engine is (nearly) stopped, or there is none.</summary>
    private bool Stopped => Tractor == null || Math.Abs(Tractor.Drive.Speed) <= Config.StoppedSpeed;

    protected override void OnServerTick(float dt)
    {
        bool refill = SeederState.RefillWanted(Mechanism.Target, Stopped, Inv.openedByPlayerGUIds.Count > 0);
        if (refill != Refilling) WatchedAttributes.SetBool(AttrHopperOpen, refill);
        Mechanism.Tick(dt, refill);

        bool hasSeed = Inv.SeedCount > 0;
        bool sowing = SeederState.SowingGate(Mechanism, PinForwardSpeed, hasSeed, Tractor != null, Config.MinSowSpeed);
        if (sowing)
        {
            IServerPlayer driver = (Tractor.Controller as EntityPlayer)?.Player as IServerPlayer;
            bool sounded = false;
            planter.Step(RowCells(), cell => TryPlantAt(cell, driver, ref sounded), () => Inv.SeedCount > 0, () => Inv.TakeOne());
        }
        else
        {
            // Pausing can't double-plant: a cell with a crop refuses (and costs nothing).
            planter.Reset();
        }

        // Out of seed with the drill down: say so once to whoever drives.
        if (hasSeed || Mechanism.Target != SeederTarget.Sow) emptyTold = false;
        else if (!emptyTold && Mechanism.AtSowPose && Tractor?.Controller is EntityPlayer ep && ep.Player is IServerPlayer sp)
        {
            emptyTold = true;
            sp.SendIngameError("flywheel-hopper-empty", Lang.Get("flywheel:msg-hopper-empty", Model));
        }

        if (sowing != IsSowing) WatchedAttributes.SetBool(AttrSowing, sowing);
        long now = World.ElapsedMilliseconds;
        if (now - lastPublishMs >= Config.SyncIntervalMs
            && (Math.Abs(Mechanism.Lid - pubLid) > 0.01 || Math.Abs(Mechanism.Lift - pubLift) > 0.01 || Math.Abs(Mechanism.Fold - pubFold) > 0.01))
        {
            Publish();
        }
        UpdateSelectionBox();
    }

    private void Publish()
    {
        var wa = WatchedAttributes;
        wa.SetInt(AttrTarget, (int)Mechanism.Target);
        wa.SetDouble(AttrLid, pubLid = Mechanism.Lid);
        wa.SetDouble(AttrLift, pubLift = Mechanism.Lift);
        wa.SetDouble(AttrFold, pubFold = Mechanism.Fold);
        lastPublishMs = World.ElapsedMilliseconds;
    }

    /// <summary>Server: mirror the hopper and its display values (seed, count, fill) to clients.</summary>
    private void PublishHopper()
    {
        var tree = new TreeAttribute();
        Inv.ToTreeAttributes(tree);
        var wa = WatchedAttributes;
        wa[AttrHopper] = tree;
        wa.MarkPathDirty(AttrHopper);

        CollectibleObject seed = Inv.SeedType;
        int count = Inv.SeedCount;
        if (seed == null) wa.RemoveAttribute(AttrSeedCode);
        else wa.SetString(AttrSeedCode, seed.Code.ToString());
        wa.SetInt(AttrSeedCount, count);
        int maxStack = seed?.MaxStackSize > 0 ? seed.MaxStackSize : 64;
        wa.SetFloat(AttrFill, (float)SeedPlanter.FillFraction(count, Inv.Count, maxStack));
    }

    /// <summary>Each row's farmland cell at the current pose.</summary>
    public List<Cell> RowCells()
    {
        double[,] rows = SeederDimensions.Rows[Config.SizeIndex];
        var cells = new List<Cell>(rows.GetLength(0));
        for (int r = 0; r < rows.GetLength(0); r++)
        {
            cells.Add(SeedPlanter.FarmlandCell(Pos.X, Pos.Y, Pos.Z, Pos.Yaw,
                rows[r, 0], rows[r, 1], rows[r, 2], Config.ModelYawOffsetDeg, SeederDimensions.LiftTravel));
        }
        return cells;
    }

    /// <summary>
    /// Plant one crop on the farmland at <paramref name="cell"/> as the game's seed does
    /// (ItemPlantableSeed.OnHeldInteractStart): farmland only, the crop-&lt;type&gt;-1 block, the
    /// farmland's own TryPlant (which refuses anything but air above), the plant sound. Needs the
    /// driver's build access; no driver, nothing planted. The caller takes the seed.
    /// </summary>
    private bool TryPlantAt(Cell cell, IServerPlayer driver, ref bool sounded)
    {
        var pos = new BlockPos(cell.X, cell.Y, cell.Z, Pos.Dimension);
        if (!SelfTestSower && (driver == null || !World.Claims.TryAccess(driver, pos, EnumBlockAccessFlags.BuildOrBreak))) return false;
        if (World.BlockAccessor.GetBlockEntity(pos) is not BlockEntityFarmland farmland) return false;
        ItemSlot slot = Inv.FirstSeedSlot();
        Block crop = slot == null ? null : HopperInventory.CropFor(World, slot.Itemstack.Collectible);
        if (crop == null) return false;

        var sel = new BlockSelection { Position = pos, Face = BlockFacing.UP, HitPosition = new Vec3d(0.5, 1, 0.5) };
        bool planted;
        try
        {
            planted = farmland.TryPlant(crop, slot, driver?.Entity, sel);
        }
        catch (Exception e)
        {
            // A crop behaviour from another mod that needs a player: skip the cell, keep the seed.
            World.Logger.Warning("[Flywheel] {0} couldn't plant {1} at {2}: {3}", Model, crop.Code, pos, e.Message);
            return false;
        }
        if (!planted) return false;
        if (!sounded)
        {
            sounded = true;
            World.PlaySoundAt(PlantSound, pos, 0.4375, null, true, 32f, 1f);
        }
        PlantedCount++;
        return true;
    }

    /// <summary>Server: the lower (true) or transport (false) key, from the driver's seat or the
    /// hopper GUI's buttons.</summary>
    public override void ToggleImplement(bool lower, IServerPlayer player)
    {
        SeederTarget next = lower ? Mechanism.NextForLower() : Mechanism.NextForTransport();
        if (next == SeederTarget.Transport && Config.Foldable && !Stopped)
        {
            player?.SendIngameError("flywheel-seeder-moving", Lang.Get("flywheel:msg-seeder-stop-to-fold", Model));
            return;
        }
        Mechanism.Target = next;
        Publish();
        player?.SendMessage(GlobalConstants.GeneralChatGroup,
            Lang.Get("flywheel:msg-plow-target", Model, StateLabel()), EnumChatType.Notification);
        if (next == SeederTarget.Sow && Inv.SeedCount == 0)
        {
            emptyTold = true;
            player?.SendIngameError("flywheel-hopper-empty", Lang.Get("flywheel:msg-hopper-empty", Model));
        }
        World.PlaySoundAt(ClankSound, this, null, true, 12f, 0.3f);
    }

    /// <summary>Self-test and tools: set the target directly.</summary>
    public void SetTarget(SeederTarget target)
    {
        Mechanism.Target = target;
        Publish();
    }

    // =====================================================================
    //  Client
    // =====================================================================

    protected override void OnClientFrame(float dt)
    {
        Mechanism.Tick(dt, Refilling);
        animator?.Frame(dt);
        UpdateSelectionBox();
    }

    protected override void OnLinkChanged()
    {
        planter?.Reset();
        if (sapi != null && !IsHitched && IsSowing) WatchedAttributes.SetBool(AttrSowing, false);
    }

    // =====================================================================
    //  Footprint
    // =====================================================================

    /// <summary>Selection box: the raised footprint at this heading, as tall as the open lids when
    /// they're open, and 3 wide once the S-5 is past half folded.</summary>
    private void UpdateSelectionBox()
    {
        if (SelectionBox == null || Config == null) return;
        double minX = Config.MinX, maxX = Config.MaxX, minZ = Config.MinZ, maxZ = Config.MaxZ;
        double height = Mechanism.Lid > 0 ? Config.OpenHeight : Config.MaxY;
        if (Config.Foldable && Config.FoldedWidth > 0 && Mechanism.Fold > SeederState.FoldFolded / 2)
        {
            minZ = -Config.FoldedWidth / 2; maxZ = Config.FoldedWidth / 2;
        }

        double lo0 = double.MaxValue, hi0 = double.MinValue, lo2 = double.MaxValue, hi2 = double.MinValue;
        foreach (double ax in new[] { minX, maxX })
        foreach (double az in new[] { minZ, maxZ })
        {
            var (lx, lz) = TowLink.FromArt(ax, az, Config.ModelYawOffsetDeg);
            var (wx, wz) = TowLink.Rotate(Pos.Yaw, lx, lz);
            lo0 = Math.Min(lo0, wx); hi0 = Math.Max(hi0, wx);
            lo2 = Math.Min(lo2, wz); hi2 = Math.Max(hi2, wz);
        }
        SelectionBox.Set((float)lo0, 0f, (float)lo2, (float)hi0, (float)height, (float)hi2);
    }

    // =====================================================================
    //  Interaction
    // =====================================================================

    public override void OnInteract(EntityAgent byEntity, ItemSlot itemslot, Vec3d hitPosition, EnumInteractMode mode)
    {
        if (byEntity is not EntityPlayer player) return;
        bool sneaking = player.Controls.Sneak || player.Controls.ShiftKey;

        if (mode == EnumInteractMode.Attack)
        {
            if (sneaking) TryPickup(player);
            return;
        }

        if (!sneaking && itemslot?.Itemstack?.Collectible is ItemPlantableSeed)
        {
            if (sapi != null) Pour(player, itemslot);
            return;
        }
        if (!sneaking) return;

        // Within reach of the eye, sneak + right-click hitches (as on the plows); anywhere else
        // it opens the hopper.
        if (NearEye(hitPosition, Config.EyeHitchRadius))
        {
            if (sapi != null && player.Player is IServerPlayer sp) Api.ModLoader.GetModSystem<HitchSystem>()?.ToggleOnFoot(sp, this);
            return;
        }
        OpenImplementGui(player);
    }

    /// <summary>Server: pour the held seed into the hopper; what doesn't fit stays in the hand.</summary>
    private void Pour(EntityPlayer player, ItemSlot hand)
    {
        var sp = player.Player as IServerPlayer;
        ItemStack held = hand.Itemstack;
        if (!Inv.IsSeed(held))
        {
            sp?.SendIngameError("flywheel-hopper-notseed", Lang.Get("flywheel:msg-hopper-not-seed"));
            return;
        }
        if (!Inv.Accepts(held))
        {
            CollectibleObject seed = Inv.SeedType;
            string name = seed?.GetHeldItemName(new ItemStack(seed)) ?? SeedCode;
            sp?.SendIngameError("flywheel-hopper-wrongseed", Lang.Get("flywheel:msg-hopper-wrong-seed", name));
            return;
        }
        if (sp != null && !World.Claims.TryAccess(sp, Pos.AsBlockPos, EnumBlockAccessFlags.Use)) return;

        int moved = 0;
        foreach (ItemSlot slot in Inv)
        {
            if (hand.Empty) break;
            moved += hand.TryPutInto(World, slot, hand.StackSize);
        }
        if (moved == 0)
        {
            sp?.SendIngameError("flywheel-hopper-full", Lang.Get("flywheel:msg-hopper-full", Model));
            return;
        }
        hand.MarkDirty();
        World.PlaySoundAt(new AssetLocation("game:sounds/block/plant"), this, null, true, 12f, 0.6f);
    }

    /// <summary>Both sides: open the hopper inventory for the player, and the dialog on the client.</summary>
    public override bool OpenImplementGui(EntityPlayer player)
    {
        IPlayer plr = World.PlayerByUid(player.PlayerUID);
        if (plr == null || Inv == null) return false;
        plr.InventoryManager.OpenInventory(Inv);

        if (capi != null && dialog == null)
        {
            dialog = new GuiDialogHopper(this, capi);
            if (dialog.TryOpen()) capi.Network.SendPacketClient(Inv.Open(plr));
            dialog.OnClosed += () =>
            {
                dialog?.Dispose();
                dialog = null;
            };
        }
        return true;
    }

    /// <summary>Slot clicks from <see cref="GuiDialogHopper"/> arrive as entity packets below 1000.</summary>
    public override void OnReceivedClientPacket(IServerPlayer player, int packetid, byte[] data)
    {
        if (packetid < 1000 && Inv.HasOpened(player))
        {
            Inv.InvNetworkUtil.HandleClientPacket(player, packetid, data);
            return;
        }
        base.OnReceivedClientPacket(player, packetid, data);
    }

    private void TryPickup(EntityPlayer player)
    {
        if (sapi == null || !Alive) return;
        var sp = player.Player as IServerPlayer;
        if (IsHitched) { sp?.SendIngameError("flywheel-seeder-hitched", Lang.Get("flywheel:msg-implement-unhitch-first", Model)); return; }
        if (Mechanism.Fold > 0) { sp?.SendIngameError("flywheel-seeder-folded", Lang.Get("flywheel:msg-implement-unfold-first", Model)); return; }
        if (Mechanism.Target == SeederTarget.Sow || Mechanism.Lift > 0)
        {
            sp?.SendIngameError("flywheel-seeder-lowered", Lang.Get("flywheel:msg-implement-raise-first", Model));
            return;
        }
        if (sp != null && !World.Claims.TryAccess(sp, Pos.AsBlockPos, EnumBlockAccessFlags.Use)) return;

        Item item = World.GetItem(new AssetLocation(FlywheelModSystem.Domain, "seeder-" + Config.Size));
        if (item == null)
        {
            World.Logger.Error("[Flywheel] No item for seed drill size '{0}', can't pick up.", Config.Size);
            return;
        }
        CloseForEveryone();
        var stack = new ItemStack(item);
        ItemSeeder.StoreContents(stack, Inv);
        if (!player.TryGiveItemStack(stack)) World.SpawnItemEntity(stack, Pos.XYZ.Add(0, 0.5, 0));
        World.Logger.Audit("{0} picked up {1} at {2}.", player.GetName(), Code, Pos.AsBlockPos);
        Die(EnumDespawnReason.PickedUp);
    }

    // =====================================================================
    //  Info
    // =====================================================================

    /// <summary>Parked / Refilling / Lowering / Sowing / Lowered / Raised for road / Folding / Folded.</summary>
    public string StateLabel()
    {
        switch (Mechanism.Target)
        {
            case SeederTarget.Transport:
                if (!Config.Foldable) return Lang.Get("flywheel:seeder-road");
                return Lang.Get(Mechanism.IsFolded ? "flywheel:seeder-folded" : "flywheel:seeder-folding");
            case SeederTarget.Sow:
                if (IsSowing) return Lang.Get("flywheel:seeder-sowing");
                return Lang.Get(Mechanism.AtSowPose ? "flywheel:seeder-lowered" : "flywheel:seeder-lowering");
            default:
                return Lang.Get(Refilling ? "flywheel:seeder-refilling" : "flywheel:seeder-parked");
        }
    }

    /// <summary>Display name of the seed in the hopper, or null.</summary>
    public string SeedName()
    {
        string code = SeedCode;
        if (code == null) return null;
        Item seed = World.GetItem(new AssetLocation(code));
        return seed?.GetHeldItemName(new ItemStack(seed)) ?? code;
    }

    public override string StatusText
    {
        get
        {
            string seed = SeedName();
            return seed == null
                ? Lang.Get("flywheel:seeder-status-empty", Model, StateLabel())
                : Lang.Get("flywheel:seeder-status", Model, StateLabel(), seed, SeedCount);
        }
    }

    public override string GetInfoText()
    {
        var sb = new System.Text.StringBuilder(base.GetInfoText());
        sb.AppendLine(StatusText);
        sb.AppendLine(Lang.Get(IsHitched ? "flywheel:info-hitched" : "flywheel:info-unhitched"));
        return sb.ToString();
    }

    public override WorldInteraction[] GetInteractionHelp(IClientWorldAccessor world, EntitySelection es, IClientPlayer player)
    {
        var help = base.GetInteractionHelp(world, es, player).ToList();
        help.Add(new WorldInteraction { ActionLangCode = "flywheel:help-hopper-fill", MouseButton = EnumMouseButton.Right });
        help.Add(new WorldInteraction { ActionLangCode = "flywheel:help-hopper", MouseButton = EnumMouseButton.Right, HotKeyCode = "shift" });
        help.Add(new WorldInteraction { ActionLangCode = "flywheel:help-hitch-eye", MouseButton = EnumMouseButton.Right, HotKeyCode = "shift" });
        help.Add(new WorldInteraction { ActionLangCode = "flywheel:help-pickup", MouseButton = EnumMouseButton.Left, HotKeyCode = "shift" });
        return help.ToArray();
    }

    public string DescribeState() => string.Format(
        "{0}: {1}, lid {2:0}, lift {3:0}, fold {4:0}, {5}, {6} x {7}, {8}, pin speed {9:0.00} b/s, articulation {10:0}°, planted {11}",
        Code, Mechanism.Target, Mechanism.Lid, Mechanism.Lift, Mechanism.Fold, IsSowing ? "sowing" : "not sowing",
        SeedCount, SeedCode ?? "no seed", IsHitched ? "hitched to " + TowedById : "unhitched",
        PinForwardSpeed, ArticulationDeg, PlantedCount);
}
