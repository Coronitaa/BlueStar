using System.Linq;
using System.Windows;
using System.Windows.Controls;
using BlueStar.App.Controls;
using Xunit;

namespace BlueStar.App.Tests;

public class VirtualizingWrapPanelStretchTests
{
    private static (ScrollViewer Scroller, ItemsControl Items) Build(int itemCount, int columns, double cardHeight)
    {
        var card = new FrameworkElementFactory(typeof(Border));
        card.SetValue(FrameworkElement.HeightProperty, cardHeight);

        var panel = new FrameworkElementFactory(typeof(VirtualizingWrapPanel));
        panel.SetValue(VirtualizingWrapPanel.ColumnsProperty, columns);

        var items = new ItemsControl
        {
            ItemsSource = Enumerable.Range(0, itemCount).ToList(),
            ItemTemplate = new DataTemplate { VisualTree = card },
            ItemsPanel = new ItemsPanelTemplate { VisualTree = panel },
        };

        var scroller = new ScrollViewer { Content = items, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroller.Measure(new Size(900, 600));
        scroller.Arrange(new Rect(0, 0, 900, 600));
        scroller.UpdateLayout();
        return (scroller, items);
    }

    private static VirtualizingWrapPanel PanelOf(ItemsControl items) =>
        FindPanel(items) ?? throw new InvalidOperationException("The items control did not create its panel.");

    private static VirtualizingWrapPanel? FindPanel(DependencyObject root)
    {
        if (root is VirtualizingWrapPanel p) return p;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (FindPanel(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        }
        return null;
    }

    [Fact]
    public void StretchColumns_RealizeOnlyTheRowsInView_ButReserveTheFullHeight()
    {
        StaTestHelper.Run(() =>
        {
            var (_, items) = Build(itemCount: 600, columns: 3, cardHeight: 100);
            var panel = PanelOf(items);

            // 200 rows of 100 px are reserved, but only the viewport plus the buffer rows exist.
            Assert.InRange(panel.Children.Count, 3, 60);
            Assert.Equal(200 * 100, panel.DesiredSize.Height, 1);
        });
    }

    [Fact]
    public void StretchColumns_SplitTheWidthEvenly()
    {
        StaTestHelper.Run(() =>
        {
            var (_, items) = Build(itemCount: 9, columns: 3, cardHeight: 100);
            var panel = PanelOf(items);

            var widths = panel.Children.Cast<FrameworkElement>().Select(c => Math.Round(c.ActualWidth)).Distinct().ToList();
            Assert.Single(widths);
            Assert.Equal(Math.Round(panel.ActualWidth / 3), widths[0]);
        });
    }

    [Fact]
    public void StretchColumns_RowsFollowTheirNaturalHeight_WhenTheModeShrinksTheCards()
    {
        StaTestHelper.Run(() =>
        {
            var panel = new FrameworkElementFactory(typeof(VirtualizingWrapPanel));
            panel.SetValue(VirtualizingWrapPanel.ColumnsProperty, 3);
            var items = new ItemsControl
            {
                ItemsSource = Enumerable.Range(0, 20).ToList(),
                ItemsPanel = new ItemsPanelTemplate { VisualTree = panel },
            };
            var scroller = new ScrollViewer { Content = items, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            DataTemplate Sized(double height)
            {
                var b = new FrameworkElementFactory(typeof(Border));
                b.SetValue(FrameworkElement.HeightProperty, height);
                return new DataTemplate { VisualTree = b };
            }
            void Relayout()
            {
                scroller.Measure(new Size(900, 600));
                scroller.Arrange(new Rect(0, 0, 900, 600));
                scroller.UpdateLayout();
            }
            items.ItemTemplate = Sized(600); // large cards
            Relayout();

            // Library list mode: one column; a pass can still see the old tall cards before the rows replace them.
            PanelOf(items).Columns = 1;
            Relayout();
            items.ItemTemplate = Sized(80);
            Relayout();

            var rows = PanelOf(items).Children.Cast<FrameworkElement>().ToList();
            Assert.NotEmpty(rows);
            Assert.All(rows, r => Assert.Equal(80, r.ActualHeight, 1));
            Assert.Equal(20 * 80, PanelOf(items).DesiredSize.Height, 1);
        });
    }
}
