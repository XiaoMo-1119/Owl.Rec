using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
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

    [Fact]
    public void RecallWindowLoadsPackagedAndUserArtWithoutPreparationOrHttp()
    {
        OnSta(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            var program = Path.Combine(root, "app");
            Directory.CreateDirectory(program);
            var marker = Path.Combine(program, "owlrec-install-layout.v1");
            File.WriteAllText(marker, "fixture");
            var plugin = Path.Combine(root, "Plugins", "tft-augments");
            Assert.Equal(plugin, TftSmitchPlannerPortraits.ResolvePluginRoot(program));
            Assert.Equal(Path.Combine(root, "flat", "Plugins", "tft-augments"),
                TftSmitchPlannerPortraits.ResolvePluginRoot(Path.Combine(root, "flat")));
            var cache = Path.Combine(root, "cache");
            var packaged = Path.Combine(plugin, "champ-icons", "DA_Kayn19_Splash.png");
            var square = Path.Combine(cache, "board-portraits-16.24.1", "DA_Sett19.png");
            var trait = Path.Combine(cache, "trait-icons", "DA_Heartsteel19.png");
            try
            {
                foreach (var file in new[] { packaged, square, trait }) Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                WritePng(packaged, 256, 152, Colors.DarkCyan);
                WritePng(square, 64, 64, Colors.DarkOrange);
                WritePng(trait, 32, 32, Colors.Lavender);
                var reader = new TftSmitchPlannerPortraits(plugin, cache);
                Assert.Equal("DA_RnB19.png", TftSmitchPlannerPortraits.GetFileForTrait("RAndB"));
                Assert.Null(TftSmitchPlannerPortraits.GetFileForTrait("HeartSteel"));
                Assert.Null(reader.Find("Kayn"));
                Assert.Null(reader.FindTrait("Heartsteel"));
                var start = new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);
                var rules = TftSmitchPlannerBundledRules.At(start)!;
                Assert.All(rules.Traits, rule => Assert.NotNull(TftSmitchPlannerPortraits.GetFileForTrait(rule.Key)));
                var kayn = rules.Units.Single(u => u.Key == "Kayn");
                var sett = rules.Units.Single(u => u.Key == "Sett");
                var ezreal = rules.Units.Single(u => u.Key == "Ezreal");
                var heart = rules.Traits.Single(t => t.Key == "Heartsteel");
                var front = rules.Traits.Single(t => t.Key == "Frontman");
                var evidence = new[] { new TftPlanTraitChange(heart, 2, 3, false), new TftPlanTraitChange(front, 2, 2, false) };
                TftPlanOption MakeOption(TftPlanUnit add, int count) =>
                    new([add], [add], [], [heart, front]) { TraitChanges = [evidence[0], evidence[1] with { AfterCount = count }] };
                var value = new TftPlanSearch([MakeOption(kayn, 2), MakeOption(sett, 3), MakeOption(ezreal, 2)], false, false);
                var view = new TftSmitchPlannerWindow(reader, () => false, isRecall: true);
                var selection = -1;
                try
                {
                    view.Populate(0, "readyLocal", value, 0, key => TftSmitchPlannerExtension.Text(key, 0), index => selection = index);
                    var surface = (FrameworkElement)view.Content;
                    Layout(surface, 530, (int)view.MeasurePopupHeight(530, 800));
                    PumpUntil(() => Descendants(surface).OfType<Image>().Any(i => i.Name != "OwlRecMark" && i.Source is not null));
                    Assert.NotNull(reader.Find("Kayn"));
                    Assert.NotNull(reader.Find("Sett"));
                    Assert.NotNull(reader.FindTrait("Heartsteel"));
                    Assert.Equal(152, reader.Find("Kayn")!.PixelWidth);
                    Assert.True(reader.Find("Kayn")!.IsFrozen);
                    Assert.Equal(64, reader.Find("Sett")!.PixelWidth);
                    Assert.Equal(32, reader.FindTrait("Heartsteel")!.PixelWidth);
                    Layout(surface, 530, (int)view.MeasurePopupHeight(530, 800));
                    var controls = Descendants(surface).ToArray();
                    Assert.Contains(controls.OfType<TextBlock>(), t => t.Text == "擇一上場");
                    var alternatives = controls.OfType<RadioButton>().OrderBy(c => AutomationProperties.GetAutomationId(c)).ToArray();
                    Assert.Equal(3, alternatives.Length);
                    Assert.Equal(UnitName(kayn), AutomationProperties.GetName(alternatives[0]));
                    Assert.DoesNotContain("2 → 3", AutomationProperties.GetHelpText(alternatives[0]));
                    Assert.Contains("2 → 3", AutomationProperties.GetHelpText(alternatives[1]));
                    Assert.Equal(3, controls.OfType<Image>().Where(image => image.Name != "OwlRecMark")
                        .Select(image => image.Source).OfType<BitmapSource>().Distinct().Count());
                    Assert.Contains(controls.OfType<TextBlock>(), text => text.Text == UnitName(ezreal) && text.ActualHeight > 0);
                    Assert.Null(reader.Find("Ezreal")); // readable fallback, not a substitute portrait
                    Assert.False(Directory.Exists(Path.Combine(cache, "planner-portraits-16.23.1")));
                    alternatives[1].IsChecked = true;
                    Layout(surface, 530, (int)view.MeasurePopupHeight(530, 800));
                    Assert.Equal(1, selection);
                    Assert.Contains(Descendants(surface).OfType<FrameworkElement>(), badge =>
                        (AutomationProperties.GetName(badge) ?? "").Contains("2 → 3", StringComparison.Ordinal));
                }
                finally { view.Close(); }
            }
            finally
            {
                foreach (var path in new[] { packaged, square, trait, marker }) File.Delete(path);
                foreach (var dir in new[] { Path.GetDirectoryName(packaged)!, plugin, Path.GetDirectoryName(plugin)!,
                    Path.GetDirectoryName(trait)!, Path.GetDirectoryName(square)!, cache, program, root })
                    if (Directory.Exists(dir)) Directory.Delete(dir);
            }
        });

        static string UnitName(TftPlanUnit unit) => unit.Chinese;
    }

    private static void PumpUntil(Func<bool> ready)
    {
        var frame = new DispatcherFrame();
        var start = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (ready() || start.Elapsed > TimeSpan.FromSeconds(2)) frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Assert.True(ready(), "Both portrait and trait art should refresh on first local recall.");
    }

    [Fact]
    public void SeparatePlansWithTheSameGainHaveDistinctLabelsAndExactSwapHelp()
    {
        OnSta(() =>
        {
            var view = new TftSmitchPlannerWindow(new TftSmitchPlannerPortraits("unused", "unused"), () => false);
            try
            {
                var heart = new TftPlanTrait("Heartsteel", "心鋼之聲", 1) { Key = "Heartsteel" };
                var front = new TftPlanTrait("Frontman", "主唱", 2) { Key = "Frontman" };
                var kayn = new TftPlanUnit("Kayn", "Kayn", "慨影", 1, 1, false, []);
                var sett = new TftPlanUnit("Sett", "Sett", "賽特", 2, 1, false, []);
                var ezreal = new TftPlanUnit("Ezreal", "Ezreal", "伊澤瑞爾", 4, 1, false, []);
                TftPlanOption Option(TftPlanUnit add, TftPlanUnit remove, int frontAfter) =>
                    new([add], [add], [remove], [heart, front])
                    { TraitChanges = [new(heart, 0, 1, false), new(front, 3, frontAfter, false)] };
                var plan = new TftPlanSearch([Option(kayn, ezreal, 3), Option(sett, kayn, 2)], false, false);
                view.Populate(0, "ready", plan, 0, key => TftSmitchPlannerExtension.Text(key, 0), null);
                var surface = (FrameworkElement)view.Content;
                Layout(surface, 530, (int)view.MeasurePopupHeight(530, 800));
                var groups = Descendants(surface).OfType<RadioButton>().ToArray();
                Assert.Equal(new[] { "1 · 開 心鋼之聲", "2 · 開 心鋼之聲" }, groups.Select(button => AutomationProperties.GetName(button)));
                Assert.Contains("下場：伊澤瑞爾", AutomationProperties.GetHelpText(groups[0]));
                Assert.Contains("下場：慨影", AutomationProperties.GetHelpText(groups[1]));
            }
            finally { view.Close(); }
        });
    }

    [Theory]
    [InlineData(350, 5, 3)]
    [InlineData(530, 5, 5)]
    [InlineData(350, 7, 4)]
    [InlineData(530, 7, 7)]
    public void CostColoredChoicesUseBalancedLanesAndKeepTheirLabels(int width, int count, int firstRow)
    {
        OnSta(() =>
        {
            var view = new TftSmitchPlannerWindow(new TftSmitchPlannerPortraits("unused", "unused"), () => false);
            try
            {
                var goal = new TftPlanTrait("Goal", "測試羈絆", 1);
                TftPlanOption Choice(int cost)
                {
                    var unit = new TftPlanUnit($"Test{cost}", $"Test {cost}", $"測試棋子{cost}", cost, 1, false, []);
                    return new([unit], [unit], [], [goal]) { TraitChanges = [new(goal, 0, 1, false)] };
                }
                var plan = new TftPlanSearch([Choice(1), Choice(2), Choice(3)], false, false)
                    { VerifiedSlotAlternatives = Enumerable.Range(4, count - 3).Select(Choice).ToArray() };
                view.Populate(0, "ready", plan, 2, key => TftSmitchPlannerExtension.Text(key, 0), null);
                var surface = (FrameworkElement)view.Content;
                Layout(surface, width, (int)view.MeasurePopupHeight(width, 800));
                var controls = Descendants(surface).ToArray();
                var buttons = controls.OfType<RadioButton>().ToArray();
                Assert.Equal(count, buttons.Length);
                var positions = buttons.Select(button => button.TransformToAncestor(surface).Transform(new Point())).ToArray();
                Assert.Equal(firstRow, positions.Count(p => p.Y == positions[0].Y));
                Assert.InRange(positions.Select(p => p.Y).Distinct().Count(), 1, 2);
                Assert.Single(controls.OfType<TextBlock>(), text => text.Text == "擇一上場" && text.ActualHeight > 0);
                Assert.DoesNotContain(controls.OfType<TextBlock>(), text => (text.Text is "上場" or "下場") && text.ActualHeight > 0);
                for (var i = 0; i < buttons.Length; i++)
                {
                    var button = buttons[i];
                    Assert.InRange(positions[i].X + button.ActualWidth, 0, width);
                    Assert.InRange(Math.Abs(button.ActualWidth - buttons[0].ActualWidth), 0, 1);
                    Assert.InRange(Math.Abs(button.ActualHeight - buttons[0].ActualHeight), 0, 1);
                    Assert.Contains($"{i + 1} 費", AutomationProperties.GetHelpText(button));
                    var name = Assert.Single(Descendants(button).OfType<TextBlock>(), text => text.Text == $"測試棋子{i + 1}");
                    Assert.True(name.ActualHeight >= 20 && name.ActualWidth <= button.ActualWidth);
                    var frame = Assert.IsType<Border>(button.Template.FindName("Frame", button));
                    Assert.Equal(button.BorderBrush, frame.BorderBrush);
                    var selection = Assert.IsType<Border>(button.Template.FindName("Selection", button));
                    Assert.Equal(i == 2 ? Visibility.Visible : Visibility.Collapsed, selection.Visibility);
                    if (i == 2)
                    {
                        Assert.True(button.IsChecked);
                        Assert.IsType<System.Windows.Shapes.Path>(selection.Child);
                    }
                }
                Assert.Equal(5, buttons.Select(b => b.BorderBrush.ToString()).Distinct().Count());
            }
            finally { view.Close(); }
        });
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
            Assert.Contains(descendants.OfType<TextBlock>(), t =>
                AutomationProperties.GetName(t).Contains("目標 9 個", StringComparison.Ordinal));
            var logo = Assert.Single(descendants.OfType<Image>(), image => image.Name == "OwlRecMark");
            Assert.True(Assert.IsAssignableFrom<BitmapSource>(logo.Source).PixelWidth > 0);
            Assert.False(logo.Focusable);
            Assert.DoesNotContain(descendants.OfType<Image>(), image => image.Name != "OwlRecMark" && image.Source is not null);
            var close = descendants.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "關閉");
            Assert.True(close.Focusable);
            Assert.IsType<Border>(VisualTreeHelper.GetChild(close, 0));
            var disclosure = descendants.OfType<Button>().Single(b => b.Content as string == "棋盤與條件");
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
                var status = elements.OfType<TextBlock>().Single(text => text.Text == Localize("battleConditionShort"));
                var name = elements.OfType<TextBlock>().Single(text => text.ActualHeight > 0 &&
                    AutomationProperties.GetName(text) == "Nunu & Willump");
                var close = elements.OfType<Button>().Single(button => AutomationProperties.GetName(button) == Localize("close"));
                var titleRight = title.TransformToAncestor(root).Transform(new Point(title.ActualWidth, 0)).X;
                var closeLeft = close.TransformToAncestor(root).Transform(new Point()).X;
                Assert.True(titleRight <= closeLeft);
                Assert.Equal(TextWrapping.Wrap, title.TextWrapping);
                Assert.Equal(TextTrimming.None, title.TextTrimming);
                Assert.Equal(TextWrapping.Wrap, name.TextWrapping);
                Assert.True(title.FontSize > name.FontSize && name.FontSize >= status.FontSize);
            }
            finally { view.Close(); }
        });
    }

    [Theory]
    [InlineData(0, "zh-TW")]
    [InlineData(1, "zh-CN")]
    [InlineData(2, "en-US")]
    public void InterfaceTypographyUsesLocalizedMainFacesWithStableSpacing(int language, string languageTag)
    {
        OnSta(() =>
        {
            var installed = Fonts.SystemFontFamilies.SelectMany(family => family.FamilyNames.Values.Append(family.Source))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var view = new TftSmitchPlannerWindow(new TftSmitchPlannerPortraits("unused", "unused"), () => false);
            try
            {
                string Localize(string key) => TftSmitchPlannerExtension.Text(key, language);
                var unit = new TftPlanUnit("Ashe", "Ashe", "艾希", 2, 1, false, []);
                var traits = Enumerable.Range(1, 9).Select(i => new TftPlanTrait($"Trait {i}", $"羈絆 {i}", 1)).ToArray();
                var option = new TftPlanOption([unit], [unit], [], traits);
                view.Populate(language, "ready", new TftPlanSearch([option, option], false, false), 0, Localize, null);
                var root = (FrameworkElement)view.Content;
                var height = (int)view.MeasurePopupHeight(340, 800);
                Layout(root, 340, height);
                var elements = Descendants(root).ToArray();
                var title = elements.OfType<TextBlock>().Single(text => text.Text == Localize("title"));
                var expectedGoal = string.Format(Localize("goal"), 9, 9);
                var metric = elements.OfType<TextBlock>().Single(text => AutomationProperties.GetName(text) == expectedGoal);
                var choices = elements.OfType<RadioButton>().OrderBy(button => (string)button.Content).ToArray();
                var name = elements.OfType<TextBlock>().Single(text => AutomationProperties.GetName(text) ==
                    (language == 2 ? "Ashe" : "艾希") && text.ActualHeight > 0);

                Assert.Equal(languageTag, title.Language.IetfLanguageTag, ignoreCase: true);
                Assert.Equal(FontWeights.Bold, title.FontWeight);
                Assert.Equal(FontWeights.Medium, name.FontWeight);
                Assert.All(choices, choice =>
                {
                    Assert.Equal(FontWeights.Medium, choice.FontWeight);
                    Assert.Equal(title.FontFamily.Source, choice.FontFamily.Source);
                });
                Assert.Equal(TextFormattingMode.Ideal, TextOptions.GetTextFormattingMode(title));
                Assert.Equal(TextRenderingMode.Grayscale, TextOptions.GetTextRenderingMode(title));
                Assert.Equal(24, title.LineHeight);
                Assert.Equal(20, name.LineHeight);
                Assert.Equal(18, metric.LineHeight);
                Assert.Equal(string.Format(Localize("compactGoal"), 9, 9), metric.Text);
                Assert.Equal(FontNumeralAlignment.Tabular, Typography.GetNumeralAlignment(metric));
                Assert.Equal(title.FontFamily.Source, metric.FontFamily.Source);

                if (language == 0 && installed.Contains("Noto Sans TC"))
                {
                    Assert.Contains("Noto Sans TC", title.FontFamily.Source);
                    var bitmap = new RenderTargetBitmap(340, height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    Assert.Contains(Glyphs(VisualTreeHelper.GetDrawing(title)), run =>
                        run.GlyphTypeface.FamilyNames.Values.Any(name => name.StartsWith("Noto Sans TC", StringComparison.OrdinalIgnoreCase)));
                }
                else if (language == 1 && !installed.Contains("Noto Sans SC") && installed.Contains("Microsoft YaHei UI"))
                {
                    Assert.Contains("Microsoft YaHei UI", title.FontFamily.Source);
                    Assert.True(!title.FontFamily.Source.Contains("Noto Sans TC", StringComparison.Ordinal) ||
                        title.FontFamily.Source.IndexOf("Microsoft YaHei UI", StringComparison.Ordinal) <
                        title.FontFamily.Source.IndexOf("Noto Sans TC", StringComparison.Ordinal));
                }
            }
            finally { view.Close(); }
        });
    }

    private static IEnumerable<GlyphRun> Glyphs(Drawing? drawing) => drawing switch
    {
        GlyphRunDrawing glyph => [glyph.GlyphRun],
        DrawingGroup group => group.Children.SelectMany(Glyphs),
        _ => []
    };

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
