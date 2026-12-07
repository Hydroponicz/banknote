using Godot;

namespace Banknote.Weather;

/// <summary>
/// Complete description of the weather at one moment. Everything visual and physical is derived from this,
/// so it is also the only thing that needs to be networked.
/// Wind/swell directions are compass degrees the wind blows TOWARDS (0 = north/-Z, 90 = east/+X).
/// </summary>
public struct WeatherState
{
    public float WindSpeed;       // m/s
    public float WindDirection;   // deg
    public float Cloudiness;      // 0..1
    public float Precipitation;   // 0..1
    public float Fog;             // 0..1
    public float Storm;           // 0..1 lightning + darkness
    public float Temperature;     // C, below ~0.5 precipitation falls as snow
    public float SwellHeight;     // m
    public float SwellLength;     // m
    public float SwellDirection;  // deg

    public static WeatherState Lerp(in WeatherState a, in WeatherState b, float t) => new()
    {
        WindSpeed = Mathf.Lerp(a.WindSpeed, b.WindSpeed, t),
        WindDirection = Mathf.RadToDeg(Mathf.LerpAngle(Mathf.DegToRad(a.WindDirection), Mathf.DegToRad(b.WindDirection), t)),
        Cloudiness = Mathf.Lerp(a.Cloudiness, b.Cloudiness, t),
        Precipitation = Mathf.Lerp(a.Precipitation, b.Precipitation, t),
        Fog = Mathf.Lerp(a.Fog, b.Fog, t),
        Storm = Mathf.Lerp(a.Storm, b.Storm, t),
        Temperature = Mathf.Lerp(a.Temperature, b.Temperature, t),
        SwellHeight = Mathf.Lerp(a.SwellHeight, b.SwellHeight, t),
        SwellLength = Mathf.Lerp(a.SwellLength, b.SwellLength, t),
        SwellDirection = Mathf.RadToDeg(Mathf.LerpAngle(Mathf.DegToRad(a.SwellDirection), Mathf.DegToRad(b.SwellDirection), t)),
    };

    public static Vector2 CompassToXZ(float degrees)
    {
        float r = Mathf.DegToRad(degrees);
        return new Vector2(Mathf.Sin(r), -Mathf.Cos(r));
    }

    public static string CompassName(float degrees)
    {
        string[] names = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
        int i = (int)Mathf.Round(Mathf.PosMod(degrees, 360f) / 45f) % 8;
        return names[i];
    }

    /// <summary>Beaufort number for a wind speed in m/s.</summary>
    public static int Beaufort(float ms)
    {
        float[] limits = { 0.5f, 1.6f, 3.4f, 5.5f, 8f, 10.8f, 13.9f, 17.2f, 20.8f, 24.5f, 28.5f, 32.7f };
        for (int i = 0; i < limits.Length; i++) if (ms < limits[i]) return i;
        return 12;
    }
}

public static class WeatherPresets
{
    public static readonly string[] Names =
    {
        "Calm", "Fair", "Overcast", "Fog Bank", "Snow Squall", "Gale", "Storm", "Bering Bomb",
    };

    public static WeatherState Get(int index) => index switch
    {
        0 => Make(3f, 0.1f, 0f, 0.08f, 0f, 6f, 0.6f, 110f),
        1 => Make(7f, 0.3f, 0f, 0.12f, 0f, 5f, 1.0f, 120f),
        2 => Make(10f, 0.8f, 0.15f, 0.25f, 0f, 3f, 1.4f, 125f),
        3 => Make(4f, 0.7f, 0f, 0.95f, 0f, 4f, 0.8f, 110f),
        4 => Make(14f, 0.92f, 0.75f, 0.45f, 0.15f, -4f, 2.0f, 130f),
        5 => Make(19f, 0.95f, 0.6f, 0.35f, 0.35f, 2f, 3.0f, 140f),
        6 => Make(24f, 1f, 0.9f, 0.4f, 0.8f, 1f, 4.0f, 150f),
        7 => Make(30f, 1f, 1f, 0.5f, 1f, -2f, 5.5f, 170f),
        _ => Make(7f, 0.3f, 0f, 0.1f, 0f, 5f, 1f, 120f),
    };

    static WeatherState Make(float wind, float cloud, float precip, float fog, float storm, float temp, float swellH, float swellL) => new()
    {
        WindSpeed = wind, WindDirection = 35f, Cloudiness = cloud, Precipitation = precip, Fog = fog, Storm = storm,
        Temperature = temp, SwellHeight = swellH, SwellLength = swellL, SwellDirection = 20f,
    };

    /// <summary>Plausible next presets for dynamic weather (neighbours on the calm→storm scale, plus fog).</summary>
    public static int[] Neighbours(int index) => index switch
    {
        0 => new[] { 1, 3 },
        1 => new[] { 0, 2, 3 },
        2 => new[] { 1, 4, 5, 3 },
        3 => new[] { 0, 1, 2 },
        4 => new[] { 2, 5 },
        5 => new[] { 2, 4, 6 },
        6 => new[] { 5, 7 },
        7 => new[] { 6 },
        _ => new[] { 1 },
    };
}
