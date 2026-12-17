using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using TaskbarStatus.Services;
using Windows.Foundation;
using Windows.UI;
using Color = Windows.UI.Color;
using Panel = Microsoft.UI.Xaml.Controls.Panel;
using Size = Windows.Foundation.Size;

namespace TaskbarStatus.UI;

/// <summary>Temperature -> color mapping chosen by the user.</summary>
public enum LavaPalette { IceToFire, Rainbow }

/// <summary>Soft = Win11 look (blurred edge + outer glow). Hard = Win10 look (crisp, solid).</summary>
public enum LavaStyle { Soft, Hard }

/// <summary>One sample of the readings that drive the lamp. Null means the sensor is unavailable.</summary>
public readonly record struct LavaFrameInput(
    double? CpuUsage,   // 0..100  -> speed / turbulence
    double? CpuTempC,   //         -> color (with GpuTempC)
    double? GpuTempC,
    double? RamUsage);  // 0..100  -> blob size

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
    private LavaPalette _palette = LavaPalette.IceToFire;

    // Smoothed values so 1 Hz sensor updates never make the lamp jump.
    private double _speed = 0.5, _turb = 0.5, _size = 1, _colorT = double.NaN;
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

    public void Apply(LavaFrameInput input, LavaStyle style, LavaPalette palette)
    {
        _target = input;
        _style = style;
        _palette = palette;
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
        var music = Audio?.Invoke();
        double volume = music?.Volume ?? 0, beat = music?.Beat ?? 0;
        double speed = music is null ? 0.35 + 1.65 * cpu : 0.25 + 2.0 * volume + 2.5 * beat;
        double turb = music is null ? 0.5 + 1.0 * cpu : 0.4 + 1.1 * volume;
        double motionEase = music is null ? ease : 1 - Math.Exp(-dt * 10.0); // music needs a quick response
        _speed += (speed - _speed) * motionEase;
        _turb += (turb - _turb) * motionEase;
        _size += (0.8 + 0.5 * ram - _size) * ease;
        _time += dt * _speed;

        double colorTarget = TempToT(_target.CpuTempC, _target.GpuTempC);
        _colorT = double.IsNaN(_colorT) ? colorTarget : _colorT + (colorTarget - _colorT) * ease;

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
                double r = (5.5 + ((i * 5) % 4) * 0.8) * 1.3 * _size * (h / 42.0) * (1 + 0.35 * beat * (i % 2 == 0 ? 1 : 0.6));
                double x = w * (i + 0.5) / BlobCount + 14 * _turb * Math.Sin(_time * 0.9 + i * 1.7);
                double y = h * 0.5 + h * 0.34 * Math.Sin(_time * 0.7 + i * 2.3) * Math.Min(1.0, 0.6 + _turb * 0.4);
                s.FillCircle((float)x, (float)y, (float)r, Shade(_colorT, i));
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

    /// <summary>0 = cool, 1 = hot. Uses the hotter available sensor; null when none (neutral).</summary>
    private static double TempToT(double? cpuC, double? gpuC)
    {
        double? t = cpuC is null ? gpuC : gpuC is null ? cpuC : Math.Max(cpuC.Value, gpuC.Value);
        return t is null ? double.NaN : Math.Clamp((t.Value - 35) / (90 - 35), 0, 1);
    }

    private Color Shade(double t, int blobIndex)
    {
        if (double.IsNaN(t)) return Color.FromArgb(255, 0x8F, 0xA3, 0xB8); // neutral: sensor unavailable
        double tt = Math.Clamp(t + (blobIndex % 3 - 1) * 0.04, 0, 1);       // slight per-blob variation
        return _palette == LavaPalette.Rainbow ? FromHsv(210 - 205 * tt, 0.75, 1.0) : Lerp(0x7F, 0xD4, 0xFF, 0xFF, 0x5A, 0x2A, tt);
    }

    private static Color Lerp(int r0, int g0, int b0, int r1, int g1, int b1, double t) =>
        Color.FromArgb(255, (byte)(r0 + (r1 - r0) * t), (byte)(g0 + (g1 - g0) * t), (byte)(b0 + (b1 - b0) * t));

    private static Color FromHsv(double hDeg, double s, double v)
    {
        double c = v * s, hp = (hDeg % 360 + 360) % 360 / 60, x = c * (1 - Math.Abs(hp % 2 - 1)), m = v - c;
        (double r, double g, double b) = (int)hp switch
        {
            0 => (c, x, 0.0), 1 => (x, c, 0.0), 2 => (0.0, c, x),
            3 => (0.0, x, c), 4 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return Color.FromArgb(255, (byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}
