using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AudioSwitch.Core.Settings;
using AudioSwitch.Imaging;
using AudioSwitch.Shell;
using Xunit;

namespace AudioSwitch.Tests;

public sealed partial class TrayImageTests
{
    private static readonly TrayLevel[] Levels = Enum.GetValues<TrayLevel>();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);

    [Theory]
    [InlineData(0, TrayLevel.Zero)]
    [InlineData(.00001f, TrayLevel.Low)]
    [InlineData(.25f, TrayLevel.Low)]
    [InlineData(.25001f, TrayLevel.Medium)]
    [InlineData(.5f, TrayLevel.Medium)]
    [InlineData(.50001f, TrayLevel.High)]
    [InlineData(.75f, TrayLevel.High)]
    [InlineData(.75001f, TrayLevel.Full)]
    [InlineData(1, TrayLevel.Full)]
    public void VolumeBandsAndMute(float volume, object expected)
    {
        Assert.Equal(Assert.IsType<TrayLevel>(expected), Images.VolumeLevel(volume, false));
        Assert.Equal(TrayLevel.Muted, Images.VolumeLevel(volume, true));
    }

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static byte[] Pixels(BitmapSource image)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        return pixels;
    }

    [Fact]
    public void MissingAndMalformedDeviceIconsUseTheWindowsSpeakerIcon() =>
        OnSta(() =>
        {
            var windowsIcon = Assert.IsAssignableFrom<BitmapSource>(
                Native.DeviceIcon(Path.Combine(Environment.SystemDirectory, "mmres.dll") + ",-3010")
            );
            var expected = Pixels(windowsIcon);
            Assert.Equal(32, windowsIcon.PixelWidth);
            Assert.Equal(32, windowsIcon.PixelHeight);
            Assert.Contains(expected.Where((_, i) => i % 4 == 3), alpha => alpha != 0);
            foreach (
                var path in new[]
                {
                    "",
                    " ",
                    "missing-device-icon.dll,-999",
                    "\0",
                    "@\"missing.dll\",invalid",
                }
            )
            {
                var fallback = Assert.IsAssignableFrom<BitmapSource>(Native.DeviceIcon(path));
                Assert.True(fallback.IsFrozen);
                Assert.Equal(expected, Pixels(fallback));
            }

            var corruptIcon = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".ico");
            try
            {
                File.WriteAllBytes(corruptIcon, [0, 0, 1, 0, 1, 0]);
                Assert.Equal(expected, Pixels((BitmapSource)Native.DeviceIcon(corruptIcon)));
            }
            finally
            {
                File.Delete(corruptIcon);
            }
        });

    [Fact]
    public void TrayFramesAndSpeakersRenderIndependentlyAtEveryTraySize() =>
        OnSta(() =>
        {
            foreach (var level in Levels)
            {
                var state = Images.TrayAsset(level, false);
                var dark = Pixels(state);
                var light = Pixels(Images.TrayAsset(level, true));
                var tinted = Pixels(
                    Images.TrayAsset(
                        level,
                        false,
                        new DeviceSettings { Hue = 120, Saturation = 100 }
                    )
                );
                int At(int x, int y) => 4 * (256 * y + x);
                Assert.Equal(0, dark[At(128, 32) + 3]);
                Assert.Equal(255, dark[At(80, 128)]);
                Assert.Equal(27, light[At(80, 128)]);
                Assert.Equal(0, tinted[At(128, 12)]);
                Assert.Equal(176, tinted[At(128, 12) + 1]);
                Assert.Equal(dark[At(128, 12)], light[At(128, 12)]);
                if (level == TrayLevel.Muted)
                    Assert.Equal(255, dark[At(172, 127) + 3]);
                else
                {
                    int[] marks = [140, 166, 189, 213];
                    for (var i = 0; i < marks.Length; i++)
                    {
                        var alpha = dark[At(marks[i], 126) + 3];
                        if (level == TrayLevel.Zero)
                            Assert.Equal(0, alpha);
                        else if (i < (int)level)
                            Assert.Equal(255, alpha);
                        else
                            Assert.Equal(109, alpha);
                    }
                }
                for (var y = 48; y < 208; y++)
                {
                    Assert.True(
                        dark.AsSpan(At(24, y), 208 * 4)
                            .SequenceEqual(tinted.AsSpan(At(24, y), 208 * 4))
                    );
                }
                Assert.Equal(256, state.PixelWidth);
                Assert.Equal(256, state.PixelHeight);
                Assert.Equal(0, Pixels(state)[3]);
                foreach (var size in new[] { 16, 20, 24, 32, 40, 48, 64 })
                {
                    var resized = Images.Resize(state, size);
                    var pixels = Pixels(resized);
                    // Corners stay transparent, while the frame fills each edge.
                    foreach (
                        var corner in new[] { 0, size - 1, size * (size - 1), size * size - 1 }
                    )
                    {
                        Assert.InRange(pixels[corner * 4 + 3], 0, 16);
                    }

                    foreach (
                        var edge in new[]
                        {
                            size / 2,
                            size * (size / 2),
                            size * (size / 2) + size - 1,
                            size * (size - 1) + size / 2,
                        }
                    )
                    {
                        Assert.Equal(255, pixels[edge * 4 + 3]);
                    }

                    var icon = Images.Icon(state, size);
                    Assert.NotEqual(0, icon);
                    Assert.True(DestroyIcon(icon));
                }
            }
        });

    [Fact]
    public void FrontSpeakersGrowAtStandardSizeAndShareTheMuteCross() =>
        OnSta(() =>
        {
            foreach (var light in new[] { false, true })
            {
                byte[]? mute = null;
                foreach (
                    var design in new[] { TrayDesign.Cone, TrayDesign.BoldCone, TrayDesign.TwoWay }
                )
                {
                    var previous = 0;
                    foreach (var level in Levels)
                    {
                        var image = Images.TrayAsset(level, light, design: design);
                        var pixels = Pixels(Images.Resize(image, 16));
                        if (level == TrayLevel.Muted)
                        {
                            mute ??= pixels;
                            Assert.Equal(mute, pixels);
                            Assert.True(pixels[4 * (8 * 16 + 8) + 3] > 200);
                            continue;
                        }
                        var ink = 0;
                        for (var y = 2; y < 14; y++)
                        for (var x = 2; x < 14; x++)
                            ink += pixels[4 * (y * 16 + x) + 3];
                        Assert.True(ink > previous, $"{design} should grow at {level}");
                        previous = ink;
                    }
                }
            }
        });

    [Fact]
    public void BorderSupportsHueSaturationAndBrightness()
    {
        Color Saturated(int hue) =>
            Images.BorderColor(new DeviceSettings { Hue = hue, Saturation = 100 });
        Assert.Equal(Images.BorderColor(null), Images.BorderColor(new DeviceSettings()));
        Assert.Equal(Color.FromRgb(176, 0, 0), Saturated(0));
        Assert.Equal(Color.FromRgb(0, 176, 0), Saturated(120));
        Assert.Equal(Color.FromRgb(0, 0, 176), Saturated(240));
        Assert.Equal(Saturated(0), Saturated(360));
        Assert.Equal(Colors.White, Images.BorderColor(new DeviceSettings { Brightness = 100 }));
        Assert.Equal(Colors.Black, Images.BorderColor(new DeviceSettings { Brightness = -100 }));
    }
}
