using System.Globalization;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace Meitou.ForceAwakening;

/// <summary>The original overlay, retained for the Faithful interface. The native Meitou dock and panel replace it while Meitou UI is active.</summary>
partial class ForceUi
{
    const float LegacySlotWidth = 118, LegacyLine = 22;

    readonly record struct LegacyStyles(string Panel, string Text, string Dim, string Button, string Lit);

    LegacyStyles _legacyStyles;
    string _legacySlot = "", _legacyGrimoire = "", _legacyClose = "", _legacyPick = "", _legacyPlace = "", _legacyAuto = "",
        _legacyTree = "", _legacyRenounce = "", _legacyFaction = "";

    void RegisterLegacy(UiRegistration registration)
    {
        var ink = new System.Numerics.Vector4(.91f, .86f, .74f, 1);
        var pad = new Meitou.Data.Ui.UiInsets(6, 1, 6, 1);
        _legacyStyles = new(
            registration.RegisterStyle("panel", new() { Background = new(.08f, .07f, .09f, .92f), Text = ink }),
            registration.RegisterStyle("text", new() { Text = ink, TextPadding = pad }),
            registration.RegisterStyle("dim", new() { Text = new(.62f, .60f, .55f, 1), TextPadding = pad }),
            registration.RegisterStyle("button", new()
            {
                Background = new(.18f, .15f, .20f, .95f), Hover = new(.30f, .24f, .34f, 1), Disabled = new(.12f, .11f, .13f, .8f), TextPadding = pad,
                TextAlign = "Center", Text = ink,
            }),
            registration.RegisterStyle("lit", new()
            {
                Background = new(.25f, .35f, .55f, .95f), Hover = new(.33f, .45f, .68f, 1), TextPadding = pad, TextAlign = "Center", Text = ink,
            }));
        _legacySlot = registration.RegisterAction("slot", c => Use(LegacyNumber(c.Argument)));
        _legacyGrimoire = registration.RegisterAction("grimoire", _ => ToggleGrimoire());
        _legacyClose = registration.RegisterAction("close", _ => SetGrimoire(false));
        _legacyPick = registration.RegisterAction("pick", c => _grimSlot = LegacyNumber(c.Argument));
        _legacyPlace = registration.RegisterAction("place", c => LegacySend(id => new BarOrder(id, _grimSlot, LegacyNumber(c.Argument)) { Tick = context.Tick }));
        _legacyAuto = registration.RegisterAction("auto", c =>
        {
            int spell = LegacyNumber(c.Argument);
            if (View() is { } view) Enqueue(new AutoOrder(view.Id, spell, !view.Auto.Contains(spell)) { Tick = context.Tick });
        });
        _legacyTree = registration.RegisterAction("tree", c => LegacySend(id => new TreeOrder(id, LegacyNumber(c.Argument)) { Tick = context.Tick }));
        _legacyRenounce = registration.RegisterAction("renounce", _ =>
        {
            if (View() is { } view) Renounce(view);
        });
        _legacyFaction = registration.RegisterAction("faction", _ => LegacySend(id => new BrainwashFactionOrder(id) { Tick = context.Tick }));
        registration.Contribute(UiSlots.Overlay, BuildLegacy, order: 57);
    }

    static int LegacyNumber(string text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;

    void LegacySend(Func<CharacterId, SimCommand> order)
    {
        if (View() is { } view) Enqueue(order(view.Id));
    }

    UiNode BuildLegacy(UiFrameContext frame)
    {
        var root = new UiNode("force-legacy") { Placement = UiPlacement.Fill, Pickable = false };
        if (context.MeitouUi.Active || _hudHidden || View() is not { } view) return root;

        if (GrimoireOpen) root.Children.Add(LegacyGrimoire(frame, view));
        else root.Children.Add(LegacyBar(frame, view));
        return root;
    }

    UiNode LegacyBar(UiFrameContext frame, BarView view)
    {
        float slotWidth = Math.Clamp((frame.Viewport.Width - 36) / 6, 48, LegacySlotWidth);
        float width = slotWidth * 6 + 7 * 4, height = LegacyLine + 48 + 12;
        var bar = new UiNode("force-bar-legacy")
        {
            Placement = new(width, height, Left: (frame.Viewport.Width - width) / 2,
                Top: Math.Clamp(frame.Viewport.Height - mod.Config.HudBottom - height, 0, Math.Max(0, frame.Viewport.Height - height))),
            Style = _legacyStyles.Panel, Flow = UiFlow.Column, Padding = 4, Gap = 2,
        };
        string head = $"{view.Name}  -  {PoolLine(view)}";
        bar.Children.Add(LegacyLabel("force-bar-head", head, UiLength.Fill, _legacyStyles.Text));

        var row = LegacyRow("force-bar-row", 48);
        for (int i = 0; i < view.Slots.Count; i++) row.Children.Add(LegacySlotButton(view, i, slotWidth));
        row.Children.Add(LegacyButton("force-bar-grim", BookCaption(), slotWidth, 48, _legacyGrimoire, "", true, false));
        bar.Children.Add(row);
        return bar;
    }

    UiNode LegacySlotButton(BarView view, int i, float slotWidth)
    {
        var slot = view.Slots[i];
        string hotkey = _mode ? $"{i + 1}  " : "";
        if (slot.Spell is not { } spell)
            return LegacyButton($"force-slot-{i}", (_mode ? $"{i + 1}\n" : "") + ForceTexts.T("GRIM_EMPTY"), slotWidth, 48, "", "", false, false);

        string state = slot.Cooldown > 0 ? ForceTexts.T("HUD_COOLDOWN", $"{slot.Cooldown:0}") : spell.Full ? ForceTexts.T("HUD_ALL", "") : $"{spell.Cost:0}";
        bool lit = _armed.Slot == i && _armed.Caster == view.Id;
        return LegacyButton($"force-slot-{i}", $"{hotkey}{ForceTexts.Short(spell)}\n{state}", slotWidth, 48, _legacySlot, $"{i}",
            slot.Usable || lit, lit);
    }

    UiNode LegacyGrimoire(UiFrameContext frame, BarView view)
    {
        const float width = 640;
        var lines = new List<UiNode>();
        var head = LegacyRow("force-grim-head", LegacyLine);
        head.Children.Add(LegacyLabel("force-grim-title", ForceTexts.T("GRIM_TITLE", view.Name, ForceTexts.PathName(view.Path)), width - 90,
            _legacyStyles.Text));
        head.Children.Add(LegacyButton("force-grim-close", "X", 70, LegacyLine, _legacyClose, "", true, false));
        lines.Add(head);
        lines.Add(LegacyLabel("force-grim-pool", PoolLine(view), UiLength.Fill, _legacyStyles.Dim));
        lines.AddRange(LegacyTrees(view));
        lines.Add(LegacyLabel("force-grim-bar", ForceTexts.T("GRIM_BAR") + "  -  " + ForceTexts.T("GRIM_HELP"), UiLength.Fill, _legacyStyles.Dim));
        lines.Add(LegacyBarSlots(view));
        lines.Add(LegacyLabel("force-grim-all", ForceTexts.T("GRIM_ALL"), UiLength.Fill, _legacyStyles.Dim));
        lines.AddRange(view.Known.Select(k => LegacySpellRow(view, k)));
        if (view.Known.Any(k => k.Spell.Kind == "brainwash"))
            lines.Add(LegacyButton("force-grim-faction", ForceTexts.T("GRIM_BRAINWASH", view.BrainwashFaction), 300, LegacyLine, _legacyFaction, "",
                true, false));
        lines.Add(LegacyButton("force-grim-renounce", ForceTexts.T("GRIM_RENOUNCE"), 200, LegacyLine, _legacyRenounce, "", true, false));

        float height = 16 + lines.Count * (LegacyLine + 2);
        var window = new UiNode("force-grim-legacy", height > frame.Viewport.Height - 100 ? UiNodeKind.ScrollView : UiNodeKind.Panel)
        {
            Placement = new(width, Math.Min(height, frame.Viewport.Height - 100), Left: (frame.Viewport.Width - width) / 2, Top: 90),
            Style = _legacyStyles.Panel, Flow = UiFlow.Column, Padding = 6, Gap = 2,
        };
        window.Children.AddRange(lines);
        return window;
    }

    IEnumerable<UiNode> LegacyTrees(BarView view)
    {
        string key = ForceConfig.KeyOf(view.Path);
        var row = LegacyRow("force-grim-trees", LegacyLine);
        row.Children.Add(LegacyLabel("force-grim-pick", ForceTexts.T("GRIM_PATH_PICK"), 300, _legacyStyles.Dim));
        for (int tree = 1; tree <= 2; tree++)
            row.Children.Add(LegacyButton($"force-tree-{tree}", ForceTexts.T($"PATH_{key}_{tree}"), 150, LegacyLine, _legacyTree, $"{tree}", true,
                view.Tree == tree));
        yield return row;
        if (view.Tree is not (1 or 2)) yield break;

        float[] levels = mod.Config.PassiveLevels;
        for (int i = 1; i <= 3; i++)
        {
            float value = mod.Config.Passives.GetValueOrDefault((view.Path, view.Tree, i));
            bool on = view.Level >= levels[i - 1];
            string text = $"{levels[i - 1]:0}: " + ForceTexts.T($"PASSIVE_{key}_{view.Tree}_{i}", $"{value:0}") + (on ? ForceTexts.T("GRIM_PASSIVE_ON") : "");
            yield return LegacyLabel($"force-passive-{i}", text, UiLength.Fill, on ? _legacyStyles.Text : _legacyStyles.Dim);
        }
    }

    UiNode LegacyBarSlots(BarView view)
    {
        var row = LegacyRow("force-grim-slots", LegacyLine);
        for (int i = 0; i < view.Slots.Count; i++)
        {
            string name = view.Slots[i].Spell is { } spell ? ForceTexts.Short(spell) : ForceTexts.T("GRIM_EMPTY");
            row.Children.Add(LegacyButton($"force-grim-slot-{i}", $"Slot {i + 1}: {name}", LegacySlotWidth, LegacyLine, _legacyPick, $"{i}", true,
                _grimSlot == i));
        }

        return row;
    }

    UiNode LegacySpellRow(BarView view, SpellView known)
    {
        var spell = known.Spell;
        var row = LegacyRow($"force-spell-{spell.Number}", LegacyLine);
        string needs = known.Learned ? "" : "  (" + ForceTexts.T("GRIM_NEEDS", $"{spell.Level:0}",
            view.Path == ForcePath.Hunter ? "Crossbows" : ForceTexts.T("STAT_FORCE")) + ")";
        string times = ForceTexts.T("GRIM_TIMES", $"{spell.CastTime:0}", $"{spell.Cooldown:0}");
        row.Children.Add(LegacyButton($"force-spell-{spell.Number}-put", ForceTexts.SpellName(spell) + needs, 260, LegacyLine, _legacyPlace,
            $"{spell.Number}", known.Learned, false));
        row.Children.Add(LegacyLabel($"force-spell-{spell.Number}-cost",
            (spell.Full ? ForceTexts.T("HUD_ALL", "") : $"{spell.Cost:0}") + times, 250, _legacyStyles.Dim));
        bool auto = view.Auto.Contains(spell.Number);
        row.Children.Add(LegacyButton($"force-spell-{spell.Number}-auto", auto ? ForceTexts.T("GRIM_AUTO_ON") : ForceTexts.T("GRIM_AUTO_OFF"), 110,
            LegacyLine, _legacyAuto, $"{spell.Number}", known.Learned, auto));
        return row;
    }

    static UiNode LegacyRow(string id, float height) => new(id) { Placement = new(UiLength.Fill, height), Flow = UiFlow.Row, Gap = 4, Pickable = false };

    static UiNode LegacyLabel(string id, string text, UiLength width, string style) =>
        new(id, UiNodeKind.Label) { Placement = new(width, LegacyLine), Text = text, Style = style };

    UiNode LegacyButton(string id, string text, float width, float height, string action, string argument, bool enabled, bool lit) =>
        new(id, UiNodeKind.Button)
        {
            Placement = new(width, height), Text = text, Style = lit ? _legacyStyles.Lit : _legacyStyles.Button, Action = enabled ? action : "",
            Argument = argument, Enabled = enabled,
        };
}
