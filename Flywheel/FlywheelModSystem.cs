/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System.Collections.Generic;
using System.Linq;
using Flywheel.Engine;
using Flywheel.Plows;
using Newtonsoft.Json;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Flywheel;

/// <summary>Client asks the server to open the boiler GUI of the engine it rides (hotkey).</summary>
[ProtoContract]
public class OpenBoilerPacket
{
    [ProtoMember(1)] public long EntityId;
}

/// <summary>Client to server: the driver pressed the gear hotkey.</summary>
[ProtoContract]
public class ToggleGearPacket
{
    [ProtoMember(1)] public long EntityId;
}

/// <summary>ModConfig/flywheel.json.</summary>
public class FlywheelSettings
{
    /// <summary>Log boiler and drive state every tick, prefixed [Flywheel]. Noisy.</summary>
    public bool DebugLogging = false;
    /// <summary>Run the plow and seed drill self-test (see PlowSelfTest) a few seconds after the server starts,
    /// at the world spawn, and log PASS/FAIL. For development servers only: it builds and then
    /// removes a soil pad high in the sky.</summary>
    public bool DebugSelfTest = false;
}

/// <summary>config/fuels.json.</summary>
public class FuelsConfig
{
    public List<FuelEntry> Fuels = new List<FuelEntry>();

    public class FuelEntry
    {
        public string Code;
        public float BurnMult = 1f;
    }
}

public class FlywheelModSystem : ModSystem
{
    public const string Domain = "flywheel";
    public const string ChannelName = "flywheel";
    public const string BoilerHotkey = "flywheel.boiler";
    public const string GearHotkey = "flywheel.gear";

    /// <summary>Fuel whitelist for this side (client and server each have their own).</summary>
    public FuelTable Fuels { get; } = new FuelTable();
    public FlywheelSettings Settings { get; private set; } = new FlywheelSettings();

    private ICoreAPI api;
    private ICoreClientAPI capi;
    private ICoreServerAPI sapi;

    public override void Start(ICoreAPI api)
    {
        this.api = api;
        api.RegisterEntity("EntityTractionEngine", typeof(EntityTractionEngine));
        api.RegisterItemClass("ItemTractionEngine", typeof(ItemTractionEngine));
        api.RegisterEntity("EntityPlow", typeof(EntityPlow));
        api.RegisterItemClass("ItemPlow", typeof(ItemPlow));
        api.RegisterEntity("EntitySeeder", typeof(Seeders.EntitySeeder));
        api.RegisterItemClass("ItemSeeder", typeof(ItemSeeder));
        api.RegisterEntityBehaviorClass("flywheelsteam", typeof(Effects.SteamVehicle));
        // Lets a rider be re-seated on the engine after a save/load.
        api.RegisterMountable(TractionEngineSeat.MountableClass, EntityRideableSeat.GetMountable);
        api.Network.RegisterChannel(ChannelName)
            .RegisterMessageType<OpenBoilerPacket>()
            .RegisterMessageType<ToggleGearPacket>();

        try
        {
            Settings = api.LoadModConfig<FlywheelSettings>("flywheel.json") ?? new FlywheelSettings();
            api.StoreModConfig(Settings, "flywheel.json");
        }
        catch (System.Exception e)
        {
            api.Logger.Error("[Flywheel] ModConfig/flywheel.json is invalid, using defaults: {0}", e.Message);
            Settings = new FlywheelSettings();
        }
    }

    public static void Debug(ICoreAPI api, string format, params object[] args)
    {
        var sys = api?.ModLoader.GetModSystem<FlywheelModSystem>();
        if (sys?.Settings.DebugLogging == true) api.Logger.Debug("[Flywheel] " + format, args);
    }

    // =====================================================================
    //  Fuel whitelist
    // =====================================================================

    public override void AssetsFinalize(ICoreAPI api)
    {
        base.AssetsFinalize(api);
        Fuels.Clear();

        IAsset asset = api.Assets.TryGet(new AssetLocation(Domain, "config/fuels.json"));
        if (asset == null)
        {
            api.Logger.Error("[Flywheel] config/fuels.json is missing; no fuel will burn.");
            return;
        }

        FuelsConfig cfg;
        try { cfg = JsonConvert.DeserializeObject<FuelsConfig>(asset.ToText()); }
        catch (JsonException e)
        {
            api.Logger.Error("[Flywheel] config/fuels.json is invalid: {0}", e.Message);
            return;
        }

        foreach (var entry in cfg?.Fuels ?? new List<FuelsConfig.FuelEntry>())
        {
            if (string.IsNullOrWhiteSpace(entry.Code)) continue;
            var loc = new AssetLocation(FuelTable.Normalize(entry.Code));
            CollectibleObject coll = (CollectibleObject)api.World.GetItem(loc) ?? api.World.GetBlock(loc);
            if (coll == null || coll.Id == 0)
            {
                api.Logger.Warning("[Flywheel] Fuel '{0}' doesn't resolve to an item or block; skipped.", entry.Code);
                continue;
            }
            CombustibleProperties props = coll.CombustibleProps;
            if (props == null || props.BurnDuration <= 0f)
            {
                api.Logger.Warning("[Flywheel] Fuel '{0}' has no combustibleProps; skipped.", entry.Code);
                continue;
            }
            Fuels.Add(new FuelInfo
            {
                Code = coll.Code.ToString(),
                BurnDuration = props.BurnDuration,
                BurnTemperature = props.BurnTemperature,
                BurnMult = entry.BurnMult,
            });
        }
        api.Logger.Notification("[Flywheel] {0} fuels whitelisted: {1}", Fuels.Count, string.Join(", ", Fuels.All.Select(f => f.Code)));
    }

    // =====================================================================
    //  Client: boiler hotkey
    // =====================================================================

    public override void StartClientSide(ICoreClientAPI api)
    {
        capi = api;
        api.Input.RegisterHotKey(BoilerHotkey, Lang.Get("flywheel:hotkey-boiler"), GlKeys.B, HotkeyType.GUIOrOtherControls);
        api.Input.SetHotKeyHandler(BoilerHotkey, _ => OpenMountedBoiler());
        // N for neutral. Vanilla only binds Ctrl+N; G (the obvious "gear") is sit-down.
        api.Input.RegisterHotKey(GearHotkey, Lang.Get("flywheel:hotkey-gear"), GlKeys.N, HotkeyType.MovementControls);
        api.Input.SetHotKeyHandler(GearHotkey, _ => ToggleMountedGear());
    }

    /// <summary>Only the driver's seat shifts; the server re-checks that and the speed.</summary>
    private bool ToggleMountedGear()
    {
        EntityPlayer self = capi.World.Player?.Entity;
        if (self?.MountedOn is not { CanControl: true } seat || seat.Entity is not EntityTractionEngine engine) return false;
        capi.Network.GetChannel(ChannelName).SendPacket(new ToggleGearPacket { EntityId = engine.EntityId });
        return true;
    }

    private bool OpenMountedBoiler()
    {
        EntityPlayer self = capi.World.Player?.Entity;
        if (self?.MountedOn?.Entity is not EntityTractionEngine engine) return false;
        capi.Network.GetChannel(ChannelName).SendPacket(new OpenBoilerPacket { EntityId = engine.EntityId });
        engine.OpenBoilerGui(self);
        return true;
    }

    // =====================================================================
    //  Server: packet handler and commands
    // =====================================================================

    public override void StartServerSide(ICoreServerAPI api)
    {
        sapi = api;
        api.Network.GetChannel(ChannelName)
            .SetMessageHandler<OpenBoilerPacket>(OnOpenBoilerPacket)
            .SetMessageHandler<ToggleGearPacket>(OnToggleGearPacket);
        RegisterCommands(api);
        if (Settings.DebugSelfTest)
        {
            api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () =>
                api.Event.RegisterCallback(_ =>
                {
                    var spawn = api.World.DefaultSpawnPosition;
                    PlowSelfTest.Run(api, (int)spawn.X, (int)spawn.Z, null);
                }, 3000));
        }
    }

    private void OnOpenBoilerPacket(IServerPlayer player, OpenBoilerPacket packet)
    {
        if (sapi.World.GetEntityById(packet.EntityId) is not EntityTractionEngine engine) return;
        // Only riders open it this way; everyone else uses sneak + right-click in range.
        if (player.Entity?.MountedOn?.Entity != engine) return;
        engine.OpenBoilerGui(player.Entity);
    }

    private void OnToggleGearPacket(IServerPlayer player, ToggleGearPacket packet)
    {
        if (sapi.World.GetEntityById(packet.EntityId) is EntityTractionEngine engine) engine.ToggleGear(player);
    }

    private void RegisterCommands(ICoreServerAPI api)
    {
        var parsers = api.ChatCommands.Parsers;
        api.ChatCommands.Create("flywheel")
            .WithDescription("Flywheel traction engine tools")
            .RequiresPrivilege(Privilege.chat)
            .RequiresPlayer()
            .BeginSubCommand("info")
                .WithDescription("Boiler state of the engine you're looking at or riding")
                .HandleWith(args =>
                {
                    var engine = TargetEngine(args.Caller);
                    return engine == null
                        ? TextCommandResult.Error("Look at or ride a traction engine (within 10 blocks).")
                        : TextCommandResult.Success(engine.DescribeState());
                })
            .EndSubCommand()
            .BeginSubCommand("boiler")
                .WithDescription("Set boiler state directly: water (L), temp (°C) or fuel (seconds of fire)")
                .RequiresPrivilege(Privilege.controlserver)
                .WithArgs(parsers.WordRange("what", "water", "temp", "fuel"), parsers.Float("value"))
                .HandleWith(args =>
                {
                    var engine = TargetEngine(args.Caller);
                    if (engine == null) return TextCommandResult.Error("Look at or ride a traction engine (within 10 blocks).");
                    float value = (float)args[1];
                    switch ((string)args[0])
                    {
                        case "water": engine.DebugSetWater(value); break;
                        case "temp": engine.DebugSetTemp(value); break;
                        case "fuel":
                            if (!engine.DebugSetFuel(value)) return TextCommandResult.Error("No whitelisted fuels are loaded.");
                            break;
                    }
                    return TextCommandResult.Success(engine.DescribeState());
                })
            .EndSubCommand()
            .BeginSubCommand("spawn")
                .WithDescription("Spawn an engine in front of you")
                .RequiresPrivilege(Privilege.controlserver)
                .WithArgs(parsers.WordRange("size", "small", "medium", "large"))
                .HandleWith(args =>
                {
                    Entity caller = args.Caller.Entity;
                    var type = api.World.GetEntityType(new AssetLocation(Domain, "tractionengine-" + (string)args[0]));
                    if (type == null) return TextCommandResult.Error("Unknown size.");
                    Entity engine = api.World.ClassRegistry.CreateEntity(type);
                    Vec3f fwd = EntityTractionEngine.Forward(caller.Pos.Yaw);
                    engine.Pos.SetPos(caller.Pos.X + fwd.X * 4, caller.Pos.Y, caller.Pos.Z + fwd.Z * 4);
                    engine.Pos.Yaw = caller.Pos.Yaw;
                    api.World.SpawnEntity(engine);
                    return TextCommandResult.Success("Spawned " + type.Code);
                })
            .EndSubCommand()
            .BeginSubCommand("selftest")
                .WithDescription("Plow and seed drill self-test: builds a soil pad in the sky above you, plows it, drills it, checks both, cleans up")
                .RequiresPrivilege(Privilege.controlserver)
                .HandleWith(args =>
                {
                    var player = args.Caller.Player as IServerPlayer;
                    Vec3d at = args.Caller.Entity.Pos.XYZ;
                    PlowSelfTest.Run(api, (int)at.X, (int)at.Z,
                        line => player?.SendMessage(GlobalConstants.GeneralChatGroup, line, EnumChatType.Notification));
                    return TextCommandResult.Success("Plow and drill self-test started; result in about 80 seconds.");
                })
            .EndSubCommand();
    }

    private EntityTractionEngine TargetEngine(Caller caller)
    {
        Entity self = caller.Entity;
        if (self is EntityAgent agent && agent.MountedOn?.Entity is EntityTractionEngine ridden) return ridden;
        if (caller.Player?.CurrentEntitySelection?.Entity is EntityTractionEngine looked) return looked;
        if (self == null) return null;
        return sapi.World.GetEntitiesAround(self.Pos.XYZ, 10, 10, e => e is EntityTractionEngine)
            .OrderBy(e => e.Pos.SquareDistanceTo(self.Pos.XYZ))
            .FirstOrDefault() as EntityTractionEngine;
    }
}
