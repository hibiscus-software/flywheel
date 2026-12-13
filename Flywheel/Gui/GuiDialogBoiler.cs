/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using Flywheel.Engine;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace Flywheel.Gui;

/// <summary>
/// Firebox slots, a water slot (drop in a bucket or jug of water: it's poured into the boiler and
/// the empty container stays in the slot), the water, temperature and pressure gauges, and the
/// fuel burning now.
/// Slot clicks go to the server as entity packets; the gauges read the engine's synced
/// WatchedAttributes four times a second.
/// </summary>
public class GuiDialogBoiler : GuiDialog
{
    private readonly EntityTractionEngine engine;
    private long tickListener;

    public override string ToggleKeyCombinationCode => null;
    public override bool PrefersUngrabbedMouse => false;
    public override bool UnregisterOnClose => true;

    public GuiDialogBoiler(EntityTractionEngine engine, ICoreClientAPI capi) : base(capi)
    {
        this.engine = engine;
        Compose();
    }

    private void Compose()
    {
        int fuelSlots = engine.Inv.FuelSlotCount;
        const double width = 280;
        double slotSize = GuiElementPassiveItemSlot.unscaledSlotSize + GuiElementItemSlotGridBase.unscaledSlotPadding;

        // Implement line: "P-3 · Working · cutting", or nothing towed.
        ElementBounds towLabel = ElementBounds.Fixed(0, 30, width, 20);
        ElementBounds fuelLabel = ElementBounds.Fixed(0, 52, 150, 20);
        ElementBounds slotBounds = ElementStdBounds.SlotGrid(EnumDialogArea.None, 0, 72, fuelSlots, 1);
        ElementBounds waterSlotLabel = ElementBounds.Fixed(width - 100, 52, 100, 20);
        ElementBounds waterSlotBounds = ElementStdBounds.SlotGrid(EnumDialogArea.None, width - slotSize, 72, 1, 1);
        ElementBounds fuelText = ElementBounds.Fixed(0, 122, width, 20);
        ElementBounds waterLabel = ElementBounds.Fixed(0, 152, width, 20);
        ElementBounds waterBar = ElementBounds.Fixed(0, 174, width, 10);
        ElementBounds tempLabel = ElementBounds.Fixed(0, 194, width, 20);
        ElementBounds tempBar = ElementBounds.Fixed(0, 216, width, 10);
        ElementBounds pressLabel = ElementBounds.Fixed(0, 236, width, 20);
        ElementBounds pressBar = ElementBounds.Fixed(0, 258, width, 10);

        ElementBounds bg = ElementBounds.Fill.WithFixedPadding(GuiStyle.ElementToDialogPadding);
        bg.BothSizing = ElementSizing.FitToChildren;
        bg.WithChildren(towLabel, fuelLabel, slotBounds, waterSlotLabel, waterSlotBounds, fuelText, waterLabel, waterBar, tempLabel, tempBar, pressLabel, pressBar);

        ElementBounds dialogBounds = ElementStdBounds.AutosizedMainDialog
            .WithAlignment(EnumDialogArea.RightMiddle)
            .WithFixedAlignmentOffset(-GuiStyle.DialogToScreenPadding, 0);

        CairoFont font = CairoFont.WhiteSmallText();
        SingleComposer = capi.Gui.CreateCompo("flywheel-boiler-" + engine.EntityId, dialogBounds)
            .AddShadedDialogBG(bg)
            .AddDialogTitleBar(Lang.Get("flywheel:gui-title", Lang.Get("flywheel:size-" + engine.Size)), () => TryClose())
            .BeginChildElements(bg)
                .AddDynamicText("", font, towLabel, "towing")
                .AddStaticText(Lang.Get("flywheel:gui-fuel-slots"), font, fuelLabel)
                .AddItemSlotGrid(engine.Inv, SendInvPacket, fuelSlots, Range(0, fuelSlots), slotBounds, "fuelslots")
                .AddStaticText(Lang.Get("flywheel:gui-water-slot"), font.Clone().WithOrientation(EnumTextOrientation.Right), waterSlotLabel)
                .AddItemSlotGrid(engine.Inv, SendInvPacket, 1, new[] { engine.Inv.WaterSlotId }, waterSlotBounds, "waterslot")
                .AddDynamicText("", font, fuelText, "fuel")
                .AddDynamicText("", font, waterLabel, "water")
                .AddStatbar(waterBar, new double[] { 0.25, 0.5, 0.9, 1 }, "waterbar")
                .AddDynamicText("", font, tempLabel, "temp")
                .AddStatbar(tempBar, new double[] { 0.9, 0.45, 0.15, 1 }, "tempbar")
                .AddDynamicText("", font, pressLabel, "pressure")
                .AddStatbar(pressBar, new double[] { 0.85, 0.75, 0.3, 1 }, "pressbar")
            .EndChildElements()
            .Compose();

        SingleComposer.GetStatbar("waterbar").HideWhenFull = false;
        SingleComposer.GetStatbar("tempbar").HideWhenFull = false;
        SingleComposer.GetStatbar("pressbar").HideWhenFull = false;
        UpdateGauges(0f);
    }

    private static int[] Range(int start, int count)
    {
        var ids = new int[count];
        for (int i = 0; i < count; i++) ids[i] = start + i;
        return ids;
    }

    private void SendInvPacket(object packet)
    {
        capi.Network.SendEntityPacketWithOffset(engine.EntityId, 0, packet);
    }

    private void UpdateGauges(float dt)
    {
        if (SingleComposer == null) return;
        var cfg = engine.Config;

        string fuel;
        if (engine.IsBurning)
        {
            string code = engine.CurrentFuelCode;
            CollectibleObject coll = code == null ? null : (CollectibleObject)capi.World.GetItem(new AssetLocation(code)) ?? capi.World.GetBlock(new AssetLocation(code));
            string name = coll?.GetHeldItemName(new ItemStack(coll)) ?? code;
            fuel = Lang.Get("flywheel:gui-burning", name, engine.FuelTimer);
        }
        else fuel = Lang.Get("flywheel:gui-fire-out");

        SingleComposer.GetDynamicText("towing").SetNewText(engine.Towed?.StatusText ?? Lang.Get("flywheel:gui-towing-none"));
        SingleComposer.GetDynamicText("fuel").SetNewText(fuel);
        SingleComposer.GetDynamicText("water").SetNewText(Lang.Get("flywheel:gui-water", engine.WaterL, cfg.WaterCapacityL));
        SingleComposer.GetStatbar("waterbar").SetValues(engine.WaterL, 0, cfg.WaterCapacityL);
        SingleComposer.GetDynamicText("temp").SetNewText(Lang.Get("flywheel:gui-temp", engine.TempC));
        SingleComposer.GetStatbar("tempbar").SetValues(Math.Max(0f, engine.TempC), 0, cfg.MaxTempC);
        SingleComposer.GetDynamicText("pressure").SetNewText(Lang.Get(engine.ReliefOpen ? "flywheel:gui-pressure-relief" : "flywheel:gui-pressure", engine.Pressure * 100f));
        SingleComposer.GetStatbar("pressbar").SetValues(engine.Pressure, 0, 1);
    }

    public override void OnGuiOpened()
    {
        base.OnGuiOpened();
        tickListener = capi.Event.RegisterGameTickListener(UpdateGauges, 250);
    }

    public override void OnGuiClosed()
    {
        base.OnGuiClosed();
        capi.Event.UnregisterGameTickListener(tickListener);
        capi.World.Player.InventoryManager.CloseInventoryAndSync(engine.Inv);
        SingleComposer.GetSlotGrid("fuelslots")?.OnGuiClosed(capi);
        SingleComposer.GetSlotGrid("waterslot")?.OnGuiClosed(capi);
    }

    public override void OnFinalizeFrame(float dt)
    {
        base.OnFinalizeFrame(dt);
        // Close when the engine is gone or out of reach (riders are always in reach).
        var self = capi.World.Player.Entity;
        bool riding = self?.MountedOn?.Entity == engine;
        if (!engine.Alive || (!riding && !capi.World.Player.IsInInteractionRangeOf(engine, 0.25f)))
        {
            capi.Event.EnqueueMainThreadTask(() => TryClose(), "flywheel-closeboiler");
        }
    }
}
