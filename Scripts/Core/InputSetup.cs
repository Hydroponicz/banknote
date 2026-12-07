using Godot;

namespace Banknote.Core;

/// <summary>
/// Registers every input action in code so keyboard/mouse and gamepad (PS5 DualSense, Xbox, etc.)
/// bindings live in one reviewable place. Godot maps all controllers to a standard SDL layout:
/// JoyButton.A = Cross, B = Circle, X = Square, Y = Triangle, Back = Create, Start = Options.
/// </summary>
public static class InputSetup
{
    static bool _done;

    public static void Register()
    {
        if (_done) return;
        _done = true;

        // On foot
        Add("move_forward", 0.2f, Key(Godot.Key.W), Axis(JoyAxis.LeftY, -1));
        Add("move_back", 0.2f, Key(Godot.Key.S), Axis(JoyAxis.LeftY, 1));
        Add("move_left", 0.2f, Key(Godot.Key.A), Axis(JoyAxis.LeftX, -1));
        Add("move_right", 0.2f, Key(Godot.Key.D), Axis(JoyAxis.LeftX, 1));
        Add("look_up", 0.15f, Axis(JoyAxis.RightY, -1));
        Add("look_down", 0.15f, Axis(JoyAxis.RightY, 1));
        Add("look_left", 0.15f, Axis(JoyAxis.RightX, -1));
        Add("look_right", 0.15f, Axis(JoyAxis.RightX, 1));
        Add("jump", 0.5f, Key(Godot.Key.Space), Btn(JoyButton.A));
        Add("sprint", 0.5f, Key(Godot.Key.Shift), Btn(JoyButton.LeftStick));
        Add("interact", 0.5f, Key(Godot.Key.E), Btn(JoyButton.X));
        Add("leave", 0.5f, Key(Godot.Key.Q), Btn(JoyButton.B));

        // At the helm
        Add("throttle_up", 0.1f, Key(Godot.Key.W), Axis(JoyAxis.TriggerRight, 1));
        Add("throttle_down", 0.1f, Key(Godot.Key.S), Axis(JoyAxis.TriggerLeft, 1));
        Add("rudder_left", 0.15f, Key(Godot.Key.A), Axis(JoyAxis.LeftX, -1));
        Add("rudder_right", 0.15f, Key(Godot.Key.D), Axis(JoyAxis.LeftX, 1));
        Add("autopilot", 0.5f, Key(Godot.Key.T), Btn(JoyButton.Y));
        Add("throttle_stop", 0.5f, Key(Godot.Key.X), Btn(JoyButton.RightShoulder));
        Add("camera_toggle", 0.5f, Key(Godot.Key.V), Btn(JoyButton.RightStick));
        Add("camera_zoom_in", 0.5f, Btn(JoyButton.DpadUp));
        Add("camera_zoom_out", 0.5f, Btn(JoyButton.DpadDown));

        // System
        Add("toggle_mouse", 0.5f, Key(Godot.Key.Escape));
        Add("pause", 0.5f, Btn(JoyButton.Start));

        // Debug trainer
        Add("debug_menu", 0.5f, Key(Godot.Key.F1), Btn(JoyButton.Back));
        Add("debug_up", 0.5f, Key(Godot.Key.Up), Btn(JoyButton.DpadUp));
        Add("debug_down", 0.5f, Key(Godot.Key.Down), Btn(JoyButton.DpadDown));
        Add("debug_left", 0.5f, Key(Godot.Key.Left), Btn(JoyButton.DpadLeft));
        Add("debug_right", 0.5f, Key(Godot.Key.Right), Btn(JoyButton.DpadRight));
        Add("debug_accept", 0.5f, Key(Godot.Key.Enter), Key(Godot.Key.KpEnter), Btn(JoyButton.A));
        Add("debug_back", 0.5f, Key(Godot.Key.Backspace), Key(Godot.Key.Escape), Btn(JoyButton.B));
        Add("debug_overlay", 0.5f, Key(Godot.Key.F2));
        Add("debug_noclip", 0.5f, Key(Godot.Key.F3));
    }

    static void Add(string action, float deadzone, params InputEvent[] events)
    {
        if (!InputMap.HasAction(action)) InputMap.AddAction(action, deadzone);
        foreach (var e in events) InputMap.ActionAddEvent(action, e);
    }

    static InputEventKey Key(Godot.Key k) => new() { PhysicalKeycode = k };
    static InputEventJoypadButton Btn(JoyButton b) => new() { ButtonIndex = b, Device = -1 };
    static InputEventJoypadMotion Axis(JoyAxis a, float v) => new() { Axis = a, AxisValue = v, Device = -1 };
}
