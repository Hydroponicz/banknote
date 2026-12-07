using System;
using Godot;
using Banknote.DebugTools;

namespace Banknote.Core;

/// <summary>
/// Global autoload: input registration, mouse capture, input-device tracking (keyboard vs. controller)
/// and button glyph lookup for on-screen prompts.
/// </summary>
public partial class Game : Node
{
    public static Game Instance { get; private set; }
    public static bool UsingController { get; private set; }
    public static string ControllerName { get; private set; } = "";
    public static bool IsPlayStationPad { get; private set; }

    public override void _EnterTree()
    {
        Instance = this;
        ProcessMode = ProcessModeEnum.Always;
        InputSetup.Register();
    }

    public override void _Ready()
    {
        Input.MouseMode = Input.MouseModeEnum.Captured;
        AddChild(new DevCommands { Name = "DevCommands" });
        Input.JoyConnectionChanged += OnJoyConnectionChanged;
        foreach (var id in Input.GetConnectedJoypads()) OnJoyConnectionChanged(id, true);
    }

    void OnJoyConnectionChanged(long device, bool connected)
    {
        if (!connected) return;
        SetController(Input.GetJoyName((int)device));
        DebugMenu.Notify($"Controller connected: {ControllerName}");
    }

    void SetController(string name)
    {
        ControllerName = name ?? "";
        var n = ControllerName.ToLowerInvariant();
        IsPlayStationPad = n.Contains("ps5") || n.Contains("ps4") || n.Contains("dualsense") || n.Contains("dualshock")
                           || n.Contains("playstation") || n.Contains("sony");
    }

    public override void _Input(InputEvent e)
    {
        switch (e)
        {
            case InputEventJoypadButton jb:
                if (!UsingController || ControllerName.Length == 0) SetController(Input.GetJoyName(jb.Device));
                UsingController = true;
                break;
            case InputEventJoypadMotion jm when Mathf.Abs(jm.AxisValue) > 0.4f:
                if (!UsingController || ControllerName.Length == 0) SetController(Input.GetJoyName(jm.Device));
                UsingController = true;
                break;
            case InputEventKey:
            case InputEventMouseButton:
                UsingController = false;
                break;
            case InputEventMouseMotion mm when mm.Relative.LengthSquared() > 9f:
                UsingController = false;
                break;
        }

        if (DebugMenu.IsOpen) return;

        if (e.IsActionPressed("toggle_mouse"))
        {
            Input.MouseMode = Input.MouseMode == Input.MouseModeEnum.Captured
                ? Input.MouseModeEnum.Visible
                : Input.MouseModeEnum.Captured;
            GetViewport().SetInputAsHandled();
        }
        else if (e is InputEventMouseButton { Pressed: true } && Input.MouseMode != Input.MouseModeEnum.Captured)
        {
            Input.MouseMode = Input.MouseModeEnum.Captured;
        }
    }

    /// <summary>Human readable button name for an action, matching the active device.</summary>
    public static string Glyph(string action)
    {
        if (!UsingController)
        {
            return action switch
            {
                "interact" => "E", "jump" => "Space", "sprint" => "Shift", "leave" => "Q",
                "throttle_up" => "W", "throttle_down" => "S", "rudder" => "A/D", "autopilot" => "T",
                "throttle_stop" => "X", "debug_menu" => "F1", "move" => "WASD", "camera_toggle" => "V", "zoom" => "Wheel",
                _ => action,
            };
        }
        if (IsPlayStationPad)
        {
            return action switch
            {
                "interact" => "Square", "jump" => "Cross", "sprint" => "L3", "leave" => "Circle",
                "throttle_up" => "R2", "throttle_down" => "L2", "rudder" => "L-Stick", "autopilot" => "Triangle",
                "throttle_stop" => "R1", "debug_menu" => "Create", "move" => "L-Stick", "camera_toggle" => "R3", "zoom" => "D-Pad",
                _ => action,
            };
        }
        return action switch
        {
            "interact" => "X", "jump" => "A", "sprint" => "LS", "leave" => "B",
            "throttle_up" => "RT", "throttle_down" => "LT", "rudder" => "L-Stick", "autopilot" => "Y",
            "throttle_stop" => "RB", "debug_menu" => "View", "move" => "L-Stick", "camera_toggle" => "RS", "zoom" => "D-Pad",
            _ => action,
        };
    }

    public static string Prompt(string action, string text) => $"[{Glyph(action)}]  {text}";
}
