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

    /// <summary>Cells across one ring level (even). Every level has the same count; each level's cells are 2x bigger.</summary>
    [Export] public int CellsPerLevel = 96;
    /// <summary>Triangle size of the innermost level, i.e. the low-poly facet size near the camera.</summary>
    [Export] public float InnerCellSize = 1.25f;
    /// <summary>Number of nested levels. 7 levels of 96 cells starting at 1.25 m reach ~3.8 km.</summary>
    [Export] public int LevelCount = 7;

    /// <summary>Debug multiplier on every wave amplitude.</summary>
    public float WaveScale = 1f;
    public bool FreezeWaves;
    public bool FlatShading = true;
    /// <summary>Test hook: offsets every level by N of its snap steps without moving the camera (should look identical).</summary>
    public int TestSnapShift;
    public bool ShowLevels;

    public SeaConditions Conditions = SeaConditions.Default;
    public float SignificantHeight { get; private set; }
    public float PeakWavelength { get; private set; }
    public double OceanTime { get; private set; }

    struct Wave
    {
        public Vector2 Dir;
        public float K, Amp, Q, Omega;
        public double Phase;
        /// <summary>How much of this wave the innermost render level can show; CPU queries use the same value.</summary>
        public float NearFade;
    }

    readonly Wave[] _waves = new Wave[MaxWaves];
    readonly float[] _waveData = new float[MaxWaves * WaveStride];
    readonly float[] _hullData = new float[MaxHulls * HullStride];
    readonly List<IHullMask> _hulls = new();

    readonly List<MeshInstance3D> _levels = new();
    readonly List<ShaderMaterial> _materials = new();
    bool _ready;

    /// <summary>Shared parameters go to every level's material (each level has its own for its ring uniforms).</summary>
    void SetParam(string name, Variant value)
    {
        foreach (var m in _materials) m.SetShaderParameter(name, value);
    }

    // Wind-sea components: wavelength ratio to the peak, angle offset (deg) from wind, relative amplitude.
    static readonly float[] WindRatio = { 1.0f, 0.78f, 1.3f, 0.6f, 0.47f, 0.37f, 0.29f, 0.22f };
    static readonly float[] WindAngle = { 0f, 22f, -18f, 35f, -30f, 52f, -46f, 14f };
    static readonly float[] WindWeight = { 1.0f, 0.75f, 0.55f, 0.5f, 0.36f, 0.26f, 0.18f, 0.13f };
    // Swell: two long waves. Chop: two short waves for low-poly sparkle even in calm water.
    static readonly float[] SwellRatio = { 1.0f, 0.82f };
    static readonly float[] SwellAngle = { 0f, 13f };
    static readonly float[] SwellWeight = { 1.0f, 0.6f };
    static readonly float[] ChopLength = { 10.5f, 7.8f };
    static readonly float[] ChopAngle = { 63f, -71f };

    public override void _EnterTree() => Instance = this;

    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
    }

    public override void _Ready()
    {
        var shader = GD.Load<Shader>("res://Shaders/ocean.gdshader");
        var grid = BuildGridMesh();
        for (int l = 0; l < LevelCount; l++)
        {
            float cell = LevelCell(l);
            var mat = new ShaderMaterial { Shader = shader };
            mat.SetShaderParameter("level_cell", cell);
            mat.SetShaderParameter("level_half", cell * CellsPerLevel * 0.5f);
            _materials.Add(mat);
            var mi = new MeshInstance3D
            {
                Name = $"OceanLevel{l}",
                Mesh = grid,
                MaterialOverride = mat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Scale = new Vector3(cell, 1f, cell),
                ExtraCullMargin = 40f,
            };
            AddChild(mi);
            _levels.Add(mi);
        }
        _ready = true;
        foreach (var arg in OS.GetCmdlineUserArgs()) // deterministic captures for visual regression checks
        {
            if (arg == "--freeze-waves") FreezeWaves = true;
            if (arg.StartsWith("--snap-shift=")) TestSnapShift = int.Parse(arg.Substring(13));
        }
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
        SetParam("sky_color", sky);
        SetParam("sun_direction", sunDir);
        SetParam("rain_amount", rain);
        SetParam("daylight", daylight);
    }

    // ------------------------------------------------------------------ simulation

    void Displacement(float x, float z, out float dx, out float dy, out float dz)
    {
        dx = dy = dz = 0f;
        for (int i = 0; i < MaxWaves; i++)
        {
            ref var w = ref _waves[i];
            if (w.Amp <= 0f) continue;
            float a = w.Amp * w.NearFade;
            if (a <= 0f) continue;
            float f = w.K * (w.Dir.X * x + w.Dir.Y * z) - (float)w.Phase;
            float c = Mathf.Cos(f), s = Mathf.Sin(f);
            dx += w.Q * a * w.Dir.X * c;
            dz += w.Q * a * w.Dir.Y * c;
            dy += a * s;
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

        if (!_ready) return;
        SetParam("wave_count", MaxWaves);
        SetParam("wave_data", _waveData);
        SetParam("wave_height_ref", Mathf.Max(SignificantHeight * 0.5f, 0.3f));
        SetParam("foam_amount", Mathf.Clamp((wind - 6f) / 16f, 0f, 1f));
        SetParam("foam_threshold", 1f - budget * 0.7f);
        SetParam("flat_shading", FlatShading);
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
        w.NearFade = 1f - Mathf.SmoothStep(wavelength / 6f, wavelength / 3.5f, InnerCellSize); // must match the shader
        // Integrate phase (instead of omega * t) so changing wavelengths never makes the sea jump,
        // and wrap it so float precision holds forever.
        w.Phase = (w.Phase + w.Omega * delta) % Math.Tau;
    }

    // ------------------------------------------------------------------ rendering

    float LevelCell(int level) => InnerCellSize * (1 << level);

    void FollowCamera()
    {
        var cam = GetViewport().GetCamera3D();
        if (cam == null) return;
        var p = cam.GlobalPosition;
        var prevMin = Vector2.Zero;
        var prevMax = Vector2.Zero;
        for (int l = 0; l < _levels.Count; l++)
        {
            // Each level snaps to twice its own cell size, so its vertices always sit on the same world lattice
            // (no resampling = no swimming), and the morph pattern (odd vertices) stays consistent.
            float cell = LevelCell(l);
            float snap = cell * 2f;
            var center = new Vector3(Mathf.Snapped(p.X, snap) + TestSnapShift * snap, 0f, Mathf.Snapped(p.Z, snap));
            var mi = _levels[l];
            mi.GlobalPosition = center;
            // Hide the part of this level that the finer level already covers.
            var mat = _materials[l];
            mat.SetShaderParameter("inner_rect", l == 0
                ? new Vector4(0f, 0f, 0f, 0f)
                : new Vector4(prevMin.X, prevMin.Y, prevMax.X, prevMax.Y));
            mat.SetShaderParameter("debug_level", ShowLevels ? l + 1 : 0);
            float half = cell * CellsPerLevel * 0.5f;
            prevMin = new Vector2(center.X - half, center.Z - half);
            prevMax = new Vector2(center.X + half, center.Z + half);
        }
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
        SetParam("hull_count", count);
        SetParam("hull_data", _hullData);
    }

    void WriteColumn(int at, Vector3 v, float w)
    {
        _hullData[at] = v.X;
        _hullData[at + 1] = v.Y;
        _hullData[at + 2] = v.Z;
        _hullData[at + 3] = w;
    }

    /// <summary>
    /// Unit-spaced square grid of CellsPerLevel x CellsPerLevel cells centred on the origin, shared by every level
    /// (each level scales it by its cell size). Diagonals alternate for a nicer faceted pattern; snapping by two
    /// cells keeps that pattern fixed in the world.
    /// </summary>
    ArrayMesh BuildGridMesh()
    {
        int n = CellsPerLevel;
        int side = n + 1;
        float half = n * 0.5f;
        var verts = new Vector3[side * side];
        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
            verts[z * side + x] = new Vector3(x - half, 0f, z - half);

        var indices = new int[n * n * 6];
        int k = 0;
        for (int z = 0; z < n; z++)
        for (int x = 0; x < n; x++)
        {
            int a = z * side + x, b = a + 1, c = a + side, d = c + 1;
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
        mesh.CustomAabb = new Aabb(new Vector3(-half, -40f, -half), new Vector3(n, 80f, n));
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
            p.Toggle("Show LOD rings", () => ShowLevels, v => ShowLevels = v,
                "Tints each nested ring of the ocean mesh so you can see where detail levels meet.");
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
