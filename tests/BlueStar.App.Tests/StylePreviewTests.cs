using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BlueStar.App.Controls;
using BlueStar.App.Services;
using Xunit;

namespace BlueStar.App.Tests;

/// <summary>Opt-in tool: BLUESTAR_STYLE_PNG=dir [BLUESTAR_BACKDROP_EFFECTS=a,b] renders each style's backdrop with sample skinned cards to dir/style.png.</summary>
[Collection("Accent")]
public sealed class StylePreviewTests
{
    [Fact]
    public void Saves_style_previews_when_env_var_set() => StaTestHelper.Run(() =>
    {
        if (Environment.GetEnvironmentVariable("BLUESTAR_STYLE_PNG") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        var only = Environment.GetEnvironmentVariable("BLUESTAR_BACKDROP_EFFECTS")?.Split(',');
        foreach (var style in StyleCatalog.Styles.Where(s => only is null || only.Contains(s.Id)))
        {
            var rtb = Render(style);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(Path.Combine(dir, style.Id + ".png"));
            enc.Save(fs);
        }
        SkinState.Current.Set(SkinSpec.Plain, Color.FromRgb(0x1B, 0x90, 0xFF), Color.FromRgb(0x16, 0x16, 0x1B));
    });

    private static RenderTargetBitmap Render(StyleChoice style)
    {
        SkinState.Current.Set(style.Skin, style.Primary, style.Surface, style.Secondary);
        var skin = style.Skin;
        var font = StyleCatalog.FontFamilyOf(style.Font) ?? new FontFamily("Segoe UI");
        var fill = skin.Fill == CardFill.Solid ? new SolidColorBrush(style.Surface) : Gradient(skin.Fill, style.Surface);
        Brush border = skin.Border switch
        {
            CardBorder.None => Brushes.Transparent,
            CardBorder.Glow => new SolidColorBrush(Color.FromArgb(0x90, style.Primary.R, style.Primary.G, style.Primary.B)),
            CardBorder.Neon => new SolidColorBrush(style.Primary),
            CardBorder.Thin => new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)),
            _ => new SolidColorBrush(Color.FromArgb(0x60, 255, 255, 255))
        };
        var root = new Grid { Width = 1280, Height = 720, Background = new SolidColorBrush(style.Background) };
        root.Children.Add(new ThemeBackdrop { Effect = style.Id, Primary = style.Primary, Secondary = style.Secondary, Background = style.Background });
        var panel = new Grid();
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        panel.ColumnDefinitions.Add(new ColumnDefinition());
        panel.Margin = new Thickness(0);
        Border Card(string title, string body, double w, double h, HorizontalAlignment ha, Thickness m)
        {
            var b = new Border
            {
                Width = w, Height = h, Background = fill, BorderBrush = border, BorderThickness = new Thickness(skin.Border == CardBorder.Thick ? 2 : 1),
                CornerRadius = new CornerRadius(12 * style.Radius), HorizontalAlignment = ha, VerticalAlignment = VerticalAlignment.Top, Margin = m, Padding = new Thickness(18),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = title, FontFamily = font, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
                        new TextBlock { Text = body, FontFamily = font, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xA1, 0xA1, 0xAA)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10) },
                        new Border { Background = new SolidColorBrush(style.Primary), CornerRadius = new CornerRadius(5), Width = 96, Height = 28, HorizontalAlignment = HorizontalAlignment.Left,
                            Child = new TextBlock { Text = "Play", FontFamily = font, Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } }
                    }
                }
            };
            SkinDecor.SetEnabled(b, true);
            return b;
        }
        var cards = new Canvas();
        void Place(Border b, double x, double y) { Canvas.SetLeft(b, x); Canvas.SetTop(b, y); cards.Children.Add(b); }
        Place(Card(style.Id.ToUpperInvariant(), "Library, 1428 games installed. The card skin of this style.", 340, 130, HorizontalAlignment.Left, new Thickness()), 560, 70);
        Place(Card("Settings", "Second panel with the same skin, smaller.", 260, 110, HorizontalAlignment.Left, new Thickness()), 360, 380);
        Place(Card("Mods", "Third panel on the lower right.", 300, 150, HorizontalAlignment.Left, new Thickness()), 800, 420);
        root.Children.Add(cards);
        root.Children.Add(new SkinTextureOverlay());
        var window = new Window
        {
            Content = root, Width = 1280, Height = 720, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
            Left = -6000, Top = 0, SizeToContent = SizeToContent.WidthAndHeight, AllowsTransparency = false
        };
        window.Show();
        Pump();
        Pump();
        var rtb = new RenderTargetBitmap(1280, 720, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(window);
        window.Close();
        Pump();
        return rtb;
    }

    private static Brush Gradient(CardFill fill, Color surface)
    {
        var lit = ColourMath.Lerp(surface, Colors.White, fill == CardFill.Glass ? 0.09 : 0.07);
        return fill == CardFill.Glass
            ? new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0xE0, lit.R, lit.G, lit.B), 0), new(Color.FromArgb(0xD2, surface.R, surface.G, surface.B), 0.4), new(Color.FromArgb(0xC8, surface.R, surface.G, surface.B), 1)
            }, 90)
            : new LinearGradientBrush(lit, surface, 90);
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
