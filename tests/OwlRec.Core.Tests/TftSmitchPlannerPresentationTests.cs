using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OwlRec.Plugin.TftAugments;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftSmitchPlannerPresentationTests
{
    [Fact]
    public void PortraitIdsUseTheExactPinnedSet19ArtWithNoNameGuessing()
    {
        Assert.Equal(94, TftSmitchPlannerPortraits.KnownIconFiles.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("DA_19_Ahri.png", TftSmitchPlannerPortraits.GetFileForUnit("Ahri"));
        Assert.Equal("DA_AkaliKDA19.png", TftSmitchPlannerPortraits.GetFileForUnit("AkaliKDA"));
        Assert.Equal("DA_Akali_TrueDamage19.png", TftSmitchPlannerPortraits.GetFileForUnit("AkaliTrueDamage"));
        Assert.Equal("DA_Kaisa19.png", TftSmitchPlannerPortraits.GetFileForUnit("KaiSa"));
        Assert.Equal("DA_Seraphine19_Indie.png", TftSmitchPlannerPortraits.GetFileForUnit("Seraphine"));
        Assert.Equal("DA_Nunu19.png", TftSmitchPlannerPortraits.GetFileForUnit("NunuWillump"));
        Assert.Null(TftSmitchPlannerPortraits.GetFileForUnit("Akali"));
        Assert.Null(TftSmitchPlannerPortraits.GetFileForUnit("TFT18_Gnar"));
        Assert.Null(TftSmitchPlannerPortraits.GetFileForUnit("../anything"));
        Assert.Equal(3, TftSmitchPlannerPortraits.ConcurrentLimit);
    }

    [Fact]
    public async Task PortraitCacheUsesKnownLocalSquareAndDoesNotStartHttpWithoutPregamePermission()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var installed = Path.Combine(root, "installed", "champ-icons");
        var cached = Path.Combine(root, "cache", "champ-icons");
        Directory.CreateDirectory(installed);
        Directory.CreateDirectory(cached);
        try
        {
            OnSta(() =>
            {
                WritePng(Path.Combine(installed, "DA_19_Ahri.png"), 64, 64, Colors.DarkCyan);
                WritePng(Path.Combine(cached, "DA_Kaisa19.png"), 64, 32, Colors.Purple);
                using var invalid = new MemoryStream("this is not a PNG"u8.ToArray());
                Assert.Null(TftSmitchPlannerPortraits.Decode(invalid));
            });
            var reader = new TftSmitchPlannerPortraits(Path.GetDirectoryName(installed)!, Path.GetDirectoryName(cached)!);
            var permissionChecks = 0;
            await reader.WarmAsync(() => { permissionChecks++; return false; }, () => { }, CancellationToken.None);
            Assert.Equal(1, permissionChecks);
            Assert.True(reader.Find("Ahri")?.IsFrozen);
            Assert.Null(reader.Find("KaiSa"));
            Assert.False(Directory.Exists(Path.Combine(root, "cache", "planner-portraits-16.23.1")));
        }
        finally
        {
            File.Delete(Path.Combine(installed, "DA_19_Ahri.png"));
            File.Delete(Path.Combine(cached, "DA_Kaisa19.png"));
            Directory.Delete(installed);
            Directory.Delete(cached);
            Directory.Delete(Path.Combine(root, "installed"));
            Directory.Delete(Path.Combine(root, "cache"));
            Directory.Delete(root);
        }
    }

    [Theory]
    [InlineData(340, true)]
    [InlineData(370, true)]
    [InlineData(530, false)]
    public void ReadyPopupSupportsNamedChangesDifferentOptionsAndResponsiveLayout(int width, bool stacked)
    {
        OnSta(() =>
        {
            var view = new TftSmitchPlannerWindow(new TftSmitchPlannerPortraits("unused", "unused"), () => false);
            var lucian = new TftPlanUnit("Lucian", "Lucian", "路西恩", 2, 1, false, []);
            var ashe = new TftPlanUnit("Ashe", "Ashe", "艾希", 2, 1, false, []);
            var gnar = new TftPlanUnit("Gnar", "Gnar", "吶兒", 1, 1, false, []);
            var traits = Enumerable.Range(1, 9).Select(i => new TftPlanTrait($"Trait {i}", $"羈絆 {i}", 1)).ToArray();
            var plan = new TftPlanSearch([
                new([lucian], [lucian], [gnar], traits),
                new([ashe], [ashe], [], traits)
            ], false, false);
            int? remembered = null;
            view.Populate(0, "ready", plan, 0, key => TftSmitchPlannerExtension.Text(key, 0), i => remembered = i);
            var surface = (FrameworkElement)view.Content;
            var height = (int)view.MeasurePopupHeight(width, 800);
            Layout(surface, width, height);

            var descendants = Descendants(surface).ToArray();
            var field = descendants.OfType<TextBlock>().Single(t => t.Text == "上場");
            var bench = descendants.OfType<TextBlock>().Single(t => t.Text == "下場");
            var fieldBox = field.TransformToAncestor(surface).Transform(new Point());
            var benchBox = bench.TransformToAncestor(surface).Transform(new Point());
            Assert.Equal(stacked, benchBox.Y > fieldBox.Y + 10);
            Assert.Contains(descendants.OfType<TextBlock>(), t => t.Text == "路西恩");
            Assert.Contains(descendants.OfType<TextBlock>(), t => t.Text == "吶兒");
            Assert.Contains(descendants.OfType<TextBlock>(), t => t.Text.Contains("目標 9 個", StringComparison.Ordinal));
            var logo = Assert.Single(descendants.OfType<Image>(), image => image.Name == "OwlRecMark");
            Assert.True(Assert.IsAssignableFrom<BitmapSource>(logo.Source).PixelWidth > 0);
            Assert.False(logo.Focusable);
            Assert.DoesNotContain(descendants.OfType<Image>(), image => image.Name != "OwlRecMark" && image.Source is not null);
            var close = descendants.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "關閉");
            Assert.True(close.Focusable);
            Assert.IsType<Border>(VisualTreeHelper.GetChild(close, 0));
            var disclosure = descendants.OfType<Button>().Single(b => b.Content as string == "查看完整棋盤與條件");
            var disclosureBottom = disclosure.TransformToAncestor(surface).Transform(new Point(0, disclosure.ActualHeight)).Y;
            Assert.InRange(height - disclosureBottom, 14, 20);
            var scroll = Assert.Single(descendants.OfType<ScrollViewer>());
            Assert.Equal(Visibility.Collapsed, scroll.ComputedVerticalScrollBarVisibility);

            disclosure.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(240, view.MeasurePopupHeight(width, 240));
            Layout(surface, width, 240);
            Assert.Equal(Visibility.Visible, scroll.ComputedVerticalScrollBarVisibility);
            disclosure.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            var option2 = descendants.OfType<RadioButton>().Where(b => b.Content as string == "方案 2").Single();
            option2.IsChecked = true;
            Layout(surface, width, (int)view.MeasurePopupHeight(width, 800));
            Assert.Equal(1, remembered);
            var selection = Descendants(surface).OfType<TextBlock>().ToArray();
            Assert.Contains(selection, t => t.Text == "艾希");
            Assert.Contains(selection, t => t.Text == "不用換下棋子");
            Assert.DoesNotContain(selection, t => t.Text == "路西恩");
            view.Close();
        });
    }

    [Fact]
    public void EnglishTitleAndUnitNameWrapWithoutOverlappingCloseOnNarrowOsd()
    {
        OnSta(() =>
        {
            const int width = 340;
            var view = new TftSmitchPlannerWindow(new TftSmitchPlannerPortraits("unused", "unused"), () => false);
            try
            {
                const int english = 2;
                string Localize(string key) => TftSmitchPlannerExtension.Text(key, english);
                var nunu = new TftPlanUnit("NunuWillump", "Nunu & Willump", "努努和威朗普", 5, 1, false, []);
                var traits = Enumerable.Range(1, 9).Select(i => new TftPlanTrait($"Trait {i}", $"羈絆 {i}", 1)).ToArray();
                view.Populate(english, "ready", new TftPlanSearch([new([nunu], [nunu], [], traits)], false, false), 0, Localize, null);
                var root = (FrameworkElement)view.Content;
                Layout(root, width, (int)view.MeasurePopupHeight(width, 800));
                var elements = Descendants(root).ToArray();
                var title = elements.OfType<TextBlock>().Single(text => text.Text == Localize("title"));
                var status = elements.OfType<TextBlock>().Single(text => text.Text == Localize("ready"));
                var name = elements.OfType<TextBlock>().Single(text => AutomationProperties.GetName(text) == "Nunu & Willump");
                var close = elements.OfType<Button>().Single(button => AutomationProperties.GetName(button) == Localize("close"));
                var titleRight = title.TransformToAncestor(root).Transform(new Point(title.ActualWidth, 0)).X;
                var closeLeft = close.TransformToAncestor(root).Transform(new Point()).X;
                Assert.True(titleRight <= closeLeft);
                Assert.Equal(TextWrapping.Wrap, title.TextWrapping);
                Assert.Equal(TextTrimming.None, title.TextTrimming);
                Assert.Equal(TextWrapping.Wrap, name.TextWrapping);
                Assert.True(title.FontSize > name.FontSize && name.FontSize > status.FontSize);
            }
            finally { view.Close(); }
        });
    }

    private static void Layout(FrameworkElement element, int width, int height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject node)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void WritePng(string path, int width, int height, Color color)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B; pixels[i + 1] = color.G; pixels[i + 2] = color.R; pixels[i + 3] = 255;
        }
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void OnSta(Action work)
    {
        ExceptionDispatchInfo? failure = null;
        var sta = new Thread(() =>
        {
            try { work(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        Assert.True(sta.Join(TimeSpan.FromSeconds(10)));
        failure?.Throw();
    }
}
