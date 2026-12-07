using System;
using System.Collections.Generic;
using Godot;
using Banknote.Core;

namespace Banknote.DebugTools;

/// <summary>
/// Controller-friendly "trainer" style debug menu (autoload).
///
/// Open:      F1 / Create (PS5) / View (Xbox)
/// Navigate:  Arrow keys / D-pad      Adjust: Left/Right (hold to accelerate)
/// Select:    Enter / Cross           Back:   Backspace / Esc / Circle
/// F2 toggles the watch overlay, F3 toggles noclip.
///
/// Systems add their own entries:
///   DebugMenu.Register(this, "Weather", p => p.Toggle("Dynamic", () => Dynamic, v => Dynamic = v));
///   DebugMenu.Watch(this, "Speed", () => $"{speed:0.0} kn");
/// Entries are removed automatically when the owning node leaves the scene tree.
/// </summary>
public partial class DebugMenu : CanvasLayer
{
    public static DebugMenu Instance { get; private set; }
    public static bool IsOpen => Instance != null && Instance._open;
    internal static GodotObject RegisteringOwner;

    const int VisibleRows = 15;
    const float Width = 500f;
    const float RepeatDelay = 0.32f;
    const float RepeatRate = 0.055f;

    public DebugPage Root { get; } = new("Main", null);

    readonly List<(DebugPage page, int index, int scroll)> _stack = new();
    readonly HashSet<GodotObject> _owners = new();
    readonly List<DebugItem> _visible = new();
    readonly Dictionary<string, (float held, float repeat)> _hold = new();
    readonly List<WatchEntry> _watches = new();

    DebugPage _page;
    int _index, _scroll;
    bool _open;
    bool _overlayOn = true;
    ulong _lastTicks;

    Control _menuRoot;
    Label _crumb, _counter, _desc, _hints;
    readonly List<(PanelContainer panel, Label left, Label right)> _rows = new();
    StyleBoxFlat _rowStyle, _rowSelStyle, _rowInfoStyle;
    Label _toast;
    float _toastTime;
    Label _overlay;
    PanelContainer _overlayPanel;

    record struct WatchEntry(GodotObject Owner, string Label, Func<string> Value);

    // ------------------------------------------------------------------ public API

    public static void Register(Node owner, string path, Action<DebugPage> build)
    {
        if (Instance == null || owner == null) return;
        var page = Instance.GetPage(path);
        RegisteringOwner = owner;
        try { build(page); }
        finally { RegisteringOwner = null; }
        Instance.TrackOwner(owner);
    }

    public static void Watch(Node owner, string label, Func<string> value)
    {
        if (Instance == null) return;
        Instance._watches.Add(new WatchEntry(owner, label, value));
        Instance.TrackOwner(owner);
    }

    public static void Notify(string message)
    {
        GD.Print($"[debug] {message}");
        if (Instance == null || Instance._toast == null) return;
        Instance._toast.Text = message;
        Instance._toastTime = 3f;
    }

    public static bool OverlayVisible
    {
        get => Instance != null && Instance._overlayOn;
        set { if (Instance != null) Instance._overlayOn = value; }
    }

    /// <summary>Open or close the trainer from code (tests, dev commands).</summary>
    public static void SetMenuOpen(bool open) => Instance?.SetOpen(open);

    public void Open(DebugPage page)
    {
        _stack.Add((_page, _index, _scroll));
        _page = page;
        _index = 0;
        _scroll = 0;
        SkipToSelectable(1);
    }

    // ------------------------------------------------------------------ lifecycle

    public override void _EnterTree()
    {
        Instance = this;
        Layer = 100;
        ProcessMode = ProcessModeEnum.Always;
        InputSetup.Register();
    }

    public override void _Ready()
    {
        _page = Root;
        BuildUi();
        RegisterBuiltIns();
        _menuRoot.Visible = false;
    }

    void TrackOwner(Node owner)
    {
        if (!_owners.Add(owner)) return;
        owner.TreeExiting += () => RemoveOwner(owner);
    }

    void RemoveOwner(GodotObject owner)
    {
        _owners.Remove(owner);
        Root.RemoveOwner(owner);
        _watches.RemoveAll(w => w.Owner == owner);
        if (!PageStillReachable(_page))
        {
            _stack.Clear();
            _page = Root;
            _index = 0;
            _scroll = 0;
        }
    }

    bool PageStillReachable(DebugPage page)
    {
        if (page == Root) return true;
        if (page?.Parent == null) return false;
        foreach (var it in page.Parent.Items)
            if (it is PageItem p && p.Target == page) return PageStillReachable(page.Parent);
        return false;
    }

    DebugPage GetPage(string path)
    {
        var page = Root;
        if (string.IsNullOrEmpty(path)) return page;
        var saved = RegisteringOwner;
        RegisteringOwner = null; // shared category pages persist
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            page = page.Page(part);
        RegisteringOwner = saved;
        return page;
    }

    // ------------------------------------------------------------------ input

    public override void _Process(double delta)
    {
        ulong now = Time.GetTicksMsec();
        float dt = _lastTicks == 0 ? 0f : Mathf.Min((now - _lastTicks) / 1000f, 0.1f); // unaffected by time scale/pause
        _lastTicks = now;

        UpdateToast(dt);
        UpdateOverlay();

        if (Input.IsActionJustPressed("debug_overlay")) _overlayOn = !_overlayOn;
        if (Input.IsActionJustPressed("debug_menu")) SetOpen(!_open);
        if (!_open) return;

        RefreshVisible();

        if (Input.IsActionJustPressed("debug_back")) { Back(); return; }

        int vert = Repeat("debug_down", dt) - Repeat("debug_up", dt);
        if (vert != 0) Move(vert);

        var item = Selected;
        if (item != null)
        {
            if (Input.IsActionJustPressed("debug_accept")) item.Accept(this);
            int r = Repeat("debug_right", dt), l = Repeat("debug_left", dt);
            if (r - l != 0)
            {
                float held = Mathf.Max(_hold.GetValueOrDefault("debug_right").held, _hold.GetValueOrDefault("debug_left").held);
                float accel = held > 3f ? 25f : held > 1.2f ? 5f : 1f;
                item.Adjust(r - l, accel);
            }
        }

        RefreshVisible();
        Redraw();
    }

    int Repeat(string action, float dt)
    {
        if (Input.IsActionJustPressed(action))
        {
            _hold[action] = (0f, 0f);
            return 1;
        }
        if (!Input.IsActionPressed(action))
        {
            _hold.Remove(action);
            return 0;
        }
        var (held, rep) = _hold.GetValueOrDefault(action);
        held += dt;
        int fire = 0;
        if (held > RepeatDelay)
        {
            rep += dt;
            if (rep >= RepeatRate) { rep = 0f; fire = 1; }
        }
        _hold[action] = (held, rep);
        return fire;
    }

    void SetOpen(bool open)
    {
        _open = open;
        _menuRoot.Visible = open;
        _hold.Clear();
        if (open)
        {
            RefreshVisible();
            SkipToSelectable(1);
            Redraw();
        }
    }

    void Back()
    {
        if (_stack.Count == 0) { SetOpen(false); return; }
        var (page, index, scroll) = _stack[^1];
        _stack.RemoveAt(_stack.Count - 1);
        _page = page;
        _index = index;
        _scroll = scroll;
        RefreshVisible();
        Redraw();
    }

    DebugItem Selected => _index >= 0 && _index < _visible.Count ? _visible[_index] : null;

    void Move(int dir)
    {
        if (_visible.Count == 0) return;
        int start = _index;
        for (int n = 0; n < _visible.Count; n++)
        {
            _index = ((_index + dir) % _visible.Count + _visible.Count) % _visible.Count;
            if (_visible[_index].Selectable) break;
        }
        if (!_visible[_index].Selectable) _index = start;
        KeepInView();
    }

    void SkipToSelectable(int dir)
    {
        RefreshVisible();
        if (_visible.Count == 0) return;
        _index = Mathf.Clamp(_index, 0, _visible.Count - 1);
        if (!_visible[_index].Selectable) Move(dir);
        KeepInView();
    }

    void KeepInView()
    {
        if (_index < _scroll) _scroll = _index;
        if (_index >= _scroll + VisibleRows) _scroll = _index - VisibleRows + 1;
        _scroll = Mathf.Clamp(_scroll, 0, Mathf.Max(0, _visible.Count - VisibleRows));
    }

    void RefreshVisible()
    {
        _visible.Clear();
        foreach (var it in _page.Items)
            if (it.IsVisible) _visible.Add(it);
        if (_index >= _visible.Count) _index = Mathf.Max(0, _visible.Count - 1);
    }

    // ------------------------------------------------------------------ UI

    static StyleBoxFlat Flat(Color c, float margin = 0f)
    {
        var s = new StyleBoxFlat { BgColor = c };
        s.SetContentMarginAll(margin);
        return s;
    }

    static Label MakeLabel(int size, Color color)
    {
        var l = new Label();
        l.AddThemeFontSizeOverride("font_size", size);
        l.AddThemeColorOverride("font_color", color);
        l.VerticalAlignment = VerticalAlignment.Center;
        return l;
    }

    void BuildUi()
    {
        _menuRoot = new Control { Position = new Vector2(40, 40), MouseFilter = Control.MouseFilterEnum.Ignore };
        AddChild(_menuRoot);

        var vbox = new VBoxContainer { CustomMinimumSize = new Vector2(Width, 0) };
        vbox.AddThemeConstantOverride("separation", 0);
        _menuRoot.AddChild(vbox);

        var header = new PanelContainer { CustomMinimumSize = new Vector2(Width, 78) };
        var headerStyle = Flat(new Color(0.06f, 0.36f, 0.72f));
        headerStyle.BorderWidthBottom = 4;
        headerStyle.BorderColor = new Color(0.98f, 0.78f, 0.2f);
        header.AddThemeStyleboxOverride("panel", headerStyle);
        var title = MakeLabel(36, Colors.White);
        title.Text = "BANKNOTE TRAINER";
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.8f));
        title.AddThemeConstantOverride("outline_size", 6);
        header.AddChild(title);
        vbox.AddChild(header);

        var sub = new PanelContainer();
        sub.AddThemeStyleboxOverride("panel", Flat(new Color(0, 0, 0, 0.95f), 8));
        var subRow = new HBoxContainer();
        _crumb = MakeLabel(16, new Color(0.98f, 0.78f, 0.2f));
        _crumb.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _crumb.ClipText = true;
        _counter = MakeLabel(16, Colors.White);
        subRow.AddChild(_crumb);
        subRow.AddChild(_counter);
        sub.AddChild(subRow);
        vbox.AddChild(sub);

        _rowStyle = Flat(new Color(0.02f, 0.03f, 0.05f, 0.82f), 0);
        _rowStyle.ContentMarginLeft = 12;
        _rowStyle.ContentMarginRight = 12;
        _rowSelStyle = Flat(new Color(0.95f, 0.95f, 0.95f, 0.97f), 0);
        _rowSelStyle.ContentMarginLeft = 12;
        _rowSelStyle.ContentMarginRight = 12;
        _rowInfoStyle = Flat(new Color(0.02f, 0.06f, 0.1f, 0.82f), 0);
        _rowInfoStyle.ContentMarginLeft = 12;
        _rowInfoStyle.ContentMarginRight = 12;

        for (int i = 0; i < VisibleRows; i++)
        {
            var panel = new PanelContainer { CustomMinimumSize = new Vector2(Width, 34) };
            var row = new HBoxContainer();
            var left = MakeLabel(19, Colors.White);
            left.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            left.ClipText = true;
            var right = MakeLabel(19, Colors.White);
            right.HorizontalAlignment = HorizontalAlignment.Right;
            row.AddChild(left);
            row.AddChild(right);
            panel.AddChild(row);
            vbox.AddChild(panel);
            _rows.Add((panel, left, right));
        }

        var foot = new PanelContainer { CustomMinimumSize = new Vector2(Width, 0) };
        foot.AddThemeStyleboxOverride("panel", Flat(new Color(0, 0, 0, 0.95f), 10));
        var footBox = new VBoxContainer();
        _desc = MakeLabel(15, new Color(0.85f, 0.85f, 0.85f));
        _desc.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _desc.CustomMinimumSize = new Vector2(Width - 20, 0);
        _hints = MakeLabel(13, new Color(0.55f, 0.6f, 0.65f));
        footBox.AddChild(_desc);
        footBox.AddChild(_hints);
        foot.AddChild(footBox);
        vbox.AddChild(foot);

        _toast = MakeLabel(22, Colors.White);
        _toast.AddThemeColorOverride("font_outline_color", Colors.Black);
        _toast.AddThemeConstantOverride("outline_size", 6);
        _toast.HorizontalAlignment = HorizontalAlignment.Center;
        _toast.SetAnchorsPreset(Control.LayoutPreset.CenterBottom);
        _toast.Position = new Vector2(-400, -160);
        _toast.Size = new Vector2(800, 40);
        _toast.GrowHorizontal = Control.GrowDirection.Both;
        AddChild(_toast);

        _overlayPanel = new PanelContainer();
        _overlayPanel.AddThemeStyleboxOverride("panel", Flat(new Color(0, 0, 0, 0.55f), 8));
        _overlayPanel.SetAnchorsPreset(Control.LayoutPreset.TopRight);
        _overlayPanel.GrowHorizontal = Control.GrowDirection.Begin;
        _overlayPanel.Position = new Vector2(-12, 12);
        _overlayPanel.MouseFilter = Control.MouseFilterEnum.Ignore;
        _overlay = MakeLabel(14, new Color(0.8f, 1f, 0.8f));
        _overlay.VerticalAlignment = VerticalAlignment.Top;
        _overlayPanel.AddChild(_overlay);
        AddChild(_overlayPanel);
    }

    void Redraw()
    {
        _crumb.Text = _page.Path;
        int selectableCount = 0, selectedNumber = 0;
        for (int i = 0; i < _visible.Count; i++)
        {
            if (!_visible[i].Selectable) continue;
            selectableCount++;
            if (i == _index) selectedNumber = selectableCount;
        }
        _counter.Text = $"{selectedNumber} / {selectableCount}";

        for (int r = 0; r < VisibleRows; r++)
        {
            var (panel, left, right) = _rows[r];
            int idx = _scroll + r;
            if (idx >= _visible.Count)
            {
                panel.Visible = false;
                continue;
            }
            panel.Visible = true;
            var item = _visible[idx];
            bool sel = idx == _index;
            panel.AddThemeStyleboxOverride("panel", sel ? _rowSelStyle : item.Selectable ? _rowStyle : _rowInfoStyle);
            left.Text = item.Selectable ? item.Label : $"   {item.Label}";
            left.AddThemeColorOverride("font_color", sel ? Colors.Black : item.Selectable ? Colors.White : new Color(0.65f, 0.7f, 0.75f));
            right.Text = item.Value;
            var vc = item.ValueColor;
            if (sel) vc = item is ToggleItem ? vc.Darkened(0.45f) : new Color(0.1f, 0.1f, 0.12f);
            right.AddThemeColorOverride("font_color", vc);
        }

        _desc.Text = Selected?.Description ?? " ";
        _hints.Text = Game.UsingController
            ? (Game.IsPlayStationPad
                ? "D-Pad navigate/adjust   Cross select   Circle back   Create close"
                : "D-Pad navigate/adjust   A select   B back   View close")
            : "Arrows navigate/adjust   Enter select   Backspace back   F1 close   F2 overlay";
    }

    void UpdateToast(float dt)
    {
        if (_toastTime <= 0f) { _toast.Visible = false; return; }
        _toastTime -= dt;
        _toast.Visible = true;
        _toast.Modulate = new Color(1, 1, 1, Mathf.Clamp(_toastTime, 0f, 1f));
    }

    void UpdateOverlay()
    {
        _overlayPanel.Visible = _overlayOn;
        if (!_overlayOn) return;
        var sb = new System.Text.StringBuilder();
        sb.Append($"FPS {Engine.GetFramesPerSecond():0}   {1000.0 / Math.Max(1, Engine.GetFramesPerSecond()):0.0} ms");
        sb.Append($"\nDraw calls {RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalDrawCallsInFrame)}");
        if (Math.Abs(Engine.TimeScale - 1.0) > 0.001) sb.Append($"\nTime scale x{Engine.TimeScale:0.00}");
        if (GetTree().Paused) sb.Append("\n[ PAUSED ]");
        foreach (var w in _watches)
        {
            string v;
            try { v = w.Value(); }
            catch (Exception e) { v = $"<{e.GetType().Name}>"; }
            sb.Append($"\n{w.Label}: {v}");
        }
        _overlay.Text = sb.ToString();
    }

    // ------------------------------------------------------------------ built-in pages

    void RegisterBuiltIns()
    {
        Register(this, "Game", p =>
        {
            p.Float("Time scale", () => (float)Engine.TimeScale, v => Engine.TimeScale = v, 0f, 8f, 0.05f, "0.00", "x",
                "Slow motion / fast forward the whole simulation.");
            p.Toggle("Pause world", () => GetTree().Paused, v => GetTree().Paused = v,
                "Freezes gameplay. The trainer keeps working.");
            p.Toggle("Watch overlay (F2)", () => _overlayOn, v => _overlayOn = v,
                "Top-right overlay with FPS and live values registered by systems.");
            p.Action("Reload scene", () => { GetTree().Paused = false; GetTree().ReloadCurrentScene(); },
                "Restart the current scene from scratch.");
            p.Action("Quit to desktop", () => GetTree().Quit());
        });

        Register(this, "Game/Display", p =>
        {
            p.Toggle("Fullscreen",
                () => DisplayServer.WindowGetMode() is DisplayServer.WindowMode.Fullscreen or DisplayServer.WindowMode.ExclusiveFullscreen,
                v => DisplayServer.WindowSetMode(v ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed));
            p.Toggle("VSync", () => DisplayServer.WindowGetVsyncMode() != DisplayServer.VSyncMode.Disabled,
                v => DisplayServer.WindowSetVsyncMode(v ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled));
            p.Int("Max FPS (0 = unlimited)", () => Engine.MaxFps, v => Engine.MaxFps = v, 0, 360, 10);
            p.Choice("Debug draw", new[] { "Normal", "Unshaded", "Lighting", "Overdraw", "Wireframe" },
                () => GetViewport().DebugDraw switch
                {
                    Viewport.DebugDrawEnum.Unshaded => 1,
                    Viewport.DebugDrawEnum.Lighting => 2,
                    Viewport.DebugDrawEnum.Overdraw => 3,
                    Viewport.DebugDrawEnum.Wireframe => 4,
                    _ => 0,
                },
                i =>
                {
                    if (i == 4) RenderingServer.SetDebugGenerateWireframes(true);
                    GetViewport().DebugDraw = i switch
                    {
                        1 => Viewport.DebugDrawEnum.Unshaded,
                        2 => Viewport.DebugDrawEnum.Lighting,
                        3 => Viewport.DebugDrawEnum.Overdraw,
                        4 => Viewport.DebugDrawEnum.Wireframe,
                        _ => Viewport.DebugDrawEnum.Disabled,
                    };
                });
        });

        Register(this, "Game/Input", p =>
        {
            p.Info("Active device", () => Game.UsingController ? "Controller" : "Keyboard/Mouse");
            p.Info("Controller", () => string.IsNullOrEmpty(Game.ControllerName) ? "none" : Game.ControllerName);
            p.Info("PlayStation layout", () => Game.IsPlayStationPad ? "yes" : "no");
            p.Info("Connected pads", () => Input.GetConnectedJoypads().Count.ToString());
        });
    }
}
