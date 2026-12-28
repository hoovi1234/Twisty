using System;
using System.Collections.Generic;
using Twisty.Bots;
using Twisty.Players;
using TMPro;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// The WORLD page's BOTS view: the demonstration bots on the left, and what the picked one does, what the checker says about
/// it, and where it goes on the right.
/// </summary>
internal sealed class BotsView
{
    private static readonly string[] s_moves = { "STAND", "WAVE", "WALK", "FOLLOW", "FLY" };       // BotMove
    private static readonly string[] s_verdicts = { "CLEAN", "SUSPICIOUS", "CHEATER" };            // BotVerdict

    private static readonly float[] s_verdictW = { 0.040f, 0.066f, 0.050f };                       // as wide as their words

    private readonly TabletController _owner;
    private readonly GameObject _root;
    private readonly TextMeshPro _count;
    private readonly GlassButton _spawn;
    private readonly GlassButton _removeAll;
    private readonly Row[] _rows = new Row[BotManager.Max];
    private readonly GameObject _controls;
    private readonly GameObject _empty;
    private readonly Renderer? _swatch;
    private readonly TextMeshPro _name;
    private readonly GlassButton[] _moves = new GlassButton[s_moves.Length];
    private readonly GlassButton[] _verdicts = new GlassButton[s_verdicts.Length];

    private int _countShown = -1;
    private int _spawnShown = -1;
    private Bot? _shown;
    private int _version = int.MinValue;

    public BotsView(TabletController owner, Transform parent, Action back)
    {
        _owner = owner;
        _root = new GameObject("Bots");
        Transform root = _root.transform;
        root.SetParent(parent, false);

        const float L = TabletLayout.Left;
        const float R = TabletLayout.Right;
        const float G = TabletLayout.Gap;

        // Top row: back, how many there are, REMOVE ALL, SPAWN.
        const float topH = 0.018f;
        const float topY = TabletLayout.ContentTop - 0.001f - topH * 0.5f;
        const float backW = 0.040f;
        const float removeAllW = 0.070f;
        const float spawnW = 0.062f;
        TabletLayout.Button(root, "Back", "BACK", L + backW * 0.5f, topY, backW, topH, back, 0.55f);
        const float removeAllX = R - spawnW - G - removeAllW * 0.5f;
        const float countL = L + backW + 0.008f;
        _count = TabletLayout.Text(root, "Count", countL, topY, removeAllX - removeAllW * 0.5f - G - countL, topH, 0.7f, TextAlignmentOptions.Left, GlassTheme.Text);
        _removeAll = TabletLayout.Fit(TabletLayout.Button(root, "RemoveAll", "REMOVE ALL", removeAllX, topY, removeAllW, topH, OnRemoveAll, 0.5f));
        _spawn = TabletLayout.Fit(TabletLayout.Button(root, "Spawn", "SPAWN", R - spawnW * 0.5f, topY, spawnW, topH, OnSpawn, 0.6f));

        // The bots.
        const float listTop = topY - topH * 0.5f - 0.005f;
        const float listW = 0.104f;
        const float rowGap = 0.0028f;
        const float rowH = (listTop - TabletLayout.ContentBottom - rowGap * (BotManager.Max - 1)) / BotManager.Max;
        for (int i = 0; i < _rows.Length; i++)
            _rows[i] = new Row(this, root, i, L + listW * 0.5f, listTop - rowH * 0.5f - i * (rowH + rowGap), listW, rowH);

        // The picked one: its name, what it does (two rows), what the checker says, and the rest.
        const float left = L + listW + 0.008f;
        const float width = R - left;
        const float ctrlH = (listTop - TabletLayout.ContentBottom - G * 4f) / 5f;
        _controls = new GameObject("Controls");
        Transform c = _controls.transform;
        c.SetParent(root, false);

        float y = listTop - ctrlH * 0.5f;
        const float inspectW = 0.052f;
        _swatch = TabletLayout.DotRenderer(UIKit.Dot(c, "Swatch", new Vector3(left + 0.006f, y, TabletLayout.ZContent), 0.011f, Color.white));
        _name = TabletLayout.Text(c, "Name", left + 0.015f, y, width - 0.015f - inspectW - 0.002f, ctrlH, 0.72f, TextAlignmentOptions.Left, GlassTheme.Text);
        TabletLayout.Button(c, "Inspect", "INSPECT", R - inspectW * 0.5f, y, inspectW, ctrlH, OnInspect, 0.5f);

        const float thirdW = (width - G * 2f) / 3f;
        const float halfW = (width - G) * 0.5f;
        y -= ctrlH + G;
        float x = left;
        for (int i = 0; i < _moves.Length; i++)
        {
            var move = (BotMove)i;
            if (i == 3)
            {
                y -= ctrlH + G;
                x = left;
            }
            _moves[i] = Cell(c, s_moves[i], ref x, y, i < 3 ? thirdW : halfW, ctrlH, () => OnMove(move));
        }

        y -= ctrlH + G;
        x = left;
        for (int i = 0; i < _verdicts.Length; i++)
        {
            var verdict = (BotVerdict)i;
            _verdicts[i] = Cell(c, s_verdicts[i], ref x, y, s_verdictW[i], ctrlH, () => OnVerdict(verdict));
        }

        y -= ctrlH + G;
        x = left;
        Cell(c, "COLOUR", ref x, y, 0.048f, ctrlH, OnColor);
        Cell(c, "BRING HERE", ref x, y, 0.060f, ctrlH, OnBring);
        Cell(c, "REMOVE", ref x, y, 0.048f, ctrlH, OnRemove, GlassTone.Danger);

        // Nothing spawned yet: what this is.
        _empty = new GameObject("Empty");
        _empty.transform.SetParent(root, false);
        TabletLayout.Paragraph(_empty.transform, "Text", 0f, (listTop + TabletLayout.ContentBottom) * 0.5f, 0.23f, 0.05f, 0.7f, GlassTheme.TextDim,
            "SPAWN puts a pretend gorilla in front of you, to show what Twisty does. Only you and other Twisty users can see it.");

        _root.SetActive(false);
    }

    /// <summary>The next button of a row; moves <paramref name="x"/> past it.</summary>
    private static GlassButton Cell(Transform parent, string label, ref float x, float y, float w, float h, Action onPress,
        GlassTone tone = GlassTone.Raised)
    {
        GlassButton button = TabletLayout.Fit(TabletLayout.Button(parent, label, label, x + w * 0.5f, y, w, h, onPress, 0.5f, tone));
        x += w + TabletLayout.Gap;
        return button;
    }

    public void SetVisible(bool visible) => TabletLayout.SetActive(_root, visible);

    public void Refresh(bool force)
    {
        BotManager? manager = BotManager.Instance;
        IReadOnlyList<Bot>? bots = manager?.Bots;
        int count = bots != null ? bots.Count : 0;
        Bot? current = manager?.Current;

        if (force || count != _countShown)
        {
            _countShown = count;
            _count.SetText("BOTS {0}/{1}", count, BotManager.Max);
            _removeAll.Interactable = count > 0;
            TabletLayout.SetActive(_empty, count == 0);
        }
        int spawn = manager == null || !BotBody.Available ? 0 : count >= BotManager.Max ? 1 : 2;
        if (force || spawn != _spawnShown)
        {
            _spawnShown = spawn;
            _spawn.Interactable = spawn == 2;
            _spawn.SetLabel(spawn == 0 ? "NOT READY" : spawn == 1 ? "FULL" : "SPAWN");
        }

        for (int i = 0; i < _rows.Length; i++)
            _rows[i].Bind(i < count ? bots![i] : null, current, force);

        TabletLayout.SetActive(_controls, current != null);
        if (current == null)
        {
            _shown = null;
            return;
        }
        if (!force && ReferenceEquals(current, _shown) && current.Info.Version == _version)
            return;
        _shown = current;
        _version = current.Info.Version;
        TabletLayout.SetDotColor(_swatch, TabletLayout.Opaque(current.Info.PlayerColor));
        _name.SetText(current.Info.DisplayName);
        for (int i = 0; i < _moves.Length; i++)
            _moves[i].Toggled = i == (int)current.Move;
        for (int i = 0; i < _verdicts.Length; i++)
            _verdicts[i].Toggled = i == (int)current.Verdict;
    }

    // ------------------------------------------------------------------ presses

    private void OnSpawn()
    {
        BotManager.Instance?.Spawn();
        _owner.RefreshNow(force: false);
    }

    private void OnRemoveAll()
    {
        BotManager.Instance?.RemoveAll();
        _owner.RefreshNow(force: false);
    }

    private void OnPick(int row)
    {
        BotManager? manager = BotManager.Instance;
        if (manager != null && row < manager.Bots.Count)
            manager.Current = manager.Bots[row];
        _owner.RefreshNow(force: false);
    }

    private void OnMove(BotMove move)
    {
        BotManager.Instance?.Current?.SetMove(move);
        _owner.RefreshNow(force: false);
    }

    private void OnVerdict(BotVerdict verdict)
    {
        Bot? bot = BotManager.Instance?.Current;
        if (bot == null || bot.Verdict == verdict)
            return;
        bot.SetVerdict(verdict);
        Hud.Instance?.AlertAbout(bot.Info);     // the same alert a real player newly flagged gets
        _owner.RefreshNow(force: false);
    }

    private void OnColor()
    {
        BotManager.Instance?.Current?.NextColor();
        _owner.RefreshNow(force: false);
    }

    private void OnBring()
    {
        BotManager? manager = BotManager.Instance;
        if (manager?.Current != null)
            manager.Bring(manager.Current);
    }

    private void OnRemove()
    {
        BotManager? manager = BotManager.Instance;
        if (manager?.Current != null)
            manager.Remove(manager.Current);
        _owner.RefreshNow(force: false);
    }

    private void OnInspect()
    {
        Bot? bot = BotManager.Instance?.Current;
        PlayerTracker? tracker = PlayerTracker.Instance;
        if (bot == null || tracker == null)
            return;
        tracker.Selected = bot.Info;
        InspectPage.LeaveMeTab();
        _owner.ShowPage(TabletController.Page.Inspect);
    }

    // ------------------------------------------------------------------ one bot in the list

    private sealed class Row
    {
        private readonly GlassButton _button;
        private readonly GameObject _go;
        private readonly Renderer? _swatch;
        private readonly Renderer? _badge;
        private readonly TextMeshPro _name;
        private Bot? _bound;
        private int _version = int.MinValue;

        public Row(BotsView view, Transform parent, int index, float cx, float cy, float w, float h)
        {
            _button = TabletLayout.Button(parent, "Bot" + index, "", cx, cy, w, h, () => view.OnPick(index));
            _go = _button.gameObject;
            Transform t = _button.Content;
            const float swatchD = 0.008f;
            const float badgeD = 0.006f;
            const float inset = 0.005f;
            const float chipW = 0.012f;
            float l = -w * 0.5f, r = w * 0.5f;

            // The rim keeps a white gorilla's dot visible on Wood's white button; the chip does the same for the badge.
            float swatchX = l + inset + swatchD * 0.5f;
            UIKit.Dot(t, "SwatchRim", new Vector3(swatchX, 0f, TabletLayout.ZContent + 0.0006f), swatchD + 0.0016f, new Color(0.13f, 0.10f, 0.08f, 1f));
            _swatch = TabletLayout.DotRenderer(UIKit.Dot(t, "Swatch", new Vector3(swatchX, 0f, TabletLayout.ZContent), swatchD, Color.white));
            float chipX = r - 0.003f - chipW * 0.5f;
            UIKit.Panel(t, "Chip", new Vector3(chipX, 0f, TabletLayout.ZContent * 0.5f), new Vector2(chipW, h - 0.004f), GlassTone.Chip, 0.004f);
            _badge = TabletLayout.DotRenderer(UIKit.Dot(t, "Badge", new Vector3(chipX, 0f, TabletLayout.ZContent), badgeD, GlassTheme.Good));
            float nameL = swatchX + swatchD * 0.5f + 0.004f;
            _name = TabletLayout.Text(t, "Name", nameL, 0f, chipX - chipW * 0.5f - 0.002f - nameL, h, 0.55f, TextAlignmentOptions.Left, GlassTheme.Text);
            _button.AddInk(_name);
            _go.SetActive(false);
        }

        public void Bind(Bot? bot, Bot? current, bool force)
        {
            TabletLayout.SetActive(_go, bot != null);
            if (bot == null)
            {
                _bound = null;
                return;
            }
            _button.Toggled = ReferenceEquals(bot, current);
            if (!force && ReferenceEquals(bot, _bound) && bot.Info.Version == _version)
                return;
            _bound = bot;
            _version = bot.Info.Version;
            _name.SetText(bot.Info.DisplayName);
            TabletLayout.SetDotColor(_swatch, TabletLayout.Opaque(bot.Info.PlayerColor));
            TabletLayout.SetDotColor(_badge, TabletLayout.SeverityColor(bot.Info.Level));
        }
    }
}
