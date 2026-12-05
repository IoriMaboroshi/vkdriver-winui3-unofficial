using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using VkDriver.Core.Devices;

namespace VkDriver.App.Services;

public enum ScreenScaleMode { Fit, Fill, Stretch }

/// <summary>
/// Renders 160x80 frames for the M5 Pro receiver screen and converts them to
/// the RGB565 byte layout the device expects.
/// </summary>
public static class ScreenRenderer
{
    public const int Width = 160;
    public const int Height = 80;

    /// <summary>RGB565 big-endian, one uint16 per pixel, row-major.</summary>
    public static byte[] ToRgb565(Bitmap bmp, int width = Width, int height = Height)
    {
        if (bmp.Width < width || bmp.Height < height)
            throw new ArgumentException("源图像尺寸小于目标屏幕尺寸。", nameof(bmp));

        var outBuf = new byte[width * height * 2];
        var bits = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var row = new byte[Math.Abs(bits.Stride)];
            for (var y = 0; y < height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(bits.Scan0 + y * bits.Stride, row, 0, row.Length);
                for (var x = 0; x < width; x++)
                {
                    var b = row[x * 3];
                    var g = row[x * 3 + 1];
                    var r = row[x * 3 + 2];
                    var v = (ushort)(((r & 0xF8) << 8) | ((g & 0xFC) << 3) | (b >> 3));
                    var o = (y * width + x) * 2;
                    outBuf[o] = (byte)(v >> 8);
                    outBuf[o + 1] = (byte)(v & 0xFF);
                }
            }
        }
        finally { bmp.UnlockBits(bits); }
        return outBuf;
    }

    public static Bitmap Resize(
        Image src,
        ScreenScaleMode scaleMode = ScreenScaleMode.Stretch,
        int width = Width,
        int height = Height)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Black);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        var scaleX = width / (double)src.Width;
        var scaleY = height / (double)src.Height;
        var scale = scaleMode switch
        {
            ScreenScaleMode.Fit => Math.Min(scaleX, scaleY),
            ScreenScaleMode.Fill => Math.Max(scaleX, scaleY),
            _ => 1,
        };

        var destWidth = scaleMode == ScreenScaleMode.Stretch ? width : (int)Math.Round(src.Width * scale);
        var destHeight = scaleMode == ScreenScaleMode.Stretch ? height : (int)Math.Round(src.Height * scale);
        var destRect = new Rectangle((width - destWidth) / 2, (height - destHeight) / 2, destWidth, destHeight);
        g.DrawImage(src, destRect);
        return bmp;
    }

    public static Bitmap Clock(bool showDate, bool showWeek, bool showBattery, int battery, Color color, int width = Width, int height = Height)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Black);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;

        var now = DateTime.Now;
        using var big = new Font("Consolas", height * 0.38f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var small = new Font("Microsoft YaHei UI", height * 0.14f, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);

        var timeStr = now.ToString("HH:mm");
        var size = g.MeasureString(timeStr, big);
        g.DrawString(timeStr, big, brush, (width - size.Width) / 2, height * 0.05f);

        var parts = new List<string>();
        if (showDate) parts.Add(now.ToString("MM-dd"));
        if (showWeek) parts.Add(now.ToString("ddd"));
        if (showBattery) parts.Add($"{battery}%");
        if (parts.Count > 0)
        {
            var s = string.Join("  ", parts);
            var ss = g.MeasureString(s, small);
            g.DrawString(s, small, brush, (width - ss.Width) / 2, height * 0.65f);
        }
        return bmp;
    }

    public static Bitmap Monitor(int cpu, int gpu, int mem, bool showCpu, bool showGpu, bool showMem, Color color, int width = Width, int height = Height)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Black);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var font = new Font("Consolas", height * 0.14f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var label = new Font("Microsoft YaHei UI", height * 0.11f, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var dim = new SolidBrush(Color.FromArgb(120, color));
        using var barBg = new SolidBrush(Color.FromArgb(40, 255, 255, 255));

        var y = 6;
        void Row(string name, int pct, bool on)
        {
            if (!on) return;
            g.DrawString(name, label, dim, 6, y);
            g.DrawString($"{pct,3}%", font, brush, width * 0.25f, y - 2);
            g.FillRectangle(barBg, width * 0.62f, y + 4, width * 0.34f, 6);
            using var bar = new SolidBrush(color);
            g.FillRectangle(bar, width * 0.62f, y + 4, (int)(width * 0.34f * Math.Clamp(pct, 0, 100) / 100.0), 6);
            y += (int)(height * 0.3f);
        }

        Row("CPU", cpu, showCpu);
        Row("GPU", gpu, showGpu);
        Row("RAM", mem, showMem);
        return bmp;
    }

    public static Bitmap RenderDesign(
        ScreenDesignSettings design,
        ScreenMode mode,
        int battery,
        int dpi,
        int cpu,
        int gpu,
        int memory,
        DateTime now,
        int width = Width,
        int height = Height)
    {
        design.Normalize();
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        var background = ParseColor(design.BackgroundColor, Color.FromArgb(7, 19, 31));
        var accent = ParseColor(design.AccentColor, Color.FromArgb(37, 217, 248));
        var text = ParseColor(design.TextColor, Color.FromArgb(247, 251, 255));
        DrawBackground(g, design, background, accent, width, height);
        DrawFrame(g, accent, width, height);

        if (mode == ScreenMode.Off)
        {
            g.Clear(Color.Black);
            return bitmap;
        }

        var timeText = now.ToString(design.ShowSeconds ? "HH:mm:ss" : "HH:mm");
        var dateParts = new List<string>();
        if (design.ShowDate) dateParts.Add(now.ToString(design.DateFormat));
        if (design.ShowWeek) dateParts.Add(now.ToString("ddd"));
        var dateText = string.Join("  ", dateParts);
        var scale = Math.Clamp(design.TimeScale, 0.75, 1.3);
        var align = design.Alignment switch
        {
            "左" => StringAlignment.Near,
            "右" => StringAlignment.Far,
            _ => StringAlignment.Center,
        };
        var anchorX = design.Alignment switch
        {
            "左" => 10f,
            "右" => width - 10f,
            _ => width / 2f,
        };

        switch (design.Template)
        {
            case "自由":
                DrawFreeform(g, mode, timeText, dateText, design, accent, text, battery, dpi, cpu, gpu, memory);
                break;
            case "极简":
                DrawMinimal(g, mode, timeText, dateText, design, accent, text, anchorX, align, scale, width, height, battery, dpi, cpu, gpu, memory);
                break;
            case "双栏":
                DrawSplit(g, mode, timeText, dateText, design, accent, text, scale, width, height, battery, dpi, cpu, gpu, memory);
                break;
            case "霓虹":
                DrawNeon(g, mode, timeText, dateText, design, accent, text, scale, width, height, battery, dpi, cpu, gpu, memory);
                break;
            default:
                DrawDashboard(g, mode, timeText, dateText, design, accent, text, scale, width, height, battery, dpi, cpu, gpu, memory);
                break;
        }

        return bitmap;
    }

    private static void DrawFreeform(
        Graphics g,
        ScreenMode mode,
        string timeText,
        string dateText,
        ScreenDesignSettings design,
        Color accent,
        Color text,
        int battery,
        int dpi,
        int cpu,
        int gpu,
        int memory)
    {
        foreach (var widget in design.Widgets)
        {
            if (widget.Type is "Cpu" or "Gpu" or "Memory" && mode != ScreenMode.Monitor)
                continue;

            var rect = new RectangleF(
                (float)widget.X,
                (float)widget.Y,
                (float)widget.Width,
                (float)widget.Height);
            var state = g.Save();
            g.SetClip(rect);
            var widgetText = ParseColor(widget.TextColor, text);
            var widgetAccent = ParseColor(widget.AccentColor, accent);
            using var textBrush = new SolidBrush(widgetText);
            using var accentBrush = new SolidBrush(widgetAccent);
            using var format = new StringFormat
            {
                Alignment = widget.Alignment switch
                {
                    "左" => StringAlignment.Near,
                    "右" => StringAlignment.Far,
                    _ => StringAlignment.Center,
                },
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
            };
            if (widget.ShowBackdrop)
            {
                var backdropColor = ParseColor(widget.BackdropColor, backgroundFor(widgetAccent));
                using var backdrop = new SolidBrush(Color.FromArgb(205, backdropColor));
                using var backdropPath = RoundedRect(rect, Math.Min(5, rect.Height / 3));
                g.FillPath(backdrop, backdropPath);
            }

            switch (widget.Type)
            {
                case "Time":
                {
                    using var font = new Font(
                        widget.FontFamily,
                        Math.Max(8, (float)(widget.Height * 0.86 * widget.TextScale)),
                        FontStyle.Bold,
                        GraphicsUnit.Pixel);
                    g.DrawString(timeText, font, textBrush, rect, format);
                    break;
                }
                case "Date":
                {
                    using var font = new Font(
                        widget.FontFamily,
                        Math.Max(5, (float)(widget.Height * 0.72 * widget.TextScale)),
                        FontStyle.Regular,
                        GraphicsUnit.Pixel);
                    using var dimBrush = new SolidBrush(Color.FromArgb(205, widgetText));
                    g.DrawString(dateText, font, dimBrush, rect, format);
                    break;
                }
                case "Battery":
                {
                    DrawPill(
                        g,
                        rect,
                        widgetAccent,
                        Color.Black,
                        $"{battery}%",
                        Math.Max(5, (float)(widget.Height * 0.55 * widget.TextScale)));
                    break;
                }
                case "Dpi":
                {
                    using var font = new Font(
                        widget.FontFamily,
                        Math.Max(5, (float)(widget.Height * 0.72 * widget.TextScale)),
                        FontStyle.Bold,
                        GraphicsUnit.Pixel);
                    g.DrawString($"{dpi}", font, accentBrush, rect, format);
                    break;
                }
                case "Cpu":
                    DrawFreeMetric(g, rect, "CPU", cpu, widgetAccent, widgetText);
                    break;
                case "Gpu":
                    DrawFreeMetric(g, rect, "GPU", gpu, widgetAccent, widgetText);
                    break;
                case "Memory":
                    DrawFreeMetric(g, rect, "RAM", memory, widgetAccent, widgetText);
                    break;
                default:
                {
                    using var font = new Font(
                        widget.FontFamily,
                        Math.Max(5, (float)(widget.Height * 0.67 * widget.TextScale)),
                        FontStyle.Regular,
                        GraphicsUnit.Pixel);
                    g.DrawString(widget.Text, font, textBrush, rect, format);
                    break;
                }
            }

            g.Restore(state);
        }

        static Color backgroundFor(Color color) => Color.FromArgb(
            Math.Clamp(color.R / 3, 8, 80),
            Math.Clamp(color.G / 3, 8, 80),
            Math.Clamp(color.B / 3, 8, 80));
    }

    private static void DrawFreeMetric(Graphics g, RectangleF rect, string label, int value, Color accent, Color text)
    {
        using var font = new Font(
            "Bahnschrift",
            Math.Max(4.5f, (float)(rect.Height * 0.52)),
            FontStyle.Bold,
            GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(Color.FromArgb(190, text));
        using var bgBrush = new SolidBrush(Color.FromArgb(35, text));
        using var barBrush = new SolidBrush(accent);
        g.DrawString($"{label} {value}%", font, textBrush, rect.X, rect.Y);
        var barY = rect.Bottom - 2;
        g.FillRectangle(bgBrush, rect.X, barY, rect.Width, 2);
        g.FillRectangle(barBrush, rect.X, barY, rect.Width * Math.Clamp(value, 0, 100) / 100f, 2);
    }

    private static void DrawMinimal(
        Graphics g,
        ScreenMode mode,
        string timeText,
        string dateText,
        ScreenDesignSettings design,
        Color accent,
        Color text,
        float x,
        StringAlignment align,
        double scale,
        int width,
        int height,
        int battery,
        int dpi,
        int cpu,
        int gpu,
        int memory)
    {
        var timeSize = (float)((design.ShowSeconds ? 23 : 35) * scale);
        using var timeFont = new Font("Bahnschrift SemiBold", timeSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var smallFont = new Font("Microsoft YaHei UI", 7.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var timeBrush = new SolidBrush(text);
        using var dimBrush = new SolidBrush(Color.FromArgb(190, text));
        using var format = new StringFormat { Alignment = align, LineAlignment = StringAlignment.Near };
        var timeY = mode == ScreenMode.Monitor ? 7f : 11f;
        g.DrawString(timeText, timeFont, timeBrush, new RectangleF(4, timeY, width - 8, 40), format);

        if (design.ShowAccentLine)
        {
            var lineWidth = Math.Min(52, g.MeasureString(timeText, timeFont).Width * 0.55f);
            var lineX = align switch
            {
                StringAlignment.Near => x,
                StringAlignment.Far => x - lineWidth,
                _ => x - lineWidth / 2,
            };
            using var line = new Pen(Color.FromArgb(190, accent), 1.5f);
            g.DrawLine(line, lineX, 48, lineX + lineWidth, 48);
        }

        if (!string.IsNullOrEmpty(dateText))
            g.DrawString(dateText, smallFont, dimBrush, new RectangleF(4, 52, width - 8, 16), format);

        var status = BuildStatus(design, mode, battery, dpi, cpu, gpu, memory);
        if (!string.IsNullOrEmpty(status))
            g.DrawString(status, smallFont, dimBrush, new RectangleF(4, 66, width - 8, 12), format);
    }

    private static void DrawDashboard(
        Graphics g,
        ScreenMode mode,
        string timeText,
        string dateText,
        ScreenDesignSettings design,
        Color accent,
        Color text,
        double scale,
        int width,
        int height,
        int battery,
        int dpi,
        int cpu,
        int gpu,
        int memory)
    {
        var timeSize = (float)((design.ShowSeconds ? 22 : 31) * scale);
        using var timeFont = new Font("Bahnschrift SemiBold", timeSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var dateFont = new Font("Microsoft YaHei UI", 7.2f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(text);
        using var dimBrush = new SolidBrush(Color.FromArgb(185, text));
        g.DrawString(timeText, timeFont, textBrush, new RectangleF(10, 4, 100, 38));
        g.DrawString(dateText, dateFont, dimBrush, new RectangleF(10, 38, 96, 14));

        var pillY = 8f;
        if (design.ShowBattery)
        {
            DrawPill(g, new RectangleF(112, pillY, 38, 16), accent, Color.White, $"{battery}%", 7.3f);
            pillY += 20;
        }
        if (design.ShowDpi)
            DrawPill(g, new RectangleF(118, pillY, 32, 16), Color.FromArgb(45, text), text, $"{dpi}", 7.3f);

        if (design.ShowAccentLine)
        {
            using var accentPen = new Pen(Color.FromArgb(220, accent), 2);
            g.DrawLine(accentPen, 10, 54, 66, 54);
        }

        if (mode == ScreenMode.Monitor)
            DrawMetricBars(g, design, accent, text, 10, 60, width - 20, cpu, gpu, memory, horizontal: true);
    }

    private static void DrawSplit(
        Graphics g,
        ScreenMode mode,
        string timeText,
        string dateText,
        ScreenDesignSettings design,
        Color accent,
        Color text,
        double scale,
        int width,
        int height,
        int battery,
        int dpi,
        int cpu,
        int gpu,
        int memory)
    {
        using var divider = new Pen(Color.FromArgb(55, accent), 1);
        g.DrawLine(divider, 82, 12, 82, 68);

        var timeSize = (float)((design.ShowSeconds ? 20 : 29) * scale);
        using var timeFont = new Font("Bahnschrift SemiBold", timeSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var labelFont = new Font("Microsoft YaHei UI", 7f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var valueFont = new Font("Bahnschrift SemiBold", 13f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(text);
        using var dimBrush = new SolidBrush(Color.FromArgb(180, text));
        g.DrawString(timeText, timeFont, textBrush, new RectangleF(8, 12, 68, 38));
        g.DrawString(dateText, labelFont, dimBrush, new RectangleF(9, 51, 68, 18));

        if (design.ShowBattery)
        {
            g.DrawString("电量", labelFont, dimBrush, 91, 10);
            g.DrawString($"{battery}%", valueFont, textBrush, 91, 20);
        }
        if (design.ShowDpi)
        {
            g.DrawString("DPI", labelFont, dimBrush, 91, 39);
            g.DrawString($"{dpi}", valueFont, textBrush, 91, 49);
        }
        if (mode == ScreenMode.Monitor)
            DrawMetricBars(g, design, accent, text, 8, 67, width - 16, cpu, gpu, memory, horizontal: true);
    }

    private static void DrawNeon(
        Graphics g,
        ScreenMode mode,
        string timeText,
        string dateText,
        ScreenDesignSettings design,
        Color accent,
        Color text,
        double scale,
        int width,
        int height,
        int battery,
        int dpi,
        int cpu,
        int gpu,
        int memory)
    {
        using var accentDim = new Pen(Color.FromArgb(80, accent), 1);
        using var accentBright = new Pen(Color.FromArgb(220, accent), 2);
        g.DrawLine(accentDim, 8, 7, width - 8, 7);
        g.DrawLine(accentBright, 8, height - 7, 54, height - 7);

        var timeSize = (float)((design.ShowSeconds ? 23 : 34) * scale);
        using var timeFont = new Font("Bahnschrift SemiBold", timeSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var smallFont = new Font("Microsoft YaHei UI", 7.2f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(text);
        using var accentBrush = new SolidBrush(accent);
        using var dimBrush = new SolidBrush(Color.FromArgb(175, text));
        g.DrawString(timeText, timeFont, textBrush, new RectangleF(10, 13, 112, 40));
        g.DrawString(dateText, smallFont, dimBrush, 11, 50, new StringFormat());

        if (design.ShowBattery)
            DrawPill(g, new RectangleF(121, 11, 29, 15), accent, Color.Black, $"{battery}%", 6.8f);
        if (design.ShowDpi)
            g.DrawString($"{dpi} DPI", smallFont, accentBrush, new RectangleF(121, 32, 34, 14));
        if (mode == ScreenMode.Monitor)
            DrawMetricBars(g, design, accent, text, 11, 63, width - 22, cpu, gpu, memory, horizontal: true);
    }

    private static void DrawMetricBars(
        Graphics g,
        ScreenDesignSettings design,
        Color accent,
        Color text,
        float x,
        float y,
        float width,
        int cpu,
        int gpu,
        int memory,
        bool horizontal)
    {
        var metrics = new List<(string Name, int Value)>();
        if (design.ShowCpu) metrics.Add(("C", cpu));
        if (design.ShowGpu) metrics.Add(("G", gpu));
        if (design.ShowMemory) metrics.Add(("M", memory));
        if (metrics.Count == 0) return;

        using var font = new Font("Bahnschrift", 6.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(Color.FromArgb(190, text));
        using var bgBrush = new SolidBrush(Color.FromArgb(35, text));
        using var barBrush = new SolidBrush(accent);
        var gap = 5f;
        var itemWidth = (width - gap * (metrics.Count - 1)) / metrics.Count;
        for (var i = 0; i < metrics.Count; i++)
        {
            var itemX = x + i * (itemWidth + gap);
            g.DrawString($"{metrics[i].Name} {metrics[i].Value}%", font, textBrush, itemX, y);
            var barY = y + 9;
            g.FillRectangle(bgBrush, itemX, barY, itemWidth, 3);
            g.FillRectangle(barBrush, itemX, barY,
                (float)(itemWidth * Math.Clamp(metrics[i].Value, 0, 100) / 100.0), 3);
        }
    }

    private static string BuildStatus(
        ScreenDesignSettings design,
        ScreenMode mode,
        int battery,
        int dpi,
        int cpu,
        int gpu,
        int memory)
    {
        var items = new List<string>();
        if (design.ShowBattery) items.Add($"{battery}%");
        if (design.ShowDpi) items.Add($"{dpi} DPI");
        if (mode == ScreenMode.Monitor)
        {
            if (design.ShowCpu) items.Add($"C {cpu}%");
            if (design.ShowGpu) items.Add($"G {gpu}%");
            if (design.ShowMemory) items.Add($"M {memory}%");
        }
        return string.Join("   ", items);
    }

    private static void DrawPill(
        Graphics g,
        RectangleF rect,
        Color fill,
        Color text,
        string value,
        float fontSize)
    {
        using var path = RoundedRect(rect, rect.Height / 2);
        using var brush = new SolidBrush(fill);
        using var font = new Font("Bahnschrift SemiBold", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(text);
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
        };
        g.FillPath(brush, path);
        g.DrawString(value, font, textBrush, rect, format);
    }

    private static void DrawBackground(
        Graphics g,
        ScreenDesignSettings design,
        Color background,
        Color accent,
        int width,
        int height)
    {
        var rect = new Rectangle(0, 0, width, height);
        switch (design.BackgroundStyle)
        {
            case "纯色":
                g.Clear(background);
                break;
            case "网格":
                g.Clear(background);
                using (var line = new Pen(Color.FromArgb(22, accent), 1))
                {
                    for (var x = 0; x < width; x += 16) g.DrawLine(line, x, 0, x, height);
                    for (var y = 0; y < height; y += 16) g.DrawLine(line, 0, y, width, y);
                }
                break;
            default:
                using (var gradient = new LinearGradientBrush(
                           rect,
                           Mix(background, accent, 0.24f),
                           Mix(background, Color.Black, 0.16f),
                           LinearGradientMode.ForwardDiagonal))
                {
                    g.FillRectangle(gradient, rect);
                }
                break;
        }
    }

    private static void DrawFrame(Graphics g, Color accent, int width, int height)
    {
        using var border = new Pen(Color.FromArgb(65, accent), 1);
        using var path = RoundedRect(new RectangleF(0.5f, 0.5f, width - 1, height - 1), 7);
        g.DrawPath(border, path);
    }

    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(rect.Left, rect.Top, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Top, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Color ParseColor(string value, Color fallback)
    {
        value = value.TrimStart('#');
        if (value.Length != 6) return fallback;
        try
        {
            return Color.FromArgb(
                Convert.ToInt32(value[..2], 16),
                Convert.ToInt32(value.Substring(2, 2), 16),
                Convert.ToInt32(value.Substring(4, 2), 16));
        }
        catch
        {
            return fallback;
        }
    }

    private static Color Mix(Color a, Color b, float amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return Color.FromArgb(
            (int)(a.R + (b.R - a.R) * amount),
            (int)(a.G + (b.G - a.G) * amount),
            (int)(a.B + (b.B - a.B) * amount));
    }

    public static Bitmap Blank()
    {
        var bmp = new Bitmap(Width, Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Black);
        return bmp;
    }
}
