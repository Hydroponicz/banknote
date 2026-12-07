using System.Collections.Generic;
using Godot;
using Banknote.Audio;
using Banknote.Core;
using Banknote.DebugTools;
using Banknote.Players;
using Banknote.Water;
using Banknote.Weather;

namespace Banknote.Ships;

/// <summary>
/// A player-crewed boat: rigid body + probe buoyancy + simple displacement-hull handling, engine telegraph,
/// rudder, autopilot (heading hold) and mooring.
///
/// Control flow is input-agnostic: whoever is at the helm calls SetHelmInput() every physics frame.
/// That keeps the door open for networking (host simulates, clients send helm input) and AI captains.
/// </summary>
public partial class Ship : RigidBody3D, IHullMask
{
    public static readonly List<Ship> All = new();

    [ExportGroup("Identity")]
    [Export] public string ShipName = "F/V Kittiwake";

    [ExportGroup("Handling")]
    [Export] public float MaxThrust = 105000f;        // N
    [Export] public float ReverseRatio = 0.5f;
    [Export] public float ForwardDrag = 2900f;         // N per (m/s)^2
    [Export] public float LateralDrag = 85000f;        // N per (m/s)^2
    [Export] public float LateralLinearDrag = 40000f;  // N per m/s
    [Export] public float RudderTorque = 520000f;      // N*m at full rudder and speed
    [Export] public float YawDamping = 3.2e6f;         // N*m per rad/s
    [Export] public float WindageArea = 70f;           // m^2 side profile
    [Export] public float BuoyancyReserve = 2.2f;      // displaced volume fully submerged / volume to float

    public ShipParts Parts { get; private set; }
    public Buoyancy Buoyancy { get; private set; }

    // Telegraph & rudder
    public float Throttle { get; private set; }
    public float ThrottleTarget { get; set; }
    public float Rudder { get; private set; }
    public bool Autopilot { get; private set; }
    public float AutopilotHeading { get; set; }
    public bool Moored { get; set; } = true;
    public bool HasOperator => Engine.GetPhysicsFrames() - _helmFrame <= 2;

    // Telemetry
    public float HeadingDegrees { get; private set; }
    public float SpeedKnots { get; private set; }
    public float ForwardSpeed { get; private set; }
    public float RollDegrees { get; private set; }
    public float PitchDegrees { get; private set; }
    public float PropellerImmersion { get; private set; } = 1f;

    // Debug tuning
    public float ThrustMultiplier = 1f;
    public bool WindForces = true;
    public int DeckLightsMode; // 0 auto, 1 on, 2 off

    Transform3D _spawn;
    Transform3D _mooring;
    float _helmThrottleAxis, _helmRudderAxis;
    ulong _helmFrame;
    EngineAudio _engineAudio;

    public bool HullMaskEnabled { get; set; } = true;
    public Transform3D HullTransform => GlobalTransform;
    public HullMaskShape HullShape => Parts.Mask;

    // ------------------------------------------------------------------ setup

    public override void _Ready()
    {
        All.Add(this);
        CollisionLayer = Layers.Ship;
        CollisionMask = Layers.World; // never collide with players: CharacterBodies would act as immovable walls
        CanSleep = false;
        if (Mass < 1000f) Mass = 140000f;

        Parts = ShipBuilder.Build(this);
        Parts.Helm.Ship = this;

        CenterOfMassMode = CenterOfMassModeEnum.Custom;
        CenterOfMass = new Vector3(0f, -0.95f, 0.6f);
        // Approximate box inertia (length 24, beam 7.6, height ~4): roll, yaw, pitch.
        Inertia = new Vector3(Mass * (7.6f * 7.6f + 4f * 4f) / 12f, Mass * (24f * 24f + 7.6f * 7.6f) / 12f, Mass * (24f * 24f + 4f * 4f) / 12f);
        AngularDamp = 0.15f;
        LinearDamp = 0.02f;

        Buoyancy = new Buoyancy { Name = "Buoyancy" };
        AddChild(Buoyancy);
        BuildProbes();

        _engineAudio = new EngineAudio { Name = "EngineAudio", Position = new Vector3(0f, -0.5f, 6f) };
        AddChild(_engineAudio);

        _spawn = GlobalTransform;
        _mooring = GlobalTransform;
        AutopilotHeading = HeadingDegrees = ComputeHeading();
        Ocean.Instance?.RegisterHull(this);
        RegisterDebug();
    }

    public override void _ExitTree()
    {
        All.Remove(this);
        Ocean.Instance?.UnregisterHull(this);
    }

    void BuildProbes()
    {
        // A grid of columns from the keel to the deck edge, volume weighted by local hull section.
        float[] zs = { 10.5f, 6.5f, 2.5f, -1.5f, -5.5f, -9.0f, -11.2f };
        float top = ShipBuilder.HullTop;
        var probes = new List<(Vector3 pos, float h, float weight)>();
        foreach (var z in zs)
        {
            float keel = KeelAt(z);
            float half = ShipBuilder.HalfWidthAt(z, ShipBuilder.Waterline);
            float h = top - keel;
            float area = half * 2f * h;
            float[] xs = half > 1.4f ? new[] { -0.62f * half, 0f, 0.62f * half } : new[] { -0.4f * half, 0.4f * half };
            foreach (var x in xs) probes.Add((new Vector3(x, keel, z), h, area / xs.Length));
        }
        float total = 0f;
        foreach (var p in probes) total += p.weight;
        float volume = Mass / Buoyancy.WaterDensity * BuoyancyReserve;
        Buoyancy.ClearProbes();
        foreach (var p in probes) Buoyancy.AddProbe(p.pos, p.h, volume * p.weight / total);
    }

    static float KeelAt(float z)
    {
        for (int i = 0; i < ShipBuilder.StationCount - 1; i++)
        {
            float z0 = ShipBuilder.StationZ(i), z1 = ShipBuilder.StationZ(i + 1);
            if (z <= z0 && z >= z1)
                return Mathf.Lerp(ShipBuilder.StationKeel(i), ShipBuilder.StationKeel(i + 1), (z0 - z) / (z0 - z1));
        }
        return -1.5f;
    }

    // ------------------------------------------------------------------ control API

    /// <summary>Call every physics frame from whoever is steering. Axes are -1..1.</summary>
    public void SetHelmInput(float throttleAxis, float rudderAxis)
    {
        _helmThrottleAxis = Mathf.Clamp(throttleAxis, -1f, 1f);
        _helmRudderAxis = Mathf.Clamp(rudderAxis, -1f, 1f);
        _helmFrame = Engine.GetPhysicsFrames();
    }

    public void SetAutopilot(bool on)
    {
        Autopilot = on;
        if (on) AutopilotHeading = HeadingDegrees;
        DebugMenu.Notify(on ? $"Autopilot ON · holding {HeadingDegrees:000}°" : "Autopilot OFF");
    }

    public void AllStop() => ThrottleTarget = 0f;

    /// <summary>World-space velocity of a point attached to the hull.</summary>
    public Vector3 PointVelocity(Vector3 worldPoint) => LinearVelocity + AngularVelocity.Cross(worldPoint - GlobalPosition);

    /// <summary>True when a world point is on/above the deck inside the hull footprint (used to carry players).</summary>
    public bool IsAboard(Vector3 worldPoint)
    {
        var l = ToLocal(worldPoint);
        if (l.Y < ShipBuilder.DeckY - 0.6f || l.Y > 12f) return false;
        if (l.Z > ShipBuilder.SternZ + 0.2f || l.Z < ShipBuilder.BowZ - 0.2f) return false;
        return Mathf.Abs(l.X) < ShipBuilder.HalfWidthAt(l.Z, ShipBuilder.HullTop) + 0.15f;
    }

    // ------------------------------------------------------------------ simulation

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;
        bool manned = HasOperator;
        float throttleAxis = manned ? _helmThrottleAxis : 0f;
        float rudderAxis = manned ? _helmRudderAxis : 0f;

        // Engine telegraph: input moves the lever, the engine spools towards it.
        ThrottleTarget = Mathf.Clamp(ThrottleTarget + throttleAxis * 0.6f * dt, -1f, 1f);
        Throttle = Mathf.MoveToward(Throttle, ThrottleTarget, 0.35f * dt);
        if (Moored && Mathf.Abs(ThrottleTarget) > 0.05f)
        {
            Moored = false;
            DebugMenu.Notify($"{ShipName} cast off!");
        }

        HeadingDegrees = ComputeHeading();
        float rudderCmd;
        if (Autopilot)
        {
            AutopilotHeading = Mathf.PosMod(AutopilotHeading + rudderAxis * 12f * dt, 360f);
            float err = Mathf.Wrap(AutopilotHeading - HeadingDegrees, -180f, 180f);
            float yawRate = -Mathf.RadToDeg(AngularVelocity.Y);
            rudderCmd = Mathf.Clamp(err * 0.08f - yawRate * 0.35f, -1f, 1f);
        }
        else
        {
            rudderCmd = rudderAxis; // spring-centred wheel: forgiving for friends who wander off
        }
        Rudder = Mathf.MoveToward(Rudder, rudderCmd, 1.6f * dt);

        var xf = GlobalTransform;
        var basis = xf.Basis;
        var fwd = -basis.Z;
        var right = basis.X;
        var flatFwd = new Vector3(fwd.X, 0f, fwd.Z).Normalized();
        var localVel = basis.Inverse() * LinearVelocity;
        ForwardSpeed = -localVel.Z;
        SpeedKnots = new Vector2(LinearVelocity.X, LinearVelocity.Z).Length() * 1.94384f;
        float wet = Mathf.Clamp(Buoyancy.SubmergedRatio * 2.2f, 0f, 1f);

        // Propeller: only pushes while it is in the water (it comes out in big seas).
        var prop = xf * new Vector3(0f, -1.5f, ShipBuilder.SternZ - 1.2f);
        float propDepth = Ocean.Instance?.Depth(prop) ?? 1f;
        PropellerImmersion = Mathf.Clamp(propDepth / 0.8f + 0.5f, 0f, 1f);
        float thrust = Throttle * MaxThrust * ThrustMultiplier * PropellerImmersion * (Throttle < 0f ? ReverseRatio : 1f);
        ApplyForce(flatFwd * thrust, prop - xf.Origin);

        // Hull drag in ship space (quadratic, plus linear sideways resistance from the keel).
        float vz = localVel.Z, vx = localVel.X;
        var dragLocal = new Vector3(
            -(LateralDrag * vx * Mathf.Abs(vx) + LateralLinearDrag * vx),
            0f,
            -ForwardDrag * vz * Mathf.Abs(vz)) * wet;
        ApplyForce(basis * dragLocal, basis * new Vector3(0f, -0.9f, 0f));

        // Rudder: needs flow over it, from speed or prop wash.
        float flow = Mathf.Clamp(Mathf.Abs(ForwardSpeed) / 5f, 0f, 1.3f) * Mathf.Sign(ForwardSpeed == 0f ? 1f : ForwardSpeed)
                     + Mathf.Max(Throttle, 0f) * 0.35f;
        ApplyTorque(Vector3.Up * (-Rudder * RudderTorque * flow * wet));
        ApplyTorque(Vector3.Up * (-AngularVelocity.Y * YawDamping * wet));

        // Wind pushes on the topsides and wheelhouse (heels the boat and makes it drift).
        if (WindForces && WeatherSystem.Instance != null)
        {
            var rel = WeatherSystem.Instance.WindVector - LinearVelocity;
            rel.Y = 0f;
            float side = Mathf.Abs(right.Dot(rel.Normalized()));
            float area = Mathf.Lerp(WindageArea * 0.35f, WindageArea, side);
            var windForce = rel * rel.Length() * (0.5f * 1.25f * 1.1f * area);
            ApplyForce(windForce, basis * new Vector3(0f, 2.8f, -3f));
        }

        if (Moored) ApplyMooring();

        var euler = basis.GetEuler();
        PitchDegrees = Mathf.RadToDeg(euler.X);
        RollDegrees = Mathf.RadToDeg(euler.Z);
    }

    void ApplyMooring()
    {
        // Spring-damper towards the mooring pose (horizontal position + heading). Lines, not a weld: it still bobs.
        float m = Mass;
        var err = _mooring.Origin - GlobalPosition;
        err.Y = 0f;
        var vel = new Vector3(LinearVelocity.X, 0f, LinearVelocity.Z);
        ApplyCentralForce(err * (m * 0.3f) - vel * (m * 0.9f));

        float targetYaw = _mooring.Basis.GetEuler().Y;
        float yaw = GlobalTransform.Basis.GetEuler().Y;
        float yawErr = Mathf.Wrap(targetYaw - yaw, -Mathf.Pi, Mathf.Pi);
        float iy = Inertia.Y;
        ApplyTorque(Vector3.Up * (yawErr * iy * 0.3f - AngularVelocity.Y * iy * 1.0f));
    }

    float ComputeHeading()
    {
        var f = -GlobalTransform.Basis.Z;
        return Mathf.PosMod(Mathf.RadToDeg(Mathf.Atan2(f.X, -f.Z)), 360f);
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        if (Parts.Wheel != null) Parts.Wheel.Rotation = new Vector3(0f, 0f, -Rudder * 2.4f);
        if (Parts.ThrottleLever != null) Parts.ThrottleLever.Rotation = new Vector3(-Throttle * 0.8f, 0f, 0f);
        if (Parts.Radar != null) Parts.Radar.RotateY(dt * 2.2f);

        bool night = (WeatherSystem.Instance?.Daylight ?? 1f) < 0.45f
                     || (WeatherSystem.Instance?.Current.Fog ?? 0f) > 0.7f
                     || (WeatherSystem.Instance?.Current.Storm ?? 0f) > 0.6f;
        bool on = DeckLightsMode switch { 1 => true, 2 => false, _ => night };
        foreach (var l in Parts.NightLights) l.Visible = on;
        foreach (var g in Parts.NightGlow) g.Visible = on;

        _engineAudio.Throttle = Throttle;
        _engineAudio.Load = PropellerImmersion;
    }

    // ------------------------------------------------------------------ utilities

    public void Teleport(Transform3D xf)
    {
        GlobalTransform = xf;
        LinearVelocity = Vector3.Zero;
        AngularVelocity = Vector3.Zero;
    }

    public void ResetToSpawn()
    {
        Teleport(_spawn);
        Throttle = ThrottleTarget = Rudder = 0f;
        Autopilot = false;
        Moored = true;
        _mooring = _spawn;
    }

    public void RightShip()
    {
        float yaw = GlobalTransform.Basis.GetEuler().Y;
        var pos = GlobalPosition;
        pos.Y = Mathf.Max(pos.Y, (Ocean.Instance?.GetHeight(pos) ?? 0f) + 0.5f);
        Teleport(new Transform3D(new Basis(Vector3.Up, yaw), pos));
    }

    /// <summary>A point in open water beside the ship (the side away from docks/land).</summary>
    public Vector3 OverboardPoint()
    {
        var space = GetWorld3D().DirectSpaceState;
        foreach (var side in new[] { -1f, 1f })
        {
            var p = ToGlobal(new Vector3(side * 7.5f, 0f, 3f));
            p.Y = (Ocean.Instance?.GetHeight(p) ?? 0f) - 0.5f;
            var query = new PhysicsPointQueryParameters3D { Position = p + Vector3.Up * 1.5f, CollisionMask = Layers.World };
            var probe = new PhysicsRayQueryParameters3D { From = p + Vector3.Up * 20f, To = p + Vector3.Down * 5f, CollisionMask = Layers.World };
            if (space.IntersectPoint(query).Count == 0 && space.IntersectRay(probe).Count == 0) return p;
        }
        return ToGlobal(new Vector3(0f, 0f, ShipBuilder.SternZ + 6f));
    }

    public void MoorHere()
    {
        _mooring = GlobalTransform;
        Moored = true;
        ThrottleTarget = 0f;
    }

    // ------------------------------------------------------------------ debug

    void RegisterDebug()
    {
        string page = $"Ship";
        DebugMenu.Register(this, page, p =>
        {
            p.Info("Name", () => ShipName);
            p.Info("Speed / heading", () => $"{SpeedKnots:0.0} kn · {HeadingDegrees:000}°");
            p.Info("Roll / pitch", () => $"{RollDegrees:0}° / {PitchDegrees:0}°");
            p.Info("Submerged", () => $"{Buoyancy.SubmergedRatio * 100f:0}%  prop {PropellerImmersion * 100f:0}%");
            p.Toggle("Moored", () => Moored, v => { if (v) MoorHere(); else Moored = false; },
                "Turning ON moors the ship where it is.");
            p.Toggle("Autopilot", () => Autopilot, SetAutopilot);
            p.Float("Throttle", () => ThrottleTarget, v => ThrottleTarget = v, -1f, 1f, 0.05f, "0.00");
            p.Float("Autopilot heading", () => AutopilotHeading, v => AutopilotHeading = Mathf.PosMod(v, 360f), -5f, 365f, 5f, "0", "°");
            p.Action("All stop", AllStop);
            p.Action("Right the ship", RightShip, "Snap upright, keep position and heading.");
            p.Action("Reset to port", ResetToSpawn);
            p.Action("Shove (roll test)", () => ApplyTorqueImpulse(GlobalTransform.Basis.Z * Inertia.X * 0.6f),
                "Hit the ship with a big roll impulse to test stability.");
            p.Action("Drop from 6 m", () => Teleport(new Transform3D(GlobalTransform.Basis, GlobalPosition + Vector3.Up * 6f)));
            p.Toggle("Freeze physics", () => Freeze, v => Freeze = v);
            p.Toggle("Chase camera", () => ChaseCamera.IsActiveFor(this), v => ChaseCamera.Toggle(this, v),
                "External camera that follows the ship. Right stick / mouse orbits while the trainer is closed.");
        });

        DebugMenu.Register(this, $"{page}/Tuning", p =>
        {
            p.Float("Thrust multiplier", () => ThrustMultiplier, v => ThrustMultiplier = v, 0f, 5f, 0.1f, "0.0", "x");
            p.Float("Buoyancy multiplier", () => Buoyancy.BuoyancyMultiplier, v => Buoyancy.BuoyancyMultiplier = v, 0f, 3f, 0.05f, "0.00", "x",
                "Below ~0.45 the ship sinks. Preview for flooding.");
            p.Float("Heave damping", () => Buoyancy.DampingRatio, v => Buoyancy.DampingRatio = v, 0f, 2f, 0.05f);
            p.Float("Rudder torque", () => RudderTorque / 1000f, v => RudderTorque = v * 1000f, 0f, 3000f, 20f, "0", " kNm");
            p.Float("Mass", () => Mass / 1000f, v => { Mass = v * 1000f; BuildProbes(); }, 20f, 600f, 10f, "0", " t");
            p.Toggle("Wind forces", () => WindForces, v => WindForces = v);
            p.Toggle("Show buoyancy probes", () => Buoyancy.ShowProbes, v => Buoyancy.ShowProbes = v,
                "Blue = submerged, red = dry.");
            p.Choice("Deck lights", new[] { "Auto", "On", "Off" }, () => DeckLightsMode, v => DeckLightsMode = v);
        });

        DebugMenu.Watch(this, "Ship", () => $"{SpeedKnots:0.0} kn  {HeadingDegrees:000}°  thr {Throttle * 100f:0}%  rud {Rudder:+0.00;-0.00}  roll {RollDegrees:0}°{(Autopilot ? "  AP" : "")}{(Moored ? "  MOORED" : "")}");
    }
}
