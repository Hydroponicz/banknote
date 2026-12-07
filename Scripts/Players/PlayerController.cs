using Godot;
using Banknote.Core;
using Banknote.DebugTools;
using Banknote.Ships;
using Banknote.Water;

namespace Banknote.Players;

/// <summary>
/// First-person crew member. Walks on moving ships (carried by the deck), swims when overboard,
/// takes the helm, and interacts with anything on the Interact layer.
///
/// Riding a ship: the ship is a RigidBody that never collides with players. Each physics frame the player is
/// moved by the same rigid transform the ship moved by, then walks normally relative to the deck.
/// </summary>
public partial class PlayerController : CharacterBody3D
{
    public static PlayerController Local { get; private set; }

    public enum MoveState { Walking, Swimming, AtHelm, Noclip }

    [ExportGroup("Movement")]
    [Export] public float WalkSpeed = 4.2f;
    [Export] public float SprintSpeed = 7.0f;
    [Export] public float JumpVelocity = 4.6f;
    [Export] public float GroundAccel = 14f;
    [Export] public float AirAccel = 3f;
    [Export] public float SwimSpeed = 2.4f;

    [ExportGroup("Look")]
    [Export] public float MouseSensitivity = 0.0022f;
    [Export] public float StickSensitivity = 3.4f;   // rad/s at full deflection
    [Export] public bool InvertY;

    public MoveState State { get; private set; } = MoveState.Walking;
    public bool IsSwimming => State == MoveState.Swimming;
    public bool AtHelm => State == MoveState.AtHelm;
    public Ship CarrierShip { get; private set; }
    public Helm CurrentHelm { get; private set; }
    public Interactable FocusedInteractable { get; private set; }
    public bool CameraUnderwater { get; private set; }

    /// <summary>Remembered between helm sessions: steer from first person or the third-person ship camera.</summary>
    public static bool ThirdPersonHelm = true;
    public bool HelmCameraActive => AtHelm && ThirdPersonHelm && _helmCam != null;

    public float SpeedMultiplier = 1f;
    public float JumpMultiplier = 1f;

    Node3D _head;
    Camera3D _camera;
    RayCast3D _ray;
    CollisionShape3D _collision;
    float _pitch;
    float _gravity;
    Transform3D _carrierPrev;
    Vector3 _spawnPoint;
    bool _teleported;
    HelmCamera _helmCam;

    public Camera3D Camera => _camera;

    public override void _Ready()
    {
        Local = this;
        _head = GetNode<Node3D>("Head");
        _camera = GetNode<Camera3D>("Head/Camera");
        _ray = GetNode<RayCast3D>("Head/Camera/InteractRay");
        _collision = GetNode<CollisionShape3D>("Collision");
        _ray.CollideWithAreas = true;
        _ray.CollisionMask = Layers.World | Layers.Ship | Layers.Interact;
        _ray.AddException(this);
        _gravity = (float)ProjectSettings.GetSetting("physics/3d/default_gravity", 9.81f);

        CollisionLayer = Layers.Player;
        CollisionMask = Layers.World | Layers.Ship;
        PlatformFloorLayers = 0; // we carry ourselves; don't let the engine add platform velocity too
        PlatformWallLayers = 0;
        FloorMaxAngle = Mathf.DegToRad(50f);
        FloorSnapLength = 0.3f;
        _camera.Current = true;
        _spawnPoint = GlobalPosition;

        RegisterDebug();
    }

    public override void _ExitTree()
    {
        if (Local == this) Local = null;
        if (CurrentHelm != null) CurrentHelm.Operator = null;
    }

    bool InputBlocked => DebugMenu.IsOpen;

    // ------------------------------------------------------------------ look

    public override void _UnhandledInput(InputEvent e)
    {
        if (InputBlocked) return;
        if (e is InputEventMouseMotion mm && Input.MouseMode == Input.MouseModeEnum.Captured)
            Look(-mm.Relative.X * MouseSensitivity, -mm.Relative.Y * MouseSensitivity * (InvertY ? -1f : 1f));
        if (HelmCameraActive && e is InputEventMouseButton { Pressed: true } mb)
        {
            if (mb.ButtonIndex == MouseButton.WheelUp) _helmCam.Zoom(0.9f);
            if (mb.ButtonIndex == MouseButton.WheelDown) _helmCam.Zoom(1.1f);
        }
    }

    void Look(float yaw, float pitch)
    {
        if (HelmCameraActive)
        {
            _helmCam.AddLook(yaw, pitch);
            return;
        }
        RotateY(yaw);
        _pitch = Mathf.Clamp(_pitch + pitch, Mathf.DegToRad(-88f), Mathf.DegToRad(88f));
        _head.Rotation = new Vector3(_pitch, 0f, 0f);
    }

    public override void _Process(double delta)
    {
        if (InputBlocked) return;
        var stick = Input.GetVector("look_left", "look_right", "look_up", "look_down");
        if (stick != Vector2.Zero)
        {
            // Expo curve: precise near centre, fast at the edge.
            var curved = stick * stick.Length();
            Look(-curved.X * StickSensitivity * (float)delta, -curved.Y * StickSensitivity * (float)delta * (InvertY ? -1f : 1f));
        }
    }

    // ------------------------------------------------------------------ movement

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;
        RideCarrier();

        switch (State)
        {
            case MoveState.Noclip: UpdateNoclip(dt); break;
            case MoveState.AtHelm: UpdateHelm(dt); break;
            default: UpdateOnFoot(dt); break;
        }

        UpdateInteraction();
        if (Input.IsActionJustPressed("debug_noclip")) SetNoclip(State != MoveState.Noclip);
        if (GlobalPosition.Y < -60f) Respawn();
        CameraUnderwater = Ocean.Instance != null && Ocean.Instance.Depth(_camera.GlobalPosition) > 0.02f;
    }

    void RideCarrier()
    {
        Ship found = null;
        if (State != MoveState.Noclip)
        {
            foreach (var ship in Ship.All)
                if (ship.IsAboard(GlobalPosition)) { found = ship; break; }
        }

        if (found != CarrierShip)
        {
            if (CarrierShip != null && found == null && IsInstanceValid(CarrierShip))
                Velocity += CarrierShip.PointVelocity(GlobalPosition); // keep momentum when stepping off
            if (found != null && CarrierShip == null && !_teleported)
                Velocity -= found.PointVelocity(GlobalPosition);       // become deck-relative when stepping on
            CarrierShip = found;
            _teleported = false;
            if (found != null) _carrierPrev = found.GlobalTransform;
            return;
        }
        _teleported = false;
        if (CarrierShip == null) return;

        var now = CarrierShip.GlobalTransform;
        var deltaXf = now * _carrierPrev.AffineInverse();
        _carrierPrev = now;

        GlobalPosition = deltaXf * GlobalPosition;
        // Only inherit yaw; pitch/roll stay world-aligned so you feel the deck tilt under you.
        var f0 = -GlobalTransform.Basis.Z;
        var f1 = deltaXf.Basis * f0;
        float yaw = Mathf.Wrap(Mathf.Atan2(-f1.X, -f1.Z) - Mathf.Atan2(-f0.X, -f0.Z), -Mathf.Pi, Mathf.Pi);
        if (Mathf.Abs(yaw) > 1e-6f) RotateY(yaw);
    }

    Vector3 WishDirection()
    {
        if (InputBlocked) return Vector3.Zero;
        var input = Input.GetVector("move_left", "move_right", "move_forward", "move_back");
        var basis = GlobalTransform.Basis;
        var dir = basis.X * input.X + basis.Z * input.Y;
        dir.Y = 0f;
        return dir.LengthSquared() > 1f ? dir.Normalized() : dir;
    }

    void UpdateOnFoot(float dt)
    {
        var ocean = Ocean.Instance;
        float waterY = ocean?.GetHeight(GlobalPosition) ?? -1000f;
        bool deep = waterY - GlobalPosition.Y > 1.15f;
        if (deep && CarrierShip == null && State != MoveState.Swimming) State = MoveState.Swimming;
        else if (State == MoveState.Swimming && (!deep || CarrierShip != null)) State = MoveState.Walking;

        var wish = WishDirection();
        var v = Velocity;

        if (State == MoveState.Swimming)
        {
            // Bob at the surface, head out of the water.
            float target = waterY - 1.35f;
            float up = (target - GlobalPosition.Y) * 5f;
            if (!InputBlocked && Input.IsActionPressed("jump")) up += 1.5f;
            v.Y = Mathf.Lerp(v.Y, up, dt * 3f);
            var hv = new Vector3(v.X, 0f, v.Z).Lerp(wish * SwimSpeed * SpeedMultiplier, dt * 2.5f);
            v.X = hv.X;
            v.Z = hv.Z;
            Velocity = v;
            MoveAndSlide();
            return;
        }

        bool sprint = !InputBlocked && Input.IsActionPressed("sprint");
        float speed = (sprint ? SprintSpeed : WalkSpeed) * SpeedMultiplier;
        bool onFloor = IsOnFloor();

        if (!onFloor) v.Y -= _gravity * dt;
        if (onFloor && !InputBlocked && Input.IsActionJustPressed("jump")) v.Y = JumpVelocity * JumpMultiplier;

        float accel = onFloor ? GroundAccel : AirAccel;
        var hvel = new Vector3(v.X, 0f, v.Z).Lerp(wish * speed, Mathf.Clamp(accel * dt, 0f, 1f));
        v.X = hvel.X;
        v.Z = hvel.Z;
        Velocity = v;
        MoveAndSlide();
    }

    void UpdateNoclip(float dt)
    {
        var input = InputBlocked ? Vector2.Zero : Input.GetVector("move_left", "move_right", "move_forward", "move_back");
        var camBasis = _camera.GlobalTransform.Basis;
        var dir = camBasis.X * input.X + camBasis.Z * input.Y;
        if (!InputBlocked && Input.IsActionPressed("jump")) dir += Vector3.Up;
        float speed = (!InputBlocked && Input.IsActionPressed("sprint") ? 45f : 12f) * SpeedMultiplier;
        GlobalPosition += dir.LimitLength(1f) * speed * dt;
        Velocity = Vector3.Zero;
    }

    // ------------------------------------------------------------------ helm

    public void EnterHelm(Helm helm)
    {
        if (helm?.Ship == null) return;
        CurrentHelm = helm;
        helm.Operator = this;
        State = MoveState.AtHelm;
        Velocity = Vector3.Zero;
        SnapToHelm();
        // Face the bow.
        var fwd = -helm.Ship.GlobalTransform.Basis.Z;
        Rotation = new Vector3(0f, Mathf.Atan2(-fwd.X, -fwd.Z), 0f);
        _helmCam?.Snap();
        UpdateHelmCamera();
    }

    public void LeaveHelm()
    {
        if (CurrentHelm != null) CurrentHelm.Operator = null;
        CurrentHelm = null;
        if (State == MoveState.AtHelm) State = MoveState.Walking;
        UpdateHelmCamera();
    }

    public void SetThirdPersonHelm(bool on)
    {
        ThirdPersonHelm = on;
        if (on) _helmCam?.Snap();
        UpdateHelmCamera();
    }

    /// <summary>Switch between the first-person camera and the third-person ship camera.</summary>
    void UpdateHelmCamera()
    {
        bool want = AtHelm && ThirdPersonHelm && CurrentHelm?.Ship != null;
        if (want)
        {
            EnsureHelmCam();
            _helmCam.Ship = CurrentHelm.Ship;
            _helmCam.Current = true;
        }
        else
        {
            if (_helmCam != null && _helmCam.Current) _camera.Current = true;
        }
    }

    void SnapToHelm()
    {
        var ship = CurrentHelm.Ship;
        GlobalPosition = ship.GlobalTransform * ship.Parts.HelmStand.Origin + Vector3.Up * 0.02f;
    }

    void UpdateHelm(float dt)
    {
        if (CurrentHelm == null || !IsInstanceValid(CurrentHelm)) { LeaveHelm(); return; }
        var ship = CurrentHelm.Ship;
        SnapToHelm();
        Velocity = Vector3.Zero;

        if (InputBlocked) { ship.SetHelmInput(0f, 0f); return; }
        float throttle = Input.GetActionStrength("throttle_up") - Input.GetActionStrength("throttle_down");
        float rudder = Input.GetActionStrength("rudder_right") - Input.GetActionStrength("rudder_left");
        ship.SetHelmInput(throttle, rudder);
        if (Input.IsActionJustPressed("autopilot")) ship.SetAutopilot(!ship.Autopilot);
        if (Input.IsActionJustPressed("throttle_stop")) ship.AllStop();
        if (Input.IsActionJustPressed("camera_toggle")) SetThirdPersonHelm(!ThirdPersonHelm);
        if (HelmCameraActive)
        {
            if (Input.IsActionPressed("camera_zoom_in")) _helmCam.Zoom(1f - dt * 1.2f);
            if (Input.IsActionPressed("camera_zoom_out")) _helmCam.Zoom(1f + dt * 1.2f);
        }
        if (Input.IsActionJustPressed("leave") || Input.IsActionJustPressed("jump")) LeaveHelm();
    }

    // ------------------------------------------------------------------ interaction

    void UpdateInteraction()
    {
        FocusedInteractable = null;
        if (InputBlocked || State == MoveState.Noclip) return;

        if (State == MoveState.AtHelm)
        {
            FocusedInteractable = CurrentHelm;
            if (Input.IsActionJustPressed("interact")) LeaveHelm();
            return;
        }

        _ray.ForceRaycastUpdate();
        if (_ray.IsColliding() && _ray.GetCollider() is Interactable it && it.CanInteract(this))
        {
            FocusedInteractable = it;
            if (Input.IsActionJustPressed("interact")) it.Interact(this);
        }
    }

    // ------------------------------------------------------------------ utilities

    public void TeleportTo(Vector3 position)
    {
        LeaveHelm();
        GlobalPosition = position;
        Velocity = Vector3.Zero;
        State = MoveState.Walking;
        CarrierShip = null; // re-acquired next frame, arriving at rest relative to the deck
        _teleported = true;
    }

    public void SetNoclip(bool on)
    {
        if (on) LeaveHelm();
        State = on ? MoveState.Noclip : MoveState.Walking;
        _collision.Disabled = on;
        CarrierShip = null;
        DebugMenu.Notify(on ? "Noclip ON" : "Noclip OFF");
    }

    public void Respawn() => TeleportTo(_spawnPoint);

    void EnsureHelmCam()
    {
        if (_helmCam != null) return;
        _helmCam = new HelmCamera { Name = "HelmCamera", Far = _camera.Far, Fov = 70f, TopLevel = true };
        AddChild(_helmCam);
    }

    void RegisterDebug()
    {
        DebugMenu.Register(this, "Player", p =>
        {
            p.Info("State", () => State.ToString());
            p.Info("Aboard", () => CarrierShip?.ShipName ?? "-");
            p.Toggle("Noclip (F3)", () => State == MoveState.Noclip, SetNoclip, "Fly through everything. Sprint = fast.");
            p.Float("Speed multiplier", () => SpeedMultiplier, v => SpeedMultiplier = v, 0.1f, 6f, 0.1f, "0.0", "x");
            p.Float("Jump multiplier", () => JumpMultiplier, v => JumpMultiplier = v, 0.1f, 6f, 0.1f, "0.0", "x");
            p.Float("Field of view", () => _camera.Fov, v => _camera.Fov = v, 50f, 110f, 1f, "0", "°");
            p.Float("Mouse sensitivity", () => MouseSensitivity * 1000f, v => MouseSensitivity = v / 1000f, 0.2f, 10f, 0.1f, "0.0");
            p.Float("Stick sensitivity", () => StickSensitivity, v => StickSensitivity = v, 0.5f, 10f, 0.1f, "0.0");
            p.Toggle("Invert Y", () => InvertY, v => InvertY = v);
        });

        DebugMenu.Register(this, "Player/Helm camera", p =>
        {
            p.Choice("View at the helm", new[] { "First person", "Third person" }, () => ThirdPersonHelm ? 1 : 0,
                i => SetThirdPersonHelm(i == 1), description: "Also toggled at the helm with V / R3.");
            p.Float("Distance", () => _helmCam?.Distance ?? 28f, v => { EnsureHelmCam(); _helmCam.Distance = v; }, 12f, 80f, 1f, "0", " m");
            p.Toggle("Auto-recenter behind stern", () => _helmCam?.AutoRecenter ?? true, v => { EnsureHelmCam(); _helmCam.AutoRecenter = v; },
                "Camera drifts back behind the ship while under way if you stop looking around.");
            p.Float("Recenter delay", () => _helmCam?.RecenterDelay ?? 2.5f, v => { EnsureHelmCam(); _helmCam.RecenterDelay = v; }, 0.5f, 10f, 0.5f, "0.0", " s");
            p.Float("Field of view", () => _helmCam?.Fov ?? 70f, v => { EnsureHelmCam(); _helmCam.Fov = v; }, 40f, 100f, 1f, "0", "°");
        });

        DebugMenu.Register(this, "Player/Teleport", p =>
        {
            p.Action("To ship deck", () =>
            {
                if (Ship.All.Count > 0) TeleportTo(Ship.All[0].ToGlobal(new Vector3(0f, ShipBuilder.DeckY + 0.2f, 6f)));
            });
            p.Action("To the helm", () =>
            {
                if (Ship.All.Count == 0) return;
                TeleportTo(Ship.All[0].ToGlobal(Ship.All[0].Parts.HelmStand.Origin + Vector3.Up * 0.2f));
                EnterHelm(Ship.All[0].Parts.Helm);
            });
            p.Action("To port (spawn)", Respawn);
            p.Action("Throw overboard", () =>
            {
                if (Ship.All.Count == 0) return;
                var ship = Ship.All[0];
                TeleportTo(ship.OverboardPoint());
                Velocity = ship.PointVelocity(GlobalPosition);
            }, "Drops you in the sea next to the ship. Swim to the stern ladder.");
            p.Action("Launch 15 m up", () => { TeleportTo(GlobalPosition + Vector3.Up * 15f); });
        });

        DebugMenu.Watch(this, "Player", () =>
        {
            var p = GlobalPosition;
            return $"{State}  ({p.X:0}, {p.Y:0.0}, {p.Z:0}){(CarrierShip != null ? "  on " + CarrierShip.ShipName : "")}";
        });
    }
}
