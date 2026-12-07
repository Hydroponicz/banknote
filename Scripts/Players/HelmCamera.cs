using Godot;
using Banknote.Ships;
using Banknote.Water;

namespace Banknote.Players;

/// <summary>
/// Third-person "vehicle" camera used while steering. Orbits the ship, keeps a level horizon (ignores the ship's
/// roll and pitch so nobody gets seasick), never dips below the water, and drifts back behind the stern while
/// under way if you stop looking around.
/// </summary>
public partial class HelmCamera : Camera3D
{
    public Ship Ship;
    public float Distance = 28f;
    public float MinDistance = 12f;
    public float MaxDistance = 80f;
    public bool AutoRecenter = true;
    public float RecenterDelay = 2.5f;

    float _yawOffset;      // relative to the ship's heading, 0 = behind the stern
    float _pitch = -0.22f; // radians, negative looks down
    float _idle;
    Vector3 _focus;
    bool _hasFocus;

    public void AddLook(float yaw, float pitch)
    {
        _yawOffset += yaw;
        _pitch = Mathf.Clamp(_pitch + pitch, -1.35f, 0.25f);
        _idle = 0f;
    }

    public void Zoom(float factor) => Distance = Mathf.Clamp(Distance * factor, MinDistance, MaxDistance);

    /// <summary>Start directly behind the ship, no smoothing from wherever the camera was before.</summary>
    public void Snap()
    {
        _yawOffset = 0f;
        _hasFocus = false;
    }

    public override void _Process(double delta)
    {
        if (Ship == null || !IsInstanceValid(Ship)) return;
        float dt = (float)delta;

        var fwd = -Ship.GlobalTransform.Basis.Z;
        float shipYaw = Mathf.Atan2(-fwd.X, -fwd.Z);

        // Smooth the follow point: hides physics-tick stepping and softens the ship's heave.
        var target = Ship.GlobalPosition + Vector3.Up * 3.5f;
        _focus = _hasFocus ? _focus.Lerp(target, 1f - Mathf.Exp(-8f * dt)) : target;
        _hasFocus = true;

        _idle += dt;
        if (AutoRecenter && _idle > RecenterDelay && Mathf.Abs(Ship.Throttle) > 0.05f)
            _yawOffset = Mathf.LerpAngle(_yawOffset, 0f, 1f - Mathf.Exp(-0.8f * dt));

        var basis = new Basis(Vector3.Up, shipYaw + _yawOffset) * new Basis(Vector3.Right, _pitch);
        var pos = _focus + basis * new Vector3(0f, 0f, Distance);

        // Never go under the waves.
        var ocean = Ocean.Instance;
        if (ocean != null) pos.Y = Mathf.Max(pos.Y, ocean.GetHeight(pos) + 1.5f);

        GlobalPosition = pos;
        LookAt(_focus, Vector3.Up);
    }
}
