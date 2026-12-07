using Godot;
using Banknote.Core;
using Banknote.DebugTools;
using Banknote.Players;
using Banknote.Ships;
using Banknote.Weather;

namespace Banknote.UI;

/// <summary>Minimal in-game HUD: crosshair, interaction prompt, helm telemetry, conditions, underwater tint.</summary>
public partial class Hud : CanvasLayer
{
    public bool ShowHud = true;
    public bool ShowConditions = true;

    Control _root;
    ColorRect _underwater;
    Label _crosshair, _prompt, _helm, _helmHints, _conditions;
    PanelContainer _helmPanel;

    public override void _Ready()
    {
        Layer = 10;
        _underwater = new ColorRect { Color = new Color(0.02f, 0.18f, 0.22f, 0.55f), MouseFilter = Control.MouseFilterEnum.Ignore };
        _underwater.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_underwater);

        _root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        _crosshair = MakeLabel(22, "•", HorizontalAlignment.Center);
        Center(_crosshair, new Vector2(0, 0), new Vector2(40, 40));

        _prompt = MakeLabel(24, "", HorizontalAlignment.Center);
        Center(_prompt, new Vector2(0, 70), new Vector2(700, 40));

        _helmPanel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        var style = new StyleBoxFlat { BgColor = new Color(0.02f, 0.04f, 0.06f, 0.7f) };
        style.SetContentMarginAll(14);
        style.SetCornerRadiusAll(6);
        style.BorderWidthLeft = 4;
        style.BorderColor = new Color(0.98f, 0.78f, 0.2f);
        _helmPanel.AddThemeStyleboxOverride("panel", style);
        _helmPanel.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
        _helmPanel.GrowVertical = Control.GrowDirection.Begin;
        _helmPanel.Position = new Vector2(30, -30);
        var box = new VBoxContainer();
        _helm = MakeLabel(22, "", HorizontalAlignment.Left);
        _helmHints = MakeLabel(15, "", HorizontalAlignment.Left);
        _helmHints.AddThemeColorOverride("font_color", new Color(0.75f, 0.8f, 0.85f));
        box.AddChild(_helm);
        box.AddChild(_helmHints);
        _helmPanel.AddChild(box);
        _root.AddChild(_helmPanel);

        _conditions = MakeLabel(16, "", HorizontalAlignment.Right);
        _conditions.SetAnchorsPreset(Control.LayoutPreset.BottomRight);
        _conditions.GrowHorizontal = Control.GrowDirection.Begin;
        _conditions.GrowVertical = Control.GrowDirection.Begin;
        _conditions.Position = new Vector2(-24, -24);
        _root.AddChild(_conditions);

        DebugMenu.Register(this, "HUD", p =>
        {
            p.Toggle("Show HUD", () => ShowHud, v => ShowHud = v, "Hide everything for screenshots/trailers.");
            p.Toggle("Conditions readout", () => ShowConditions, v => ShowConditions = v);
        });
    }

    Label MakeLabel(int size, string text, HorizontalAlignment align)
    {
        var l = new Label { Text = text, HorizontalAlignment = align, MouseFilter = Control.MouseFilterEnum.Ignore };
        l.AddThemeFontSizeOverride("font_size", size);
        l.AddThemeColorOverride("font_color", Colors.White);
        l.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.85f));
        l.AddThemeConstantOverride("outline_size", 5);
        return l;
    }

    void Center(Control c, Vector2 offset, Vector2 size)
    {
        c.SetAnchorsPreset(Control.LayoutPreset.Center);
        c.Size = size;
        c.Position = offset - size * 0.5f;
        c.GrowHorizontal = Control.GrowDirection.Both;
        c.GrowVertical = Control.GrowDirection.Both;
        _root.AddChild(c);
    }

    public override void _Process(double delta)
    {
        var player = PlayerController.Local;
        _underwater.Visible = player != null && player.CameraUnderwater;
        _root.Visible = ShowHud && !DebugMenu.IsOpen;
        if (!_root.Visible || player == null) return;

        // Interaction prompt
        var focus = player.FocusedInteractable;
        if (player.AtHelm) _prompt.Text = "";
        else _prompt.Text = focus != null ? Game.Prompt("interact", focus.GetPrompt(player)) : "";
        _crosshair.Visible = !player.AtHelm;
        _crosshair.Modulate = focus != null ? new Color(1f, 0.85f, 0.3f) : new Color(1, 1, 1, 0.7f);

        // Helm telemetry
        var ship = player.CurrentHelm?.Ship;
        _helmPanel.Visible = ship != null;
        if (ship != null)
        {
            string ap = ship.Autopilot ? $"AUTOPILOT {ship.AutopilotHeading:000}°" : "MANUAL";
            _helm.Text =
                $"{ship.ShipName}\n" +
                $"THROTTLE  {Bar(ship.ThrottleTarget)}  {ship.Throttle * 100f:+0;-0;0}%\n" +
                $"RUDDER    {RudderBar(ship.Rudder)}\n" +
                $"SPEED  {ship.SpeedKnots:0.0} kn     HEADING  {ship.HeadingDegrees:000}°\n" +
                $"{ap}{(ship.Moored ? "   ·  MOORED (throttle to cast off)" : "")}";
            _helmHints.Text =
                $"{Game.Glyph("throttle_up")}/{Game.Glyph("throttle_down")} throttle   {Game.Glyph("rudder")} rudder   " +
                $"{Game.Glyph("autopilot")} autopilot   {Game.Glyph("throttle_stop")} all stop\n" +
                $"{Game.Glyph("camera_toggle")} {(player.HelmCameraActive ? "first person" : "ship camera")}" +
                $"{(player.HelmCameraActive ? $"   {Game.Glyph("zoom")} zoom" : "")}   {Game.Glyph("leave")} leave helm";
        }

        // Conditions readout
        var w = WeatherSystem.Instance;
        _conditions.Visible = ShowConditions && w != null;
        if (w != null && ShowConditions)
        {
            var s = w.Current;
            int hh = (int)w.TimeOfDay, mm = (int)(w.TimeOfDay % 1f * 60f);
            _conditions.Text =
                $"{hh:00}:{mm:00}\n" +
                $"Wind {s.WindSpeed:0} m/s {WeatherState.CompassName(s.WindDirection)} · Bft {WeatherState.Beaufort(s.WindSpeed)}\n" +
                $"{s.Temperature:0}°C · {WeatherPresets.Names[w.PresetIndex]}";
        }
    }

    static string Bar(float v)
    {
        const int n = 10;
        int filled = Mathf.RoundToInt(Mathf.Abs(v) * n);
        string fill = new string('|', filled).PadRight(n, '.');
        return v < 0f ? $"R[{fill}]" : $" [{fill}]";
    }

    static string RudderBar(float r)
    {
        const int half = 6;
        int pos = Mathf.RoundToInt(r * half) + half;
        var chars = new char[half * 2 + 1];
        for (int i = 0; i < chars.Length; i++) chars[i] = i == half ? '|' : '-';
        chars[pos] = 'O';
        return $"P [{new string(chars)}] S";
    }
}
