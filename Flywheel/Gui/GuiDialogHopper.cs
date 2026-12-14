/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System.Collections.Generic;
using Flywheel.Seeders;
using Flywheel.Towing;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace Flywheel.Gui;

/// <summary>
/// A seed drill's hopper: the seed slots (on the S-5 in three boxes, Near / Main / Far, two each),
/// the fill gauge, the seed and count, how many blocks of rows that sows, the drill's state, and
/// Lower/Raise and (S-5) Fold buttons that do what the L and K keys do, so a drill can be worked
/// on foot. Laid out like <see cref="GuiDialogBoiler"/>; slot clicks go to the server as entity
/// packets, the rest reads the drill's synced attributes four times a second.
/// </summary>
public class GuiDialogHopper : GuiDialog
{
    private readonly EntitySeeder seeder;
    private readonly List<string> grids = new List<string>();
    private long tickListener;

    public override string ToggleKeyCombinationCode => null;
    public override bool PrefersUngrabbedMouse => false;
    public override bool UnregisterOnClose => true;

    public GuiDialogHopper(EntitySeeder seeder, ICoreClientAPI capi) : base(capi)
    {
        this.seeder = seeder;
        Compose();
    }

    private void Compose()
    {
        const double width = 300;
        int slots = seeder.Inv.Count;
        double slotSize = GuiElementPassiveItemSlot.unscaledSlotSize + GuiElementItemSlotGridBase.unscaledSlotPadding;
        CairoFont font = CairoFont.WhiteSmallText();
        bool boxes = seeder.Config.SizeIndex == 2 && slots == 6;

        ElementBounds stateText = ElementBounds.Fixed(0, 30, width, 20);
        var children = new List<ElementBounds> { stateText };
        double y = 56;

        // Slot groups: (label, first slot, count, x).
        var groups = new List<(string label, int first, int count, double x, int cols)>();
        if (boxes)
        {
            // Inventory order is main 0-1, near 2-3, far 4-5; shown Near | Main | Far.
            double colW = slotSize + 40;
            groups.Add((Lang.Get("flywheel:gui-hopper-near"), 2, 2, 0, 1));
            groups.Add((Lang.Get("flywheel:gui-hopper-main"), 0, 2, colW, 1));
            groups.Add((Lang.Get("flywheel:gui-hopper-far"), 4, 2, 2 * colW, 1));
        }
        else
        {
            groups.Add((Lang.Get("flywheel:gui-hopper-slots"), 0, slots, 0, slots));
        }

        var labelBounds = new List<ElementBounds>();
        var gridBounds = new List<ElementBounds>();
        int maxRows = 1;
        foreach (var g in groups)
        {
            int rows = (g.count + g.cols - 1) / g.cols;
            if (rows > maxRows) maxRows = rows;
            ElementBounds label = ElementBounds.Fixed(g.x, y, 100, 20);
            ElementBounds grid = ElementStdBounds.SlotGrid(EnumDialogArea.None, g.x, y + 20, g.cols, rows);
            labelBounds.Add(label);
            gridBounds.Add(grid);
            children.Add(label);
            children.Add(grid);
        }
        y += 20 + maxRows * slotSize + 10;

        ElementBounds seedText = ElementBounds.Fixed(0, y, width, 20); y += 22;
        ElementBounds fillBar = ElementBounds.Fixed(0, y, width, 10); y += 18;
        ElementBounds rowText = ElementBounds.Fixed(0, y, width, 20); y += 30;
        ElementBounds lowerButton = ElementBounds.Fixed(0, y, 140, 24);
        ElementBounds foldButton = ElementBounds.Fixed(width - 140, y, 140, 24);
        children.AddRange(new[] { seedText, fillBar, rowText, lowerButton });
        if (seeder.Config.Foldable) children.Add(foldButton);

        ElementBounds bg = ElementBounds.Fill.WithFixedPadding(GuiStyle.ElementToDialogPadding);
        bg.BothSizing = ElementSizing.FitToChildren;
        bg.WithChildren(children.ToArray());

        ElementBounds dialogBounds = ElementStdBounds.AutosizedMainDialog
            .WithAlignment(EnumDialogArea.RightMiddle)
            .WithFixedAlignmentOffset(-GuiStyle.DialogToScreenPadding, 0);

        GuiComposer composer = capi.Gui.CreateCompo("flywheel-hopper-" + seeder.EntityId, dialogBounds)
            .AddShadedDialogBG(bg)
            .AddDialogTitleBar(Lang.Get("flywheel:gui-hopper-title", seeder.Model), () => TryClose())
            .BeginChildElements(bg)
                .AddDynamicText("", font, stateText, "state");
        grids.Clear();
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            string key = "slots" + i;
            grids.Add(key);
            composer.AddStaticText(g.label, font, labelBounds[i])
                .AddItemSlotGrid(seeder.Inv, SendInvPacket, g.cols, Range(g.first, g.count), gridBounds[i], key);
        }
        composer.AddDynamicText("", font, seedText, "seed")
            .AddStatbar(fillBar, new double[] { 0.85, 0.7, 0.3, 1 }, "fillbar")
            .AddDynamicText("", font, rowText, "rows")
            .AddSmallButton(Lang.Get("flywheel:gui-hopper-lower"), () => Button(true), lowerButton, EnumButtonStyle.Normal, "lower");
        if (seeder.Config.Foldable)
        {
            composer.AddSmallButton(Lang.Get("flywheel:gui-hopper-fold"), () => Button(false), foldButton, EnumButtonStyle.Normal, "fold");
        }
        SingleComposer = composer.EndChildElements().Compose();
        SingleComposer.GetStatbar("fillbar").HideWhenFull = false;
        Update(0f);
    }

    private static int[] Range(int start, int count)
    {
        var ids = new int[count];
        for (int i = 0; i < count; i++) ids[i] = start + i;
        return ids;
    }

    private bool Button(bool lower)
    {
        capi.ModLoader.GetModSystem<HitchSystem>()?.SendButton(seeder, lower);
        return true;
    }

    private void SendInvPacket(object packet)
    {
        capi.Network.SendEntityPacketWithOffset(seeder.EntityId, 0, packet);
    }

    private void Update(float dt)
    {
        if (SingleComposer == null) return;
        int count = seeder.SeedCount;
        string seed = seeder.SeedName();
        SingleComposer.GetDynamicText("state").SetNewText(Lang.Get("flywheel:gui-hopper-state", seeder.StateLabel()));
        SingleComposer.GetDynamicText("seed").SetNewText(seed == null
            ? Lang.Get("flywheel:gui-hopper-empty")
            : Lang.Get("flywheel:gui-hopper-seed", seed, count));
        SingleComposer.GetStatbar("fillbar").SetValues(seeder.Fill, 0, 1);
        int rows = seeder.RowCount;
        SingleComposer.GetDynamicText("rows").SetNewText(Lang.Get("flywheel:gui-hopper-rows", count / rows, rows));
    }

    public override void OnGuiOpened()
    {
        base.OnGuiOpened();
        tickListener = capi.Event.RegisterGameTickListener(Update, 250);
    }

    public override void OnGuiClosed()
    {
        base.OnGuiClosed();
        capi.Event.UnregisterGameTickListener(tickListener);
        capi.World.Player.InventoryManager.CloseInventoryAndSync(seeder.Inv);
        foreach (string key in grids) SingleComposer.GetSlotGrid(key)?.OnGuiClosed(capi);
    }

    public override void OnFinalizeFrame(float dt)
    {
        base.OnFinalizeFrame(dt);
        // Close when the drill is gone or more than GuiRange away (riders of its engine excepted).
        var self = capi.World.Player.Entity;
        bool riding = seeder.Tractor != null && self?.MountedOn?.Entity == seeder.Tractor;
        bool far = self == null || self.Pos.XYZ.DistanceTo(seeder.Pos.XYZ) > seeder.Config.GuiRange;
        if (!seeder.Alive || (!riding && far))
        {
            capi.Event.EnqueueMainThreadTask(() => TryClose(), "flywheel-closehopper");
        }
    }
}
