using Godot;

namespace Banknote.Audio;

/// <summary>Procedural diesel thrum for a ship. 3D positioned, pitch and grit follow the throttle.</summary>
public partial class EngineAudio : AudioStreamPlayer3D
{
    const float Rate = 22050f;
    public float Throttle;
    public float Load = 1f;

    AudioStreamGeneratorPlayback _playback;
    Vector2[] _buffer = new Vector2[4096];
    float _phase, _rpm, _lp, _lp2;
    uint _seed = 0x1234567;

    public override void _Ready()
    {
        Stream = new AudioStreamGenerator { MixRate = Rate, BufferLength = 0.2f };
        UnitSize = 6f;
        MaxDistance = 90f;
        VolumeDb = -2f;
        Play();
        _playback = (AudioStreamGeneratorPlayback)GetStreamPlayback();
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
        if (_playback == null) return;
        int frames = _playback.GetFramesAvailable();
        if (frames <= 0) return;
        if (_buffer.Length < frames) _buffer = new Vector2[frames];

        float a = Mathf.Abs(Throttle);
        // Prop out of the water -> engine races.
        float targetRpm = 0.25f + a * 0.75f + (1f - Load) * a * 0.4f;
        for (int i = 0; i < frames; i++)
        {
            _rpm += (targetRpm - _rpm) * 0.00005f;
            float freq = 22f + _rpm * 38f;
            _phase += freq / Rate;
            if (_phase > 1f) _phase -= 1f;
            // Firing pulses: a sharp half-sine per cylinder stroke, plus noise for grit.
            float pulse = Mathf.Max(0f, Mathf.Sin(_phase * Mathf.Tau * 2f));
            pulse = pulse * pulse * pulse;
            float n = Noise();
            float raw = pulse * 0.9f + n * (0.12f + a * 0.2f);
            _lp += (raw - _lp) * 0.08f;
            _lp2 += (_lp - _lp2) * 0.12f;
            float s = _lp2 * (0.35f + _rpm * 0.65f);
            _buffer[i] = new Vector2(s, s);
        }
        if (frames == _buffer.Length) _playback.PushBuffer(_buffer);
        else _playback.PushBuffer(_buffer[..frames]);
    }
}
