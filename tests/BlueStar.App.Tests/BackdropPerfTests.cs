using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BlueStar.App.Controls;
using BlueStar.App.Services;
using Xunit;

namespace BlueStar.App.Tests;

/// <summary>Opt-in tool: BLUESTAR_BACKDROP_PERF=out.txt [BLUESTAR_BACKDROP_EFFECTS=a,b] measures the idle CPU and memory of each backdrop.</summary>
public sealed class BackdropPerfTests
{
    [Fact]
    public void Measures_backdrop_cpu_when_env_var_set() => StaTestHelper.Run(() =>
    {
        if (Environment.GetEnvironmentVariable("BLUESTAR_BACKDROP_PERF") is not { Length: > 0 } outFile) return;
        var only = Environment.GetEnvironmentVariable("BLUESTAR_BACKDROP_EFFECTS")?.Split(',');
        var ids = only ?? ThemeBackdrop.EffectIds.ToArray();
        var lines = new List<string> { $"render tier {RenderCapability.Tier >> 16}, cores {Environment.ProcessorCount}" };
        var proc = Process.GetCurrentProcess();
        // The first window pays for JIT, font and GPU start-up: measure it once and throw it away.
        var warm = new Window { Content = new ThemeBackdrop { Effect = ids[0] }, Width = 1280, Height = 720, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        warm.Show();
        warm.Activate();
        Sleep(3500);
        warm.Close();
        Sleep(400);
        foreach (var id in ids)
        {
            var c = new ThemeBackdrop { Effect = id };
            if (StyleCatalog.Styles.FirstOrDefault(s => s.Id == id) is { } style)
            {
                (c.Primary, c.Secondary, c.Background) = (style.Primary, style.Secondary, style.Background);
                SkinState.Current.Set(style.Skin ?? SkinSpec.Plain, style.Primary, style.Surface, style.Secondary);
            }
            var host = new Grid();
            host.Children.Add(c);
            host.Children.Add(new SkinTextureOverlay());
            var build = Stopwatch.StartNew();
            host.Measure(new Size(1280, 720));
            host.Arrange(new Rect(0, 0, 1280, 720));
            var buildMs = build.ElapsedMilliseconds;
            var w = new Window { Content = host, Width = 1280, Height = 720, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = 50, Top = 50 };
            w.Show();
            w.Activate();
            Sleep(1500);
            proc.Refresh();
            var cpu0 = proc.TotalProcessorTime;
            var sw = Stopwatch.StartNew();
            Sleep(4000);
            proc.Refresh();
            var pct = (proc.TotalProcessorTime - cpu0).TotalMilliseconds / sw.Elapsed.TotalMilliseconds * 100;
            var wsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
            var privMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);
            lines.Add($"{id,-12} cpu={pct,5:F1}%  ws={wsMb,6:F1}MB  priv={privMb,6:F1}MB  build={buildMs}ms  running={c.IsRunning}");
            w.Close();
        }
        File.WriteAllLines(outFile, lines);
    });

    private static void Sleep(int ms)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }
}
