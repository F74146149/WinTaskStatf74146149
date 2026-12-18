using System.Diagnostics;
using NAudio.Dsp;
using NAudio.Wave;

namespace TaskbarStatus.Services;

/// <summary>Volume and beat of what the system is playing, both 0..1. Nothing is recorded or stored.</summary>
public readonly record struct AudioLevel(float Volume, float Beat);

/// <summary>
/// A beat is an onset: the spectrum just grew clearly more than it did during the last 1.5 s, so a bass that
/// never drops still shows its kicks. No tempo is predicted, so tempo changes and stops need no special care.
/// </summary>
public sealed class AudioLevelService : IDisposable
{
    private const int FftBits = 10, FftSize = 1 << FftBits, Hop = FftSize / 2;
    private const double HistorySeconds = 1.5;
    private const float Threshold = 2f, MinGapSeconds = 0.12f; // higher threshold = only the stronger accents

    private WasapiLoopbackCapture? _capture;
    private readonly Complex[] _fft = new Complex[FftSize];
    private readonly float[] _window = new float[FftSize];
    private readonly float[] _magnitudes = new float[FftSize / 2];
    private float[] _onsets = [];
    private int _filled, _count, _next;
    private float _loudest;
    private volatile float _volume, _strength;
    private long _updated, _onsetAt;

    public bool Active => _capture != null;

    /// <summary>Capture only while something needs the levels. Follows the default output device at start.</summary>
    public void SetActive(bool active)
    {
        if (active == Active) return;
        if (!active) { Stop(); return; }
        try
        {
            var capture = new WasapiLoopbackCapture();
            if (capture.WaveFormat.BitsPerSample != 32) { capture.Dispose(); return; }
            capture.DataAvailable += OnData;
            // device unplugged or changed: drop it, the next SetActive(true) opens the new one
            capture.RecordingStopped += (s, _) => { if (ReferenceEquals(s, _capture)) Stop(); };
            _capture = capture;
            capture.StartRecording();
        }
        catch (Exception ex) // no output device: the lamp keeps following the hardware readings
        {
            Debug.WriteLine($"Audio capture failed: {ex.Message}");
            Stop();
        }
    }

    /// <summary>Safe to call from the render thread.</summary>
    public AudioLevel Read() => ReadAt(Stopwatch.GetTimestamp());

    internal AudioLevel ReadAt(long now)
    {
        // Loopback sends nothing during silence, so both values fade by age.
        float volume = _volume * MathF.Exp(-Age(Interlocked.Read(ref _updated), now) * 4);
        float beat = _strength * MathF.Exp(-Age(Interlocked.Read(ref _onsetAt), now) * 10);
        return new AudioLevel(volume, beat);
    }

    private static float Age(long since, long now) =>
        since == 0 ? 60 : MathF.Max(0, (float)Stopwatch.GetElapsedTime(since, now).TotalSeconds);

    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (sender is not WasapiLoopbackCapture capture) return;
        var samples = new WaveBuffer(e.Buffer).FloatBuffer;
        int channels = capture.WaveFormat.Channels, frames = e.BytesRecorded / 4 / channels;
        var mono = new float[frames];
        for (int i = 0; i < frames; i++)
            mono[i] = channels > 1 ? (samples[i * channels] + samples[i * channels + 1]) / 2 : samples[i * channels];
        Process(mono, capture.WaveFormat.SampleRate, Stopwatch.GetTimestamp());
    }

    /// <param name="now">Stopwatch time of the last sample.</param>
    internal void Process(ReadOnlySpan<float> mono, int rate, long now)
    {
        int length = (int)(HistorySeconds * rate / Hop);
        if (_onsets.Length != length) { _onsets = new float[length]; _count = _next = 0; }

        for (int i = 0; i < mono.Length; i++)
        {
            _window[_filled++] = mono[i];
            if (_filled < FftSize) continue;
            Analyze(now - (long)((mono.Length - 1 - i) / (double)rate * Stopwatch.Frequency));
            Array.Copy(_window, Hop, _window, 0, Hop);
            _filled = Hop;
        }
    }

    private void Analyze(long time)
    {
        float power = 0;
        for (int i = 0; i < FftSize; i++)
        {
            power += _window[i] * _window[i];
            _fft[i].X = _window[i] * (float)FastFourierTransform.HannWindow(i, FftSize);
            _fft[i].Y = 0;
        }
        FastFourierTransform.FFT(true, FftBits, _fft);

        float onset = 0;
        for (int i = 1; i < FftSize / 2; i++)
        {
            float m = MathF.Log(1 + 1000 * MathF.Sqrt(_fft[i].X * _fft[i].X + _fft[i].Y * _fft[i].Y));
            onset += MathF.Max(0, m - _magnitudes[i]) * (i <= 4 ? 4 : 1); // kicks (below ~200 Hz) weigh more
            _magnitudes[i] = m;
        }

        // Relative to the recent loudest part, so the player's volume slider does not matter much.
        float rms = MathF.Sqrt(power / FftSize);
        _loudest = MathF.Max(MathF.Max(rms, _loudest * 0.998f), 0.02f);
        _volume = Math.Clamp(rms / _loudest, 0, 1);
        Interlocked.Exchange(ref _updated, time);

        if (_count > 20)
        {
            float mean = 0, square = 0;
            for (int i = 0; i < _count; i++) { mean += _onsets[i]; square += _onsets[i] * _onsets[i]; }
            mean /= _count;
            float deviation = MathF.Sqrt(MathF.Max(0, square / _count - mean * mean));
            if (rms > 0.01f && onset > mean + Threshold * deviation && Age(_onsetAt, time) > MinGapSeconds)
            {
                _strength = Math.Clamp((onset - mean) / (3 * deviation + 0.001f), 0.45f, 1);
                Interlocked.Exchange(ref _onsetAt, time);
            }
        }

        _onsets[_next] = onset;
        _next = (_next + 1) % _onsets.Length;
        _count = Math.Min(_count + 1, _onsets.Length);
    }

    private void Stop()
    {
        var capture = _capture;
        _capture = null;
        _volume = _strength = 0;
        _count = _next = _filled = 0;
        if (capture == null) return;
        capture.DataAvailable -= OnData;
        try { capture.Dispose(); }
        catch (Exception ex) { Debug.WriteLine($"Audio capture dispose failed: {ex.Message}"); }
    }

    public void Dispose() => Stop();
}
