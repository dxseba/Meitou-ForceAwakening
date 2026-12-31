using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Modding;
using Meitou.Simulation;

namespace Meitou.ForceAwakening;

/// <summary>
/// The native Meitou skill-bar dock and grimoire window, skill mode (G: 1-5 use the bar, otherwise they select squads), and the click-a-target
/// cast (a target skill waits for the next left click in the world, <see cref="ClickPatch"/>; Esc cancels). Host thread.
/// </summary>
sealed partial class ForceUi(ForceAwakeningMod mod, ModContext context) : IUiExtension
{
    internal ModKeyAction? BookKey { get; set; }

    const float MaxBarWidth = 560, BarHeight = 80, SlotHeight = 44, Gap = 4, Pad = 6;
    const float GrimoireWidth = 640, GrimoireHeight = 560, GrimoireRowHeight = 26, GrimoireGap = 4, GrimoirePad = 8;
    const string BarPanel = "bar-panel", GrimoirePanel = "grimoire";

    bool _mode;
    bool _legacyOpen, _hudHidden;
    int _grimSlot;
    long _renounceAsk;
    string? _notice;

    /// <summary>The HUD's character and the character under the pointer, as of the last frame.</summary>
    CharacterId? _shown, _hovered;

    /// <summary>The armed cast: the caster and its bar slot; slot -1 when none waits for a click.</summary>
    (CharacterId Caster, int Slot) _armed = (CharacterId.None, -1);

    public string Id => "dxseba.forceawakening.ui";

    public bool Armed => _armed.Slot >= 0;

    public CharacterId? Hovered => _hovered;

    public void Register(UiRegistration registration)
    {
        RegisterLegacy(registration);
        registration.AddKeyInput(Key);
    }

    /// <summary>Registers the two native Meitou widgets; the old overlay is not drawn in the native HUD.</summary>
    internal void RegisterNative(MeitouUiApi api)
    {
        // Native panels provide header dragging in normal play. The extra 38 logical units are the panel's header and gap.
        api.AddPanel(BarPanel, new MeitouPanelOptions("Force Awakening", Width: MaxBarWidth, Height: BarHeight + 38,
            Draggable: true, Closable: false), DrawBar);

        api.AddPanel(GrimoirePanel, new MeitouPanelOptions("Grimoire", Width: GrimoireWidth, Height: GrimoireHeight,
            Draggable: true, Closable: true), DrawGrimoire);
    }

    #region Input

    public void Frame(ModFrame frame)
    {
        _shown = frame.Shown;
        _hovered = frame.Hovered;
        if (_notice is { } notice) frame.Notify(notice);
        _notice = null;
        _hudHidden = HudHidden(frame);

        // Native docks follow HudComposer.DocksHidden. A floating panel is drawn in the overlay layer, so close it with the same HUD.
        if (_hudHidden && GrimoireOpen) SetGrimoire(false);
        UpdateBarPanel();
    }

    void UpdateBarPanel()
    {
        if (!context.MeitouUi.Active) return;

        bool shouldShow = !_hudHidden && !GrimoireOpen && View() is not null;
        bool isOpen = context.Interface.IsWindowOpen(BarPanel);
        if (shouldShow && !isOpen) context.Interface.OpenWindow(BarPanel);
        else if (!shouldShow && isOpen) context.Interface.CloseWindow(BarPanel);
    }

    static bool HudHidden(ModFrame frame) => !frame.UiVisible || frame.TitleOpen || frame.DialogueOpen || frame.BuildModeActive || frame.ModalOpen;

    public void ToggleMode(ModKeyContext key) => ToggleMode();

    void ToggleMode()
    {
        _mode = !_mode;
        if (!_mode) _armed = (CharacterId.None, -1);
        _notice = ForceTexts.T(_mode ? "ST_MODE_ON" : "ST_MODE_OFF");
    }

    public void ToggleGrimoire(ModKeyContext key) => ToggleGrimoire();

    void ToggleGrimoire() => SetGrimoire(!GrimoireOpen);

    void SetGrimoire(bool open)
    {
        if (!context.MeitouUi.Active)
        {
            _legacyOpen = open;
            return;
        }

        if (open) context.Interface.CloseWindow(BarPanel);
        if (open) context.Interface.OpenWindow(GrimoirePanel);
        else context.Interface.CloseWindow(GrimoirePanel);
    }

    bool GrimoireOpen => context.MeitouUi.Active ? context.Interface.IsWindowOpen(GrimoirePanel) : _legacyOpen;

    /// <summary>Esc cancels an armed cast; in skill mode 1-5 use the bar (the keys are taken, so they do not select squads).</summary>
    bool Key(UiKeyInput input)
    {
        if (input.Cancel && GrimoireOpen && !Armed)
        {
            SetGrimoire(false);
            return true;
        }

        if (input.Cancel && Armed)
        {
            _armed = (CharacterId.None, -1);
            _notice = ForceTexts.T("ST_CANCELLED");
            return true;
        }

        if (!_mode || input.Ctrl || input.Alt || input.Key is < Meitou.Game.Host.Input.Key.D1 or > Meitou.Game.Host.Input.Key.D5) return false;

        Use(input.Key - Meitou.Game.Host.Input.Key.D1);
        return true;
    }

    /// <summary>A bar slot used: a skill on the caster (or round it) goes at once; a target or point skill waits for the click.</summary>
    void Use(int slot)
    {
        if (View() is not { } view || slot < 0 || slot >= view.Slots.Count || view.Slots[slot].Spell is not { } spell) return;

        if (ForceSystem.SelfKinds.Contains(spell.Kind))
        {
            Enqueue(new CastOrder(view.Id, slot, CharacterId.None, null) { Tick = context.Tick });
            return;
        }

        _armed = (view.Id, slot);
        _notice = ForceTexts.T("ST_PICK_TARGET", ForceTexts.SpellName(spell));
    }

    /// <summary>The armed cast's click (<see cref="ClickPatch"/>): on the character under the pointer, else the ground point.</summary>
    public void Click(CharacterId? target, Vector3? point)
    {
        var (caster, slot) = _armed;
        _armed = (CharacterId.None, -1);
        if (target is null && point is null)
        {
            _notice = ForceTexts.T("ST_TARGET_GONE");
            return;
        }

        Enqueue(new CastOrder(caster, slot, target ?? CharacterId.None, point) { Tick = context.Tick });
    }

    void Renounce(BarView view)
    {
        long now = Environment.TickCount64;
        if (now - _renounceAsk > 5000)
        {
            _renounceAsk = now;
            _notice = ForceTexts.T("GRIM_RENOUNCE_ASK", view.Name, ForceTexts.PathName(view.Path));
            return;
        }

        _renounceAsk = 0;
        Enqueue(new RenounceOrder(view.Id) { Tick = context.Tick });
    }

    void Enqueue(SimCommand command) => context.Enqueue(command);

    BarView? View() => View(_shown);

    BarView? View(CharacterId? id) => id is { } value && ForceAwakeningMod.Running?.Bars.GetValueOrDefault(value) is { } view ? view : null;

    #endregion

    #region Native bar

    void DrawBar(MeitouHudContext ctx, IMeitouCanvas ui, UiRect rect)
    {
        if (GrimoireOpen || View(ctx.Lead?.Id) is not { } view) return;

        float s = ui.Scale, pad = Pad * s, gap = Gap * s;
        float x = rect.X + pad, y = rect.Y + pad;
        string head = $"{view.Name}  -  {PoolLine(view)}";
        float modeWidth = 118 * s, modeGap = 4 * s;
        ui.Text(ui.FitText(head, rect.Width - 2 * pad - modeWidth - modeGap, 12), x, y, 12, ui.Tokens.PaperLight);
        var modeButton = new UiRect(rect.X + rect.Width - pad - modeWidth, rect.Y, modeWidth, 18 * s);
        if (Button(ui, "mode", modeButton, "", selected: _mode, tooltip: ForceTexts.T("HUD_MODE", "G"))) ToggleMode();

        var modeColour = _mode ? ui.Tokens.Good : ui.Tokens.Brass;
        modeColour.W = .9f;
        ui.Fill(modeButton, modeColour, radius: 4, border: modeColour, borderWidth: 1);
        string modeText = ui.FitText($"On/Off (G): {(_mode ? "ON" : "OFF")}", modeButton.Width - 4 * ui.Scale, 10);
        float modeTextWidth = ui.MeasureText(modeText, 10);
        ui.Text(modeText, modeButton.X + MathF.Max(2 * ui.Scale, (modeButton.Width - modeTextWidth) / 2), modeButton.Y + 4 * ui.Scale, 10,
            ContrastInk(modeColour, ui.Tokens.Secondary, ui.Tokens.PaperLight));

        y += 18 * s + gap;
        int count = view.Slots.Count + 1;
        float slotWidth = MathF.Max(1, (rect.Width - 2 * pad - (count - 1) * gap) / count);
        for (int i = 0; i < view.Slots.Count; i++)
            DrawSlot(ui, view, i, new UiRect(x + i * (slotWidth + gap), y, slotWidth, SlotHeight * s));

        DrawBook(ui, new UiRect(x + (count - 1) * (slotWidth + gap), y, slotWidth, SlotHeight * s));
    }

    void DrawSlot(IMeitouCanvas ui, BarView view, int i, UiRect rect)
    {
        var slot = view.Slots[i];
        bool lit = _armed.Slot == i && _armed.Caster == view.Id;
        float s = ui.Scale, pad = 4 * s;
        if (slot.Spell is not { } spell)
        {
            ui.Button($"slot-{i}", rect, "", disabled: true);
            ui.Text(HotkeyLabel(i), rect.X + pad, rect.Y + 3 * s, 9, ui.Tokens.Main);
            ui.Text(ui.FitText(ForceTexts.T("GRIM_EMPTY"), rect.Width - 2 * pad, 11), rect.X + pad, rect.Y + 19 * s, 11,
                ui.Tokens.GreyedBright);
            return;
        }

        string state = slot.Cooldown > 0 ? ForceTexts.T("HUD_COOLDOWN", $"{slot.Cooldown:0}") : spell.Full ? ForceTexts.T("HUD_ALL", "") : $"{spell.Cost:0}";
        bool enabled = slot.Usable || lit;
        string tooltip = ForceTexts.SpellName(spell) + "\n" + state + (_mode ? "" : "\n" + ForceTexts.T("HUD_MODE", "G"));
        if (ui.Button($"slot-{i}", rect, "", selected: lit, disabled: !enabled, tooltip: tooltip)) Use(i);

        var ink = enabled ? ui.Tokens.Main : ui.Tokens.GreyedBright;
        ui.Text(HotkeyLabel(i), rect.X + pad, rect.Y + 2 * s, 9, ui.Tokens.Main);
        ui.Text(ui.FitText(ForceTexts.Short(spell), rect.Width - 2 * pad, 11), rect.X + pad, rect.Y + 13 * s, 11, ink);
        ui.Text(ui.FitText(state, rect.Width - 2 * pad, 9), rect.X + pad, rect.Y + 28 * s, 9, ui.Tokens.GreyedBright);
    }

    string HotkeyLabel(int slot) => _mode ? $"{slot + 1}" : "";

    void DrawBook(IMeitouCanvas ui, UiRect rect)
    {
        string caption = BookCaption();
        if (Button(ui, "grimoire", rect, caption, tooltip: caption)) ToggleGrimoire();
    }

    string BookCaption()
    {
        string key = BookKey?.Keys is { Count: > 0 } keys ? keys[0].ToString() : "Book";
        return ForceTexts.T("HUD_GRIMOIRE", key);
    }

    #endregion

    #region Native grimoire

    enum GrimoireRowKind { Text, Trees, BarSlots, Spell, Brainwash, Renounce }

    sealed record GrimoireRow(GrimoireRowKind Kind, string Text = "", SpellView? Spell = null, bool Lit = false, bool Dim = false);

    void DrawGrimoire(MeitouHudContext ctx, IMeitouCanvas ui, UiRect rect)
    {
        if (View(ctx.Lead?.Id) is not { } view) return;

        var rows = GrimoireRows(view);
        float s = ui.Scale, pad = GrimoirePad * s, gap = GrimoireGap * s, rowHeight = GrimoireRowHeight * s;
        float contentHeight = 2 * pad + rows.Count * rowHeight + MathF.Max(0, rows.Count - 1) * gap;
        float scroll = ui.BeginScrollWell("grimoire-scroll", rect, contentHeight);
        try
        {
            float barSpace = contentHeight > rect.Height + 1 ? 14 * s : 0;
            float x = rect.X + pad, y = rect.Y + pad - scroll, width = MathF.Max(1, rect.Width - 2 * pad - barSpace);
            foreach (var row in rows)
            {
                DrawGrimoireRow(ui, view, row, new UiRect(x, y, width, rowHeight), s);
                y += rowHeight + gap;
            }
        }
        finally
        {
            ui.EndScrollWell();
        }
    }

    List<GrimoireRow> GrimoireRows(BarView view)
    {
        var rows = new List<GrimoireRow>
        {
            new(GrimoireRowKind.Text, PoolLine(view), Dim: true),
            new(GrimoireRowKind.Trees),
        };

        string key = ForceConfig.KeyOf(view.Path);
        if (view.Tree is 1 or 2)
        {
            float[] levels = mod.Config.PassiveLevels;
            for (int i = 1; i <= 3; i++)
            {
                float value = mod.Config.Passives.GetValueOrDefault((view.Path, view.Tree, i));
                bool on = view.Level >= levels[i - 1];
                string text = $"{levels[i - 1]:0}: " + ForceTexts.T($"PASSIVE_{key}_{view.Tree}_{i}", $"{value:0}") +
                    (on ? ForceTexts.T("GRIM_PASSIVE_ON") : "");
                rows.Add(new(GrimoireRowKind.Text, text, Lit: on, Dim: !on));
            }
        }

        rows.Add(new(GrimoireRowKind.Text, ForceTexts.T("GRIM_BAR") + "  -  " + ForceTexts.T("GRIM_HELP"), Dim: true));
        rows.Add(new(GrimoireRowKind.BarSlots));
        rows.Add(new(GrimoireRowKind.Text, ForceTexts.T("GRIM_ALL"), Dim: true));
        foreach (var known in view.Known) rows.Add(new(GrimoireRowKind.Spell, Spell: known));
        if (view.Known.Any(k => k.Spell.Kind == "brainwash"))
            rows.Add(new(GrimoireRowKind.Brainwash, ForceTexts.T("GRIM_BRAINWASH", view.BrainwashFaction)));
        rows.Add(new(GrimoireRowKind.Renounce, ForceTexts.T("GRIM_RENOUNCE")));
        return rows;
    }

    void DrawGrimoireRow(IMeitouCanvas ui, BarView view, GrimoireRow row, UiRect rect, float s)
    {
        switch (row.Kind)
        {
            case GrimoireRowKind.Text:
                var ink = row.Lit ? ui.Tokens.Good : row.Dim ? ui.Tokens.GreyedBright : ui.Tokens.Main;
                ui.Text(ui.FitText(row.Text, rect.Width, 12), rect.X, rect.Y + 4 * s, 12, ink);
                break;
            case GrimoireRowKind.Trees:
                DrawTrees(ui, view, rect, s);
                break;
            case GrimoireRowKind.BarSlots:
                DrawBarSlots(ui, view, rect, s);
                break;
            case GrimoireRowKind.Spell:
                if (row.Spell is { } known) DrawSpell(ui, view, known, rect, s);
                break;
            case GrimoireRowKind.Brainwash:
                if (Button(ui, "brainwash", rect, row.Text)) Enqueue(new BrainwashFactionOrder(view.Id) { Tick = context.Tick });
                break;
            case GrimoireRowKind.Renounce:
                if (Button(ui, "renounce", rect, row.Text)) Renounce(view);
                break;
        }
    }

    void DrawTrees(IMeitouCanvas ui, BarView view, UiRect rect, float s)
    {
        string key = ForceConfig.KeyOf(view.Path);
        float gap = 4 * s, labelWidth = rect.Width * .46f, buttonWidth = (rect.Width - labelWidth - 2 * gap) / 2;
        ui.Text(ui.FitText(ForceTexts.T("GRIM_PATH_PICK"), labelWidth, 11), rect.X, rect.Y + 5 * s, 11, ui.Tokens.GreyedBright);
        for (int tree = 1; tree <= 2; tree++)
        {
            var button = new UiRect(rect.X + labelWidth + gap + (tree - 1) * (buttonWidth + gap), rect.Y, buttonWidth, rect.Height);
            if (Button(ui, $"tree-{tree}", button, ForceTexts.T($"PATH_{key}_{tree}"), selected: view.Tree == tree))
                Enqueue(new TreeOrder(view.Id, tree) { Tick = context.Tick });
        }
    }

    void DrawBarSlots(IMeitouCanvas ui, BarView view, UiRect rect, float s)
    {
        if (view.Slots.Count == 0) return;

        float gap = 4 * s, width = MathF.Max(1, (rect.Width - (view.Slots.Count - 1) * gap) / view.Slots.Count);
        for (int i = 0; i < view.Slots.Count; i++)
        {
            string name = view.Slots[i].Spell is { } spell ? ForceTexts.Short(spell) : ForceTexts.T("GRIM_EMPTY");
            var button = new UiRect(rect.X + i * (width + gap), rect.Y, width, rect.Height);
            string tooltip = view.Slots[i].Spell is { } slotSpell ? ForceTexts.SpellName(slotSpell) : ForceTexts.T("GRIM_EMPTY");
            if (Button(ui, $"grim-slot-{i}", button, $"Slot {i + 1}: {name}", selected: _grimSlot == i, tooltip: tooltip)) _grimSlot = i;
        }
    }

    void DrawSpell(IMeitouCanvas ui, BarView view, SpellView known, UiRect rect, float s)
    {
        var spell = known.Spell;
        float gap = 4 * s, putWidth = rect.Width * .46f, autoWidth = rect.Width * .24f;
        float costWidth = MathF.Max(1, rect.Width - putWidth - autoWidth - 2 * gap);
        string needs = known.Learned ? "" : "  (" + ForceTexts.T("GRIM_NEEDS", $"{spell.Level:0}",
            view.Path == ForcePath.Hunter ? "Crossbows" : ForceTexts.T("STAT_FORCE")) + ")";
        string times = ForceTexts.T("GRIM_TIMES", $"{spell.CastTime:0}", $"{spell.Cooldown:0}");

        var put = new UiRect(rect.X, rect.Y, putWidth, rect.Height);
        string putText = ForceTexts.SpellName(spell) + needs;
        if (Button(ui, $"spell-{spell.Number}-put", put, putText, disabled: !known.Learned, tooltip: putText))
            Enqueue(new BarOrder(view.Id, _grimSlot, spell.Number) { Tick = context.Tick });

        string cost = (spell.Full ? ForceTexts.T("HUD_ALL", "") : $"{spell.Cost:0}") + times;
        ui.Text(ui.FitText(cost, costWidth, 11), rect.X + putWidth + gap, rect.Y + 5 * s, 11, ui.Tokens.GreyedBright);

        bool auto = view.Auto.Contains(spell.Number);
        var autoButton = new UiRect(rect.X + putWidth + gap + costWidth + gap, rect.Y, autoWidth, rect.Height);
        string autoText = auto ? ForceTexts.T("GRIM_AUTO_ON") : ForceTexts.T("GRIM_AUTO_OFF");
        if (Button(ui, $"spell-{spell.Number}-auto", autoButton, autoText, selected: auto, disabled: !known.Learned, tooltip: autoText))
            Enqueue(new AutoOrder(view.Id, spell.Number, !auto) { Tick = context.Tick });
    }

    static bool Button(IMeitouCanvas ui, string id, UiRect rect, string text, bool selected = false, bool disabled = false, string? tooltip = null) =>
        ui.Button(id, rect, ui.FitText(text, MathF.Max(0, rect.Width - 8 * ui.Scale), uppercase: true), selected, false, disabled, tooltip);

    static Vector4 ContrastInk(Vector4 background, Vector4 darkInk, Vector4 lightInk)
    {
        float luminance = background.X * .299f + background.Y * .587f + background.Z * .114f;
        return luminance > .45f ? darkInk : lightInk;
    }

    #endregion

    string PoolLine(BarView v)
    {
        string pool = $"{v.Pool:0}", max = $"{v.PoolMax:0}", level = $"{v.Level:0}";
        return v.Path switch
        {
            ForcePath.Sith => ForceTexts.T("HUD_SITH", pool, max, level),
            ForcePath.Hunter => ForceTexts.T("HUD_FOCUS", pool, max, level),
            _ => ForceTexts.T("HUD_FORCE", pool, max, level),
        };
    }
}
