using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OwlRec.Core.Models;
using OwlRec.Core.Plugins;
using OwlRec.Plugin.TftAugments;
using Windows.Media.Ocr;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class TftAugmentIdentityOcrTests
{
    private static string Ffmpeg => Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", "ffmpeg.exe");
    public sealed class WithChineseOcrAttribute : FactAttribute
    {
        public WithChineseOcrAttribute()
        {
            if (!File.Exists(Ffmpeg) || !OcrEngine.AvailableRecognizerLanguages.Any(l =>
                    l.LanguageTag.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase) ||
                    l.LanguageTag.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase)))
                Skip = "The end-to-end fixture requires the native Traditional Chinese OCR pack and FFmpeg.";
        }
    }

    // No user recordings or pre-recognized strings. Feed generated 1080p offer pixels through
    // the same public plugin entry point as Review; the other cards contain rival evidence.
    [WithChineseOcr]
    public async Task RecordedOfferResolvesBothDirectionsAndAbstainsWithoutItsOwnEffect()
    {
        var root = Directory.CreateTempSubdirectory("owlrec-augment-id-");
        try
        {
            var components = TftAugmentIdentityTests.Components;
            var champions = TftAugmentIdentityTests.Champions;
            var left = TftAugmentIdentityTests.CatalogCard("L", "全副武裝慷慨大方", "左");
            var mid = TftAugmentIdentityTests.CatalogCard("M", "錫柯的號角", "中");
            var cards = new[] { champions, components, left, mid }.Select(c =>
                new TftAugmentCardInfo(c.Id, c.Name, c.Description, c.Locale, c.ImageFile, c.Category)).ToArray();

            foreach (var actual in new[] { components, champions, null })
            {
                var frame = Path.Combine(root.FullName, "offer.png");
                var video = Path.Combine(root.FullName, "offer.mp4");
                var ownBody = actual == components ? new[] { "從3個組件中選擇1個。接下來2回", "合，獲得該組件的1個複製品。" }
                    : actual == champions ? ["每場玩家戰鬥後，獲得盤面上", "隨機一名英雄的複製體。"] : Array.Empty<string>();
                DrawFrame(frame, ownBody);
                var psi = new ProcessStartInfo(Ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                foreach (var arg in new[] { "-y", "-loglevel", "error", "-loop", "1", "-framerate", "6", "-i", frame,
                    "-frames:v", "5", "-c:v", "libx264", "-preset", "ultrafast", "-threads", "1", "-pix_fmt", "yuv420p", video })
                    psi.ArgumentList.Add(arg);
                using var ff = Process.Start(psi)!;
                var stderr = ff.StandardError.ReadToEndAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                await ff.WaitForExitAsync(timeout.Token);
                Assert.True(ff.ExitCode == 0, await stderr);
                var now = DateTimeOffset.UtcNow;
                var clip = new ClipRecord { GameId = "tft", FilePath = video, DurationSeconds = 5.0 / 6,
                    Events = [new("a", "c", TimelineEventType.Objective, "增幅裝置 (Stage 3-2)", 0, now)],
                    Metadata = new() { TftClickHints = [new(2, 4.0 / 6, now)] } };
                var review = await new TftAugmentPluginEntry().AnalyzeAsync(clip, Ffmpeg, cards, [], [], null,
                    new(true, false, false), null, timeout.Token);
                var round = Assert.Single(review.Rounds);
                var choice = round.Slots[2].Initial;
                Assert.NotNull(choice);
                Assert.Equal("複製", choice.Name);
                Assert.Equal(actual?.Id, choice.CatalogId);
                Assert.Equal(actual?.ImageFile, choice.ImageFile);
                Assert.Equal(actual?.Category, choice.Category);
                Assert.Equal(choice with { OffsetSeconds = 4.0 / 6 }, round.Selected);
                Assert.Empty(round.Slots[2].Replacements);
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private static void DrawFrame(string path, string[] rightBody)
    {
        Exception? failure = null;
        var worker = new Thread(() =>
        {
            try
            {
                var visual = new DrawingVisual();
                var font = new Typeface("Microsoft JhengHei");
                var tw = CultureInfo.GetCultureInfo("zh-TW");
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 1920, 1080));
                    void Text(string text, int x, int y, double size)
                    {
                        var label = new FormattedText(text, tw, FlowDirection.LeftToRight, font, size, Brushes.White, 1);
                        dc.DrawText(label, new Point(x - label.Width / 2, y));
                    }
                    Text("選一個", 960, 155, 42);
                    Text("全副武裝慷慨大方", 528, 512, 31);
                    Text("錫柯的號角", 960, 512, 31);
                    Text("複製", 1392, 512, 31);
                    Text("每場玩家戰鬥後，獲得盤面上", 528, 572, 20);
                    Text("隨機一名英雄的複製體。", 528, 606, 20);
                    Text("從3個組件中選擇1個。", 960, 572, 20);
                    for (var i = 0; i < rightBody.Length; i++) Text(rightBody[i], 1392, 572 + 34 * i, 20);
                }
                var bitmap = new RenderTargetBitmap(1920, 1080, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(path);
                png.Save(stream);
            }
            catch (Exception ex) { failure = ex; }
        });
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        worker.Join();
        if (failure is not null) throw new InvalidOperationException("Cannot render OCR fixture", failure);
    }
}
