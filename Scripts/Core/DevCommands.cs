using System.Globalization;
using Godot;
using Banknote.Players;
using Banknote.Ships;
using Banknote.Weather;

namespace Banknote.Core;

/// <summary>
/// Command-line hooks for automated testing and screenshots. Pass after a "--" separator, e.g.
///   Godot --path . -- --weather=6 --time=13 --view=helm --throttle=0.8 --capture=shot.png --capture-delay=8
/// Recognised: --weather=&lt;preset index&gt;  --time=&lt;hours&gt;  --view=helm|helm3|deck|overboard|bow  --chase  --menu[=Page/Sub]  --freeze-waves  --snap-shift=N  --no-precip  --hide-ui
///             --cam=x,y,z,yawDeg,pitchDeg  --throttle=&lt;-1..1&gt;  --capture=&lt;png path&gt;  --capture-delay=&lt;s&gt;  --quit-after=&lt;s&gt;
/// </summary>
public partial class DevCommands : Node
{
    string _capturePath;
    float _captureDelay = 6f;
    float _quitAfter = -1f;
    float _t;
    bool _applied;

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            var kv = arg.TrimStart('-').Split('=', 2);
            string key = kv[0], val = kv.Length > 1 ? kv[1] : "";
            switch (key)
            {
                case "capture": _capturePath = val; break;
                case "capture-delay": _captureDelay = F(val); break;
                case "quit-after": _quitAfter = F(val); break;
            }
        }
    }

    static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    void ApplyScenario()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            var kv = arg.TrimStart('-').Split('=', 2);
            string key = kv[0], val = kv.Length > 1 ? kv[1] : "";
            var weather = WeatherSystem.Instance;
            var player = PlayerController.Local;
            var ship = Ship.All.Count > 0 ? Ship.All[0] : null;
            switch (key)
            {
                case "weather" when weather != null:
                    weather.Dynamic = false;
                    weather.ApplyPreset(int.Parse(val), instant: true);
                    break;
                case "no-precip" when weather != null:
                    weather.Target.Precipitation = 0f;
                    weather.Current.Precipitation = 0f;
                    weather.Target.Storm = 0f; // no random lightning flashes either
                    weather.Current.Storm = 0f;
                    break;
                case "time" when weather != null:
                    weather.TimeOfDay = F(val);
                    weather.FreezeTime = true;
                    break;
                case "throttle" when ship != null:
                    ship.Moored = false;
                    ship.ThrottleTarget = F(val);
                    ship.SetAutopilot(true);
                    break;
                case "view" when player != null && ship != null:
                    switch (val)
                    {
                        case "helm":
                        case "helm1":
                        case "helm3":
                            player.TeleportTo(ship.ToGlobal(ship.Parts.HelmStand.Origin));
                            PlayerController.ThirdPersonHelm = val == "helm3";
                            player.EnterHelm(ship.Parts.Helm);
                            break;
                        case "deck":
                            player.TeleportTo(ship.ToGlobal(new Vector3(0f, ShipBuilder.DeckY + 0.1f, 11f)));
                            player.Rotation = new Vector3(0f, ship.Rotation.Y, 0f);
                            break;
                        case "bow":
                            player.TeleportTo(ship.ToGlobal(new Vector3(0f, ShipBuilder.DeckY + 0.1f, -10.5f)));
                            player.Rotation = new Vector3(0f, ship.Rotation.Y + Mathf.Pi, 0f);
                            break;
                        case "overboard":
                            player.TeleportTo(ship.OverboardPoint());
                            var toShip = ship.GlobalPosition - player.GlobalPosition;
                            player.Rotation = new Vector3(0f, Mathf.Atan2(-toShip.X, -toShip.Z), 0f);
                            break;
                    }
                    break;
                case "menu":
                    Banknote.DebugTools.DebugMenu.SetMenuOpen(true);
                    if (val.Length > 0)
                    {
                        var page = Banknote.DebugTools.DebugMenu.Instance.Root;
                        foreach (var part in val.Split('/'))
                            foreach (var it in page.Items)
                                if (it is Banknote.DebugTools.PageItem pi && pi.Label == part) { Banknote.DebugTools.DebugMenu.Instance.Open(pi.Target); page = pi.Target; break; }
                    }
                    break;
                case "freeze-waves" when Banknote.Water.Ocean.Instance != null:
                    Banknote.Water.Ocean.Instance.FreezeWaves = true;
                    break;
                case "hide-ui":
                    DebugTools.DebugMenu.OverlayVisible = false;
                    foreach (var n in GetTree().CurrentScene.GetChildren())
                        if (n is CanvasLayer cl) cl.Visible = false;
                    break;
                case "chase" when ship != null:
                    Banknote.Players.ChaseCamera.Toggle(ship, true);
                    break;
                case "cam":
                {
                    var p = val.Split(',');
                    var cam = new Camera3D { Far = 8000f, Fov = 70f };
                    GetTree().CurrentScene.AddChild(cam);
                    cam.GlobalPosition = new Vector3(F(p[0]), F(p[1]), F(p[2]));
                    cam.RotationDegrees = new Vector3(p.Length > 4 ? F(p[4]) : 0f, p.Length > 3 ? F(p[3]) : 0f, 0f);
                    cam.Current = true;
                    break;
                }
            }
        }
    }

    public override void _Process(double delta)
    {
        _t += (float)delta;
        if (!_applied && _t > 0.3f)
        {
            _applied = true;
            ApplyScenario();
        }

        if (_capturePath != null && _t >= _captureDelay)
        {
            var img = GetViewport().GetTexture().GetImage();
            img.SavePng(_capturePath);
            GD.Print($"[dev] captured {_capturePath}");
            _capturePath = null;
            if (_quitAfter < 0f) GetTree().Quit();
        }
        if (_quitAfter >= 0f && _t >= _quitAfter) GetTree().Quit();
    }
}
