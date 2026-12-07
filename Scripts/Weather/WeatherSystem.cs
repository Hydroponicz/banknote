using Godot;
using Banknote.Audio;
using Banknote.DebugTools;
using Banknote.Water;

namespace Banknote.Weather;

/// <summary>
/// Owns the weather and the time of day. Smoothly blends Current towards Target, optionally picks new targets
/// on its own (dynamic weather), and drives the sky, lights, fog, ocean, precipitation and lightning.
/// Expects sibling nodes "WorldEnvironment" and "Sun".
/// </summary>
public partial class WeatherSystem : Node
{
    public static WeatherSystem Instance { get; private set; }

    [Export] public int StartPreset = 1;
    [Export] public float StartTimeOfDay = 10.5f;
    [Export] public float DayLengthMinutes = 30f;

    public WeatherState Current;
    public WeatherState Target;
    public int PresetIndex { get; private set; }
    public bool Dynamic = true;
    public bool InstantTransitions;
    /// <summary>Seconds to blend fully into a new target.</summary>
    public float TransitionSeconds = 120f;
    public float TimeOfDay;
    public bool FreezeTime;

    public float Daylight { get; private set; } = 1f;
    public Vector3 SunDirection { get; private set; } = Vector3.Up;
    public Vector3 WindVector { get; private set; }
    public bool IsSnowing => Current.Temperature < 0.5f;

    WorldEnvironment _worldEnv;
    Environment _env;
    ProceduralSkyMaterial _sky;
    DirectionalLight3D _sun, _moon, _flash;
    Precipitation _precip;
    float _holdTimer;
    float _flashTime = -1f;
    float _nextStrikeCheck;
    readonly RandomNumberGenerator _rng = new();

    public override void _EnterTree() => Instance = this;

    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
    }

    public override void _Ready()
    {
        _rng.Randomize();
        _worldEnv = GetNodeOrNull<WorldEnvironment>("../WorldEnvironment");
        _env = _worldEnv?.Environment;
        _sky = _env?.Sky?.SkyMaterial as ProceduralSkyMaterial;
        _sun = GetNodeOrNull<DirectionalLight3D>("../Sun");

        _moon = new DirectionalLight3D { Name = "Moon", LightColor = new Color(0.55f, 0.65f, 0.9f), ShadowEnabled = false, LightEnergy = 0f };
        _flash = new DirectionalLight3D { Name = "Lightning", LightColor = new Color(0.85f, 0.9f, 1f), ShadowEnabled = false, LightEnergy = 0f, Visible = false };
        AddChild(_moon);
        AddChild(_flash);

        _precip = new Precipitation { Name = "Precipitation" };
        AddChild(_precip);

        TimeOfDay = StartTimeOfDay;
        ApplyPreset(StartPreset, instant: true);
        RegisterDebug();
    }

    // ------------------------------------------------------------------ API

    public void ApplyPreset(int index, bool instant)
    {
        PresetIndex = Mathf.Clamp(index, 0, WeatherPresets.Names.Length - 1);
        var keepDir = Target.WindSpeed > 0f ? Target.WindDirection : 35f;
        var keepSwell = Target.WindSpeed > 0f ? Target.SwellDirection : 20f;
        Target = WeatherPresets.Get(PresetIndex);
        Target.WindDirection = keepDir;
        Target.SwellDirection = keepSwell;
        if (instant || InstantTransitions) Current = Target;
        _holdTimer = _rng.RandfRange(180f, 480f);
    }

    public void TriggerLightning()
    {
        _flashTime = 0f;
        var dir = new Vector3(_rng.RandfRange(-1f, 1f), _rng.RandfRange(0.4f, 1f), _rng.RandfRange(-1f, 1f)).Normalized();
        _flash.Basis = Basis.LookingAt(-dir, Vector3.Up);
        float distance = _rng.RandfRange(300f, 3500f);
        AmbientAudio.Instance?.Thunder(distance);
    }

    // ------------------------------------------------------------------ update

    public override void _Process(double delta)
    {
        float dt = (float)delta;

        if (!FreezeTime && DayLengthMinutes > 0f)
            TimeOfDay = Mathf.PosMod(TimeOfDay + dt * 24f / (DayLengthMinutes * 60f), 24f);

        if (Dynamic)
        {
            _holdTimer -= dt;
            if (_holdTimer <= 0f) PickNextWeather();
        }

        float t = InstantTransitions ? 1f : Mathf.Clamp(dt / Mathf.Max(TransitionSeconds, 0.1f) * 3f, 0f, 1f);
        Current = WeatherState.Lerp(Current, Target, t);

        var wind2 = WeatherState.CompassToXZ(Current.WindDirection);
        WindVector = new Vector3(wind2.X, 0f, wind2.Y) * Current.WindSpeed;

        UpdateOcean();
        UpdateSkyAndLights(dt);
        UpdateLightning(dt);
        _precip.Apply(Current, WindVector);
    }

    void PickNextWeather()
    {
        var options = WeatherPresets.Neighbours(PresetIndex);
        // Bias slightly towards calmer weather so storms are events, not the norm.
        int pick = options[_rng.RandiRange(0, options.Length - 1)];
        if (pick > PresetIndex && _rng.Randf() < 0.3f) pick = PresetIndex;
        ApplyPreset(pick, instant: false);
        Target.WindDirection = Mathf.PosMod(Current.WindDirection + _rng.RandfRange(-50f, 50f), 360f);
        Target.SwellDirection = Mathf.PosMod(Current.SwellDirection + _rng.RandfRange(-20f, 20f), 360f);
        DebugMenu.Notify($"Weather turning: {WeatherPresets.Names[PresetIndex]}");
    }

    void UpdateOcean()
    {
        var ocean = Ocean.Instance;
        if (ocean == null) return;
        ocean.Conditions = new SeaConditions
        {
            WindSpeed = Current.WindSpeed,
            WindDir = WeatherState.CompassToXZ(Current.WindDirection),
            SwellHeight = Current.SwellHeight,
            SwellLength = Current.SwellLength,
            SwellDir = WeatherState.CompassToXZ(Current.SwellDirection),
            Choppiness = Mathf.Lerp(0.35f, 0.9f, Mathf.SmoothStep(4f, 26f, Current.WindSpeed)),
        };
    }

    void UpdateSkyAndLights(float dt)
    {
        // Sun path: rises in the east (+X), peaks to the south (+Z) at ~47 degrees, sets in the west.
        float theta = (TimeOfDay - 6f) / 24f * Mathf.Tau;
        SunDirection = new Vector3(Mathf.Cos(theta), Mathf.Sin(theta) * 0.75f, Mathf.Sin(theta) * 0.45f + 0.2f).Normalized();
        Daylight = Mathf.SmoothStep(-0.2f, 0.16f, SunDirection.Y); // long subarctic twilight
        float golden = 1f - Mathf.SmoothStep(0.05f, 0.4f, SunDirection.Y);

        float cloud = Current.Cloudiness;
        float gloom = Mathf.Clamp(cloud * 0.6f + Current.Storm * 0.4f + Current.Precipitation * 0.2f, 0f, 1f);

        var clearTop = new Color(0.22f, 0.42f, 0.72f);
        var clearHorizon = new Color(0.62f, 0.72f, 0.82f);
        var stormTop = new Color(0.2f, 0.23f, 0.27f);
        var stormHorizon = new Color(0.42f, 0.46f, 0.5f);
        // Night stays readable (moonlit) so night trips are playable, not a black screen.
        var nightTop = new Color(0.025f, 0.04f, 0.085f);
        var nightHorizon = new Color(0.09f, 0.12f, 0.18f);
        var duskHorizon = new Color(0.95f, 0.55f, 0.35f);

        var top = clearTop.Lerp(stormTop, gloom);
        var horizon = clearHorizon.Lerp(stormHorizon, gloom);
        horizon = horizon.Lerp(duskHorizon, golden * Daylight * (1f - gloom) * 0.8f);
        top = nightTop.Lerp(top, Daylight);
        horizon = nightHorizon.Lerp(horizon, Daylight);

        if (_sky != null)
        {
            _sky.SkyTopColor = top;
            _sky.SkyHorizonColor = horizon;
            _sky.GroundHorizonColor = horizon;
            _sky.GroundBottomColor = horizon.Darkened(0.6f);
            _sky.SunAngleMax = Mathf.Lerp(30f, 8f, gloom);
        }

        if (_env != null)
        {
            _env.FogEnabled = true;
            _env.FogLightColor = horizon.Lerp(new Color(0.7f, 0.74f, 0.78f) * Mathf.Max(Daylight, 0.08f), 0.35f);
            _env.FogDensity = 0.00035f + Current.Fog * Current.Fog * 0.02f + Current.Precipitation * 0.0025f;
            _env.FogSkyAffect = Mathf.Lerp(0.15f, 1f, Mathf.Max(Current.Fog, gloom * 0.6f));
            _env.AmbientLightEnergy = Mathf.Lerp(0.45f, 1f, Daylight) * Mathf.Lerp(1f, 0.75f, gloom);
        }

        if (_sun != null)
        {
            _sun.Basis = Basis.LookingAt(-SunDirection, Vector3.Up);
            var sunColor = new Color(1f, 0.97f, 0.9f).Lerp(new Color(1f, 0.6f, 0.35f), golden);
            _sun.LightColor = sunColor.Lerp(new Color(0.75f, 0.8f, 0.88f), gloom);
            _sun.LightEnergy = Daylight * Mathf.Lerp(1.25f, 0.3f, gloom);
            _sun.Visible = _sun.LightEnergy > 0.01f;
            _sun.ShadowOpacity = Mathf.Lerp(1f, 0.35f, gloom);
        }

        var moonDir = new Vector3(-SunDirection.X, Mathf.Max(-SunDirection.Y, 0.25f), -SunDirection.Z * 0.5f).Normalized();
        _moon.Basis = Basis.LookingAt(-moonDir, Vector3.Up);
        _moon.LightEnergy = (1f - Daylight) * 0.32f * (1f - cloud * 0.6f);
        _moon.Visible = _moon.LightEnergy > 0.005f;

        Ocean.Instance?.SetLook(horizon, SunDirection, Current.Precipitation, Mathf.Max(Daylight, 0.15f));
    }

    void UpdateLightning(float dt)
    {
        if (Current.Storm > 0.25f)
        {
            _nextStrikeCheck -= dt;
            if (_nextStrikeCheck <= 0f)
            {
                _nextStrikeCheck = 1f;
                if (_rng.Randf() < Current.Storm * 0.07f) TriggerLightning();
            }
        }

        if (_flashTime < 0f) return;
        _flashTime += dt;
        // Two quick flickers then a fade.
        float e = _flashTime switch
        {
            < 0.06f => 3.5f,
            < 0.12f => 0.4f,
            < 0.2f => 2.5f,
            _ => Mathf.Max(0f, 2.5f * (1f - (_flashTime - 0.2f) / 0.35f)),
        };
        _flash.Visible = e > 0.01f;
        _flash.LightEnergy = e;
        if (_flashTime > 0.6f)
        {
            _flashTime = -1f;
            _flash.Visible = false;
        }
    }

    // ------------------------------------------------------------------ debug

    string Clock => $"{(int)TimeOfDay:00}:{(int)(TimeOfDay % 1f * 60f):00}";

    void RegisterDebug()
    {
        DebugMenu.Register(this, "Weather", p =>
        {
            p.Choice("Preset", WeatherPresets.Names, () => PresetIndex, i => ApplyPreset(i, false), applyOnAccept: true,
                description: "Left/Right to pick, Accept to blend into it (instantly if Instant transitions is on).");
            p.Toggle("Dynamic weather", () => Dynamic, v => Dynamic = v,
                "Weather drifts between presets on its own, like a real Bering Sea forecast.");
            p.Toggle("Instant transitions", () => InstantTransitions, v => InstantTransitions = v);
            p.Float("Transition time", () => TransitionSeconds, v => TransitionSeconds = v, 1f, 900f, 5f, "0", " s");
            p.Action("Force next weather change", PickNextWeather);
            p.Action("Lightning strike", TriggerLightning);
            p.Info("Now", () => $"{Current.WindSpeed:0} m/s {WeatherState.CompassName(Current.WindDirection)} · {Current.Temperature:0}°C");
        });

        DebugMenu.Register(this, "Weather/Manual", p =>
        {
            p.Float("Wind speed", () => Target.WindSpeed, v => SetManual(ref Target.WindSpeed, ref Current.WindSpeed, v), 0f, 40f, 0.5f, "0.0", " m/s");
            p.Float("Wind direction", () => Target.WindDirection, v => SetManual(ref Target.WindDirection, ref Current.WindDirection, Mathf.PosMod(v, 360f)), -1f, 361f, 5f, "0", "°");
            p.Float("Cloudiness", () => Target.Cloudiness, v => SetManual(ref Target.Cloudiness, ref Current.Cloudiness, v), 0f, 1f, 0.05f);
            p.Float("Precipitation", () => Target.Precipitation, v => SetManual(ref Target.Precipitation, ref Current.Precipitation, v), 0f, 1f, 0.05f);
            p.Float("Fog", () => Target.Fog, v => SetManual(ref Target.Fog, ref Current.Fog, v), 0f, 1f, 0.05f);
            p.Float("Storm (lightning)", () => Target.Storm, v => SetManual(ref Target.Storm, ref Current.Storm, v), 0f, 1f, 0.05f);
            p.Float("Temperature", () => Target.Temperature, v => SetManual(ref Target.Temperature, ref Current.Temperature, v), -25f, 20f, 0.5f, "0.0", "°C",
                "Below 0.5°C precipitation falls as snow.");
            p.Float("Swell height", () => Target.SwellHeight, v => SetManual(ref Target.SwellHeight, ref Current.SwellHeight, v), 0f, 10f, 0.1f, "0.0", " m");
            p.Float("Swell length", () => Target.SwellLength, v => SetManual(ref Target.SwellLength, ref Current.SwellLength, v), 20f, 300f, 5f, "0", " m");
            p.Float("Swell direction", () => Target.SwellDirection, v => SetManual(ref Target.SwellDirection, ref Current.SwellDirection, Mathf.PosMod(v, 360f)), -1f, 361f, 5f, "0", "°");
        });

        DebugMenu.Register(this, "Weather/Time of day", p =>
        {
            p.Float("Time", () => TimeOfDay, v => TimeOfDay = Mathf.PosMod(v, 24f), -0.25f, 24.25f, 0.25f, "0.00", " h");
            p.Toggle("Freeze time", () => FreezeTime, v => FreezeTime = v);
            p.Float("Day length", () => DayLengthMinutes, v => DayLengthMinutes = v, 1f, 240f, 1f, "0", " min");
            p.Action("Dawn (05:30)", () => TimeOfDay = 5.5f);
            p.Action("Noon", () => TimeOfDay = 12f);
            p.Action("Golden hour (17:15)", () => TimeOfDay = 17.25f);
            p.Action("Dusk (18:15)", () => TimeOfDay = 18.25f);
            p.Action("Midnight", () => TimeOfDay = 0f);
        });

        DebugMenu.Watch(this, "Weather", () =>
            $"{WeatherPresets.Names[PresetIndex]}  {Current.WindSpeed:0} m/s (Bft {WeatherState.Beaufort(Current.WindSpeed)})  {Clock}");
    }

    /// <summary>Manual slider edits always set the target, and jump immediately when transitions are instant.</summary>
    void SetManual(ref float target, ref float current, float value)
    {
        target = value;
        if (InstantTransitions) current = value;
        Dynamic = false;
    }
}
