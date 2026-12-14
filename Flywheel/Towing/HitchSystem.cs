/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using Flywheel.Engine;
using Flywheel.Plows;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace Flywheel.Towing;

/// <summary>Client to server: the driver pressed the hitch key.</summary>
[ProtoContract]
public class HitchPacket
{
    [ProtoMember(1)] public long EntityId;
}

/// <summary>Client to server: the driver pressed an implement key.</summary>
[ProtoContract]
public class ImplementPacket
{
    [ProtoMember(1)] public long EntityId;
    /// <summary>True = lower key, false = transport key.</summary>
    [ProtoMember(2)] public bool Lower;
}

/// <summary>Client to server: the driver pressed the implement GUI key.</summary>
[ProtoContract]
public class ImplementGuiPacket
{
    [ProtoMember(1)] public long EntityId;
}

/// <summary>Client to server: a button in an implement's own GUI (works on foot too).</summary>
[ProtoContract]
public class ImplementButtonPacket
{
    [ProtoMember(1)] public long ImplementId;
    /// <summary>True = lower/raise, false = transport (fold).</summary>
    [ProtoMember(2)] public bool Lower;
}

/// <summary>
/// Hitching and implement controls. Hotkeys are client-side and only send packets; the server
/// validates everything (seat, speed, range, angle, size, links, claims).
///
/// Defaults: U hitch/unhitch, L lower/raise, K transport, O the towed implement's GUI (the seed
/// drill's hopper). The handoffs' H and J clash with the vanilla handbook (H) and journal (J), and
/// L was taken by lower, so the GUI went to O (I, O and P are the free letters). All can be rebound.
/// </summary>
public class HitchSystem : ModSystem
{
    public const string ChannelName = "flywheel-hitch";
    public const string HitchHotkey = "flywheel.hitch";
    public const string LowerHotkey = "flywheel.implement.lower";
    public const string TransportHotkey = "flywheel.implement.transport";
    public const string GuiHotkey = "flywheel.implement.gui";

    private const string ClankSound = "game:sounds/block/heavymetal-hit";

    private ICoreClientAPI capi;
    private ICoreServerAPI sapi;

    public override void Start(ICoreAPI api)
    {
        api.Network.RegisterChannel(ChannelName)
            .RegisterMessageType<HitchPacket>()
            .RegisterMessageType<ImplementPacket>()
            .RegisterMessageType<ImplementGuiPacket>()
            .RegisterMessageType<ImplementButtonPacket>();
    }

    // =====================================================================
    //  Client
    // =====================================================================

    public override void StartClientSide(ICoreClientAPI api)
    {
        capi = api;
        api.Input.RegisterHotKey(HitchHotkey, Lang.Get("flywheel:hotkey-hitch"), GlKeys.U, HotkeyType.MovementControls);
        api.Input.SetHotKeyHandler(HitchHotkey, _ => SendFromSeat(id => new HitchPacket { EntityId = id }));
        api.Input.RegisterHotKey(LowerHotkey, Lang.Get("flywheel:hotkey-implement-lower"), GlKeys.L, HotkeyType.MovementControls);
        api.Input.SetHotKeyHandler(LowerHotkey, _ => SendFromSeat(id => new ImplementPacket { EntityId = id, Lower = true }));
        api.Input.RegisterHotKey(TransportHotkey, Lang.Get("flywheel:hotkey-implement-transport"), GlKeys.K, HotkeyType.MovementControls);
        api.Input.SetHotKeyHandler(TransportHotkey, _ => SendFromSeat(id => new ImplementPacket { EntityId = id, Lower = false }));
        api.Input.RegisterHotKey(GuiHotkey, Lang.Get("flywheel:hotkey-implement-gui"), GlKeys.O, HotkeyType.GUIOrOtherControls);
        api.Input.SetHotKeyHandler(GuiHotkey, _ => OpenTowedGui());
    }

    /// <summary>From an engine's seat: open the towed implement's GUI (both sides, as the boiler).</summary>
    private bool OpenTowedGui()
    {
        EntityPlayer self = capi.World.Player?.Entity;
        if (self?.MountedOn?.Entity is not EntityTractionEngine engine) return false;
        if (engine.Towed is not EntityTowable implement) return false;
        capi.Network.GetChannel(ChannelName).SendPacket(new ImplementGuiPacket { EntityId = engine.EntityId });
        implement.OpenImplementGui(self);
        return true;
    }

    /// <summary>A button in an implement's GUI.</summary>
    public void SendButton(EntityTowable implement, bool lower)
    {
        capi?.Network.GetChannel(ChannelName).SendPacket(new ImplementButtonPacket { ImplementId = implement.EntityId, Lower = lower });
    }

    /// <summary>Only from the driving seat of an engine; anywhere else the key is left alone.</summary>
    private bool SendFromSeat<T>(System.Func<long, T> packet)
    {
        EntityPlayer self = capi.World.Player?.Entity;
        if (self?.MountedOn is not { CanControl: true } seat || seat.Entity is not EntityTractionEngine engine) return false;
        capi.Network.GetChannel(ChannelName).SendPacket(packet(engine.EntityId));
        return true;
    }

    // =====================================================================
    //  Server
    // =====================================================================

    public override void StartServerSide(ICoreServerAPI api)
    {
        sapi = api;
        api.Network.GetChannel(ChannelName)
            .SetMessageHandler<HitchPacket>(OnHitchPacket)
            .SetMessageHandler<ImplementPacket>(OnImplementPacket)
            .SetMessageHandler<ImplementGuiPacket>(OnImplementGuiPacket)
            .SetMessageHandler<ImplementButtonPacket>(OnImplementButtonPacket);
    }

    private EntityTractionEngine DrivenEngine(IServerPlayer player, long entityId)
    {
        if (sapi.World.GetEntityById(entityId) is not EntityTractionEngine engine) return null;
        IMountableSeat seat = player.Entity?.MountedOn;
        return seat != null && seat.CanControl && seat.Entity == engine ? engine : null;
    }

    private void OnHitchPacket(IServerPlayer player, HitchPacket packet)
    {
        EntityTractionEngine engine = DrivenEngine(player, packet.EntityId);
        if (engine == null) return;
        if (engine.TowingId != 0)
        {
            TryUnhitch(player, engine, engine.Towed);
            return;
        }
        var plows = sapi.World.GetEntitiesAround(engine.DrawpinWorld(), 8, 4, e => e is EntityTowable)
            .Cast<EntityTowable>();
        TryHitch(player, new[] { engine }, plows);
    }

    private void OnImplementPacket(IServerPlayer player, ImplementPacket packet)
    {
        EntityTractionEngine engine = DrivenEngine(player, packet.EntityId);
        if (engine == null) return;
        if (engine.Towed is not EntityTowable implement)
        {
            player.SendIngameError("flywheel-no-implement", Lang.Get("flywheel:msg-no-implement"));
            return;
        }
        implement.ToggleImplement(packet.Lower, player);
    }

    private void OnImplementGuiPacket(IServerPlayer player, ImplementGuiPacket packet)
    {
        if (sapi.World.GetEntityById(packet.EntityId) is not EntityTractionEngine engine) return;
        if (player.Entity?.MountedOn?.Entity != engine) return; // riders only; on foot it's sneak + right-click
        (engine.Towed as EntityTowable)?.OpenImplementGui(player.Entity);
    }

    /// <summary>GUI buttons: from the towing engine's seat or within the implement's GUI range.</summary>
    private void OnImplementButtonPacket(IServerPlayer player, ImplementButtonPacket packet)
    {
        if (sapi.World.GetEntityById(packet.ImplementId) is not EntityTowable implement || !implement.Alive) return;
        bool riding = implement.Tractor != null && player.Entity?.MountedOn?.Entity == implement.Tractor;
        // The GUI closes past 6 blocks from the implement's origin; allow a little lag on top.
        if (!riding && (player.Entity == null || player.Entity.Pos.XYZ.DistanceTo(implement.Pos.XYZ) > 8)) return;
        implement.ToggleImplement(packet.Lower, player);
    }

    /// <summary>Sneak + right-click on an implement: the same toggle, for hitching by hand.</summary>
    public void ToggleOnFoot(IServerPlayer player, EntityTowable towed)
    {
        if (towed.IsHitched)
        {
            TryUnhitch(player, towed.Tractor, towed);
            return;
        }
        var engines = sapi.World.GetEntitiesAround(towed.EyeWorld(), 8, 4, e => e is EntityTractionEngine)
            .Cast<EntityTractionEngine>();
        TryHitch(player, engines, new[] { towed });
    }

    /// <summary>
    /// Check every engine/implement pair, hitch the closest one that passes. When none does, the
    /// pair closest to passing (within the hint range) says why.
    /// </summary>
    private void TryHitch(IServerPlayer player, IEnumerable<EntityTractionEngine> engines, IEnumerable<EntityTowable> towables)
    {
        var tried = new List<(EntityTractionEngine engine, EntityTowable towed, HitchResult result, double dist)>();
        foreach (EntityTractionEngine engine in engines)
        {
            Vec3d pin = engine.DrawpinWorld();
            foreach (EntityTowable towed in towables)
            {
                if (!towed.Alive) continue;
                Vec3d eye = towed.EyeWorld();
                double dist = Math.Sqrt((pin.X - eye.X) * (pin.X - eye.X) + (pin.Z - eye.Z) * (pin.Z - eye.Z));
                var candidate = new HitchCandidate
                {
                    PinToEye = dist,
                    HeightGap = Math.Abs(pin.Y - eye.Y),
                    YawDelta = engine.Pos.Yaw - towed.Pos.Yaw,
                    EngineSpeed = engine.Drive.Speed,
                    SizesMatch = engine.Size == towed.TowSize,
                    EngineLinked = engine.TowingId != 0,
                    TowedLinked = towed.IsHitched,
                };
                tried.Add((engine, towed, HitchRules.Check(candidate, towed.Limits), dist));
            }
        }

        var ok = tried.Where(t => t.result == HitchResult.Ok).OrderBy(t => t.dist).FirstOrDefault();
        if (ok.towed != null)
        {
            if (!sapi.World.Claims.TryAccess(player, ok.towed.Pos.AsBlockPos, EnumBlockAccessFlags.BuildOrBreak))
            {
                player.SendIngameError("flywheel-hitch-claim", Lang.Get("flywheel:msg-hitch-claim"));
                return;
            }
            ok.towed.Hitch(ok.engine);
            player.SendMessage(GlobalConstants.GeneralChatGroup, Lang.Get("flywheel:msg-hitched", ok.towed.Model), EnumChatType.Notification);
            sapi.World.PlaySoundAt(new AssetLocation(ClankSound), ok.towed, null, true, 16f, 0.7f);
            return;
        }

        var near = tried.Where(t => t.dist <= t.towed.HitchHintRange).OrderBy(t => t.dist).FirstOrDefault();
        if (near.towed == null)
        {
            player.SendIngameError("flywheel-hitch-none", Lang.Get("flywheel:msg-hitch-none"));
            return;
        }
        player.SendIngameError("flywheel-hitch-" + near.result.ToString().ToLowerInvariant(), Reason(near.result, near.towed, near.dist));
    }

    private static string Reason(HitchResult result, EntityTowable towed, double dist) => result switch
    {
        HitchResult.EngineBusy => Lang.Get("flywheel:msg-hitch-engine-busy"),
        HitchResult.TowedBusy => Lang.Get("flywheel:msg-hitch-towed-busy", towed.Model),
        HitchResult.Moving => Lang.Get("flywheel:msg-hitch-moving"),
        HitchResult.SizeMismatch => Lang.Get("flywheel:msg-hitch-size", towed.Model, Lang.Get("flywheel:size-" + towed.TowSize).ToLowerInvariant()),
        HitchResult.TooFar => Lang.Get("flywheel:msg-hitch-far", dist, towed.Limits.Range),
        HitchResult.BadAngle => Lang.Get("flywheel:msg-hitch-angle"),
        _ => "",
    };

    private void TryUnhitch(IServerPlayer player, EntityTractionEngine engine, EntityTowable towed)
    {
        if (engine != null && !HitchRules.CanUnhitch(engine.Drive.Speed, towed?.Limits ?? HitchLimits.Default))
        {
            player.SendIngameError("flywheel-hitch-moving", Lang.Get("flywheel:msg-hitch-moving"));
            return;
        }
        if (towed == null)
        {
            // The implement isn't loaded: just drop the engine's record of it.
            engine?.WatchedAttributes.SetLong(EntityTractionEngine.AttrTowing, 0);
            return;
        }
        string model = towed.Model;
        towed.Unhitch();
        player.SendMessage(GlobalConstants.GeneralChatGroup, Lang.Get("flywheel:msg-unhitched", model), EnumChatType.Notification);
        sapi.World.PlaySoundAt(new AssetLocation(ClankSound), towed, null, true, 16f, 0.5f);
    }
}
