/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using Flywheel.Engine;
using Flywheel.Towing;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Flywheel.Plows;

/// <summary>
/// A towed plow (P-1 / P-3 / P-5). Tuning from <c>attributes.flywheel</c> (<see cref="PlowConfig"/>),
/// geometry from the art JSON (<see cref="PlowArt"/>), share points from the generated
/// <see cref="PlowDimensions"/>.
///
/// The server owns <see cref="PlowState.Target"/> and decides cutting; it publishes target,
/// depth, winding and cutting at about 4 Hz. Clients tick the same <see cref="PlowState"/> every
/// frame for smooth clips and snap to the server's values when they drift.
/// </summary>
public class EntityPlow : EntityTowable
{
    public const string AttrTarget = "flywheel:plowTarget";
    public const string AttrDepth = "flywheel:plowDepth";
    public const string AttrWinding = "flywheel:plowWinding";
    public const string AttrCutting = "flywheel:cutting";

    /// <summary>Most recently handled share positions; consecutive ticks overlap.</summary>
    private const int RecentCapacity = 256;

    private static readonly Dictionary<string, PlowArt> ArtCache = new Dictionary<string, PlowArt>();

    public PlowConfig Config { get; private set; }
    public PlowArt Art { get; private set; }
    public PlowResistance Draught { get; private set; }
    /// <summary>Lift depth, wing winding and the driver's target (named Lift: Entity.State is taken).</summary>
    public PlowState Lift { get; private set; }

    private PlowAnimator animator;
    private long lastPublishMs;
    private double pubDepth = -1, pubWinding = -1;
    private readonly HashSet<BlockPos> recent = new HashSet<BlockPos>();
    private readonly Queue<BlockPos> recentOrder = new Queue<BlockPos>();
    private long lastTillSoundMs;
    private float particleTimer;

    /// <summary>Server self-test only: till with no driver and no claim check.</summary>
    internal bool SelfTestTiller;
    /// <summary>Blocks this plow has turned to farmland since it was spawned (self-test, debug).</summary>
    public int TilledCount { get; private set; }

    public override string TowSize => Config.Size;
    public override string Model => Config.Model;
    public override HitchLimits Limits => new HitchLimits
    {
        Range = Config.HitchRange, MaxHeightGap = Config.HitchHeightGap,
        MaxAngleDeg = Config.HitchAngleDeg, MaxSpeed = Config.HitchMaxSpeed,
    };
    public override double HitchHintRange => Config.HitchHintRange;

    /// <summary>Cutting this tick: decided by the server, synced to clients.</summary>
    public bool IsCutting => WatchedAttributes.GetBool(AttrCutting, false);
    public override float WorkLoad => IsCutting ? Draught.CutLoad : 0f;
    public override float SpeedMult => IsCutting ? Draught.CutSpeedMult : 1f;

    public override double FrustumSphereRadius => Math.Max(3.0, (Art.MaxX - Art.MinX + Art.MaxZ - Art.MinZ) / 2.0 + 1.0);

    // =====================================================================
    //  Lifecycle
    // =====================================================================

    public override void Initialize(EntityProperties properties, ICoreAPI api, long inChunkIndex3d)
    {
        Config = (properties.Attributes?["flywheel"]?.AsObject<PlowConfig>(null) ?? new PlowConfig()).Sanitize();
        Art = LoadArt(api, Config.ArtAsset);
        var table = properties.Attributes?["flywheelResistance"]?.AsObject<PlowResistanceTable>(null) ?? new PlowResistanceTable();
        Draught = table.For(Art.Resistance);

        var (ex, ez) = TowLink.FromArt(Art.EyeX, Art.EyeZ, Config.ModelYawOffsetDeg);
        Link = new TowLink
        {
            EyeX = ex, EyeY = Art.EyeY, EyeZ = ez,
            L = Art.L,
            MaxArticulation = Config.MaxArticulationDeg * GameMath.DEG2RAD,
        };

        Lift = new PlowState(Art.Foldable, Config.LowerSeconds, Config.FoldSeconds)
        {
            Target = (PlowTarget)GameMath.Clamp(WatchedAttributes.GetInt(AttrTarget, 0), 0, 2),
            Depth = GameMath.Clamp(WatchedAttributes.GetDouble(AttrDepth, 0), 0, 1),
            Winding = Art.Foldable ? GameMath.Clamp(WatchedAttributes.GetDouble(AttrWinding, 0), 0, 1) : 0,
        };

        base.Initialize(properties, api, inChunkIndex3d);

        float shapeRot = properties.Client?.Shape?.rotateY ?? 0f;
        if (Math.Abs(shapeRot) > 0.01f)
        {
            api.Logger.Warning("[Flywheel] {0}: shape rotateY {1} should be 0 (the 1.22 renderer applies it twice; " +
                "modelYawOffsetDeg turns the model instead). The plow will be drawn turned from where it works.",
                Code, shapeRot);
        }

        if (capi != null)
        {
            animator = new PlowAnimator(this, capi);
            WatchedAttributes.RegisterModifiedListener(AttrTarget, () =>
                Lift.Target = (PlowTarget)GameMath.Clamp(WatchedAttributes.GetInt(AttrTarget, 0), 0, 2));
            WatchedAttributes.RegisterModifiedListener(AttrDepth, Reconcile);
            WatchedAttributes.RegisterModifiedListener(AttrWinding, Reconcile);
        }
        UpdateSelectionBox();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Shape, Shape> ShapeCache = new();

    /// <summary>
    /// Turn the model by <see cref="PlowConfig.ModelYawOffsetDeg"/> with a pivot element, as the
    /// engines do (<see cref="Flywheel.Engine.EngineShape"/>). Not the JSON <c>shape.rotateY</c>:
    /// the 1.22 renderer applies that both when tesselating and in the model matrix, so 180
    /// became 360 and the plow was drawn back to front: its eye where the code puts the tail.
    /// </summary>
    protected override void OnTesselation(ref Shape entityShape, string shapePathForLogging, ref bool shapeIsCloned)
    {
        if (entityShape != null && Config.ModelYawOffsetDeg != 0f)
        {
            Shape source = entityShape;
            Shape prepared;
            lock (ShapeCache)
            {
                if (!ShapeCache.TryGetValue(source, out prepared))
                {
                    prepared = source.Clone();
                    Flywheel.Engine.EngineShape.AddYawPivot(prepared, Config.ModelYawOffsetDeg);
                    ShapeCache.Add(source, prepared);
                }
            }
            entityShape = prepared;
            shapeIsCloned = true;
        }
        base.OnTesselation(ref entityShape, shapePathForLogging, ref shapeIsCloned);
    }

    private void Reconcile() =>
        Lift.Reconcile(WatchedAttributes.GetDouble(AttrDepth, Lift.Depth), WatchedAttributes.GetDouble(AttrWinding, Lift.Winding));

    private static PlowArt LoadArt(ICoreAPI api, string asset)
    {
        lock (ArtCache)
        {
            if (ArtCache.TryGetValue(asset, out PlowArt cached)) return cached;
            PlowArt art;
            try
            {
                IAsset file = api.Assets.TryGet(new AssetLocation(asset));
                if (file == null) throw new System.IO.FileNotFoundException(asset);
                art = PlowArt.Parse(file.ToText());
            }
            catch (Exception e)
            {
                api.Logger.Error("[Flywheel] Plow art {0} unreadable ({1}); using a 1-block stub.", asset, e.Message);
                art = new PlowArt { EyeX = -1.5, EyeY = 0.4, AxleX = -0.4, MinX = -1.6, MaxX = 1.5, MinZ = -0.7, MaxZ = 0.7, MaxY = 1.5, WheelRadius = 0.4 };
            }
            ArtCache[asset] = art;
            return art;
        }
    }

    // =====================================================================
    //  Server
    // =====================================================================

    protected override void OnServerTick(float dt)
    {
        Lift.Tick(dt);

        bool cutting = false;
        if (Tractor != null)
        {
            List<BlockPos> ground = ShareGround();
            bool inSoil = ground.Any(p => IsSoil(World.BlockAccessor.GetBlock(p)));
            cutting = PlowState.CuttingGate(Lift, PinForwardSpeed, inSoil, Config.MinCutSpeed);
            if (cutting)
            {
                IServerPlayer driver = (Tractor.Controller as EntityPlayer)?.Player as IServerPlayer;
                foreach (BlockPos pos in ground) Till(pos, driver);
            }
        }
        if (!cutting && recent.Count > 0) { recent.Clear(); recentOrder.Clear(); }

        if (cutting != IsCutting) WatchedAttributes.SetBool(AttrCutting, cutting);
        long now = World.ElapsedMilliseconds;
        if (now - lastPublishMs >= Config.SyncIntervalMs
            && (Math.Abs(Lift.Depth - pubDepth) > 0.001 || Math.Abs(Lift.Winding - pubWinding) > 0.001))
        {
            Publish();
        }
        UpdateSelectionBox();
    }

    private void Publish()
    {
        WatchedAttributes.SetInt(AttrTarget, (int)Lift.Target);
        WatchedAttributes.SetDouble(AttrDepth, pubDepth = Lift.Depth);
        WatchedAttributes.SetDouble(AttrWinding, pubWinding = Lift.Winding);
        lastPublishMs = World.ElapsedMilliseconds;
    }

    /// <summary>Server: the driver's lower (true) or transport (false) key.</summary>
    public void Toggle(bool lower, IServerPlayer player)
    {
        PlowTarget next = lower ? Lift.NextForLower() : Lift.NextForTransport();
        Lift.Target = next;
        Publish();
        player?.SendMessage(GlobalConstants.GeneralChatGroup,
            Lang.Get("flywheel:msg-plow-target", Model, Lang.Get(TargetLangKey(next))), EnumChatType.Notification);
        World.PlaySoundAt(new AssetLocation("game:sounds/block/heavymetal-hit"), this, null, true, 12f, 0.3f);
    }

    /// <summary>Self-test and tools: set the target directly.</summary>
    public void SetTarget(PlowTarget target)
    {
        Lift.Target = target;
        Publish();
    }

    /// <summary>Share points (<see cref="PlowDimensions.Soil"/>, the soilN attachment points)
    /// through the plow's pose, projected down to the block they cut.</summary>
    public List<BlockPos> ShareGround()
    {
        var result = new List<BlockPos>();
        double[,] soil = PlowDimensions.Soil[Config.SizeIndex];
        for (int i = 0; i < soil.GetLength(0); i++)
        {
            var (lx, lz) = TowLink.FromArt(soil[i, 0], soil[i, 1], Config.ModelYawOffsetDeg);
            var (wx, wz) = TowLink.Rotate(Pos.Yaw, lx, lz);
            BlockPos ground = GroundBlock(Pos.X + wx, Pos.Y, Pos.Z + wz);
            if (ground != null) result.Add(ground);
        }
        return result;
    }

    /// <summary>The first block at or below the plow's level that isn't air or a plant.</summary>
    private BlockPos GroundBlock(double x, double y, double z)
    {
        IBlockAccessor ba = World.BlockAccessor;
        int top = (int)Math.Floor(y + 0.5);
        var pos = new BlockPos((int)Math.Floor(x), top, (int)Math.Floor(z), Pos.Dimension);
        for (int by = top; by >= top - 3; by--)
        {
            pos.Y = by;
            Block block = ba.GetBlock(pos);
            if (block.Id == 0 || (block.Replaceable >= 6000 && !IsSoil(block))) continue;
            return pos.Copy();
        }
        return null;
    }

    private static bool IsSoil(Block block) =>
        block?.Code != null && (block.Code.PathStartsWith("soil") || block.Code.PathStartsWith("farmland"));

    /// <summary>
    /// Turn one soil block to farmland exactly as the vanilla hoe does (ItemHoe.DoTill): only
    /// soil-*, into farmland-dry-&lt;fertility&gt;, the soil's nutrient block entity handed to the new
    /// farmland, the soil's place sound. Unlike the hoe, a plant on top (tall grass, flowers:
    /// replaceable blocks) is ploughed under instead of blocking the cut; anything else on top
    /// does block it. Needs the driver's build access; no driver, no tilling.
    /// </summary>
    private void Till(BlockPos pos, IServerPlayer driver)
    {
        if (recent.Contains(pos)) return;
        Remember(pos);

        IBlockAccessor ba = World.BlockAccessor;
        Block block = ba.GetBlock(pos);
        if (block?.Code == null || !block.Code.PathStartsWith("soil")) return;
        if (!SelfTestTiller && (driver == null || !World.Claims.TryAccess(driver, pos, EnumBlockAccessFlags.BuildOrBreak))) return;

        BlockPos up = pos.UpCopy();
        Block above = ba.GetBlock(up);
        bool clearAbove = false;
        if (above.Id != 0)
        {
            if (above.Replaceable < 6000 || above.IsLiquid()) return;
            clearAbove = true;
        }

        Block farmland = World.GetBlock(new AssetLocation("game:farmland-dry-" + block.LastCodePart(1)));
        if (farmland == null) return;

        TreeAttribute nutrients = null;
        if (ba.GetBlockEntity(pos) is BlockEntitySoilNutrition soilBe)
        {
            nutrients = new TreeAttribute();
            soilBe.ToTreeAttributes(nutrients);
        }

        if (clearAbove) ba.SetBlock(0, up);
        long now = World.ElapsedMilliseconds;
        if (block.Sounds != null && now - lastTillSoundMs > 250)
        {
            lastTillSoundMs = now;
            World.PlaySoundAt(block.Sounds.Place, pos, 0.4, null, 1f); // as ItemHoe.DoTill
        }
        ba.SetBlock(farmland.BlockId, pos);
        if (ba.GetBlockEntity(pos) is BlockEntityFarmland farmlandBe) farmlandBe.OnCreatedFromSoil(block, nutrients);
        ba.MarkBlockDirty(pos);
        TilledCount++;
    }

    private void Remember(BlockPos pos)
    {
        BlockPos copy = pos.Copy();
        recent.Add(copy);
        recentOrder.Enqueue(copy);
        while (recentOrder.Count > RecentCapacity) recent.Remove(recentOrder.Dequeue());
    }

    // =====================================================================
    //  Client
    // =====================================================================

    protected override void OnClientFrame(float dt)
    {
        Lift.Tick(dt);
        animator?.Frame(dt);
        UpdateSelectionBox();

        // Dirt thrown up at the shares while cutting: visual only.
        if (!IsCutting) return;
        particleTimer -= dt;
        if (particleTimer > 0f) return;
        particleTimer = 0.1f;
        foreach (BlockPos ground in ShareGround())
        {
            var at = new Vec3d(ground.X + 0.5, ground.Y + 1.02, ground.Z + 0.5);
            World.SpawnCubeParticles(ground, at, 0.4f, 2, 0.6f, null, null);
        }
    }

    protected override void OnLinkChanged()
    {
        if (sapi != null && !IsHitched && IsCutting) WatchedAttributes.SetBool(AttrCutting, false);
    }

    // =====================================================================
    //  Footprint
    // =====================================================================

    /// <summary>Selection box: the axis-aligned bounds of the raised footprint at this heading;
    /// the large plow's narrower folded footprint once its wings are past half way.</summary>
    private void UpdateSelectionBox()
    {
        if (SelectionBox == null || Art == null) return;
        double minX = Art.MinX, maxX = Art.MaxX, minZ = Art.MinZ, maxZ = Art.MaxZ, height = Art.MaxY;
        if (Lift.Foldable && Lift.Winding > 0.5 && Config.FoldedWidth > 0)
        {
            minZ = -Config.FoldedWidth / 2; maxZ = Config.FoldedWidth / 2;
        }
        if (Lift.Foldable && Lift.Winding > 0 && Config.FoldedHeight > 0) height = Math.Max(height, Config.FoldedHeight);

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
        if (!sneaking) return; // plain clicks do nothing yet

        if (mode == EnumInteractMode.Attack) { TryPickup(player); return; }
        if (sapi != null && player.Player is IServerPlayer sp)
        {
            Api.ModLoader.GetModSystem<HitchSystem>()?.ToggleOnFoot(sp, this);
        }
    }

    private void TryPickup(EntityPlayer player)
    {
        if (sapi == null || !Alive) return;
        var sp = player.Player as IServerPlayer;
        if (IsHitched) { sp?.SendIngameError("flywheel-plow-hitched", Lang.Get("flywheel:msg-plow-unhitch-first")); return; }
        if (Lift.Winding > 0) { sp?.SendIngameError("flywheel-plow-folded", Lang.Get("flywheel:msg-plow-unfold-first")); return; }
        if (Lift.Target == PlowTarget.Working || Lift.Depth > 0) { sp?.SendIngameError("flywheel-plow-lowered", Lang.Get("flywheel:msg-plow-raise-first")); return; }
        if (sp != null && !World.Claims.TryAccess(sp, Pos.AsBlockPos, EnumBlockAccessFlags.Use)) return;

        Item item = World.GetItem(new AssetLocation(FlywheelModSystem.Domain, "plow-" + Config.Size));
        if (item == null)
        {
            World.Logger.Error("[Flywheel] No item for plow size '{0}', can't pick up.", Config.Size);
            return;
        }
        var stack = new ItemStack(item);
        if (!player.TryGiveItemStack(stack)) World.SpawnItemEntity(stack, Pos.XYZ.Add(0, 0.5, 0));
        World.Logger.Audit("{0} picked up {1} at {2}.", player.GetName(), Code, Pos.AsBlockPos);
        Die(EnumDespawnReason.PickedUp);
    }

    // =====================================================================
    //  Info
    // =====================================================================

    private static string TargetLangKey(PlowTarget t) => t switch
    {
        PlowTarget.Working => "flywheel:plow-working",
        PlowTarget.Transport => "flywheel:plow-transport",
        _ => "flywheel:plow-raised",
    };

    public override string StatusText =>
        IsCutting
            ? Lang.Get("flywheel:plow-status-cutting", Model, Lang.Get(TargetLangKey(Lift.Target)))
            : Lang.Get("flywheel:plow-status", Model, Lang.Get(TargetLangKey(Lift.Target)));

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
        help.Add(new WorldInteraction { ActionLangCode = "flywheel:help-hitch", MouseButton = EnumMouseButton.Right, HotKeyCode = "shift" });
        help.Add(new WorldInteraction { ActionLangCode = "flywheel:help-pickup", MouseButton = EnumMouseButton.Left, HotKeyCode = "shift" });
        return help.ToArray();
    }

    public string DescribeState() => string.Format(
        "{0}: {1}, depth {2:0.00}, winding {3:0.00}, {4}, pin speed {5:0.00} b/s, articulation {6:0}°, tilled {7}",
        Code, Lift.Target, Lift.Depth, Lift.Winding, IsHitched ? "hitched to " + TowedById : "unhitched",
        PinForwardSpeed, ArticulationDeg, TilledCount);
}
