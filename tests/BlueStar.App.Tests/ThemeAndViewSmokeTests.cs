using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using BlueStar.App.Views;
using FluentAssertions;
using Xunit;

namespace BlueStar.App.Tests;

// Catches XAML parse crashes and missing StaticResource keys (e.g. a converter declared after its first use).
public sealed class ThemeAndViewSmokeTests
{
    // Same order as src/BlueStar.App/App.xaml.
    private static readonly string[] Themes = ["Colors", "Icons", "Typography", "Motion", "Controls", "DarkTheme", "Strings.en"];

    [Fact]
    public void Theme_dictionaries_load_in_app_order_without_errors()
    {
        StaTestHelper.Run(() =>
        {
            var root = new ResourceDictionary();
            foreach (var name in Themes)
                root.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"pack://application:,,,/BlueStar;component/Themes/{name}.xaml", UriKind.Absolute)
                });
            root.MergedDictionaries.Should().HaveCount(Themes.Length);
        });
    }

    public static IEnumerable<object[]> Views() =>
    [
        [typeof(SettingsView)], [typeof(HomeView)], [typeof(BrowseView)], [typeof(LibraryView)], [typeof(InstanceDetailView)], [typeof(DownloadsView)], [typeof(BlueStar.App.Controls.CommandPaletteOverlay)]
    ];

    [Theory]
    [MemberData(nameof(Views))]
    public void View_builds_and_lays_out(Type viewType)
    {
        StaTestHelper.Run(() =>
        {
            var view = (FrameworkElement)Activator.CreateInstance(viewType)!;
            view.Measure(new Size(1280, 800));
            view.Arrange(new Rect(0, 0, 1280, 800));
            view.UpdateLayout();
            view.Should().BeAssignableTo<UserControl>();
        });
    }

    [Theory]
    [InlineData("Strings.en")]
    [InlineData("Strings.es")]
    public void Localized_dictionaries_load_and_views_lay_out_in_both_languages(string languageDict)
    {
        StaTestHelper.Run(() =>
        {
            var merged = Application.Current!.Resources.MergedDictionaries;
            var previousStrings = merged.FirstOrDefault(d => d.Source?.OriginalString.Contains("Strings.", StringComparison.OrdinalIgnoreCase) == true);
            var targetDict = new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/BlueStar;component/Themes/{languageDict}.xaml", UriKind.Absolute)
            };

            try
            {
                if (previousStrings != null) merged.Remove(previousStrings);
                merged.Add(targetDict);

                foreach (var viewType in new[] { typeof(BrowseView), typeof(DownloadsView), typeof(InstanceDetailView), typeof(BlueStar.App.Controls.CommandPaletteOverlay) })
                {
                    var view = (FrameworkElement)Activator.CreateInstance(viewType)!;
                    view.Measure(new Size(1280, 800));
                    view.Arrange(new Rect(0, 0, 1280, 800));
                    view.UpdateLayout();
                    view.Should().BeAssignableTo<UserControl>();
                }
            }
            finally
            {
                merged.Remove(targetDict);
                if (previousStrings != null) merged.Add(previousStrings);
            }
        });
    }

    // StaticResource resolves at load time, so a key used above its own definition in the same file crashes once the
    // template is first built (e.g. only when a list gets items) - which the construction test above can miss.
    [Fact]
    public void No_xaml_file_uses_a_local_StaticResource_before_defining_it()
    {
        var app = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src", "BlueStar.App"));
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(app, "*.xaml", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                              && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
        {
            var text = File.ReadAllText(file);
            foreach (Match def in Regex.Matches(text, "x:Key=\"([^\"{}]+)\""))
            {
                var key = Regex.Escape(def.Groups[1].Value);
                var use = Regex.Match(text, @"\{StaticResource\s+" + key + @"\s*\}");
                if (use.Success && use.Index < def.Index)
                    problems.Add($"{Path.GetFileName(file)}: '{def.Groups[1].Value}' used before its definition");
            }
        }
        problems.Should().BeEmpty();
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
