/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using System.IO;
using System.Linq;
using Flywheel.Effects;
using Flywheel.Towing;
using Flywheel.Gui;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace Flywheel.Engine;

/// <summary>
/// A drivable steam traction engine. One class for every size: all tuning comes from
/// <c>attributes.flywheel</c> in the entity JSON (<see cref="EngineConfig"/>).
///
/// Authority: the boiler is simulated on the server only and published to WatchedAttributes
/// (at most ~4 Hz). Driving follows the 1.22 controlled-mount chain: both sides run the
/// <see cref="DriveController"/> from the seat's controls, the controlling client's copy moves
/// the entity and streams its position to the server.
/// </summary>
public class EntityTractionEngine : Entity, ISeatInstSupplier, IMountableListener, IRenderer
{
    // ---- WatchedAttributes keys (synced to clients and saved with the entity) ----
    public const string AttrWater = "fw-water";
    public const string AttrTemp = "fw-temp";
    public const string AttrFuelTimer = "fw-fueltimer";
    public const string AttrFuelTotal = "fw-fueltotal";
    public const string AttrFuelCode = "fw-fuelcode";
    public const string AttrTargetTemp = "fw-targettemp";
    public const string AttrSteer = "fw-steer";
    public const string AttrFirebox = "fw-firebox";
    /// <summary>Bool, default true. Saved, and synced so every client simulates the same gear.</summary>
    public const string AttrInGear = "fw-ingear";
    /// <summary>Out-of-gear crank revs (DriveController.NeutralRevs) for spectators' animation.</summary>
    public const string AttrRevs = "fw-revs";
    /// <summary>Long: EntityId of the implement this engine tows; 0 = none. Saved and synced.</summary>
    public const string AttrTowing = "flywheel:towing";

    private const int PublishIntervalMs = 250;
    private const int AmbientIntervalMs = 5000;

    public EngineConfig Config { get; private set; }
    public FireboxInventory Inv { get; private set; }
    public DriveController Drive { get; private set; }
    /// <summary>The authoritative boiler; null on clients (they read the published gauges).</summary>
    public Boiler Boiler { get; private set; }

    /// <summary>"small", "medium" or "large", from the entity code.</summary>
    public string Size => Code?.Path?.Split('-').LastOrDefault() ?? "small";

    private ICoreClientAPI capi;
    private ICoreServerAPI sapi;
    private long controllingEntityId;
    private long lastPublishMs;
    private long lastAmbientMs = -AmbientIntervalMs;
    private float ambientC = 20f;
    private float lastPublishedSteer;
    private float lastPublishedRevs;
    private float pubWater = -1f, pubTemp = -1000f, pubFuel = -1f;
    private float pubFire = -1f, pubLoad = -1f, pubRelief = -1f;
    private GuiDialogBoiler dialog;
    private EngineVisuals visuals;
    private float towedMissing;
    private long lastJackknifeMsgMs = -10000;

    /// <summary>Server-only drive input with nobody in the seat (the plow self-test). Null = none.</summary>
    public DriveInput? DebugInput;

    public override bool IsCreature => true;
    public override bool ApplyGravity => true;
    public override bool IsInteractable => true;
    public override float MaterialDensity => 7800f;
    /// <summary>Big enough for the whole body from its ground-centre origin, chimney included.</summary>
    public override double FrustumSphereRadius =>
        Math.Max(3.0, Math.Sqrt(Config.Length * Config.Length / 4 + Config.Width * Config.Width / 4 + 16.0));
    public double RenderOrder => 0.0;
    public int RenderRange => 999;

    // =====================================================================
    //  Lifecycle
    // =====================================================================

    public override void Initialize(EntityProperties properties, ICoreAPI api, long inChunkIndex3d)
    {
        Config = (properties.Attributes?["flywheel"]?.AsObject<EngineConfig>(null) ?? new EngineConfig()).Sanitize();
        Drive = new DriveController(Config);

        base.Initialize(properties, api, inChunkIndex3d);

        capi = api as ICoreClientAPI;
        sapi = api as ICoreServerAPI;
        UpdateSelectionBox();

        Inv = new FireboxInventory(Config.FireboxSlots, EntityId, api);
        if (WatchedAttributes[AttrFirebox] is ITreeAttribute invTree) Inv.FromTreeAttributes(invTree);

        if (sapi != null)
        {
            Boiler = new Boiler(Config, ambientC);
            LoadBoilerFromAttributes();
            Inv.SlotModified += OnSlotModified;
        }
        else
        {
            WatchedAttributes.RegisterModifiedListener(AttrFirebox, () =>
            {
                if (WatchedAttributes[AttrFirebox] is ITreeAttribute tree) Inv.FromTreeAttributes(tree);
            });
            capi.Event.RegisterRenderer(this, EnumRenderStage.Before, "flywheel-engine");
            visuals = new EngineVisuals(this, capi);
        }
    }

    private void LoadBoilerFromAttributes()
    {
        var wa = WatchedAttributes;
        Boiler.WaterL = GameMath.Clamp(wa.GetFloat(AttrWater, 0f), 0f, Config.WaterCapacityL);
        Boiler.TempC = wa.GetFloat(AttrTemp, ambientC);
        Boiler.FuelTimer = wa.GetFloat(AttrFuelTimer, 0f);
        Boiler.FuelTimerTotal = wa.GetFloat(AttrFuelTotal, 0f);
        Boiler.CurrentFuelCode = wa.GetString(AttrFuelCode, null);
        Boiler.TargetTempC = wa.GetFloat(AttrTargetTemp, 0f);
        if (Boiler.FuelTimer <= 0f) Boiler.Extinguish();
    }

    private bool GaugesChanged() =>
        Math.Abs(Boiler.WaterL - pubWater) >= 0.01f
        || Math.Abs(Boiler.TempC - pubTemp) >= 0.1f
        || Math.Abs(Boiler.FuelTimer - pubFuel) >= 0.2f
        || Math.Abs(SteamFire() - pubFire) >= 0.01f
        || Math.Abs(SteamLoad() - pubLoad) >= 0.02f
        || Math.Abs(SteamRelief() - pubRelief) >= 0.005f;

    // ---- SteamVehicle inputs (published with the gauges; see Flywheel.Effects) ----

    /// <summary>0..1, how hard the fire is: the current fuel's target over the firebox cap.</summary>
    private float SteamFire() =>
        Boiler.IsBurning ? GameMath.Clamp(Boiler.TargetTempC / Config.MaxTempC, 0f, 1f) : 0f;

    /// <summary>0..1 work load: throttle while moving, or the revs while running out of gear,
    /// raised to a working implement's load.</summary>
    private float SteamLoad()
    {
        float load = !Drive.InGear ? Drive.NeutralRevs
            : Math.Abs(Drive.Speed) > 0.02f ? Math.Abs(Drive.Throttle) : 0f;
        // A working implement makes the exhaust labour: max(throttle, cut load).
        return Math.Max(load, Towed?.WorkLoad ?? 0f);
    }

    /// <summary>Pressure as a fraction of the relief setting: valves lift at 1, reseat at 0.91.</summary>
    private float SteamRelief() => Boiler.ReliefFraction(Boiler.TempC, Boiler.WaterL, Config.ReliefTempC);

    /// <summary>Copy the boiler into WatchedAttributes. Throttled by the caller; forced on events.</summary>
    private void PublishBoiler()
    {
        if (Boiler == null) return;
        var wa = WatchedAttributes;
        wa.SetFloat(AttrWater, Boiler.WaterL);
        wa.SetFloat(AttrTemp, Boiler.TempC);
        wa.SetFloat(AttrFuelTimer, Boiler.FuelTimer);
        wa.SetFloat(AttrFuelTotal, Boiler.FuelTimerTotal);
        wa.SetFloat(AttrTargetTemp, Boiler.TargetTempC);
        if (Boiler.CurrentFuelCode != null) wa.SetString(AttrFuelCode, Boiler.CurrentFuelCode);
        else wa.RemoveAttribute(AttrFuelCode);
        wa.SetFloat(SteamVehicle.FireKey, pubFire = SteamFire());
        wa.SetFloat(SteamVehicle.LoadKey, pubLoad = SteamLoad());
        wa.SetFloat(SteamVehicle.PressureKey, pubRelief = SteamRelief());
        lastPublishMs = World.ElapsedMilliseconds;
        pubWater = Boiler.WaterL;
        pubTemp = Boiler.TempC;
        pubFuel = Boiler.FuelTimer;
    }

    private void PublishInventory()
    {
        var tree = new TreeAttribute();
        Inv.ToTreeAttributes(tree);
        WatchedAttributes[AttrFirebox] = tree;
        WatchedAttributes.MarkPathDirty(AttrFirebox);
    }

    /// <summary>Make sure the save holds the live boiler state, not the last 4 Hz snapshot.</summary>
    public override void ToBytes(BinaryWriter writer, bool forClient)
    {
        if (!forClient && sapi != null) PublishBoiler();
        base.ToBytes(writer, forClient);
    }

    public override void OnEntityDespawn(EntityDespawnData despawn)
    {
        base.OnEntityDespawn(despawn);
        if (capi != null)
        {
            capi.Event.UnregisterRenderer(this, EnumRenderStage.Before);
            visuals?.Dispose();
            visuals = null;
            dialog?.TryClose();
        }
    }

    public void Dispose() { }

    /// <summary>Swap in the prepared shape (yaw pivot + steering clip, see <see cref="EngineShape"/>)
    /// before the base builds the animator from it, so it's built once, from the right shape.</summary>
    protected override void OnTesselation(ref Shape entityShape, string shapePathForLogging, ref bool shapeIsCloned)
    {
        if (entityShape != null)
        {
            entityShape = EngineShape.Prepare(entityShape, Config, Api.Logger, shapePathForLogging);
            // Never the vanilla cached animator: its cache is keyed on the unprepared shape.
            shapeIsCloned = true;
        }
        base.OnTesselation(ref entityShape, shapePathForLogging, ref shapeIsCloned);
    }

    // =====================================================================
    //  Footprint
    // =====================================================================

    /// <summary>
    /// Entity selection boxes are axis-aligned and the JSON size is square, which for a 6-block
    /// engine would select it from well off its sides. Keep the box at the bounding box of the
    /// real footprint for the current heading instead. Both sides run this every tick from yaw
    /// alone (two trig calls), so nothing that resets the box can leave it stale.
    /// </summary>
    private void UpdateSelectionBox()
    {
        if (SelectionBox == null) return;
        float c = Math.Abs(GameMath.Cos(Pos.Yaw)), s = Math.Abs(GameMath.Sin(Pos.Yaw));
        float hx = s * Config.Length / 2f + c * Config.Width / 2f;
        float hz = c * Config.Length / 2f + s * Config.Width / 2f;
        SelectionBox.Set(-hx, SelectionBox.Y1, -hz, hx, SelectionBox.Y2, hz);
    }

    // =====================================================================
    //  Gauges (readable on both sides)
    // =====================================================================

    public float WaterL => Boiler?.WaterL ?? WatchedAttributes.GetFloat(AttrWater, 0f);
    public float TempC => Boiler?.TempC ?? WatchedAttributes.GetFloat(AttrTemp, ambientC);
    public float FuelTimer => Boiler?.FuelTimer ?? WatchedAttributes.GetFloat(AttrFuelTimer, 0f);
    public float FuelTimerTotal => Boiler?.FuelTimerTotal ?? WatchedAttributes.GetFloat(AttrFuelTotal, 0f);
    public string CurrentFuelCode => Boiler != null ? Boiler.CurrentFuelCode : WatchedAttributes.GetString(AttrFuelCode, null);
    public bool IsBurning => FuelTimer > 0f;
    /// <summary>Safety valves lifting (relief pressure reached, water in the boiler).</summary>
    public bool ReliefOpen => Boiler?.ReliefOpen
        ?? WatchedAttributes.GetFloat(SteamVehicle.PressureKey, 0f) >= SteamData.OpenAt;
    public float Pressure => Boiler.PressureFor(TempC, WaterL, Config.WorkingTempC);

    /// <summary>False while out of gear (idling in place). Server-owned, synced.</summary>
    public bool InGear => WatchedAttributes.GetBool(AttrInGear, true);

    /// <summary>Out-of-gear crank speed (0..1 of full rate) to animate: live for the driver,
    /// synced for everyone else; 0 in gear.</summary>
    public float VisualNeutralRevs =>
        InGear ? 0f : capi != null && IsLocalPlayerController ? Drive.NeutralRevs : WatchedAttributes.GetFloat(AttrRevs, 0f);

    /// <summary>Steering to show on the front axle: live input for the driver, synced for everyone else.</summary>
    public float VisualSteer =>
        capi != null && IsLocalPlayerController ? Drive.Steer : WatchedAttributes.GetFloat(AttrSteer, 0f);

    // =====================================================================
    //  Simulation
    // =====================================================================

    public override void OnGameTick(float dt)
    {
        base.OnGameTick(dt);
        UpdateSelectionBox();
        CheckTowed(dt);
        if (sapi != null) ServerTick(dt);
        else visuals?.OnGameTick(dt);
    }

    // =====================================================================
    //  Towing (the implement drives the linking; see EntityTowable)
    // =====================================================================

    public long TowingId => WatchedAttributes.GetLong(AttrTowing, 0);
    /// <summary>The linked implement, or null (none, or not loaded yet).</summary>
    public EntityTowable Towed { get; private set; }

    /// <summary>Drawpin in this engine's local frame (+X forward), blocks.</summary>
    public (double X, double Y, double Z) DrawpinLocal
    {
        get
        {
            float[] pin = Config.Drawpin;
            var (x, z) = TowLink.FromArt(pin[0], pin[2], Config.ModelYawOffsetDeg);
            return (x, pin[1], z);
        }
    }

    /// <summary>World position of the drawpin.</summary>
    public Vec3d DrawpinWorld()
    {
        var (lx, ly, lz) = DrawpinLocal;
        var (dx, dz) = TowLink.Rotate(Pos.Yaw, lx, lz);
        return new Vec3d(Pos.X + dx, Pos.Y + ly, Pos.Z + dz);
    }

    internal void AttachTowed(EntityTowable towed)
    {
        Towed = towed;
        Drive.Tow = towed;
        towedMissing = 0;
    }

    internal void DetachTowed(EntityTowable towed)
    {
        if (Towed != towed) return;
        Towed = null;
        Drive.Tow = null;
    }

    /// <summary>Drop a stale link; on the server, clear a towing record whose implement is really
    /// gone (its area is loaded and it isn't there) after <see cref="EntityTowable.PartnerTimeoutSec"/>.</summary>
    private void CheckTowed(float dt)
    {
        long id = TowingId;
        if (Towed != null && (id != Towed.EntityId || !Towed.Alive || Towed.State == EnumEntityState.Despawned || Towed.TowedById != EntityId))
        {
            DetachTowed(Towed);
        }
        if (id == 0 || Towed != null || sapi == null) { towedMissing = 0; return; }
        if (World.GetEntityById(id) is EntityTowable t && t.TowedById == EntityId) { towedMissing = 0; return; }

        var ba = World.BlockAccessor;
        for (int dx = -8; dx <= 8; dx += 16)
        for (int dz = -8; dz <= 8; dz += 16)
        {
            if (ba.GetChunkAtBlockPos(new BlockPos((int)Pos.X + dx, (int)Pos.Y, (int)Pos.Z + dz, Pos.Dimension)) == null) return;
        }
        towedMissing += dt;
        if (towedMissing >= EntityTowable.PartnerTimeoutSec)
        {
            World.Logger.Notification("[Flywheel] {0} {1} at {2}: towed implement {3} is missing; unhitched.", Code, EntityId, Pos.AsBlockPos, id);
            WatchedAttributes.SetLong(AttrTowing, 0);
            towedMissing = 0;
        }
    }

    private void ServerTick(float dt)
    {
        long now = World.ElapsedMilliseconds;
        if (now - lastAmbientMs >= AmbientIntervalMs)
        {
            lastAmbientMs = now;
            ClimateCondition climate = World.BlockAccessor.GetClimateAt(Pos.AsBlockPos, EnumGetClimateMode.NowValues);
            if (climate != null) ambientC = climate.Temperature;
        }

        // Driving runs here too so the server knows the throttle (steam demand) and can coast
        // the engine on its own once the driver gets off.
        SimulateDrive(dt);

        BoilerEvents events = Boiler.Tick(dt, ambientC, Drive.Throttle, Inv.TakeOneFuel, 1f + (Towed?.WorkLoad ?? 0f));
        if ((events & BoilerEvents.BoiledDry) != 0) WarnBoiledDry();

        // Gauges go out at most every PublishIntervalMs, and only when they moved;
        // fire events go out at once. A cold, parked engine sends nothing.
        if (events != BoilerEvents.None) PublishBoiler();
        else if (now - lastPublishMs >= PublishIntervalMs && GaugesChanged()) PublishBoiler();

        if (Math.Abs(Drive.Steer - lastPublishedSteer) > 0.05f || (Drive.Steer == 0f && lastPublishedSteer != 0f))
        {
            lastPublishedSteer = Drive.Steer;
            WatchedAttributes.SetFloat(AttrSteer, Drive.Steer);
        }

        float revs = Drive.NeutralRevs;
        if (Math.Abs(revs - lastPublishedRevs) > 0.03f || (revs == 0f && lastPublishedRevs != 0f))
        {
            lastPublishedRevs = revs;
            WatchedAttributes.SetFloat(AttrRevs, revs);
        }

        FlywheelModSystem.Debug(Api, "engine {0}: water={1:0.0}L temp={2:0}C p={3:0.00} fuel={4:0.0}s speed={5:0.00} ev={6}",
            EntityId, Boiler.WaterL, Boiler.TempC, Boiler.Pressure, Boiler.FuelTimer, Drive.Speed, events);
    }

    private void WarnBoiledDry()
    {
        foreach (var seat in Seatable?.Seats ?? Array.Empty<IMountableSeat>())
        {
            if (seat.Passenger is EntityPlayer ep && ep.Player is IServerPlayer sp)
            {
                sp.SendMessage(GlobalConstants.GeneralChatGroup, Lang.Get("flywheel:msg-boiled-dry"), EnumChatType.Notification);
            }
        }
    }

    /// <summary>Client: run the drive model every render frame for smooth motion (boat pattern).</summary>
    public void OnRenderFrame(float dt, EnumRenderStage stage)
    {
        if (capi == null || capi.IsGamePaused) return;
        SimulateDrive(dt);
        visuals?.OnRenderFrame(dt);
    }

    private EntityBehaviorSeatable seatable;
    private EntityBehaviorSeatable Seatable => seatable ??= GetBehavior<EntityBehaviorSeatable>();

    private IMountableSeat ControllingSeat()
    {
        var seats = Seatable?.Seats;
        if (seats == null) return null;
        IMountableSeat fallback = null;
        foreach (var seat in seats)
        {
            if (!seat.CanControl || seat.Passenger == null) continue;
            if (seat.Passenger.EntityId == controllingEntityId) return seat;
            fallback ??= seat;
        }
        return fallback;
    }

    public Entity Controller => ControllingSeat()?.Passenger;

    private bool IsLocalPlayerController =>
        capi != null && Controller != null && Controller.EntityId == capi.World.Player?.Entity?.EntityId;

    private void SimulateDrive(float dt)
    {
        dt = Math.Min(dt, 0.25f);
        IMountableSeat seat = ControllingSeat();

        // Controlled-mount chain step 1: assign the Controller on every pass. With it set,
        // the riding client integrates our passive physics and streams the position.
        if (Seatable != null) Seatable.Controller = seat?.Passenger;

        var input = DriveInput.None;
        if (seat?.Controls is EntityControls c)
        {
            input = new DriveInput { Forward = c.Forward, Backward = c.Backward, Left = c.Left, Right = c.Right };
        }
        else if (seat == null && sapi != null && DebugInput.HasValue)
        {
            input = DebugInput.Value;
        }
        Drive.InGear = InGear;
        Drive.Step(dt, input, Pressure);

        if (Drive.Jackknifed && capi != null && IsLocalPlayerController
            && World.ElapsedMilliseconds - lastJackknifeMsgMs > 2000)
        {
            lastJackknifeMsgMs = World.ElapsedMilliseconds;
            capi.TriggerIngameError(this, "flywheel-jackknifed", Lang.Get("flywheel:msg-jackknifed"));
        }

        bool authoritative = sapi != null ? seat == null : IsLocalPlayerController;
        if (!authoritative && sapi == null) return; // spectators: interpolation moves us

        if (seat == null && Drive.Speed == 0f && !(sapi != null && DebugInput.HasValue))
        {
            // Parked: a heavy engine doesn't slide. Ground drag is off in the JSON so that
            // driving speed is exact; this is what holds it still instead.
            if (OnGround) { Pos.Motion.X = 0; Pos.Motion.Z = 0; }
            return;
        }

        // Yaw first, through the multibox so a blocked turn is refused.
        if (Drive.YawRateDeg != 0f)
        {
            float newYaw = Pos.Yaw + Drive.YawRateDeg * GameMath.DEG2RAD * dt;
            var physics = GetBehavior<EntityBehaviorPassivePhysicsMultiBox>();
            if (physics == null || physics.AdjustCollisionBoxesToYaw(dt * 60f, true, newYaw)) Pos.Yaw = newYaw;
        }

        // Set (never add) the horizontal motion. Motion is blocks per 1/60 s.
        Vec3f fwd = Forward(Pos.Yaw);
        double perTick = Drive.Speed / 60.0;
        Pos.Motion.X = fwd.X * perTick;
        Pos.Motion.Z = fwd.Z * perTick;

        if (authoritative) TryStepUp();

        // The server only runs physics for entities some player tracks. The self-test drives
        // with nobody online, so it moves the engine itself (flat pad, nothing to collide with).
        if (sapi != null && DebugInput.HasValue && IsTracked == 0)
        {
            Pos.X += Pos.Motion.X * dt * 60.0;
            Pos.Z += Pos.Motion.Z * dt * 60.0;
        }
    }

    /// <summary>Server: the driver asked to change gear (hotkey). Only from (nearly) standing.</summary>
    public void ToggleGear(IServerPlayer player)
    {
        if (sapi == null || Controller == null || Controller.EntityId != player.Entity?.EntityId) return;
        bool wantInGear = !InGear;
        Drive.InGear = InGear;
        if (!Drive.SetGear(wantInGear))
        {
            player.SendIngameError("flywheel-shift-moving", Lang.Get("flywheel:msg-shift-moving"));
            return;
        }
        WatchedAttributes.SetBool(AttrInGear, wantInGear);
        player.SendMessage(GlobalConstants.GeneralChatGroup,
            Lang.Get(wantInGear ? "flywheel:msg-in-gear" : "flywheel:msg-out-of-gear"), EnumChatType.Notification);
        World.PlaySoundAt(new AssetLocation("game:sounds/block/heavymetal-hit"), this, null, true, 12f, 0.5f);
    }

    /// <summary>World direction the model's +X (front) points at for a given yaw.</summary>
    public static Vec3f Forward(float yaw) => new Vec3f(-GameMath.Sin(yaw), 0f, -GameMath.Cos(yaw));

    /// <summary>
    /// Passive physics has no step height. When the collision boxes would hit something just
    /// ahead, look for the lowest lift up to <see cref="EngineConfig.StepHeight"/> that clears it.
    /// The probe must clear the obstacle at the lead position, so walls aren't climbable.
    /// </summary>
    private void TryStepUp()
    {
        double mx = Pos.Motion.X, mz = Pos.Motion.Z;
        double len = Math.Sqrt(mx * mx + mz * mz);
        if (len < 1e-5 || Math.Abs(Pos.Motion.Y) > 0.1) return;

        Cuboidf[] boxes = CurrentCollisionBoxes();
        if (boxes == null || boxes.Length == 0) return;

        double lead = 0.15 / len;
        var probe = new Vec3d(Pos.X + mx * lead, Pos.Y + 0.01, Pos.Z + mz * lead);
        if (!AnyBoxColliding(boxes, probe)) return;

        for (float h = 0.0625f; h <= Config.StepHeight + 0.001f; h += 0.0625f)
        {
            probe.Y = Pos.Y + h;
            if (!AnyBoxColliding(boxes, probe))
            {
                Pos.Y += h + 0.001;
                return;
            }
        }
    }

    // The multibox keeps its yaw-rotated boxes in a protected field; read it rather than
    // replacing the vanilla physics behavior. Falls back to the plain hitbox.
    private static readonly System.Reflection.FieldInfo MultiBoxesField =
        typeof(EntityBehaviorPassivePhysicsMultiBox).GetField("CollisionBoxes",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    private Cuboidf[] CurrentCollisionBoxes()
    {
        var physics = GetBehavior<EntityBehaviorPassivePhysicsMultiBox>();
        if (physics != null && MultiBoxesField?.GetValue(physics) is Cuboidf[] boxes && boxes.Length > 0) return boxes;
        return CollisionBox != null ? new[] { CollisionBox } : null;
    }

    private bool AnyBoxColliding(Cuboidf[] boxes, Vec3d at)
    {
        foreach (var box in boxes)
        {
            if (World.CollisionTester.IsColliding(World.BlockAccessor, box, at, false)) return true;
        }
        return false;
    }

    // =====================================================================
    //  Seats
    // =====================================================================

    public IMountableSeat CreateSeat(IMountable mountable, string seatId, SeatConfig config) =>
        new TractionEngineSeat(mountable, seatId, config);

    public void DidMount(EntityAgent entityAgent)
    {
        if (entityAgent.MountedOn != null && entityAgent.MountedOn.CanControl && controllingEntityId <= 0)
        {
            controllingEntityId = entityAgent.EntityId;
        }
    }

    public void DidUnmount(EntityAgent entityAgent)
    {
        if (controllingEntityId == entityAgent.EntityId)
        {
            var next = Seatable?.Seats.FirstOrDefault(s => s.CanControl && s.Passenger != null && s.Passenger != entityAgent);
            controllingEntityId = next?.Passenger?.EntityId ?? 0;
        }

        // While controlled, interpolation stops applying server positions but keeps queueing
        // them; flush that queue for the rider who just got off so the engine doesn't snap back.
        if (capi != null && entityAgent == capi.World.Player?.Entity)
        {
            var interp = GetBehavior<EntityBehaviorInterpolatePosition>();
            if (interp != null)
            {
                EnumHandling handled = EnumHandling.PassThrough;
                interp.OnReceivedServerPos(true, ref handled);
            }
        }
    }

    public bool AnyMounted() => Seatable?.AnyMounted() == true;

    // =====================================================================
    //  Interaction
    // =====================================================================

    public override void OnInteract(EntityAgent byEntity, ItemSlot itemslot, Vec3d hitPosition, EnumInteractMode mode)
    {
        if (byEntity is not EntityPlayer player) { base.OnInteract(byEntity, itemslot, hitPosition, mode); return; }
        bool sneaking = player.Controls.Sneak || player.Controls.ShiftKey;

        if (mode == EnumInteractMode.Attack)
        {
            if (sneaking && !AnyMounted()) { TryPickup(player); return; }
            return; // engines don't take damage
        }

        if (itemslot?.Itemstack?.Collectible is ILiquidSource && TryFillWater(player, itemslot)) return;

        if (sneaking)
        {
            OpenBoilerGui(player);
            return;
        }

        base.OnInteract(byEntity, itemslot, hitPosition, mode); // seats: plain right-click mounts
    }

    private enum PourResult { NoLiquid, WrongLiquid, Stacked, Full, Poured }

    /// <summary>Pour water from a held liquid container. Returns false when it held no liquid,
    /// so an empty bucket falls through to mounting.</summary>
    private bool TryFillWater(EntityPlayer player, ItemSlot slot)
    {
        var src = (ILiquidSource)slot.Itemstack.Collectible;
        if (src.GetContent(slot.Itemstack) == null) return false;
        if (sapi == null) return true;

        switch (PourWater(slot))
        {
            case PourResult.WrongLiquid: Tell(player, "flywheel:msg-water-only"); break;
            case PourResult.Stacked: Tell(player, "flywheel:msg-one-container"); break;
            case PourResult.Full: Tell(player, "flywheel:msg-boiler-full"); break;
        }
        return true;
    }

    /// <summary>
    /// Server: pour as much fresh water as fits from the liquid container in <paramref name="slot"/>
    /// into the boiler. Used by right-click with a held container and by the GUI's water slot.
    /// </summary>
    private PourResult PourWater(ItemSlot slot)
    {
        if (slot?.Itemstack?.Collectible is not ILiquidSource src) return PourResult.NoLiquid;
        ItemStack content = src.GetContent(slot.Itemstack);
        if (content == null) return PourResult.NoLiquid;
        if (content.Collectible.Code.ToString() != "game:waterportion") return PourResult.WrongLiquid;
        if (slot.Itemstack.StackSize > 1) return PourResult.Stacked;

        float itemsPerLitre = src.GetContentProps(slot.Itemstack)?.ItemsPerLitre ?? 100f;
        float space = Config.WaterCapacityL - Boiler.WaterL;
        if (space < 1f / itemsPerLitre) return PourResult.Full;

        int wantItems = (int)Math.Min(content.StackSize, Math.Floor(space * itemsPerLitre));
        ItemStack taken = src.TryTakeContent(slot.Itemstack, wantItems);
        if (taken == null || taken.StackSize <= 0) return PourResult.Full;
        slot.MarkDirty();

        Boiler.AddWater(taken.StackSize / itemsPerLitre, ambientC);
        PublishBoiler();
        World.PlaySoundAt(new AssetLocation("game:sounds/effect/water-fill"), this, null, true, 16f);
        return PourResult.Poured;
    }

    private bool pouringFromSlot;

    /// <summary>Server: mirror the inventory to clients, and empty a container of water put in
    /// the water slot into the boiler. The emptied container stays in the slot to take back.</summary>
    private void OnSlotModified(int slotId)
    {
        if (slotId == Inv.WaterSlotId && !pouringFromSlot)
        {
            pouringFromSlot = true;
            try { PourWater(Inv.WaterSlot); }
            finally { pouringFromSlot = false; }
        }
        PublishInventory();
    }

    /// <summary>Both sides: open the firebox inventory for the player, and the dialog on the client.</summary>
    public void OpenBoilerGui(EntityPlayer player)
    {
        IPlayer plr = World.PlayerByUid(player.PlayerUID);
        if (plr == null) return;
        plr.InventoryManager.OpenInventory(Inv);

        if (capi != null && dialog == null)
        {
            dialog = new GuiDialogBoiler(this, capi);
            if (dialog.TryOpen()) capi.Network.SendPacketClient(Inv.Open(plr));
            dialog.OnClosed += () =>
            {
                dialog?.Dispose();
                dialog = null;
            };
        }
    }

    /// <summary>Slot clicks from <see cref="GuiDialogBoiler"/> arrive as entity packets below 1000.</summary>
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
        // Alive guards a second pickup in the same tick (two players, or a double click).
        if (sapi == null || !Alive) return;
        IPlayer plr = World.PlayerByUid(player.PlayerUID);
        if (plr != null && !World.Claims.TryAccess(plr, Pos.AsBlockPos, EnumBlockAccessFlags.Use)) return;

        Item item = World.GetItem(new AssetLocation(FlywheelModSystem.Domain, "tractionengine-" + Size));
        if (item == null)
        {
            World.Logger.Error("[Flywheel] No item for engine size '{0}', can't pick up.", Size);
            return;
        }

        // Close every open view of the firebox before the entity goes away.
        foreach (var opener in Inv.openedByPlayerGUIds.ToArray())
        {
            World.PlayerByUid(opener)?.InventoryManager.CloseInventory(Inv);
        }

        // Whatever it tows is left where it stands.
        if (TowingId != 0)
        {
            if (Towed != null) Towed.Unhitch();
            else WatchedAttributes.SetLong(AttrTowing, 0);
        }

        var stack = new ItemStack(item);
        Boiler.Extinguish(); // a burning fire is put out; the item that was burning is lost
        ItemTractionEngine.StoreContents(stack, Boiler.WaterL, Inv);

        if (!player.TryGiveItemStack(stack)) World.SpawnItemEntity(stack, Pos.XYZ.Add(0, 0.5, 0));
        World.Logger.Audit("{0} picked up {1} at {2}.", player.GetName(), Code, Pos.AsBlockPos);
        Die(EnumDespawnReason.PickedUp);
    }

    private static void Tell(EntityPlayer player, string langKey)
    {
        (player.Player as IServerPlayer)?.SendMessage(GlobalConstants.GeneralChatGroup, Lang.Get(langKey), EnumChatType.Notification);
    }

    public override bool CanCollect(Entity byEntity) => false;

    /// <summary>Engines don't take damage (no explosions yet; see TODO(explosion) in Boiler).</summary>
    public override bool ReceiveDamage(DamageSource damageSource, float damage) => false;

    public override WorldInteraction[] GetInteractionHelp(IClientWorldAccessor world, EntitySelection es, IClientPlayer player)
    {
        var help = base.GetInteractionHelp(world, es, player).ToList();
        help.Add(new WorldInteraction { ActionLangCode = "flywheel:help-fill", MouseButton = EnumMouseButton.Right, Itemstacks = LiquidContainers(world) });
        help.Add(new WorldInteraction { ActionLangCode = "flywheel:help-boiler", MouseButton = EnumMouseButton.Right, HotKeyCode = "shift" });
        help.Add(new WorldInteraction { ActionLangCode = "flywheel:help-pickup", MouseButton = EnumMouseButton.Left, HotKeyCode = "shift" });
        return help.ToArray();
    }

    /// <summary>Every liquid container in the game (bucket, jug, ...) for the water fill hint.</summary>
    private static ItemStack[] LiquidContainers(IWorldAccessor world) =>
        ObjectCacheUtil.GetOrCreate(world.Api, "flywheel-liquidcontainers", () => world.Collectibles
            .Where(c => c is ILiquidSource && c.CreativeInventoryTabs?.Length > 0)
            .Select(c => new ItemStack(c))
            .ToArray());

    public override string GetInfoText()
    {
        var sb = new System.Text.StringBuilder(base.GetInfoText());
        sb.AppendLine(Lang.Get("flywheel:info-water", WaterL, Config.WaterCapacityL));
        sb.AppendLine(Lang.Get("flywheel:info-temp", TempC));
        sb.AppendLine(Lang.Get("flywheel:info-pressure", Pressure * 100f));
        if (!InGear) sb.AppendLine(Lang.Get("flywheel:info-out-of-gear"));
        if (Towed != null) sb.AppendLine(Towed.StatusText);
        return sb.ToString();
    }

    // =====================================================================
    //  Dev tooling (/flywheel boiler ...)
    // =====================================================================

    public string DescribeState()
    {
        return string.Format(
            "{0}: water {1:0.0}/{2:0} L, temp {3:0} °C, pressure {4:0}%, fire {5} ({6:0.0}/{7:0.0} s), speed {8:0.00} b/s, {10}, ambient {9:0} °C",
            Code, WaterL, Config.WaterCapacityL, TempC, Pressure * 100f,
            CurrentFuelCode ?? "out", FuelTimer, FuelTimerTotal, Drive.Speed, ambientC,
            InGear ? "in gear" : $"out of gear, revs {Drive.NeutralRevs:0.00}")
            + (Towed != null ? $", towing {Towed.StatusText} at {Towed.ArticulationDeg:0}°" : TowingId != 0 ? ", towing (not loaded)" : "");
    }

    public void DebugSetWater(float litres)
    {
        Boiler.WaterL = GameMath.Clamp(litres, 0f, Config.WaterCapacityL);
        PublishBoiler();
    }

    public void DebugSetTemp(float tempC)
    {
        Boiler.TempC = tempC;
        PublishBoiler();
    }

    /// <summary>Set the fire's remaining burn time. Lights it with the first whitelisted fuel if it was out.</summary>
    public bool DebugSetFuel(float seconds)
    {
        if (seconds <= 0f) { Boiler.Extinguish(); PublishBoiler(); return true; }
        if (!Boiler.IsBurning)
        {
            var fuels = Api.ModLoader.GetModSystem<FlywheelModSystem>().Fuels;
            FuelInfo fuel = fuels.Get("game:charcoal") ?? fuels.All.FirstOrDefault();
            if (fuel == null) return false;
            Boiler.CurrentFuelCode = fuel.Code;
            Boiler.TargetTempC = Math.Min(fuel.BurnTemperature, Config.MaxTempC);
        }
        Boiler.FuelTimer = seconds;
        Boiler.FuelTimerTotal = Math.Max(Boiler.FuelTimerTotal, seconds);
        PublishBoiler();
        return true;
    }
}
