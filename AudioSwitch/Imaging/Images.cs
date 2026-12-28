using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AudioSwitch.Core.Settings;

namespace AudioSwitch.Imaging;

internal enum TrayLevel
{
    Zero,
    Low,
    Medium,
    High,
    Full,
    Muted,
}

internal static partial class Images
{
    internal static TrayLevel VolumeLevel(float volume, bool muted) =>
        muted ? TrayLevel.Muted
        : volume <= 0 ? TrayLevel.Zero
        : volume <= .25f ? TrayLevel.Low
        : volume <= .5f ? TrayLevel.Medium
        : volume <= .75f ? TrayLevel.High
        : TrayLevel.Full;

    private static Geometry FrozenPath(string path)
    {
        var geometry = Geometry.Parse(path);
        geometry.Freeze();
        return geometry;
    }

    private static readonly Geometry speakerBody = FrozenPath(
        "M 23,85 H 54 L 109.5,41.8 A 8.8,8.8 0 0 1 123.8,48.8 V 208 "
            + "A 8.8,8.8 0 0 1 109.5,215 L 54,171.6 H 23 "
            + "A 10.4,10.4 0 0 1 12.6,161.2 V 95.4 A 10.4,10.4 0 0 1 23,85 Z"
    );

    private static readonly Geometry[] soundWaves =
    [
        FrozenPath("M 165.4,92.1 A 52.3,52.3 0 0 1 165.4,158.4"),
        FrozenPath("M 187.6,70.6 A 83,83 0 0 1 187.6,181.1"),
        FrozenPath("M 211,49.2 A 114,114 0 0 1 211,203.5"),
    ];

    private static void DrawClassicSpeaker(DrawingContext context, Brush ink, TrayLevel level)
    {
        // Fit the speaker's 256-unit drawing into the same inset as the original artwork.
        context.PushTransform(new MatrixTransform(200d / 256, 0, 0, 200d / 256, 27, 28));
        context.DrawGeometry(ink, null, speakerBody);
        if (level == TrayLevel.Muted)
        {
            var cross = RoundPen(ink, 18.5);
            context.DrawLine(cross, new Point(153.8, 94.2), new Point(218.5, 158.4));
            context.DrawLine(cross, new Point(218.5, 94.2), new Point(153.8, 158.4));
        }
        else if (level != TrayLevel.Zero)
        {
            context.DrawEllipse(ink, null, new Point(144.7, 125.2), 12.3, 12.3);
            var wave = RoundPen(ink, 15.4);
            for (var i = 0; i < soundWaves.Length; i++)
            {
                var dim = i + 1 >= (int)level;
                if (dim)
                    context.PushOpacity(109d / 255);
                context.DrawGeometry(null, wave, soundWaves[i]);
                if (dim)
                    context.Pop();
            }
        }
        context.Pop();
    }

    private static Pen RoundPen(Brush ink, double width) =>
        new(ink, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

    internal static BitmapSource TrayAsset(
        TrayLevel level,
        bool lightTaskbar,
        DeviceSettings? settings = null,
        TrayDesign design = TrayDesign.Classic
    )
    {
        // Work at 16x to keep the 1.5 px frame and the fine waves smooth at tray sizes.
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var frame = new GeometryGroup { FillRule = FillRule.EvenOdd };
            frame.Children.Add(new RectangleGeometry(new Rect(0, 0, 256, 256), 48, 48));
            frame.Children.Add(new RectangleGeometry(new Rect(24, 24, 208, 208), 24, 24));
            context.DrawGeometry(new SolidColorBrush(BorderColor(settings)), null, frame);

            var speaker = lightTaskbar
                ? new SolidColorBrush(Color.FromRgb(27, 27, 27))
                : Brushes.White;
            if (design == TrayDesign.Classic)
            {
                DrawClassicSpeaker(context, speaker, level);
            }
            else
            {
                DrawFrontSpeaker(context, speaker, design, level);
            }
        }
        var result = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return result;
    }

    private static void DrawFrontSpeaker(
        DrawingContext context,
        Brush ink,
        TrayDesign design,
        TrayLevel level
    )
    {
        // The samples use a 20-unit square centered on the speaker.
        context.PushTransform(new MatrixTransform(12.8, 0, 0, 12.8, 128, 128));
        if (level == TrayLevel.Muted)
        {
            var pen = RoundPen(ink, 2.4);
            context.DrawLine(pen, new Point(-4.5, -4.5), new Point(4.5, 4.5));
            context.DrawLine(pen, new Point(-4.5, 4.5), new Point(4.5, -4.5));
        }
        else
        {
            var center = new Point(0, design == TrayDesign.TwoWay ? 2 : 0);
            if (design == TrayDesign.TwoWay)
                context.DrawEllipse(ink, null, new Point(0, -5.3), 1.4, 1.4);

            var (radius, thickness, cap) = ConeDimensions(design, (int)level);
            var midline = radius - thickness / 2;
            context.DrawEllipse(null, new Pen(ink, thickness), center, midline, midline);
            if (cap > 0)
                context.DrawEllipse(ink, null, center, cap, cap);
        }
        context.Pop();
    }

    private static (double Radius, double Thickness, double Cap) ConeDimensions(
        TrayDesign design,
        int level
    )
    {
        ReadOnlySpan<double> cone = [0, 1.05, 1.55, 2.1, 2.75];
        ReadOnlySpan<double> bold = [0, 1, 1.35, 1.8, 2.2];
        ReadOnlySpan<double> rim = [1.5, 1.85, 2.4, 3, 3.55];
        ReadOnlySpan<double> twoWay = [0, .9, 1.25, 1.6, 2];
        return design switch
        {
            TrayDesign.Cone => (3 + level, level == 0 ? 1.4 : 1.75, cone[level]),
            TrayDesign.BoldCone => (3 + level, rim[level], bold[level]),
            TrayDesign.TwoWay => (2.5 + .75 * level, level == 0 ? 1.3 : 1.55, twoWay[level]),
            _ => throw new ArgumentOutOfRangeException(nameof(design)),
        };
    }

    internal static BitmapSource Resize(BitmapSource source, int size)
    {
        var result = new TransformedBitmap(
            source,
            new ScaleTransform((double)size / source.PixelWidth, (double)size / source.PixelHeight)
        );
        result.Freeze();
        return result;
    }

    internal static BitmapSource Load(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri(Path.GetFullPath(path));
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    internal static BitmapSource Asset(string name)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri($"pack://application:,,,/AudioSwitch;component/Assets/{name}");
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    internal static Color BorderColor(DeviceSettings? settings)
    {
        // Keep the original gray as the starting point for saved device colors.
        const byte gray = 88;
        if (settings is null)
            return Color.FromRgb(gray, gray, gray);

        var light = Math.Clamp(gray / 255d + settings.Brightness / 100d, 0, 1);
        var saturation = Math.Clamp(settings.Saturation / 100d, 0, 1);
        var hue = ((settings.Hue % 360 + 360) % 360) / 60d;
        var chroma = (1 - Math.Abs(2 * light - 1)) * saturation;
        var x = chroma * (1 - Math.Abs(hue % 2 - 1));
        var m = light - chroma / 2;
        var (r, g, b) = (int)hue switch
        {
            0 => (chroma, x, 0d),
            1 => (x, chroma, 0d),
            2 => (0d, chroma, x),
            3 => (0d, x, chroma),
            4 => (x, 0d, chroma),
            _ => (chroma, 0d, x),
        };
        byte Channel(double value) => (byte)Math.Round((value + m) * 255);
        return Color.FromRgb(Channel(r), Channel(g), Channel(b));
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint CreateIconFromResourceEx(
        byte[] data,
        uint size,
        [MarshalAs(UnmanagedType.Bool)] bool icon,
        uint version,
        int width,
        int height,
        uint flags
    );

    internal static nint Icon(BitmapSource image, int size = 32)
    {
        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Resize(image, size)));
        encoder.Save(stream);
        var bytes = stream.ToArray();
        var icon = CreateIconFromResourceEx(
            bytes,
            (uint)bytes.Length,
            true,
            0x30000,
            size,
            size,
            0
        );
        if (icon == 0)
        {
            throw new System.ComponentModel.Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not create the tray icon."
            );
        }

        return icon;
    }
}
