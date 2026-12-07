using System;
using System.Collections.Generic;
using Godot;
using Banknote.DebugTools;

namespace Banknote.Water;

/// <summary>Sea state the ocean should show. Written by WeatherSystem, read by Ocean.</summary>
public struct SeaConditions
{
    public float WindSpeed;     // m/s
    public Vector2 WindDir;     // normalized, xz direction the wind blows towards
    public float SwellHeight;   // m (significant height)
    public float SwellLength;   // m
    public Vector2 SwellDir;    // normalized
    public float Choppiness;    // 0..1 Gerstner steepness budget

    public static SeaConditions Default => new()
    {
        WindSpeed = 6f, WindDir = new Vector2(0.6f, 0.8f), SwellHeight = 0.8f, SwellLength = 110f,
        SwellDir = new Vector2(0.3f, 1f).Normalized(), Choppiness = 0.45f,
    };
}

/// <summary>
/// Gerstner-wave ocean. The same wave set drives the GPU mesh (ocean.gdshader) and CPU height queries,
/// so floating objects match the rendered surface exactly near the camera.
///
/// The wave set is deterministic given (conditions, phase per wave). For multiplayer, only time and
/// the weather state need to be synced; every client then evaluates identical waves locally.
/// </summary>
public partial class Ocean : Node3D
{
    public static Ocean Instance { get; private set; }

    public const int MaxWaves = 12;
    const int WaveStride = 8;
    const int MaxHulls = 4;
    const int HullStride = 24;
    public const float Gravity = 9.81f;

    [Export] public int GridHalfResolution = 96;
    [Export] public float InnerCellSize = 1.6f;
    [Export] public float FarDistance = 4500f;

    /// <summary>Debug multiplier on every wave amplitude.</summary>
    public float WaveScale = 1f;
    public bool FreezeWaves;
    public bool FlatShading = true;

    public SeaConditions Conditions = SeaConditions.Default;
    public float SignificantHeight { get; private set; }
    public float PeakWavelength { get; private set; }
    public double OceanTime { get; private set; }

    struct Wave
    {
        public Vector2 Dir;
        public float K, Amp, Q, Omega;
        public double Phase;
    }

    readonly Wave[] _waves = new Wave[MaxWaves];
    readonly float[] _waveData = new float[MaxWaves * WaveStride];
    readonly float[] _hullData = new float[MaxHulls * HullStride];
    readonly List<IHullMask> _hulls = new();

    MeshInstance3D _mesh;
    ShaderMaterial _material;

    // Wind-sea components: wavelength ratio to the peak, angle offset (deg) from wind, relative amplitude.
    static readonly float[] WindRatio = { 1.0f, 0.78f, 1.3f, 0.6f, 0.47f, 0.37f, 0.29f, 0.22f };
    static readonly float[] WindAngle = { 0f, 22f, -18f, 35f, -30f, 52f, -46f, 14f };
    static readonly float[] WindWeight = { 1.0f, 0.75f, 0.55f, 0.5f, 0.36f, 0.26f, 0.18f, 0.13f };
    // Swell: two long waves. Chop: two short waves for low-poly sparkle even in calm water.
    static readonly float[] SwellRatio = { 1.0f, 0.82f };
    static readonly float[] SwellAngle = { 0f, 13f };
    static readonly float[] SwellWeight = { 1.0f, 0.6f };
    static readonly float[] ChopLength = { 7.3f, 5.1f };
    static readonly float[] ChopAngle = { 63f, -71f };

    public override void _EnterTree() => Instance = this;

    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
    }

    public override void _Ready()
    {
        _material = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/ocean.gdshader") };
        _mesh = new MeshInstance3D
        {
            Name = "OceanMesh",
            Mesh = BuildGridMesh(),
            MaterialOverride = _material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            ExtraCullMargin = 50f,
        };
        AddChild(_mesh);
        UpdateWaves(0.0);
        RegisterDebug();
    }

    // ------------------------------------------------------------------ public API

    /// <summary>Water surface height at a world xz position.</summary>
    public float GetHeight(Vector3 worldPos) => GetHeight(worldPos.X, worldPos.Z);

    public float GetHeight(float x, float z)
    {
        // Gerstner waves move points sideways, so iterate to find the undisplaced point that lands at (x, z).
        float px = x, pz = z;
        for (int it = 0; it < 4; it++)
        {
            Displacement(px, pz, out float dx, out _, out float dz);
            px = x - dx;
            pz = z - dz;
        }
        Displacement(px, pz, out _, out float dy, out _);
        return dy;
    }

    /// <summary>Signed depth of a point below the surface (positive = underwater).</summary>
    public float Depth(Vector3 worldPos) => GetHeight(worldPos) - worldPos.Y;

    public void RegisterHull(IHullMask hull)
    {
        if (!_hulls.Contains(hull)) _hulls.Add(hull);
    }

    public void UnregisterHull(IHullMask hull) => _hulls.Remove(hull);

    /// <summary>Colour/lighting hints from the weather system.</summary>
    public void SetLook(Color sky, Vector3 sunDir, float rain, float daylight)
    {
        _material.SetShaderParameter("sky_color", sky);
        _material.SetShaderParameter("sun_direction", sunDir);
        _material.SetShaderParameter("rain_amount", rain);
        _material.SetShaderParameter("daylight", daylight);
    }

    // ------------------------------------------------------------------ simulation

    void Displacement(float x, float z, out float dx, out float dy, out float dz)
    {
        dx = dy = dz = 0f;
        for (int i = 0; i < MaxWaves; i++)
        {
            ref var w = ref _waves[i];
            if (w.Amp <= 0f) continue;
            float f = w.K * (w.Dir.X * x + w.Dir.Y * z) - (float)w.Phase;
            float c = Mathf.Cos(f), s = Mathf.Sin(f);
            dx += w.Q * w.Amp * w.Dir.X * c;
            dz += w.Q * w.Amp * w.Dir.Y * c;
            dy += w.Amp * s;
        }
    }

    public override void _Process(double delta)
    {
        if (!FreezeWaves) OceanTime += delta;
        UpdateWaves(FreezeWaves ? 0.0 : delta);
        FollowCamera();
        UploadHulls();
    }

    void UpdateWaves(double delta)
    {
        var c = Conditions;
        float wind = Mathf.Max(c.WindSpeed, 0f);

        // Fully-developed-sea style relationships, compressed for gameplay readability.
        float hsWind = Mathf.Min(0.021f * wind * wind, 11f);
        float peak = Mathf.Clamp(4f + 0.45f * wind * wind, 8f, 140f);
        float spread = Mathf.Lerp(1.25f, 0.7f, Mathf.Clamp(wind / 25f, 0f, 1f));
        SignificantHeight = Mathf.Sqrt(hsWind * hsWind + c.SwellHeight * c.SwellHeight) * WaveScale;
        PeakWavelength = peak;

        float windNorm = Amplitudes(WindWeight, hsWind);
        float swellNorm = Amplitudes(SwellWeight, c.SwellHeight);
        float windAngle = Mathf.Atan2(c.WindDir.Y, c.WindDir.X);
        float swellAngle = Mathf.Atan2(c.SwellDir.Y, c.SwellDir.X);
        float chopAmp = Mathf.Clamp(0.05f + 0.011f * wind, 0f, 0.35f);

        int idx = 0;
        for (int i = 0; i < WindRatio.Length; i++)
            SetWave(idx++, windAngle + Mathf.DegToRad(WindAngle[i]) * spread, peak * WindRatio[i], WindWeight[i] * windNorm, delta);
        for (int i = 0; i < SwellRatio.Length; i++)
            SetWave(idx++, swellAngle + Mathf.DegToRad(SwellAngle[i]), Mathf.Max(c.SwellLength, 20f) * SwellRatio[i], SwellWeight[i] * swellNorm, delta);
        for (int i = 0; i < ChopLength.Length; i++)
            SetWave(idx++, windAngle + Mathf.DegToRad(ChopAngle[i]), ChopLength[i], chopAmp * (i == 0 ? 1f : 0.7f), delta);

        // Steepness: split the choppiness budget so the sum of Q*k*A never exceeds 1 (no looping crests).
        int active = 0;
        for (int i = 0; i < MaxWaves; i++) if (_waves[i].Amp > 0.001f) active++;
        float budget = Mathf.Clamp(c.Choppiness, 0f, 0.95f);
        for (int i = 0; i < MaxWaves; i++)
        {
            ref var w = ref _waves[i];
            float ka = w.K * w.Amp;
            w.Q = ka > 1e-5f ? Mathf.Clamp(budget / (ka * Mathf.Max(active, 1)), 0f, 1f) : 0f;
            int b = i * WaveStride;
            _waveData[b + 0] = w.Dir.X;
            _waveData[b + 1] = w.Dir.Y;
            _waveData[b + 2] = w.K;
            _waveData[b + 3] = w.Amp;
            _waveData[b + 4] = w.Q;
            _waveData[b + 5] = (float)w.Phase;
        }

        if (_material == null) return;
        _material.SetShaderParameter("wave_count", MaxWaves);
        _material.SetShaderParameter("wave_data", _waveData);
        _material.SetShaderParameter("wave_height_ref", Mathf.Max(SignificantHeight * 0.5f, 0.3f));
        _material.SetShaderParameter("foam_amount", Mathf.Clamp((wind - 6f) / 16f, 0f, 1f));
        _material.SetShaderParameter("foam_threshold", 1f - budget * 0.7f);
        _material.SetShaderParameter("flat_shading", FlatShading);
    }

    /// <summary>Returns the scale that turns relative weights into amplitudes for a target significant height.</summary>
    static float Amplitudes(float[] weights, float hs)
    {
        // Hs = 4 * sqrt(sum(a^2) / 2)  =>  sum(a^2) = Hs^2 / 8
        float sum = 0f;
        foreach (var w in weights) sum += w * w;
        return hs / Mathf.Sqrt(8f * sum);
    }

    void SetWave(int i, float angle, float wavelength, float amp, double delta)
    {
        ref var w = ref _waves[i];
        w.Dir = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
        w.K = Mathf.Tau / Mathf.Max(wavelength, 0.5f);
        w.Omega = Mathf.Sqrt(Gravity * w.K); // deep water dispersion
        w.Amp = Mathf.Max(amp, 0f) * WaveScale;
        // Integrate phase (instead of omega * t) so changing wavelengths never makes the sea jump,
        // and wrap it so float precision holds forever.
        w.Phase = (w.Phase + w.Omega * delta) % Math.Tau;
    }

    // ------------------------------------------------------------------ rendering

    void FollowCamera()
    {
        var cam = GetViewport().GetCamera3D();
        if (cam == null) return;
        var p = cam.GlobalPosition;
        float snap = InnerCellSize * 2f;
        _mesh.GlobalPosition = new Vector3(Mathf.Snapped(p.X, snap), 0f, Mathf.Snapped(p.Z, snap));
    }

    void UploadHulls()
    {
        int count = 0;
        for (int i = _hulls.Count - 1; i >= 0; i--)
        {
            if (_hulls[i] is GodotObject go && !IsInstanceValid(go)) _hulls.RemoveAt(i);
        }
        foreach (var hull in _hulls)
        {
            if (count >= MaxHulls) break;
            if (!hull.HullMaskEnabled) continue;
            var inv = hull.HullTransform.AffineInverse();
            int b = count * HullStride;
            WriteColumn(b + 0, inv.Basis.X, 0f);
            WriteColumn(b + 4, inv.Basis.Y, 0f);
            WriteColumn(b + 8, inv.Basis.Z, 0f);
            WriteColumn(b + 12, inv.Origin, 1f);
            var s = hull.HullShape;
            _hullData[b + 16] = s.SternZ;
            _hullData[b + 17] = s.BowTipZ;
            _hullData[b + 18] = s.BowStartZ;
            _hullData[b + 19] = s.HalfBeam;
            _hullData[b + 20] = s.Top;
            _hullData[b + 21] = s.Bottom;
            count++;
        }
        _material.SetShaderParameter("hull_count", count);
        _material.SetShaderParameter("hull_data", _hullData);
    }

    void WriteColumn(int at, Vector3 v, float w)
    {
        _hullData[at] = v.X;
        _hullData[at + 1] = v.Y;
        _hullData[at + 2] = v.Z;
        _hullData[at + 3] = w;
    }

    /// <summary>
    /// Square grid, dense in the middle and stretched cubically towards the horizon.
    /// Snapped to the camera so the dense part is always where you look.
    /// </summary>
    ArrayMesh BuildGridMesh()
    {
        int n = GridHalfResolution;
        int side = 2 * n + 1;
        float linear = InnerCellSize * n;
        float growth = Mathf.Max(FarDistance / linear - 1f, 0f);
        float Map(int i)
        {
            float t = Mathf.Abs(i) / (float)n;
            return Mathf.Sign(i) * InnerCellSize * Mathf.Abs(i) * (1f + growth * t * t * t);
        }

        var verts = new Vector3[side * side];
        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
            verts[z * side + x] = new Vector3(Map(x - n), 0f, Map(z - n));

        var indices = new int[(side - 1) * (side - 1) * 6];
        int k = 0;
        for (int z = 0; z < side - 1; z++)
        for (int x = 0; x < side - 1; x++)
        {
            int a = z * side + x, b = a + 1, c = a + side, d = c + 1;
            // Alternate the diagonal for a nicer faceted pattern.
            if (((x + z) & 1) == 0)
            {
                indices[k++] = a; indices[k++] = b; indices[k++] = c;
                indices[k++] = b; indices[k++] = d; indices[k++] = c;
            }
            else
            {
                indices[k++] = a; indices[k++] = b; indices[k++] = d;
                indices[k++] = a; indices[k++] = d; indices[k++] = c;
            }
        }

        var normals = new Vector3[verts.Length];
        Array.Fill(normals, Vector3.Up);
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Index] = indices;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        float far = Map(n);
        mesh.CustomAabb = new Aabb(new Vector3(-far, -30f, -far), new Vector3(far * 2f, 60f, far * 2f));
        return mesh;
    }

    // ------------------------------------------------------------------ debug

    void RegisterDebug()
    {
        DebugMenu.Register(this, "Ocean", p =>
        {
            p.Info("Significant wave height", () => $"{SignificantHeight:0.0} m");
            p.Info("Peak wavelength", () => $"{PeakWavelength:0} m");
            p.Info("Height under camera", () =>
            {
                var cam = GetViewport().GetCamera3D();
                return cam == null ? "-" : $"{GetHeight(cam.GlobalPosition):0.00} m";
            });
            p.Float("Wave scale", () => WaveScale, v => WaveScale = v, 0f, 3f, 0.05f, "0.00", "x",
                "Multiplies every wave. 0 = mirror-flat sea.");
            p.Toggle("Freeze waves", () => FreezeWaves, v => FreezeWaves = v);
            p.Toggle("Flat (low-poly) shading", () => FlatShading, v => FlatShading = v,
                "OFF uses smooth analytic normals.");
            p.Toggle("Hull water masking", () => _hulls.Count == 0 || _hulls[0].HullMaskEnabled,
                v => { foreach (var h in _hulls) h.HullMaskEnabled = v; },
                "Hides the sea surface inside ship hulls so the deck stays dry.");
        });
        DebugMenu.Watch(this, "Sea", () => $"Hs {SignificantHeight:0.0} m  λ {PeakWavelength:0} m");
    }
}

/// <summary>Anything that should cut the ocean surface out of its interior (ship hulls).</summary>
public interface IHullMask
{
    bool HullMaskEnabled { get; set; }
    Transform3D HullTransform { get; }
    HullMaskShape HullShape { get; }
}

public struct HullMaskShape
{
    public float SternZ, BowTipZ, BowStartZ, HalfBeam, Top, Bottom;
}
