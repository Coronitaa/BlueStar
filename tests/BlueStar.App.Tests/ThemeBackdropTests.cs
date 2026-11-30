using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BlueStar.App.Controls;
using FluentAssertions;
using Xunit;

namespace BlueStar.App.Tests;

public sealed class ThemeBackdropTests
{
    private const string PngDir = @"C:\Users\Valen\AppData\Local\Temp\claude\dd62bcbb9788acee\f225b3b1-2e95-46ab-84e0-edeeac8af6a9\scratchpad\backdrops";

    public static TheoryData<string> Effects => new(ThemeBackdrop.EffectIds);

    private static RenderTargetBitmap Render(string effect)
    {
        var c = new ThemeBackdrop { Effect = effect };
        c.Measure(new Size(800, 600));
        c.Arrange(new Rect(0, 0, 800, 600));
        var rtb = new RenderTargetBitmap(800, 600, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(c);
        return rtb;
    }

    [Theory]
    [MemberData(nameof(Effects))]
    public void Renders_every_effect(string effect) => StaTestHelper.Run(() =>
    {
        var rtb = Render(effect);
        var px = new byte[800 * 600 * 4];
        rtb.CopyPixels(px, 800 * 4, 0);
        var distinct = Enumerable.Range(0, 800 * 600).Select(i => BitConverter.ToInt32(px, i * 4)).Distinct().Take(2).Count();
        if (effect == "none") distinct.Should().Be(1);
        else distinct.Should().BeGreaterThan(1);
    });

    [Fact]
    public void Animations_run_only_when_animated_loaded_visible_and_active() => StaTestHelper.Run(() =>
    {
        var c = new ThemeBackdrop { Effect = "stars", IsAnimated = false };
        var w = new Window { Content = c, Width = 400, Height = 300, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            w.Show();
            Pump();
            c.IsRunning.Should().BeFalse();

            c.IsAnimated = true;
            // Runs only while the window is active; a background window keeps the backdrop idle.
            c.IsRunning.Should().Be(SystemParameters.ClientAreaAnimation && w.IsActive);

            w.WindowState = WindowState.Minimized;
            Pump();
            c.IsRunning.Should().BeFalse();
        }
        finally { w.Close(); }
        Pump();
        c.IsRunning.Should().BeFalse();
    });

    [Fact]
    public void Saves_pngs_when_env_var_set() => StaTestHelper.Run(() =>
    {
        if (Environment.GetEnvironmentVariable("BLUESTAR_BACKDROP_PNG") is not { Length: > 0 } v) return;
        var dir = Path.IsPathRooted(v) ? v : PngDir;
        Directory.CreateDirectory(dir);
        foreach (var e in ThemeBackdrop.EffectIds)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(Render(e)));
            using var fs = File.Create(Path.Combine(dir, e + ".png"));
            enc.Save(fs);
        }
    });

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
