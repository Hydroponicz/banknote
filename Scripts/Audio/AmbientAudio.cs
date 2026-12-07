using Godot;
using Banknote.DebugTools;
using Banknote.Water;
using Banknote.Weather;

namespace Banknote.Audio;

/// <summary>
/// Procedural placeholder soundscape (wind, rain, sea wash, thunder) synthesized from filtered noise.
/// Replace with recorded loops later; the weather inputs stay the same.
/// </summary>
public partial class AmbientAudio : Node
{
    public static AmbientAudio Instance { get; private set; }

    const float Rate = 22050f;
    public float Volume = 0.8f;
    public bool Enabled = true;

    AudioStreamPlayer _player;
    AudioStreamGeneratorPlayback _playback;
    Vector2[] _buffer = new Vector2[4096];

    uint _seed = 0x9E3779B9;
    float _windL, _windR, _gust, _gustTarget, _rainLp, _seaLp, _seaLp2, _t;
    float _thunderDelay = -1f, _thunderTime = -1f, _thunderAmp, _thunderLp, _thunderLp2;
    float _wind01, _rain01, _sea01, _snow01, _muffle;

    public override void _EnterTree() => Instance = this;

    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
    }

    public override void _Ready()
    {
        var gen = new AudioStreamGenerator { MixRate = Rate, BufferLength = 0.2f };
        _player = new AudioStreamPlayer { Stream = gen, VolumeDb = -4f, Name = "AmbientPlayer" };
        AddChild(_player);
        _player.Play();
        _playback = (AudioStreamGeneratorPlayback)_player.GetStreamPlayback();

        DebugMenu.Register(this, "Audio", p =>
        {
            p.Toggle("Ambience", () => Enabled, v => Enabled = v);
            p.Float("Ambience volume", () => Volume, v => Volume = v, 0f, 2f, 0.05f);
            p.Float("Master volume (dB)", () => AudioServer.GetBusVolumeDb(0), v => AudioServer.SetBusVolumeDb(0, v), -40f, 6f, 1f, "0", " dB");
            p.Action("Thunder (near)", () => Thunder(250f));
            p.Action("Thunder (far)", () => Thunder(3000f));
        });
    }

    /// <summary>Queue a thunder clap. Sound arrives distance/343 seconds after the flash.</summary>
    public void Thunder(float distanceMeters)
    {
        _thunderDelay = distanceMeters / 343f;
        _thunderAmp = Mathf.Clamp(1.4f - distanceMeters / 3000f, 0.25f, 1.2f);
    }

    float Noise()
    {
        _seed ^= _seed << 13;
        _seed ^= _seed >> 17;
        _seed ^= _seed << 5;
        return (_seed / (float)uint.MaxValue) * 2f - 1f;
    }

    public override void _Process(double delta)
    {
        var w = WeatherSystem.Instance;
        float dt = (float)delta;
        if (w != null)
        {
            var s = w.Current;
            _wind01 = Mathf.Lerp(_wind01, Mathf.Clamp(s.WindSpeed / 30f, 0f, 1f), dt);
            float precip = Mathf.Clamp(s.Precipitation, 0f, 1f);
            _rain01 = Mathf.Lerp(_rain01, w.IsSnowing ? 0f : precip, dt);
            _snow01 = Mathf.Lerp(_snow01, w.IsSnowing ? precip : 0f, dt);
        }
        float hs = Ocean.Instance?.SignificantHeight ?? 1f;
        _sea01 = Mathf.Lerp(_sea01, Mathf.Clamp(0.25f + hs / 8f, 0f, 1f), dt);

        var cam = GetViewport().GetCamera3D();
        bool underwater = cam != null && Ocean.Instance != null && Ocean.Instance.Depth(cam.GlobalPosition) > 0.05f;
        _muffle = Mathf.Lerp(_muffle, underwater ? 1f : 0f, Mathf.Min(dt * 8f, 1f));

        if (_thunderDelay >= 0f)
        {
            _thunderDelay -= dt;
            if (_thunderDelay < 0f) _thunderTime = 0f;
        }

        Fill();
    }

    void Fill()
    {
        if (_playback == null) return;
        int frames = _playback.GetFramesAvailable();
        if (frames <= 0) return;
        if (_buffer.Length < frames) _buffer = new Vector2[frames];

        float vol = Enabled ? Volume : 0f;
        float inv = 1f / Rate;
        for (int i = 0; i < frames; i++)
        {
            _t += inv;
            float n1 = Noise(), n2 = Noise(), n3 = Noise();

            // Wind: slowly gusting low-passed noise, slightly different per ear.
            if (((int)(_t * 4f)) != ((int)((_t - inv) * 4f))) _gustTarget = 0.5f + 0.5f * Noise();
            _gust += (_gustTarget - _gust) * 0.00008f;
            float windCut = 0.004f + 0.03f * _wind01 * (0.6f + _gust * 0.6f);
            _windL += (n1 - _windL) * windCut;
            _windR += (n2 - _windR) * windCut;
            float windAmp = _wind01 * _wind01 * (0.5f + _gust) * 2.2f;

            // Rain: bright hiss. Snow: almost silent soft hiss.
            _rainLp += (n3 - _rainLp) * 0.35f;
            float rain = (n3 - _rainLp) * (_rain01 * 0.35f + _snow01 * 0.03f);

            // Sea wash: very low rumble with slow swells.
            _seaLp += (n1 - _seaLp) * 0.01f;
            _seaLp2 += (_seaLp - _seaLp2) * 0.01f;
            float swell = 0.55f + 0.45f * Mathf.Sin(_t * 0.6f) * Mathf.Sin(_t * 0.23f + 1f);
            float sea = _seaLp2 * 6f * _sea01 * swell;

            // Thunder: crack followed by long rumble.
            float thunder = 0f;
            if (_thunderTime >= 0f)
            {
                _thunderTime += inv;
                float env = Mathf.Exp(-_thunderTime * 0.9f) * Mathf.Min(_thunderTime * 20f, 1f);
                _thunderLp += (n2 - _thunderLp) * 0.02f;
                _thunderLp2 += (_thunderLp - _thunderLp2) * 0.05f;
                float crack = _thunderTime < 0.25f ? n3 * (0.25f - _thunderTime) * 2f : 0f;
                thunder = (_thunderLp2 * 9f + crack) * env * _thunderAmp;
                if (_thunderTime > 6f) _thunderTime = -1f;
            }

            float l = _windL * windAmp + rain + sea + thunder;
            float r = _windR * windAmp + rain * 0.9f + sea + thunder;
            if (_muffle > 0.01f)
            {
                l *= 1f - _muffle * 0.85f;
                r *= 1f - _muffle * 0.85f;
            }
            _buffer[i] = new Vector2(Mathf.Clamp(l * vol, -1f, 1f), Mathf.Clamp(r * vol, -1f, 1f));
        }

        if (frames == _buffer.Length) _playback.PushBuffer(_buffer);
        else _playback.PushBuffer(_buffer[..frames]);
    }
}
