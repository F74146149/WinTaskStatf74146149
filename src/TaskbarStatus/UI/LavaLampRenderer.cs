using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using TaskbarStatus.Models;
using TaskbarStatus.Services;
using Windows.Foundation;
using Windows.UI;
using Color = Windows.UI.Color;
using Panel = Microsoft.UI.Xaml.Controls.Panel;
using Size = Windows.Foundation.Size;

namespace TaskbarStatus.UI;

/// <summary>Soft = Win11 look (blurred edge + outer glow). Hard = Win10 look (crisp, solid).</summary>
public enum LavaStyle { Soft, Hard }

/// <summary>One sample of the readings that drive the lamp. Null means the sensor is unavailable.</summary>
public readonly record struct LavaFrameInput(
    double? CpuUsage,   // 0..100  -> speed / turbulence
    double? CpuTempC,
    double? GpuTempC,
    double? RamUsage,   // 0..100  -> blob size
    double? GpuUsage);  // any of these (or the volume) can drive the color

/// <summary>
/// Metaball lava lamp drawn with Win2D on a CanvasAnimatedControl (~30 FPS).
/// Pipeline: blurred blobs -> alpha threshold via LinearTransferEffect (-> glow for Soft).
/// Owns its control: attach to a host Grid, Pause when hidden, Dispose on exit.
/// </summary>
public sealed class LavaLampRenderer : IDisposable
{
    private const int BlobCount = 11;

    private readonly Panel _host;
    private CanvasAnimatedControl? _canvas;
    private CanvasRenderTarget? _blobs;
    private Size _blobsSize;

    private LavaFrameInput _target;
    private LavaStyle _style = LavaStyle.Soft;

    // one color change per blob, as positions on the color bar
    private readonly (double From, double To, double Start, double Seconds)[] _changes = new (double, double, double, double)[BlobCount];
    private readonly Random _random = new();
    private double _clock;

    // Smoothed values so 1 Hz sensor updates never make the lamp jump.
    private double _speed = 0.5, _turb = 0.5, _size = 1;
    private double _time;

    public LavaLampRenderer(Panel host)
    {
        _host = host;
        _canvas = new CanvasAnimatedControl
        {
            IsFixedTimeStep = true,
            TargetElapsedTime = TimeSpan.FromMilliseconds(33),
            ClearColor = Colors.Transparent,
        };
        _canvas.Draw += OnDraw;
        _host.Children.Add(_canvas);
    }

    /// <summary>Stop animating while the lamp is not visible (hidden module / minimized).</summary>
    public bool Paused
    {
        get => _canvas?.Paused ?? true;
        set { if (_canvas != null) _canvas.Paused = value; }
    }

    /// <summary>Color drawn behind the blobs (the frame fill). Transparent lets the frame show through.</summary>
    public Color Backdrop { get; set; } = Colors.Transparent;

    /// <summary>Inner corner radius of the frame; blobs and glow are clipped to it so nothing leaks out.</summary>
    public float CornerRadius { get; set; }

    /// <summary>While set and returning a level, the music drives the motion; hardware still drives color.</summary>
    public Func<AudioLevel?>? Audio { get; set; }

    public LavaColorBar ColorBar { get; set; } = LavaColorBar.Default;
    public LavaColorVariation Variation { get; set; } = new();

    /// <summary>Multiplier on every blob's starting size (1 = default). RAM usage and the beat still grow and shrink them on top.</summary>
    public double BubbleScale { get; set; } = 1;

    /// <summary>False: ignore the system audio and move with the hardware readings only.</summary>
    public bool FollowMusic { get; set; } = true;

    public void Apply(LavaFrameInput input, LavaStyle style)
    {
        _target = input;
        _style = style;
    }

    public void Dispose()
    {
        if (_canvas == null) return;
        _canvas.Draw -= OnDraw;
        _host.Children.Remove(_canvas);
        _canvas.RemoveFromVisualTree(); // Win2D: release the swap chain / device
        _canvas = null;
        _blobs?.Dispose();
        _blobs = null;
    }

    // ------------------------------------------------------------------ drawing

    private void OnDraw(ICanvasAnimatedControl sender, CanvasAnimatedDrawEventArgs args)
    {
        double w = sender.Size.Width, h = sender.Size.Height;
        if (w < 4 || h < 4) return;
        double dt = args.Timing.ElapsedTime.TotalSeconds;

        // Readings -> motion parameters (eased).
        double cpu = Math.Clamp((_target.CpuUsage ?? 20) / 100, 0, 1);
        double ram = Math.Clamp((_target.RamUsage ?? 50) / 100, 0, 1);
        double ease = 1 - Math.Exp(-dt * 2.0);
        var music = FollowMusic ? Audio?.Invoke() : null;
        double volume = music?.Volume ?? 0, beat = music?.Beat ?? 0;
        double speed = music is null ? 0.35 + 1.65 * cpu : 0.25 + 2.0 * volume + 2.5 * beat;
        double turb = music is null ? 0.5 + 1.0 * cpu : 0.4 + 1.1 * volume;
        double motionEase = music is null ? ease : 1 - Math.Exp(-dt * 10.0); // music needs a quick response
        _speed += (speed - _speed) * motionEase;
        _turb += (turb - _turb) * motionEase;
        _size += (0.8 + 0.5 * ram - _size) * ease;
        _time += dt * _speed;

        _clock += dt;
        var bar = ColorBar;
        var variation = Variation;
        double? reading = Reading(bar.Source, music);

        if (_blobs == null || _blobsSize.Width != w || _blobsSize.Height != h)
        {
            _blobs?.Dispose();
            _blobs = new CanvasRenderTarget(sender, (float)w, (float)h, 96, Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float, CanvasAlphaMode.Premultiplied); // float: 8-bit blur banding turns edges white
            _blobsSize = new Size(w, h);
        }

        // 1) blobs, each in a slightly different shade of the current color
        using (var s = _blobs.CreateDrawingSession())
        {
            s.Clear(Colors.Transparent);
            for (int i = 0; i < BlobCount; i++)
            {
                double r = (5.5 + ((i * 5) % 4) * 0.8) * 1.3 * BubbleScale * _size * (h / 42.0) * (1 + 0.35 * beat * (i % 2 == 0 ? 1 : 0.6));
                double x = w * (i + 0.5) / BlobCount + 14 * _turb * Math.Sin(_time * 0.9 + i * 1.7);
                double y = h * 0.5 + h * 0.34 * Math.Sin(_time * 0.7 + i * 2.3) * Math.Min(1.0, 0.6 + _turb * 0.4);
                s.FillCircle((float)x, (float)y, (float)r, Shade(bar, variation, reading, i));
            }
        }

        // 2) blur, then push alpha through a steep ramp = metaball surface
        bool soft = _style == LavaStyle.Soft;
        var blur = new GaussianBlurEffect { Source = _blobs, BlurAmount = (float)(h * 0.16), BorderMode = EffectBorderMode.Soft };
        // LinearTransferEffect un/re-premultiplies internally, so it can take the blur directly.
        var thresholded = new LinearTransferEffect
        {
            Source = blur,
            AlphaSlope = soft ? 10f : 40f,
            AlphaOffset = soft ? -4f : -19f,
            ClampOutput = true,
        };

        var ds = args.DrawingSession;
        ds.Clear(Backdrop);
        using var clip = Microsoft.Graphics.Canvas.Geometry.CanvasGeometry.CreateRoundedRectangle(ds, 0, 0, (float)w, (float)h, CornerRadius, CornerRadius);
        using var layer = ds.CreateLayer(1f, clip);
        if (soft)
        {
            // outer glow: a wider blur of the same shape, drawn underneath
            ds.DrawImage(new GaussianBlurEffect { Source = thresholded, BlurAmount = (float)(h * 0.12) }, 0, 0, new Rect(0, 0, w, h), 0.4f);
        }
        ds.DrawImage(thresholded);
    }

    // ------------------------------------------------------------------ color

    /// <summary>Null when the sensor is unavailable.</summary>
    private double? Reading(ColorSource source, AudioLevel? music) => source switch
    {
        ColorSource.CpuTemp => _target.CpuTempC,
        ColorSource.GpuTemp => _target.GpuTempC,
        ColorSource.CpuUsage => _target.CpuUsage,
        ColorSource.GpuUsage => _target.GpuUsage,
        ColorSource.RamUsage => _target.RamUsage,
        ColorSource.Volume => (music?.Volume ?? 0) * 100, // nothing playing counts as silent
        _ => _target.CpuTempC is double c ? Math.Max(c, _target.GpuTempC ?? c) : _target.GpuTempC,
    };

    private Color Shade(LavaColorBar bar, LavaColorVariation variation, double? reading, int blobIndex)
    {
        if (reading is null) return Color.FromArgb(255, 0x8F, 0xA3, 0xB8); // neutral: sensor unavailable
        double target = bar.PositionOf(reading.Value);

        ref var change = ref _changes[blobIndex];
        double progress = change.Seconds > 0 ? Math.Min(1, (_clock - change.Start) / change.Seconds) : 1;
        double current = change.Seconds > 0 ? change.From + (change.To - change.From) * progress : target;
        double moved = Math.Abs(target - change.To);
        // a new change starts when the last one finished, or at once after a big jump
        if (change.Seconds <= 0 || (moved > 0.02 && (progress >= 1 || moved > 0.25)))
            change = (current, target, _clock, variation.DrawSeconds(_random));

        double size = ((blobIndex * 5) % 4) / 3.0; // matches the radius: 0 smallest .. 1 largest
        double position = current * (1 - variation.SizeSpread) + size * variation.SizeSpread + (blobIndex % 3 - 1) * 0.04;
        return bar.At(Math.Clamp(position, 0, 1));
    }
}
