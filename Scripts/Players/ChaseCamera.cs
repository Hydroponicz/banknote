using Godot;
using Banknote.DebugTools;

namespace Banknote.Players;

/// <summary>Debug/spectator camera that orbits and follows a target (e.g. a ship in a storm).</summary>
public partial class ChaseCamera : Camera3D
{
    static ChaseCamera _instance;

    public Node3D Target;
    public float Distance = 38f;
    float _yaw = Mathf.Pi * 0.8f;
    float _pitch = -0.28f;

    public static bool IsActiveFor(Node3D target) => _instance != null && IsInstanceValid(_instance) && _instance.Target == target;

    public static void Toggle(Node3D target, bool on)
    {
        if (on)
        {
            if (_instance == null || !IsInstanceValid(_instance))
            {
                _instance = new ChaseCamera { Name = "ChaseCamera", Far = 8000f, Fov = 65f };
                target.GetTree().CurrentScene.AddChild(_instance);
            }
            _instance.Target = target;
            _instance.Current = true;
        }
        else if (_instance != null && IsInstanceValid(_instance))
        {
            _instance.QueueFree();
            _instance = null;
            PlayerController.Local?.Camera?.MakeCurrent();
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (DebugMenu.IsOpen) return;
        if (e is InputEventMouseMotion mm && Input.MouseMode == Input.MouseModeEnum.Captured)
        {
            _yaw -= mm.Relative.X * 0.004f;
            _pitch = Mathf.Clamp(_pitch - mm.Relative.Y * 0.004f, -1.4f, 0.3f);
        }
        if (e is InputEventMouseButton { Pressed: true } mb)
        {
            if (mb.ButtonIndex == MouseButton.WheelUp) Distance = Mathf.Max(8f, Distance * 0.9f);
            if (mb.ButtonIndex == MouseButton.WheelDown) Distance = Mathf.Min(200f, Distance * 1.1f);
        }
    }

    public override void _Process(double delta)
    {
        if (Target == null || !IsInstanceValid(Target)) { QueueFree(); return; }
        if (!DebugMenu.IsOpen)
        {
            var stick = Input.GetVector("look_left", "look_right", "look_up", "look_down");
            _yaw -= stick.X * 2f * (float)delta;
            _pitch = Mathf.Clamp(_pitch - stick.Y * 1.5f * (float)delta, -1.4f, 0.3f);
        }
        var focus = Target.GlobalPosition + Vector3.Up * 2f;
        var offset = new Basis(Vector3.Up, _yaw) * new Basis(Vector3.Right, _pitch) * new Vector3(0f, 0f, Distance);
        GlobalPosition = focus + offset;
        LookAt(focus, Vector3.Up);
    }
}
