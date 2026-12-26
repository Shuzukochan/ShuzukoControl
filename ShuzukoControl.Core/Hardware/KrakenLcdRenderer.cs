using ShuzukoControl.Core.Models;
using SkiaSharp;

namespace ShuzukoControl.Core.Hardware;

/// <summary>
/// Renders 12+ NZXT CAM-style 640x640 circular LCD templates for Kraken Elite 360 RGB.
/// Supports smooth interactive Zoom (0.5x..3.5x) & Drag-Pan (OffsetX/Y) for ANY custom Image or Animated GIF!
/// </summary>
public static class KrakenLcdRenderer
{
    public const int Resolution = 640;

    private static readonly object _gifLock = new();
    private static string _cachedMediaPath = string.Empty;
    private static List<SKBitmap> _cachedSourceFrames = new();
    private static int _gifFrameIndex = 0;

    public static bool HasAnimatedGifLoaded(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        return path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);
    }

    public static SKBitmap RenderFrame(KrakenLcdConfig config, HardwareTelemetry telemetry, bool advanceGifFrame = false)
    {
        var bmp = new SKBitmap(Resolution, Resolution, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);

        var bgCol = ParseColor(config.BackgroundHex, new SKColor(11, 13, 20));
        var accent1 = ParseColor(config.PrimaryAccentHex, new SKColor(139, 92, 246));
        var accent2 = ParseColor(config.SecondaryAccentHex, new SKColor(236, 72, 153));
        var textCol = ParseColor(config.TextHex, new SKColor(248, 250, 252));

        canvas.Clear(bgCol);

        // Layer 1: Custom Background Image / GIF with live Zoom & Pan!
        bool hasBgMedia = TryDrawBackgroundMedia(canvas, config, advanceGifFrame);
        if (hasBgMedia && config.Mode != KrakenLcdDisplayMode.MediaOnly)
        {
            byte dimAlpha = (byte)Math.Clamp((int)Math.Round(config.BackgroundDimPercent / 100.0 * 255.0), 0, 220);
            if (dimAlpha > 0)
            {
                using var scrim = new SKPaint { Color = new SKColor(0, 0, 0, dimAlpha) };
                canvas.DrawRect(0, 0, Resolution, Resolution, scrim);
            }
        }

        // Layer 2: Selected Telemetry Overlay Template
        var m1 = FormatMetric(config.PrimaryMetric, telemetry);
        var m2 = FormatMetric(config.SecondaryMetric, telemetry);

        switch (config.Mode)
        {
            // === Ultra-Clean Pure NZXT Minimalist Styles (No Boxes, No Rings) ===
            case KrakenLcdDisplayMode.PureDualHorizontal:
                DrawPureDualHorizontal(canvas, m1, m2, textCol);
                break;
            case KrakenLcdDisplayMode.PureSingleBig:
                DrawPureSingleBig(canvas, m1, textCol);
                break;
            case KrakenLcdDisplayMode.PureDualVertical:
                DrawPureDualVertical(canvas, m1, m2, textCol);
                break;
            case KrakenLcdDisplayMode.PureTripleClean:
                DrawPureTripleClean(canvas, m1, m2, FormatMetric(LcdMetricKind.LiquidTemp, telemetry), textCol);
                break;
            case KrakenLcdDisplayMode.PureBottomClean:
                DrawPureBottomClean(canvas, m1, m2, textCol);
                break;

            // === Infographic & Decorative Templates ===
            case KrakenLcdDisplayMode.DualInfographic:
                DrawDualInfographic(canvas, telemetry, accent1, accent2, textCol, hasBgMedia);
                break;
            case KrakenLcdDisplayMode.SideBySideDual:
                DrawSideBySideDual(canvas, telemetry, accent1, accent2, textCol, hasBgMedia);
                break;
            case KrakenLcdDisplayMode.TripleInfographic:
                DrawTripleInfographic(canvas, telemetry, accent1, accent2, textCol, hasBgMedia);
                break;
            case KrakenLcdDisplayMode.BottomPill:
                DrawBottomPillOverlay(canvas, telemetry, accent1, accent2, textCol);
                break;
            case KrakenLcdDisplayMode.TopBottomMinimal:
                DrawTopBottomOverlay(canvas, telemetry, accent1, accent2, textCol);
                break;
            case KrakenLcdDisplayMode.CornerHud:
                DrawCornerHud(canvas, telemetry, accent1, accent2, textCol);
                break;
            case KrakenLcdDisplayMode.NeonCyberRing:
                DrawNeonCyberRing(canvas, telemetry, accent1, accent2, textCol, hasBgMedia);
                break;
            case KrakenLcdDisplayMode.UltraWhiteCard:
                DrawUltraWhiteCard(canvas, telemetry, accent1, accent2);
                break;
            case KrakenLcdDisplayMode.ClockAndTemps:
                DrawClockAndTemps(canvas, telemetry, accent1, accent2, textCol, hasBgMedia);
                break;
            case KrakenLcdDisplayMode.AnalogClockHud:
                DrawAnalogClockHud(canvas, telemetry, accent1, accent2, textCol, hasBgMedia);
                break;
            case KrakenLcdDisplayMode.MinimalRing:
            case KrakenLcdDisplayMode.LiquidNative:
                DrawMinimalRing(canvas, telemetry, accent1, accent2, textCol, hasBgMedia);
                break;
            case KrakenLcdDisplayMode.MediaOnly:
                if (!hasBgMedia)
                    DrawDualInfographic(canvas, telemetry, accent1, accent2, textCol, false);
                break;
        }

        return bmp;
    }

    private static bool TryDrawBackgroundMedia(SKCanvas canvas, KrakenLcdConfig config, bool advanceFrame)
    {
        string path = config.CustomMediaPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;

        lock (_gifLock)
        {
            try
            {
                if (!string.Equals(_cachedMediaPath, path, StringComparison.OrdinalIgnoreCase) || _cachedSourceFrames.Count == 0)
                {
                    foreach (var old in _cachedSourceFrames) old.Dispose();
                    _cachedSourceFrames.Clear();
                    _gifFrameIndex = 0;
                    _cachedMediaPath = path;

                    using var stream = File.OpenRead(path);
                    using var codec = SKCodec.Create(stream);
                    if (codec != null && codec.FrameCount > 1)
                    {
                        int maxFrames = Math.Min(codec.FrameCount, 48);
                        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
                        for (int f = 0; f < maxFrames; f++)
                        {
                            using var raw = new SKBitmap(info);
                            codec.GetPixels(info, raw.GetPixels(), new SKCodecOptions(f));
                            _cachedSourceFrames.Add(FitMaxDimension(raw, 1024));
                        }
                    }
                    else
                    {
                        using var single = SKBitmap.Decode(path);
                        if (single != null)
                            _cachedSourceFrames.Add(FitMaxDimension(single, 1280));
                    }
                }

                if (_cachedSourceFrames.Count == 0) return false;
                if (advanceFrame && _cachedSourceFrames.Count > 1)
                    _gifFrameIndex = (_gifFrameIndex + 1) % _cachedSourceFrames.Count;

                var src = _cachedSourceFrames[_gifFrameIndex % _cachedSourceFrames.Count];
                if (src.Width <= 0 || src.Height <= 0) return false;

                // Cover-fit scale * user zoom + user drag pan offset
                float baseScale = Math.Max((float)Resolution / src.Width, (float)Resolution / src.Height);
                float scale = baseScale * (float)Math.Clamp(config.MediaZoom, 0.4, 4.0);
                float drawW = src.Width * scale;
                float drawH = src.Height * scale;
                float dx = (Resolution - drawW) / 2f + (float)(config.MediaOffsetX * (Resolution / 2.0));
                float dy = (Resolution - drawH) / 2f + (float)(config.MediaOffsetY * (Resolution / 2.0));

                using var paint = new SKPaint { IsAntialias = true };
                canvas.DrawBitmap(src, new SKRect(dx, dy, dx + drawW, dy + drawH), paint);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private static SKBitmap FitMaxDimension(SKBitmap src, int maxDim)
    {
        if (src.Width <= maxDim && src.Height <= maxDim)
            return src.Copy();

        float ratio = Math.Min((float)maxDim / src.Width, (float)maxDim / src.Height);
        int w = Math.Max(1, (int)Math.Round(src.Width * ratio));
        int h = Math.Max(1, (int)Math.Round(src.Height * ratio));
        var dst = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var c = new SKCanvas(dst);
        using var p = new SKPaint { IsAntialias = true };
        c.DrawBitmap(src, new SKRect(0, 0, w, h), p);
        return dst;
    }

    public static (string Label, string Value) FormatMetric(LcdMetricKind kind, HardwareTelemetry t) => kind switch
    {
        LcdMetricKind.CpuTemp => ("CPU", $"{Math.Round(t.CpuTempC)}°"),
        LcdMetricKind.GpuTemp => ("GPU", $"{Math.Round(t.GpuTempC)}°"),
        LcdMetricKind.LiquidTemp => ("LIQUID", $"{Math.Round(t.LiquidTempC)}°"),
        LcdMetricKind.CpuLoad => ("CPU", $"{Math.Round(t.CpuLoadPercent)}%"),
        LcdMetricKind.GpuLoad => ("GPU", $"{Math.Round(t.GpuLoadPercent)}%"),
        LcdMetricKind.CpuPower => ("CPU W", $"{Math.Round(t.CpuPowerWatts)}W"),
        LcdMetricKind.GpuPower => ("GPU W", $"{Math.Round(t.GpuPowerWatts)}W"),
        LcdMetricKind.CpuClock => ("CPU", t.CpuClockMhz >= 1000 ? $"{t.CpuClockMhz / 1000f:0.0}G" : $"{Math.Round(t.CpuClockMhz)}"),
        LcdMetricKind.GpuClock => ("GPU MHz", $"{Math.Round(t.GpuClockMhz)}"),
        LcdMetricKind.GpuVram => ("VRAM", $"{t.GpuVramUsedGb:0.0}G"),
        LcdMetricKind.RamLoad => ("RAM", $"{Math.Round(t.RamLoadPercent)}%"),
        LcdMetricKind.PumpRpm => ("PUMP", $"{t.KrakenPumpRpm}"),
        LcdMetricKind.RadFanRpm => ("FAN", $"{t.KrakenFanRpm}"),
        LcdMetricKind.ClockTime => (DateTime.Now.ToString("dd MMM").ToUpperInvariant(), DateTime.Now.ToString("HH:mm")),
        _ => ("CPU", $"{Math.Round(t.CpuTempC)}°")
    };

    // === ULTRA-CLEAN PURE MINIMALIST NZXT CAM STYLES (ZERO BOXES, ZERO RINGS) ===

    // Exact match to NZXT CAM Pure Dual over Photo/GIF!
    private static void DrawPureDualHorizontal(SKCanvas canvas, (string Label, string Value) m1, (string Label, string Value) m2, SKColor text)
    {
        float valSize = (m1.Value.Length > 4 || m2.Value.Length > 4) ? 86 : 112;
        DrawCenteredText(canvas, m1.Value, 200, 336, valSize, text, SKFontStyleWeight.Bold, true);
        DrawCenteredText(canvas, m1.Label, 200, 412, 38, text.WithAlpha(240), SKFontStyleWeight.Bold, true);

        DrawCenteredText(canvas, m2.Value, 440, 336, valSize, text, SKFontStyleWeight.Bold, true);
        DrawCenteredText(canvas, m2.Label, 440, 412, 38, text.WithAlpha(240), SKFontStyleWeight.Bold, true);
    }

    // Pure Single Giant Stat
    private static void DrawPureSingleBig(SKCanvas canvas, (string Label, string Value) m1, SKColor text)
    {
        float valSize = m1.Value.Length > 4 ? 128 : 172;
        DrawCenteredText(canvas, m1.Value, 320, 362, valSize, text, SKFontStyleWeight.Bold, true);
        DrawCenteredText(canvas, m1.Label, 320, 445, 42, text.WithAlpha(235), SKFontStyleWeight.Bold, true);
    }

    // Pure Dual Stacked Vertically (No Boxes)
    private static void DrawPureDualVertical(SKCanvas canvas, (string Label, string Value) m1, (string Label, string Value) m2, SKColor text)
    {
        DrawCenteredText(canvas, m1.Label, 320, 165, 32, text.WithAlpha(220), SKFontStyleWeight.Bold, true);
        DrawCenteredText(canvas, m1.Value, 320, 272, 114, text, SKFontStyleWeight.Bold, true);

        DrawCenteredText(canvas, m2.Label, 320, 385, 32, text.WithAlpha(220), SKFontStyleWeight.Bold, true);
        DrawCenteredText(canvas, m2.Value, 320, 492, 114, text, SKFontStyleWeight.Bold, true);
    }

    // Pure Triple Clean (No Boxes)
    private static void DrawPureTripleClean(SKCanvas canvas, (string Label, string Value) m1, (string Label, string Value) m2, (string Label, string Value) m3, SKColor text)
    {
        DrawCenteredText(canvas, m1.Value, 205, 290, 96, text, SKFontStyleWeight.Bold, true);
        DrawCenteredText(canvas, m1.Label, 205, 344, 30, text.WithAlpha(235), SKFontStyleWeight.Bold, true);

        DrawCenteredText(canvas, m2.Value, 435, 290, 96, text, SKFontStyleWeight.Bold, true);
        DrawCenteredText(canvas, m2.Label, 435, 344, 30, text.WithAlpha(235), SKFontStyleWeight.Bold, true);

        DrawCenteredText(canvas, m3.Value, 320, 476, 78, text, SKFontStyleWeight.Bold, true);
        DrawCenteredText(canvas, m3.Label, 320, 520, 26, text.WithAlpha(225), SKFontStyleWeight.Bold, true);
    }

    // Pure Bottom Minimal (No box, keeps entire portrait center 100% unobstructed!)
    private static void DrawPureBottomClean(SKCanvas canvas, (string Label, string Value) m1, (string Label, string Value) m2, SKColor text)
    {
        DrawCenteredText(canvas, $"{m1.Label} {m1.Value}    {m2.Label} {m2.Value}", 320, 528, 46, text, SKFontStyleWeight.Bold, true);
    }

    // 1. NZXT CAM Classic Dual Temps
    private static void DrawDualInfographic(SKCanvas canvas, HardwareTelemetry t, SKColor c1, SKColor c2, SKColor text, bool shadow)
    {
        float cx = 320, cy = 320;
        var rect = new SKRect(34, 34, 606, 606);

        using var track = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 22, Color = text.WithAlpha(32), IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        canvas.DrawArc(rect, 115, 130, false, track);
        canvas.DrawArc(rect, -65, 130, false, track);

        float cpuPct = Math.Clamp((t.CpuTempC - 20f) / 75f, 0.05f, 1f);
        using (var p = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 24, Color = c1, IsAntialias = true, StrokeCap = SKStrokeCap.Round })
            canvas.DrawArc(rect, 245 - 130 * cpuPct, 130 * cpuPct, false, p);

        float gpuPct = Math.Clamp((t.GpuTempC - 20f) / 70f, 0.05f, 1f);
        using (var p = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 24, Color = c2, IsAntialias = true, StrokeCap = SKStrokeCap.Round })
            canvas.DrawArc(rect, 65 - 130 * gpuPct, 130 * gpuPct, false, p);

        using (var div = new SKPaint { Color = text.WithAlpha(55), StrokeWidth = 2, IsAntialias = true })
            canvas.DrawLine(160, cy, 480, cy, div);

        DrawCenteredText(canvas, "CPU", cx, 168, 30, c1, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{Math.Round(t.CpuTempC)}°", cx, 278, 114, text, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, "GPU", cx, 378, 30, c2, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{Math.Round(t.GpuTempC)}°", cx, 488, 114, text, SKFontStyleWeight.Bold, shadow);

        if (t.LiquidTempC > 0)
            DrawCenteredText(canvas, $"LIQUID {t.LiquidTempC:0.0}°C", cx, 560, 22, text.WithAlpha(200), SKFontStyleWeight.SemiBold, shadow);
    }

    // 2. Side-by-Side Split Dual (Left CPU | Right GPU)
    private static void DrawSideBySideDual(SKCanvas canvas, HardwareTelemetry t, SKColor c1, SKColor c2, SKColor text, bool shadow)
    {
        var leftRing = new SKRect(56, 175, 296, 415);
        var rightRing = new SKRect(344, 175, 584, 415);
        using var tr = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 14, Color = text.WithAlpha(30), IsAntialias = true };
        canvas.DrawOval(leftRing, tr);
        canvas.DrawOval(rightRing, tr);

        float cpuPct = Math.Clamp((t.CpuTempC - 20f) / 75f, 0.06f, 1f);
        using (var p = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 16, Color = c1, IsAntialias = true, StrokeCap = SKStrokeCap.Round })
            canvas.DrawArc(leftRing, -90, 360 * cpuPct, false, p);

        float gpuPct = Math.Clamp((t.GpuTempC - 20f) / 70f, 0.06f, 1f);
        using (var p = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 16, Color = c2, IsAntialias = true, StrokeCap = SKStrokeCap.Round })
            canvas.DrawArc(rightRing, -90, 360 * gpuPct, false, p);

        DrawCenteredText(canvas, "CPU", 176, 252, 26, c1, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{Math.Round(t.CpuTempC)}°", 176, 336, 78, text, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{Math.Round(t.CpuLoadPercent)}%", 176, 376, 22, text.WithAlpha(185), SKFontStyleWeight.Medium, shadow);

        DrawCenteredText(canvas, "GPU", 464, 252, 26, c2, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{Math.Round(t.GpuTempC)}°", 464, 336, 78, text, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{Math.Round(t.GpuLoadPercent)}%", 464, 376, 22, text.WithAlpha(185), SKFontStyleWeight.Medium, shadow);

        // Top time + bottom liquid pill
        DrawCenteredText(canvas, DateTime.Now.ToString("HH:mm"), 320, 125, 36, text.WithAlpha(220), SKFontStyleWeight.SemiBold, shadow);
        DrawCenteredText(canvas, $"LIQUID {t.LiquidTempC:0.0}°C  •  {t.KrakenPumpRpm} RPM", 320, 505, 24, new SKColor(56, 189, 248), SKFontStyleWeight.SemiBold, shadow);
    }

    // 3. Triple Infographic
    private static void DrawTripleInfographic(SKCanvas canvas, HardwareTelemetry t, SKColor c1, SKColor c2, SKColor text, bool shadow)
    {
        var c3 = new SKColor(56, 189, 248);
        var outer = new SKRect(26, 26, 614, 614);
        using var ring = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 14, Shader = SKShader.CreateSweepGradient(new SKPoint(320, 320), new[] { c1, c2, c3, c1 }), IsAntialias = true };
        canvas.DrawOval(outer, ring);

        DrawCenteredText(canvas, "CPU", 205, 195, 28, c1, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{Math.Round(t.CpuTempC)}°", 205, 290, 92, text, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{Math.Round(t.CpuLoadPercent)}%", 205, 330, 22, text.WithAlpha(185), SKFontStyleWeight.Medium, shadow);

        DrawCenteredText(canvas, "GPU", 435, 195, 28, c2, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{Math.Round(t.GpuTempC)}°", 435, 290, 92, text, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{Math.Round(t.GpuLoadPercent)}%", 435, 330, 22, text.WithAlpha(185), SKFontStyleWeight.Medium, shadow);

        using var div = new SKPaint { Color = text.WithAlpha(55), StrokeWidth = 2, IsAntialias = true };
        canvas.DrawLine(320, 155, 320, 345, div);
        canvas.DrawLine(120, 372, 520, 372, div);

        DrawCenteredText(canvas, "LIQUID", 320, 422, 26, c3, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{t.LiquidTempC:0.0}°", 320, 512, 84, text, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"PUMP {t.KrakenPumpRpm} RPM", 320, 558, 22, text.WithAlpha(195), SKFontStyleWeight.SemiBold, shadow);
    }

    // 4. Bottom Glass Pill
    private static void DrawBottomPillOverlay(SKCanvas canvas, HardwareTelemetry t, SKColor c1, SKColor c2, SKColor text)
    {
        var pillRect = new SKRoundRect(new SKRect(86, 445, 554, 555), 55, 55);
        using (var bg = new SKPaint { Color = new SKColor(10, 12, 20, 195), IsAntialias = true })
            canvas.DrawRoundRect(pillRect, bg);
        using (var border = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 3, Shader = SKShader.CreateLinearGradient(new SKPoint(86, 500), new SKPoint(554, 500), new[] { c1, c2 }, SKShaderTileMode.Clamp), IsAntialias = true })
            canvas.DrawRoundRect(pillRect, border);

        DrawCenteredText(canvas, "CPU", 178, 482, 20, c1, SKFontStyleWeight.Bold, false);
        DrawCenteredText(canvas, $"{Math.Round(t.CpuTempC)}°", 178, 534, 46, text, SKFontStyleWeight.Bold, false);

        DrawCenteredText(canvas, "GPU", 320, 482, 20, c2, SKFontStyleWeight.Bold, false);
        DrawCenteredText(canvas, $"{Math.Round(t.GpuTempC)}°", 320, 534, 46, text, SKFontStyleWeight.Bold, false);

        DrawCenteredText(canvas, "H2O", 462, 482, 20, new SKColor(56, 189, 248), SKFontStyleWeight.Bold, false);
        DrawCenteredText(canvas, $"{Math.Round(t.LiquidTempC)}°", 462, 534, 46, text, SKFontStyleWeight.Bold, false);
    }

    // 5. Top & Bottom Minimal Pills
    private static void DrawTopBottomOverlay(SKCanvas canvas, HardwareTelemetry t, SKColor c1, SKColor c2, SKColor text)
    {
        var topPill = new SKRoundRect(new SKRect(185, 68, 455, 152), 42, 42);
        var botPill = new SKRoundRect(new SKRect(185, 488, 455, 572), 42, 42);
        using var bg = new SKPaint { Color = new SKColor(10, 12, 20, 185), IsAntialias = true };
        canvas.DrawRoundRect(topPill, bg);
        canvas.DrawRoundRect(botPill, bg);

        using (var b1 = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 3, Color = c1, IsAntialias = true })
            canvas.DrawRoundRect(topPill, b1);
        using (var b2 = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 3, Color = c2, IsAntialias = true })
            canvas.DrawRoundRect(botPill, b2);

        DrawCenteredText(canvas, $"CPU  {Math.Round(t.CpuTempC)}°C", 320, 124, 40, text, SKFontStyleWeight.Bold, false);
        DrawCenteredText(canvas, $"GPU  {Math.Round(t.GpuTempC)}°C", 320, 544, 40, text, SKFontStyleWeight.Bold, false);
    }

    // 6. Ultra-Minimal Floating Arc HUD (Zero heavy boxes — shows maximum image/GIF!)
    private static void DrawCornerHud(SKCanvas canvas, HardwareTelemetry t, SKColor c1, SKColor c2, SKColor text)
    {
        // Soft bottom vignette gradient so white numbers float cleanly over any image
        using var vig = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(320, 410), new SKPoint(320, 640),
                new[] { new SKColor(0, 0, 0, 0), new SKColor(0, 0, 0, 210) },
                SKShaderTileMode.Clamp)
        };
        canvas.DrawRect(0, 410, 640, 230, vig);

        // Thin glowing outer ring
        using var rim = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 6,
            Shader = SKShader.CreateSweepGradient(new SKPoint(320, 320), new[] { c1, c2, c1 }),
            IsAntialias = true
        };
        canvas.DrawOval(new SKRect(14, 14, 626, 626), rim);

        DrawCenteredText(canvas, $"CPU {Math.Round(t.CpuTempC)}°   •   GPU {Math.Round(t.GpuTempC)}°", 320, 530, 42, text, SKFontStyleWeight.Bold, true);
        DrawCenteredText(canvas, $"LIQUID {t.LiquidTempC:0.0}°C", 320, 574, 24, c1, SKFontStyleWeight.SemiBold, true);
    }

    // 7. Segmented Cyberpunk Neon Ring
    private static void DrawNeonCyberRing(SKCanvas canvas, HardwareTelemetry t, SKColor c1, SKColor c2, SKColor text, bool shadow)
    {
        // 36 radial segmented ticks around perimeter
        using var tickOff = new SKPaint { Color = text.WithAlpha(38), StrokeWidth = 6, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        using var tickOn1 = new SKPaint { Color = c1, StrokeWidth = 7, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        using var tickOn2 = new SKPaint { Color = c2, StrokeWidth = 7, IsAntialias = true, StrokeCap = SKStrokeCap.Round };

        int cpuTicks = (int)Math.Clamp((t.CpuTempC - 20f) / 75f * 18, 1, 18);
        int gpuTicks = (int)Math.Clamp((t.GpuTempC - 20f) / 70f * 18, 1, 18);

        for (int i = 0; i < 36; i++)
        {
            double deg = -90 + i * 10;
            double rad = deg * Math.PI / 180.0;
            float x1 = 320 + (float)(262 * Math.Cos(rad));
            float y1 = 320 + (float)(262 * Math.Sin(rad));
            float x2 = 320 + (float)(296 * Math.Cos(rad));
            float y2 = 320 + (float)(296 * Math.Sin(rad));

            SKPaint paint = tickOff;
            if (i < 18 && i < gpuTicks) paint = tickOn2;
            else if (i >= 18 && (35 - i) < cpuTicks) paint = tickOn1;
            canvas.DrawLine(x1, y1, x2, y2, paint);
        }

        // Center HUD framing lines
        using var hudLine = new SKPaint { Color = c1.WithAlpha(140), StrokeWidth = 2, IsAntialias = true };
        canvas.DrawLine(150, 215, 490, 215, hudLine);
        canvas.DrawLine(150, 425, 490, 425, hudLine);

        DrawCenteredText(canvas, "SHUZUKO // RIG", 320, 178, 22, c2, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{Math.Round(t.CpuTempC)}°", 215, 340, 96, text, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, "CPU", 215, 385, 24, c1, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{Math.Round(t.GpuTempC)}°", 425, 340, 96, text, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, "GPU", 425, 385, 24, c2, SKFontStyleWeight.Bold, shadow);

        DrawCenteredText(canvas, $"H2O {t.LiquidTempC:0.0}°C  |  PUMP {t.KrakenPumpRpm}  |  FAN {t.KrakenFanRpm}", 320, 480, 20, text.WithAlpha(210), SKFontStyleWeight.SemiBold, shadow);
    }

    // 8. Ultra White Pastel Frosted Glass Card (Matches White Case + RTX 5060 Ti Ultra W!)
    private static void DrawUltraWhiteCard(SKCanvas canvas, HardwareTelemetry t, SKColor c1, SKColor c2)
    {
        var card = new SKRoundRect(new SKRect(104, 154, 536, 486), 44, 44);
        using (var bg = new SKPaint { Color = new SKColor(255, 255, 255, 218), IsAntialias = true })
            canvas.DrawRoundRect(card, bg);
        using (var border = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 5, Shader = SKShader.CreateLinearGradient(new SKPoint(104, 154), new SKPoint(536, 486), new[] { c1, c2 }, SKShaderTileMode.Clamp), IsAntialias = true })
            canvas.DrawRoundRect(card, border);

        var darkText = new SKColor(30, 27, 46);
        var muted = new SKColor(100, 94, 120);

        DrawCenteredText(canvas, "SHUZUKO ULTRA", 320, 208, 22, c2, SKFontStyleWeight.Bold, false);

        DrawCenteredText(canvas, "CPU", 215, 265, 24, c1, SKFontStyleWeight.Bold, false);
        DrawCenteredText(canvas, $"{Math.Round(t.CpuTempC)}°", 215, 355, 86, darkText, SKFontStyleWeight.Bold, false);

        DrawCenteredText(canvas, "GPU", 425, 265, 24, c2, SKFontStyleWeight.Bold, false);
        DrawCenteredText(canvas, $"{Math.Round(t.GpuTempC)}°", 425, 355, 86, darkText, SKFontStyleWeight.Bold, false);

        using var sep = new SKPaint { Color = new SKColor(220, 210, 238), StrokeWidth = 2 };
        canvas.DrawLine(320, 240, 320, 372, sep);

        DrawCenteredText(canvas, $"LIQUID {t.LiquidTempC:0.0}°C   •   {t.KrakenPumpRpm} RPM", 320, 442, 24, muted, SKFontStyleWeight.SemiBold, false);
    }

    // 9. Digital Clock + Temps
    private static void DrawClockAndTemps(SKCanvas canvas, HardwareTelemetry t, SKColor c1, SKColor c2, SKColor text, bool shadow)
    {
        var rect = new SKRect(34, 34, 606, 606);
        using var ring = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 10, Color = c1.WithAlpha(180), IsAntialias = true };
        canvas.DrawOval(rect, ring);

        var now = DateTime.Now;
        DrawCenteredText(canvas, now.ToString("ddd, dd MMM").ToUpperInvariant(), 320, 200, 28, c2, SKFontStyleWeight.SemiBold, shadow);
        DrawCenteredText(canvas, now.ToString("HH:mm"), 320, 348, 140, text, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"CPU {Math.Round(t.CpuTempC)}°   •   GPU {Math.Round(t.GpuTempC)}°   •   H2O {Math.Round(t.LiquidTempC)}°",
            320, 452, 26, text.WithAlpha(225), SKFontStyleWeight.SemiBold, shadow);
    }

    // 10. Minimalist Analog Clock + Temps
    private static void DrawAnalogClockHud(SKCanvas canvas, HardwareTelemetry t, SKColor c1, SKColor c2, SKColor text, bool shadow)
    {
        // 12 hour markers
        for (int i = 0; i < 12; i++)
        {
            double rad = (-90 + i * 30) * Math.PI / 180.0;
            bool major = i % 3 == 0;
            float r1 = major ? 250f : 268f;
            float r2 = 292f;
            using var p = new SKPaint { Color = major ? c1 : text.WithAlpha(130), StrokeWidth = major ? 8 : 4, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
            canvas.DrawLine(320 + (float)(r1 * Math.Cos(rad)), 320 + (float)(r1 * Math.Sin(rad)),
                            320 + (float)(r2 * Math.Cos(rad)), 320 + (float)(r2 * Math.Sin(rad)), p);
        }

        // Sub-badges for CPU & GPU
        DrawCenteredText(canvas, $"CPU {Math.Round(t.CpuTempC)}°", 210, 430, 28, c1, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"GPU {Math.Round(t.GpuTempC)}°", 430, 430, 28, c2, SKFontStyleWeight.Bold, shadow);

        var now = DateTime.Now;
        double hourAng = (-90 + ((now.Hour % 12) + now.Minute / 60.0) * 30) * Math.PI / 180.0;
        double minAng = (-90 + now.Minute * 6) * Math.PI / 180.0;

        using (var hp = new SKPaint { Color = text, StrokeWidth = 14, IsAntialias = true, StrokeCap = SKStrokeCap.Round })
            canvas.DrawLine(320, 320, 320 + (float)(150 * Math.Cos(hourAng)), 320 + (float)(150 * Math.Sin(hourAng)), hp);
        using (var mp = new SKPaint { Color = c2, StrokeWidth = 9, IsAntialias = true, StrokeCap = SKStrokeCap.Round })
            canvas.DrawLine(320, 320, 320 + (float)(220 * Math.Cos(minAng)), 320 + (float)(220 * Math.Sin(minAng)), mp);
        using (var dot = new SKPaint { Color = c1, IsAntialias = true })
            canvas.DrawCircle(320, 320, 14, dot);
    }

    // 11. Minimal Liquid Ring
    private static void DrawMinimalRing(SKCanvas canvas, HardwareTelemetry t, SKColor c1, SKColor c2, SKColor text, bool shadow)
    {
        var rect = new SKRect(42, 42, 598, 598);
        using var track = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 30, Color = text.WithAlpha(28), IsAntialias = true };
        canvas.DrawOval(rect, track);

        float pct = Math.Clamp((t.LiquidTempC - 20f) / 40f, 0.08f, 1f);
        using var arc = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 32, Shader = SKShader.CreateSweepGradient(new SKPoint(320, 320), new[] { c1, c2, c1 }), IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        canvas.DrawArc(rect, -90, 360 * pct, false, arc);

        DrawCenteredText(canvas, "LIQUID TEMP", 320, 225, 26, c1, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{Math.Round(t.LiquidTempC)}°", 320, 368, 150, text, SKFontStyleWeight.Bold, shadow);
        DrawCenteredText(canvas, $"{t.KrakenPumpRpm} RPM", 320, 448, 28, text.WithAlpha(205), SKFontStyleWeight.SemiBold, shadow);
    }

    private static void DrawCenteredText(SKCanvas canvas, string text, float x, float y, float size, SKColor color, SKFontStyleWeight weight, bool dropShadow)
    {
        using var typeface = SKTypeface.FromFamilyName("Segoe UI", weight, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        using var font = new SKFont(typeface, size) { Subpixel = true };
        if (dropShadow)
        {
            using var sp = new SKPaint { Color = new SKColor(0, 0, 0, 200), IsAntialias = true };
            canvas.DrawText(text, x + 3, y + 3, SKTextAlign.Center, font, sp);
        }
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        canvas.DrawText(text, x, y, SKTextAlign.Center, font, paint);
    }

    public static byte[] ToKrakenRgbaBytes(SKBitmap bitmap, int orientationDegrees)
    {
        SKBitmap source = bitmap;
        SKBitmap? rotated = null;
        int rot = ((orientationDegrees % 360) + 360) % 360;
        if (rot != 0)
        {
            rotated = new SKBitmap(Resolution, Resolution, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var c = new SKCanvas(rotated);
            c.Translate(Resolution / 2f, Resolution / 2f);
            c.RotateDegrees(rot);
            c.Translate(-Resolution / 2f, -Resolution / 2f);
            c.DrawBitmap(bitmap, 0, 0);
            source = rotated;
        }

        try
        {
            byte[] raw = source.Bytes;
            byte[] output = new byte[Resolution * Resolution * 4];
            int count = Math.Min(raw.Length, output.Length);
            for (int i = 0; i < count; i += 4)
            {
                output[i] = raw[i];
                output[i + 1] = raw[i + 1];
                output[i + 2] = raw[i + 2];
                output[i + 3] = 0;
            }
            return output;
        }
        finally
        {
            rotated?.Dispose();
        }
    }

    private static SKColor ParseColor(string hex, SKColor fallback)
    {
        return SKColor.TryParse(hex, out var c) ? c : fallback;
    }
}
