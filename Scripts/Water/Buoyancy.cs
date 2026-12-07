using System.Collections.Generic;
using Godot;

namespace Banknote.Water;

/// <summary>
/// Reusable probe-based buoyancy for any RigidBody3D (ships, life rafts, crates, fish totes...).
/// Each probe is a vertical column; the fraction under the surface pushes up and damps motion.
/// Add as a child of the body and call AddProbe(), or let the owner fill Probes directly.
/// </summary>
public partial class Buoyancy : Node
{
    public struct Probe
    {
        public Vector3 Local;   // bottom of the column, body space
        public float Height;    // column height (m)
        public float Volume;    // displaced volume when fully submerged (m^3)
        public float Submerged; // 0..1, last physics step
    }

    [Export] public float WaterDensity = 1025f;
    /// <summary>Vertical damping per probe, as a fraction of critical damping.</summary>
    [Export] public float DampingRatio = 0.35f;
    /// <summary>Horizontal water drag per probe (N per m/s per m^3 submerged).</summary>
    [Export] public float HorizontalDrag = 60f;
    public float BuoyancyMultiplier = 1f;

    public readonly List<Probe> Probes = new();
    public RigidBody3D Body { get; private set; }
    public float SubmergedRatio { get; private set; }
    public float TotalVolume { get; private set; }

    readonly List<MeshInstance3D> _debugMarkers = new();
    StandardMaterial3D _dryMat, _wetMat;
    bool _showProbes;

    public bool ShowProbes
    {
        get => _showProbes;
        set { _showProbes = value; UpdateMarkers(); }
    }

    public override void _Ready()
    {
        Body = GetParent<RigidBody3D>();
    }

    public void AddProbe(Vector3 local, float height, float volume)
    {
        Probes.Add(new Probe { Local = local, Height = height, Volume = volume });
        TotalVolume += volume;
    }

    public void ClearProbes()
    {
        Probes.Clear();
        TotalVolume = 0f;
    }

    public override void _PhysicsProcess(double delta)
    {
        var ocean = Ocean.Instance;
        if (Body == null || ocean == null || Body.Freeze) return;

        var xf = Body.GlobalTransform;
        var origin = xf.Origin;
        float g = (float)ProjectSettings.GetSetting("physics/3d/default_gravity", 9.81f);
        float subTotal = 0f;
        float massPerVolume = TotalVolume > 0f ? Body.Mass / TotalVolume : 0f;

        for (int i = 0; i < Probes.Count; i++)
        {
            var p = Probes[i];
            var world = xf * p.Local;
            float depth = ocean.GetHeight(world) - world.Y;
            float sub = Mathf.Clamp(depth / p.Height, 0f, 1f);
            p.Submerged = sub;
            Probes[i] = p;
            subTotal += sub * p.Volume;
            if (sub <= 0f) continue;

            var offset = world - origin;
            var pointVel = Body.LinearVelocity + Body.AngularVelocity.Cross(offset);

            // Archimedes
            var force = Vector3.Up * (WaterDensity * g * p.Volume * sub * BuoyancyMultiplier);

            // Vertical damping: c = 2 * zeta * sqrt(k * m) per probe column.
            float k = WaterDensity * g * p.Volume / p.Height;
            float m = massPerVolume * p.Volume;
            float c = 2f * DampingRatio * Mathf.Sqrt(k * m);
            force.Y -= pointVel.Y * c * sub;

            // Light horizontal drag (hull-specific drag lives in the owning controller).
            force.X -= pointVel.X * HorizontalDrag * p.Volume * sub;
            force.Z -= pointVel.Z * HorizontalDrag * p.Volume * sub;

            Body.ApplyForce(force, offset);
        }

        SubmergedRatio = TotalVolume > 0f ? subTotal / TotalVolume : 0f;
        if (_showProbes) UpdateMarkers();
    }

    void UpdateMarkers()
    {
        if (!_showProbes)
        {
            foreach (var m in _debugMarkers) m.Visible = false;
            return;
        }
        _dryMat ??= new StandardMaterial3D { AlbedoColor = new Color(1f, 0.3f, 0.2f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, NoDepthTest = true };
        _wetMat ??= new StandardMaterial3D { AlbedoColor = new Color(0.2f, 0.6f, 1f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, NoDepthTest = true };
        while (_debugMarkers.Count < Probes.Count)
        {
            var mi = new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.25f, Height = 0.5f, RadialSegments = 8, Rings = 4 } };
            Body.AddChild(mi);
            _debugMarkers.Add(mi);
        }
        for (int i = 0; i < _debugMarkers.Count; i++)
        {
            var mi = _debugMarkers[i];
            if (i >= Probes.Count) { mi.Visible = false; continue; }
            var p = Probes[i];
            mi.Visible = true;
            mi.Position = p.Local + Vector3.Up * (p.Height * p.Submerged);
            mi.MaterialOverride = p.Submerged > 0f ? _wetMat : _dryMat;
        }
    }
}
