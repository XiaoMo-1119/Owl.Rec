using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace OwlRec.Plugin.TftAugments;

/// <summary>Local presentation only. The view receives a completed plan and reads only frozen cached images.</summary>
internal sealed class TftSmitchPlannerWindow : Window
{
    // The main app's popover, card, ink and accent tokens, on an opaque
    // surface: the changing TFT board must not affect small text contrast.
    private static readonly Brush Backdrop = Paint("#0B0F1B"), Card = Paint("#141926"),
        Ink = Paint("#E8E8E8"), Muted = Paint("#ADB8CF"), Accent = Paint("#82DBF7"), Indigo = Paint("#A6B0F2"),
        Divider = Paint("#20FFFFFF"), Edge = Paint("#29FFFFFF"),
        Gain = Paint("#A6EDCC"), Bench = Paint("#F7B7C8"), Selected = Paint("#222B46");
    // Same TFT cost palette as the review's shop cards. Selection adds an inset
    // mark; it never replaces the price color.
    private static readonly Brush[] CostBorders =
    [
        Divider, Paint("#9AA4B2"), Paint("#37B878"), Paint("#459EF4"), Paint("#CB70F2"),
        Paint("#F5C55D"), Paint("#F5C55D"), Paint("#F5C55D"),
    ];
    // Match theme.css's interface stack without downloading fonts in-game.
    // The Windows fallbacks remain locale-specific if Noto isn't installed.
    private static readonly Lazy<HashSet<string>> InstalledFonts = new(() => new(
        Fonts.SystemFontFamilies.SelectMany(family => family.FamilyNames.Values.Append(family.Source)),
        StringComparer.OrdinalIgnoreCase));
    private static readonly Lazy<FontFamily[]> InterfaceFonts = new(() =>
    [
        LocalFontStack("Plus Jakarta Sans", "Noto Sans TC", "Noto Sans SC", "Microsoft JhengHei UI", "PingFang TC", "Segoe UI"),
        LocalFontStack("Plus Jakarta Sans", "Noto Sans SC", "Microsoft YaHei UI", "Noto Sans TC", "Microsoft JhengHei UI", "Segoe UI"),
        LocalFontStack("Plus Jakarta Sans", "Noto Sans TC", "Noto Sans SC", "Microsoft JhengHei UI", "Segoe UI", "Microsoft YaHei UI")
    ]);
    private static readonly Lazy<BitmapSource?> BrandMark = new(LoadBrandMark);
    private static readonly Thickness ChromeInsets = new(5, 4, 5, 6);
    private static readonly CornerRadius ChromeRadius = new(14);
    private const double PreferredWidthDip = 530;
    private const uint KeepZAndFocus = 0x0004 | 0x0010, KeepSize = 0x0001;

    // WPF Styles and templates belong to the popup's dispatcher, unlike our frozen brushes.
    private readonly Style _darkButton = BuildControlStyle(typeof(Button)), _darkOption = BuildControlStyle(typeof(RadioButton)),
        _unitChoice = BuildControlStyle(typeof(RadioButton), preserveBorder: true);
    private readonly TftSmitchPlannerPortraits _portraits;
    private readonly TextBlock _title = Text("", Ink, TypeRole.Title);
    private readonly Button _close;
    private readonly Grid _header = new() { Margin = new Thickness(16, 11, 12, 10) };
    private readonly TextBlock _context = Text("", Muted);
    private readonly Border _headerRule = new() { Height = 1, Background = Divider, Margin = new Thickness(16, 0, 16, 0) };
    private readonly StackPanel _content = new() { Margin = new Thickness(16, 10, 16, 10) };
    private readonly StackPanel _selection = new();
    private readonly ScrollViewer _scroll;
    private readonly List<(string Key, bool Trait, Image Target, UIElement? Placeholder)> _imageTargets = [];
    private readonly Func<bool> _canActivate;
    private string? _position;
    private Func<IntPtr, Int32Rect, uint, (Int32Rect Reserved, Int32Rect Visible)>? _osdBounds;
    private HwndSource? _source;
    private IntPtr _monitor;
    private TftPlanOption[] _options = [];
    private TftSmitchPlannerDisplayGroups.Group[] _displayGroups = [];
    private CancellationTokenSource? _localArt;
    private int _selectionIndex, _language;
    private Func<string, string> _text = key => key;
    private Action<int>? _rememberSelection;
    private Action<double>? _fitActionColumns;
    private bool _showDetails;

    internal bool IsRecall { get; }

    internal TftSmitchPlannerWindow(TftSmitchPlannerPortraits portraits, Func<bool> canActivate, bool isRecall = true,
        string? position = null, Func<IntPtr, Int32Rect, uint, (Int32Rect Reserved, Int32Rect Visible)>? osdBounds = null)
    {
        _portraits = portraits;
        _canActivate = canActivate;
        IsRecall = isRecall;
        _position = position;
        _osdBounds = osdBounds;
        Width = PreferredWidthDip;
        Height = 132;
        Background = Brushes.Transparent;
        Foreground = Ink;
        FontFamily = InterfaceFonts.Value[0];
        Language = XmlLanguage.GetLanguage("zh-TW");
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        // Display snaps advance widths to physical pixels and squeezes small
        // CJK glyphs compared with the WebView. Keep fractional text metrics.
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        Opacity = 0;

        _close = new Button
        {
            Style = _darkButton, Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Top,
            Content = Glyph("M4 4 L12 12 M12 4 L4 12", Ink, 16)
        };
        _close.Click += (_, _) => Close();
        _title.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(_title, AutomationHeadingLevel.Level1);
        AutomationProperties.SetLiveSetting(_context, AutomationLiveSetting.Polite);
        _header.ColumnDefinitions.Add(new());
        _header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var headerText = new StackPanel { Margin = new Thickness(0, 0, 9, 0) };
        var titleRow = new DockPanel();
        if (BrandMark.Value is { } mark)
        {
            var logo = new DecorativeImage
            {
                Name = "OwlRecMark", Source = mark, Width = 23, Height = 23,
                Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0),
                IsHitTestVisible = false, Focusable = false
            };
            RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
            DockPanel.SetDock(logo, Dock.Left);
            titleRow.Children.Add(logo);
        }
        titleRow.Children.Add(_title);
        headerText.Children.Add(titleRow);
        _context.Margin = new Thickness(0, 4, 0, 0);
        headerText.Children.Add(_context);
        _header.Children.Add(headerText);
        Grid.SetColumn(_close, 1);
        _header.Children.Add(_close);
        _content.Children.Add(_selection);
        _scroll = new ScrollViewer
        {
            Content = _content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, CanContentScroll = false,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0)
        };
        var surface = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_header, Dock.Top);
        surface.Children.Add(_header);
        DockPanel.SetDock(_headerRule, Dock.Top);
        surface.Children.Add(_headerRule);
        surface.Children.Add(_scroll);
        Content = CreateOsdChrome(surface);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(() => FitWorkArea()));
    }

    private static Grid CreateOsdChrome(UIElement content)
    {
        var outer = new Grid();
        var layers = new Grid { Margin = ChromeInsets };
        outer.Children.Add(layers);
        // Keep the shadow on a sibling, so it never blurs the lettering or portraits.
        layers.Children.Add(new Border
        {
            CornerRadius = ChromeRadius, Background = Backdrop, IsHitTestVisible = false,
            Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 14, ShadowDepth = 3, Opacity = .62 }
        });
        layers.Children.Add(new Border
        {
            CornerRadius = ChromeRadius, Background = Backdrop, BorderBrush = Edge,
            BorderThickness = new Thickness(1), IsHitTestVisible = false
        });
        layers.Children.Add(new Border { Margin = new Thickness(1), Child = content });
        return outer;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        const int extendedStyle = -20, toolWindow = 0x0080, noActivate = 0x08000000;
        SetWindowLong(hwnd, extendedStyle, GetWindowLong(hwnd, extendedStyle) | toolWindow |
            (AllowActivation() ? 0 : noActivate));
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(OnMessage);
    }

    protected override void OnClosed(EventArgs e)
    {
        _localArt?.Cancel();
        _source?.RemoveHook(OnMessage);
        _source = null;
        base.OnClosed(e);
    }

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Mouse still works on our own non-activating popup while the game keeps keyboard focus.
        if (message != 0x0021 || AllowActivation()) return IntPtr.Zero;
        handled = true;
        return new IntPtr(3);
    }

    private bool AllowActivation()
    {
        if (IsRecall) return false;
        try { return _canActivate(); }
        catch (Exception) { return false; }
    }

    internal void ShowOnActiveDisplay(bool requestFocus)
    {
        // Locate the display before Show creates our own foreground candidate.
        FindActiveDisplay();
        Show();
        if (!FitWorkArea(moveToMonitor: true)) Opacity = 1;
        if (requestFocus) FocusForPreparation();
    }

    internal void FocusForPreparation()
    {
        if (Opacity > 0 && AllowActivation() && Activate()) _close.Focus();
    }

    internal void RepositionOnActiveDisplay(string? position,
        Func<IntPtr, Int32Rect, uint, (Int32Rect Reserved, Int32Rect Visible)>? osdBounds)
    {
        _position = position;
        _osdBounds = osdBounds;
        if (!IsVisible) return;
        FindActiveDisplay();
        FitWorkArea(moveToMonitor: true);
    }

    private void FindActiveDisplay()
    {
        var foreground = GetForegroundWindow();
        _monitor = foreground == IntPtr.Zero ? IntPtr.Zero : MonitorFromWindow(foreground, 2);
        if (_monitor == IntPtr.Zero && GetCursorPos(out var cursor)) _monitor = MonitorFromPoint(cursor, 2);
    }

    internal void RefreshPlacement()
    {
        if (_position == "underOsd") FitWorkArea();
    }

    private bool FitWorkArea(bool moveToMonitor = false)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !IsVisible) return false;
        if (!moveToMonitor || _monitor == IntPtr.Zero) _monitor = MonitorFromWindow(hwnd, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (_monitor == IntPtr.Zero || !GetMonitorInfo(_monitor, ref info)) return false;
        var work = info.Work;
        if (moveToMonitor)
            SetWindowPos(hwnd, IntPtr.Zero, work.Left + 14, work.Top + 14, 0, 0, KeepZAndFocus | KeepSize);
        var dpi = GetDpiForWindow(hwnd);
        var area = new Int32Rect(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top);
        var position = ResolvePlacement(_monitor, area, dpi);
        if (position.HideUntilClear)
        {
            Opacity = 0;
            IsHitTestVisible = false;
            return true;
        }

        var heightDip = MeasurePopupHeight(position.Width / position.Scale, position.HeightLimit / position.Scale);
        var height = Math.Min(position.HeightLimit, (int)Math.Ceiling(heightDip * position.Scale));
        SetWindowPos(hwnd, IntPtr.Zero, position.Left, position.TopForHeight(height), position.Width, height, KeepZAndFocus);
        Opacity = 1;
        IsHitTestVisible = true;
        return true;
    }

    internal PopupPlacement ResolvePlacement(IntPtr monitor, Int32Rect work, uint dpi)
    {
        if (_position is null)
            return CalculatePlacement(work.X, work.Y, work.X + work.Width, work.Y + work.Height, dpi, IsRecall);
        var osd = _position == "underOsd" && _osdBounds is { } bounds ? bounds(monitor, work, dpi) : default;
        return CalculatePopupPlacement(work, dpi, _position, osd.Reserved, osd.Visible);
    }

    internal readonly record struct PopupPlacement(int Left, int Top, int Width, int HeightLimit, double Scale)
    {
        internal bool FromBottom { get; init; }
        internal bool HideUntilClear { get; init; }
        internal int TopForHeight(int height) => FromBottom ? Top + HeightLimit - height : Top;
    }

    internal static PopupPlacement CalculatePlacement(int left, int top, int right, int bottom, uint dpi, bool isRecall)
    {
        var scale = dpi >= 24 ? dpi / 96d : 1;
        var inset = Math.Min(14, Math.Max(0, Math.Min(right - left, bottom - top) / 8));
        var width = (int)Math.Max(1, Math.Min(Math.Ceiling(PreferredWidthDip * scale), right - left - 2 * inset));
        var heightLimit = Math.Max(1, bottom - top - 2 * inset);
        // The original Settings appearance and older host's shortcut anchor do not change.
        return new(isRecall ? left + inset : right - width - inset, top + inset, width, heightLimit, scale);
    }

    internal static PopupPlacement CalculatePopupPlacement(Int32Rect work, uint dpi, string position,
        Int32Rect reservedOsd = default, Int32Rect visibleOsd = default)
    {
        var right = work.X + work.Width;
        var bottom = work.Y + work.Height;
        var rightAligned = CalculatePlacement(work.X, work.Y, right, bottom, dpi, isRecall: false);
        var leftAligned = CalculatePlacement(work.X, work.Y, right, bottom, dpi, isRecall: true);
        if (position == "topLeft") return leftAligned;
        if (position == "bottomLeft") return leftAligned with { FromBottom = true };
        if (position == "bottomRight") return rightAligned with { FromBottom = true };

        // Prefer a stable configured OSD lane. If the planned stack leaves too little
        // room on a small/high-DPI screen, use only the OSD that is actually visible.
        return ClearLane(reservedOsd, 155, 290) ??
               ClearLane(visibleOsd, 155, 290) ??
               ClearLane(visibleOsd, 84, 205) ??
               (rightAligned with { HideUntilClear = true });

        PopupPlacement? ClearLane(Int32Rect osd, double minHeightDip, double minWidthDip)
        {
            var osdBottom = osd.Y + osd.Height;
            var osdRight = osd.X + osd.Width;
            if (osd.IsEmpty || osdRight <= work.X || osd.X >= right || osdBottom <= work.Y || osd.Y >= bottom)
                return rightAligned;

            var gap = (int)Math.Ceiling(10 * rightAligned.Scale);
            var safeBottom = rightAligned.Top + rightAligned.HeightLimit;
            var below = Math.Max(rightAligned.Top, osdBottom + gap);
            if (safeBottom - below >= minHeightDip * rightAligned.Scale)
                return rightAligned with { Top = below, HeightLimit = safeBottom - below };

            var leftWidth = Math.Min(leftAligned.Width, osd.X - gap - leftAligned.Left);
            if (leftWidth >= minWidthDip * rightAligned.Scale)
                return leftAligned with { Width = leftWidth };
            return null;
        }
    }

    internal double MeasurePopupHeight(double windowWidth, double maxHeight)
    {
        // Measure the localized content, not other options or a fake minimum.
        // Reserve the transparent OSD edge and the one-pixel inset around the content.
        var inside = Math.Max(1, windowWidth - ChromeInsets.Left - ChromeInsets.Right - 2);
        _header.Measure(new Size(inside, double.PositiveInfinity));
        var ceiling = Math.Max(1, _showDetails ? Math.Min(594, maxHeight) : maxHeight);
        var natural = NaturalHeight(inside);
        if (natural > ceiling) _ = NaturalHeight(Math.Max(1, inside - SystemParameters.VerticalScrollBarWidth));
        return Math.Min(ceiling, natural);

        double NaturalHeight(double scrollWidth)
        {
            var chrome = ChromeInsets.Top + ChromeInsets.Bottom + 2;
            if (_scroll.Visibility == Visibility.Collapsed)
                return Math.Ceiling(_header.DesiredSize.Height + chrome);
            _fitActionColumns?.Invoke(Math.Max(1, scrollWidth - _content.Margin.Left - _content.Margin.Right));
            _content.Measure(new Size(scrollWidth, double.PositiveInfinity));
            return Math.Max(1, Math.Ceiling(_header.DesiredSize.Height + _content.DesiredSize.Height + _headerRule.Height + chrome));
        }
    }

    private void RefreshWindowSize()
    {
        if (IsVisible) FitWorkArea();
        else Height = MeasurePopupHeight(Width, 594);
    }

    internal void Populate(int language, string state, TftPlanSearch? plan, int preferredOption,
        Func<string, string> text, Action<int>? rememberSelection)
    {
        _language = language is 1 or 2 ? language : 0;
        FontFamily = InterfaceFonts.Value[_language];
        Language = XmlLanguage.GetLanguage(_language == 2 ? "en-US" : _language == 1 ? "zh-CN" : "zh-TW");
        _text = text;
        _rememberSelection = rememberSelection;
        _options = plan?.DisplayOptions ?? [];
        _displayGroups = TftSmitchPlannerDisplayGroups.Build(_options);
        _selectionIndex = Math.Clamp(preferredOption, 0, Math.Max(0, _options.Length - 1));
        _showDetails = false;
        Title = _title.Text = text("title");
        _close.ToolTip = text("close");
        AutomationProperties.SetName(_close, text("close"));
        _context.Text = text(state);
        _context.Visibility = state is "ready" or "readyLocal" or "already" ? Visibility.Collapsed : Visibility.Visible;
        _context.Foreground = state switch
        {
            "working" or "workingLocal" or "readyLocal" or "already" => Accent,
            "ready" or "recall" => Indigo,
            "clipboardBusy" or "invalid" or "wrongSet" or "catalog" or "ambiguous" or "unknown" or
                "liveCatalogMissing" or "rulesExpired" or "duplicateUnit" or "invalidFacts" => Bench,
            _ => Muted
        };
        var hasBody = _options.Length > 0 || state is "none" or "budget";
        _scroll.Visibility = _headerRule.Visibility = hasBody ? Visibility.Visible : Visibility.Collapsed;
        _selection.Children.Clear();
        _imageTargets.Clear();
        _fitActionColumns = null;
        if (_options.Length > 0)
        {
            var notes = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            if (plan?.RemovedTarget == true) notes.Children.Add(Text(text("omit"), Muted, TypeRole.Caption));
            if (plan?.BudgetReached == true) notes.Children.Add(Text(text("partial"), Muted, TypeRole.Caption));
            if (notes.Children.Count > 0) _selection.Children.Add(notes);
            var result = new StackPanel();
            if (_displayGroups.Length > 1)
            {
                var choices = new System.Windows.Controls.Primitives.UniformGrid { Columns = _displayGroups.Length, Margin = new Thickness(0, 0, 0, 8) };
                var group = "options-" + Guid.NewGuid().ToString("N");
                var labels = _displayGroups.Select((entry, index) => GroupLabel(_options[entry.OptionIndices[0]], index + 1)).ToArray();
                for (var i = 0; i < _displayGroups.Length; i++)
                {
                    var display = _displayGroups[i];
                    var indices = display.OptionIndices;
                    var label = labels.Count(other => other == labels[i]) > 1 ? $"{i + 1} · {labels[i]}" : labels[i];
                    var summary = GroupSummary(display);
                    var choice = new RadioButton
                    {
                        Style = _darkOption, GroupName = group, Content = label, ToolTip = summary,
                        IsChecked = indices.Contains(_selectionIndex),
                        MinHeight = 34, Margin = new Thickness(i == 0 ? 0 : 6, 0, 0, 0)
                    };
                    AutomationProperties.SetName(choice, label);
                    AutomationProperties.SetHelpText(choice, summary);
                    choice.Checked += (_, _) =>
                    {
                        if (indices.Contains(_selectionIndex)) return;
                        SelectOption(result, indices[0]);
                    };
                    choices.Children.Add(choice);
                }
                _selection.Children.Add(choices);
            }
            _selection.Children.Add(result);
            RenderOption(result);
        }
        else if (state is "none" or "budget")
        {
            var toggle = new Button { Style = _darkButton, Content = text("showConditions"), HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(9, 4, 9, 4), MinHeight = 28 };
            var limits = Text(text("assumptions"), Muted, TypeRole.Caption);
            limits.Margin = new Thickness(2, 6, 2, 0);
            limits.Visibility = Visibility.Collapsed;
            toggle.Click += (_, _) =>
            {
                _showDetails = !_showDetails;
                limits.Visibility = _showDetails ? Visibility.Visible : Visibility.Collapsed;
                toggle.Content = text(_showDetails ? "hideConditions" : "showConditions");
                RefreshWindowSize();
            };
            _selection.Children.Add(toggle);
            _selection.Children.Add(limits);
        }
        _scroll.ScrollToTop();
        RefreshWindowSize();
        _localArt?.Cancel();
        if (plan is { Options.Length: > 0 }) _ = LoadLocalArtAsync(plan);
    }

    private async Task LoadLocalArtAsync(TftPlanSearch plan)
    {
        var work = _localArt = new CancellationTokenSource();
        var changed = false;
        try
        {
            changed = await Task.Run(() => _portraits.LoadLocal(plan, work.Token), work.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception) { /* Optional artwork cannot interrupt an already rendered plan. */ }
        try
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(_localArt, work)) return;
                _localArt = null;
                if (changed && !work.IsCancellationRequested) RefreshPortraits();
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException) { /* Dispatcher is shutting down. */ }
        finally { work.Dispose(); }
    }

    private void SelectOption(StackPanel result, int index)
    {
        _selectionIndex = index;
        _rememberSelection?.Invoke(index);
        RenderOption(result);
        RefreshWindowSize();
    }

    private string GroupLabel(TftPlanOption option, int number)
    {
        var gain = option.TraitChanges.FirstOrDefault(change => change.NewlyActive)?.Trait;
        if (gain is not null) return string.Format(_text("openTrait"), TraitName(gain));
        if (option.Removed.Length == 1 && option.TraitChanges.Length > 0)
            return string.Format(_text("benchChampion"), UnitName(option.Removed[0]));
        return $"{_text("option")} {number}";
    }

    private string GroupSummary(TftSmitchPlannerDisplayGroups.Group group)
    {
        var lines = new List<string>();
        if (group.FixedAdded.Length > 0) lines.Add($"{_text("field")}：{string.Join(" / ", group.FixedAdded.Select(UnitName))}");
        if (group.OptionIndices.Length > 1)
        {
            var incoming = group.OptionIndices.Select(index =>
                _options[index].Added.Single(unit => group.FixedAdded.All(fixedUnit => fixedUnit.Key != unit.Key))).Select(UnitName);
            lines.Add($"{_text("pickOne")}：{string.Join(" / ", incoming)}");
        }
        if (group.Removed.Length > 0) lines.Add($"{_text("bench")}：{string.Join(" / ", group.Removed.Select(UnitName))}");
        return lines.Count == 0 ? _text("noChange") : string.Join("\n", lines);
    }

    private void RenderOption(StackPanel target)
    {
        target.Children.Clear();
        _imageTargets.Clear();
        var option = _options[_selectionIndex];
        var display = _displayGroups.First(group => group.OptionIndices.Contains(_selectionIndex));
        var hasRemoved = display.Removed.Length > 0;
        var hasAddOnly = option.ChangeCount > 0 && !hasRemoved;
        var heading = Text(string.Format(_text("compactGoal"), option.Traits.Length, TftSmitchPlannerLogic.RequiredTraits),
            Indigo, TypeRole.Chip);
        Typography.SetNumeralAlignment(heading, FontNumeralAlignment.Tabular);
        AutomationProperties.SetName(heading, string.Format(_text("goal"), option.Traits.Length, TftSmitchPlannerLogic.RequiredTraits));
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        var changeCount = Text(option.ChangeCount == 0 ? _text("noChange") :
            string.Format(_text("editCount"), option.ChangeCount), Muted, hasAddOnly ? TypeRole.Caption : TypeRole.Chip);
        var verified = new Border
        {
            Background = Selected, Padding = new Thickness(8, 2, 8, 2), CornerRadius = new CornerRadius(5),
            VerticalAlignment = VerticalAlignment.Top, Child = heading
        };
        if (!hasAddOnly)
        {
            changeCount.Margin = new Thickness(0, 2, 8, 0);
            target.Children.Add(HeadingRow(changeCount, verified, new Thickness(0, 0, 0, 8)));
        }

        var swaps = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        var add = UnitGroup(true, display.FixedAdded, display.OptionIndices.Length > 1 ? display : null, target,
            hasAddOnly ? verified : null);
        var bench = UnitGroup(false, display.Removed, null, target);
        swaps.Children.Add(add);
        if (hasRemoved) swaps.Children.Add(bench);
        var stacked = false;
        void ArrangeGroups(double available, bool force = false)
        {
            var stack = hasRemoved && available > 0 && available < 380;
            if (!force && stack == stacked) return;
            stacked = stack;
            swaps.ColumnDefinitions.Clear();
            swaps.RowDefinitions.Clear();
            swaps.ColumnDefinitions.Add(new());
            swaps.RowDefinitions.Add(new() { Height = GridLength.Auto });
            if (!hasRemoved) return;
            if (stacked) swaps.RowDefinitions.Add(new() { Height = GridLength.Auto });
            else swaps.ColumnDefinitions.Add(new());
            Grid.SetRow(bench, stacked ? 1 : 0);
            Grid.SetColumn(bench, stacked ? 0 : 1);
            bench.Margin = stacked ? new Thickness(0, 7, 0, 0) : new Thickness(8, 0, 0, 0);
        }
        ArrangeGroups(ActualWidth - 36, force: true);
        _fitActionColumns = width => ArrangeGroups(width);
        swaps.SizeChanged += (_, e) => ArrangeGroups(e.NewSize.Width);
        var retained = option.TraitChanges.Where(c => c.ActiveOnBoth)
            .OrderByDescending(c => c.BeforeCount != c.AfterCount).ThenByDescending(c => c.SharedBySwaps).ToArray();
        var shared = option.TraitChanges.Where(c => c.SharedBySwaps).ToArray();
        if (option.ChangeCount > 0)
        {
            target.Children.Add(swaps);
            var deltas = SummaryDeltas(option, display);
            AddComparison(target, "traitResult", deltas, "retainedHint", limit: 5);
            if (deltas.Length == 0 && display.OptionIndices.Length > 1 &&
                display.OptionIndices.Any(index => SummaryDeltas(_options[index], display).Length > 0))
                target.Children.Add(new Border { MinHeight = 30 });
        }

        var expand = new Button
        {
            Style = _darkButton, Padding = new Thickness(10, 4, 10, 4), HorizontalAlignment = HorizontalAlignment.Right,
            Content = _text("details"), MinHeight = 30
        };
        var details = new StackPanel { Margin = new Thickness(1, 8, 1, 0), Visibility = _showDetails ? Visibility.Visible : Visibility.Collapsed };
        details.Children.Add(Text(_text("units"), Indigo, TypeRole.Section));
        var board = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        foreach (var unit in option.Units)
        {
            var tile = UnitTile(unit);
            tile.Margin = new Thickness(0, 0, 4, 4);
            board.Children.Add(tile);
        }
        details.Children.Add(board);
        var traitHeading = Text(_text("traits"), Indigo, TypeRole.Section);
        traitHeading.Margin = new Thickness(0, 8, 0, 3);
        details.Children.Add(traitHeading);
        var traits = new WrapPanel();
        foreach (var trait in option.Traits)
            traits.Children.Add(TraitTile(trait, "", Ink));
        details.Children.Add(traits);
        AddComparison(details, "retainedTraits", retained, "retainedHint");
        AddComparison(details, "sharedSwapTraits", shared, "sharedSwapNote");
        AddComparison(details, "newTraits", option.TraitChanges.Where(c => c.NewlyActive).ToArray());
        AddComparison(details, "lostTraits", option.TraitChanges.Where(c => c.Lost).ToArray());
        var assumptions = Text(_text("assumptions"), Muted, TypeRole.Caption);
        assumptions.Margin = new Thickness(0, 6, 0, 0);
        details.Children.Add(assumptions);
        var credits = Text(_text("data") + "  ·  " + _text("art"), Muted, TypeRole.Caption);
        credits.Margin = new Thickness(0, 5, 0, 0);
        details.Children.Add(credits);
        void RenderExpand()
        {
            details.Visibility = _showDetails ? Visibility.Visible : Visibility.Collapsed;
            expand.Content = _text(_showDetails ? "hideDetails" : "details");
        }
        expand.Click += (_, _) =>
        {
            _showDetails = !_showDetails;
            RenderExpand();
            RefreshWindowSize();
            if (_showDetails) details.BringIntoView();
        };
        RenderExpand();
        var description = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var condition = Text(_text("battleConditionShort"), Muted, TypeRole.Caption);
        condition.ToolTip = _text("condition");
        description.Children.Add(condition);
        if (hasAddOnly)
        {
            var separator = Text(" · ", Muted, TypeRole.Caption);
            description.Children.Add(new WrapPanel { Children = { changeCount, separator, Text(_text("benchNone"), Muted, TypeRole.Caption) } });
        }
        var footer = new DockPanel { Margin = new Thickness(0, 4, 0, 0), Children = { expand, description } };
        DockPanel.SetDock(expand, Dock.Right);
        target.Children.Add(footer);
        target.Children.Add(details);
        RefreshPortraits();
    }

    private TftPlanTraitChange[] OptionSecondaryDifferences(TftPlanOption option, TftSmitchPlannerDisplayGroups.Group group) =>
        option.TraitChanges.Where(c => c.ActiveOnBoth && c.AfterCount != c.BeforeCount &&
            group.OptionIndices.Any(other => _options[other].TraitChanges.Any(d => d.Trait == c.Trait && d.AfterCount != c.AfterCount))).ToArray();

    private TftPlanTraitChange[] SummaryDeltas(TftPlanOption option, TftSmitchPlannerDisplayGroups.Group group)
    {
        var grouped = group.OptionIndices.Length > 1;
        var sharedGoal = grouped ? option.TraitChanges.Where(c => c.NewlyActive).ToArray() : [];
        var duplicateBadge = grouped ? OptionSecondaryDifferences(option, group).FirstOrDefault() : null;
        return option.TraitChanges.Where(c => c.NewlyActive || c.Lost || c.ActiveOnBoth && c.BeforeCount != c.AfterCount)
            .Where(c => (sharedGoal.Length != 1 || c != sharedGoal[0]) && c != duplicateBadge)
            .OrderByDescending(c => c.Lost).ThenByDescending(c => c.NewlyActive).ToArray();
    }

    private void AddComparison(StackPanel parent, string title, TftPlanTraitChange[] changes, string? help = null, int limit = int.MaxValue)
    {
        if (changes.Length == 0) return;
        var heading = Text(_text(title), Indigo, TypeRole.Section);
        heading.Margin = new Thickness(1, 0, 7, 4);
        heading.VerticalAlignment = VerticalAlignment.Center;
        if (help is not null) heading.ToolTip = _text(help);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
        var chips = new WrapPanel();
        chips.Children.Add(heading);
        foreach (var change in changes.Take(limit))
        {
            var caption = title == "sharedSwapTraits" || change.BeforeCount is not { } before ? "" :
                before == change.AfterCount ? $"{before}" : $"{before} → {change.AfterCount}";
            var status = change.Lost ? "lostTraits" : change.NewlyActive ? "newTraits" : title;
            var tint = change.Lost ? Bench : title == "sharedSwapTraits" ? Indigo : change.BeforeCount > change.AfterCount ? Bench : Gain;
            chips.Children.Add(TraitTile(change.Trait, caption, tint, _text(status), help,
                title == "traitResult" ? change.NewlyActive ? "+" : change.Lost ? "−" : "" : ""));
        }
        if (changes.Length > limit) chips.Children.Add(Text($"+{changes.Length - limit}", Muted, TypeRole.Chip));
        chips.Margin = new Thickness(0, 1, 0, 2);
        parent.Children.Add(chips);
    }

    private static DockPanel HeadingRow(UIElement content, UIElement? trailing, Thickness margin)
    {
        var row = new DockPanel { Margin = margin };
        if (trailing is not null)
        {
            DockPanel.SetDock(trailing, Dock.Right);
            row.Children.Add(trailing);
        }
        row.Children.Add(content);
        return row;
    }

    private Border UnitGroup(bool add, IReadOnlyList<TftPlanUnit> units, TftSmitchPlannerDisplayGroups.Group? choices,
        StackPanel result, UIElement? goal = null)
    {
        var tint = add ? Ink : Bench;
        var rows = new StackPanel();
        if (choices is null || units.Count > 0)
        {
            var label = Text(_text(add ? choices is null ? "field" : "fixedIncoming" : "bench"), tint, TypeRole.Section);
            AutomationProperties.SetHeadingLevel(label, AutomationHeadingLevel.Level3);
            rows.Children.Add(HeadingRow(label, goal, new Thickness(0, 0, 0, 5)));
            goal = null;
        }
        if (units.Count == 0 && choices is null) rows.Children.Add(Text(_text(add ? "fieldNone" : "benchNone"), Muted));
        var tiles = new WrapPanel();
        foreach (var unit in units)
        {
            var tile = UnitTile(unit);
            tile.Margin = new Thickness(0, 0, 4, 3);
            tiles.Children.Add(tile);
        }
        if (tiles.Children.Count > 0) rows.Children.Add(tiles);
        if (choices is not null)
        {
            var selected = _options[_selectionIndex];
            var mainTraits = selected.TraitChanges.Where(c => c.NewlyActive).ToArray();
            var labelPrompt = Text(_text("pickOne"), tint, TypeRole.Section);
            labelPrompt.VerticalAlignment = VerticalAlignment.Center;
            labelPrompt.Margin = new Thickness(0, 0, 8, 4);
            labelPrompt.ToolTip = _text("pickOneHelp");
            AutomationProperties.SetHeadingLevel(labelPrompt, AutomationHeadingLevel.Level3);
            var pickHeading = new WrapPanel { Children = { labelPrompt } };
            if (mainTraits.Length == 1)
            {
                var key = mainTraits[0];
                pickHeading.Children.Add(TraitTile(key.Trait, $"{key.BeforeCount} → {key.AfterCount}", Gain, _text("newTraits"),
                    showNameWithIcon: _displayGroups.Length == 1));
            }
            rows.Children.Add(HeadingRow(pickHeading, goal, new Thickness(0, units.Count > 0 ? 5 : 0, 0, 2)));
            var available = new CandidateGrid { HorizontalAlignment = HorizontalAlignment.Left };
            var hasSecondary = choices.OptionIndices.Any(index => OptionSecondaryDifferences(_options[index], choices).Length > 0);
            var groupName = "incoming-" + Guid.NewGuid().ToString("N");
            // A single variable slot. Each tile selects an entire existing plan;
            // there is no independence between different candidate rows.
            foreach (var index in choices.OptionIndices)
            {
                var option = _options[index];
                var candidate = option.Added.Single(unit => choices.FixedAdded.All(fixedUnit => fixedUnit.Key != unit.Key));
                var differences = OptionSecondaryDifferences(option, choices);
                var secondary = differences.Select(c => $"{TraitName(c.Trait)} {c.BeforeCount} → {c.AfterCount}").ToArray();
                var name = UnitName(candidate);
                var price = UnitPrice(candidate);
                var tooltip = $"{name}  ·  {price}" + (secondary.Length > 0 ? "\n" + string.Join("\n", secondary) : "");
                var art = UnitTile(candidate, tooltip, choice: true);
                art.IsHitTestVisible = false;
                var face = new Grid();
                face.RowDefinitions.Add(new());
                if (hasSecondary) face.RowDefinitions.Add(new() { Height = new GridLength(21) });
                face.Children.Add(art);
                if (differences.FirstOrDefault() is { BeforeCount: { } was } delta)
                {
                    var stat = TraitTile(delta.Trait, $"{was} → {delta.AfterCount}", delta.AfterCount > was ? Gain : Bench,
                        _text("traitResult"), tight: true);
                    Grid.SetRow(stat, 1);
                    stat.HorizontalAlignment = HorizontalAlignment.Center;
                    stat.VerticalAlignment = VerticalAlignment.Center;
                    face.Children.Add(stat);
                }
                var radio = new RadioButton
                {
                    Style = _unitChoice, GroupName = groupName, Content = face, IsChecked = index == _selectionIndex,
                    BorderBrush = CostBorder(candidate.Cost), MinHeight = hasSecondary ? 96 : 79,
                    Padding = new Thickness(3, 6, 3, 5), ToolTip = tooltip,
                };
                AutomationProperties.SetAutomationId(radio, $"SmeechIncomingOption-{index}");
                AutomationProperties.SetName(radio, name);
                AutomationProperties.SetHelpText(radio, price + "\n" + _text("pickOneHelp") +
                    (secondary.Length > 0 ? "\n" + string.Join("\n", secondary) : ""));
                radio.Checked += (_, _) =>
                {
                    if (_selectionIndex == index) return;
                    var restoreFocus = radio.IsKeyboardFocusWithin && AllowActivation();
                    SelectOption(result, index);
                    if (restoreFocus) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
                    {
                        if (_selectionIndex != index || !AllowActivation()) return;
                        FindIncomingChoice(result, index)?.Focus();
                    }));
                };
                available.Children.Add(radio);
            }
            rows.Children.Add(available);
        }
        return new Border
        {
            Background = Card, CornerRadius = new CornerRadius(8), BorderBrush = Divider,
            BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 10), Child = rows
        };
    }

    /// <summary>Fit as many readable tiles as possible, then balance a short last row.</summary>
    private sealed class CandidateGrid : Panel
    {
        private const double Gap = 6, MinStride = 65, MaxTileWidth = 91;
        private int _columns;
        private double _height;

        protected override Size MeasureOverride(Size constraint)
        {
            var count = InternalChildren.Count;
            if (count == 0) return default;
            var width = double.IsFinite(constraint.Width) ? constraint.Width : count * (MaxTileWidth + Gap) - Gap;
            var capacity = (int)Math.Clamp(Math.Floor((width + Gap) / MinStride), 1, count);
            var rows = (count + capacity - 1) / capacity;
            _columns = (count + rows - 1) / rows;
            var tileWidth = TileWidth(width);
            _height = 0;
            foreach (UIElement child in InternalChildren)
            {
                child.Measure(new Size(tileWidth, double.PositiveInfinity));
                _height = Math.Max(_height, child.DesiredSize.Height);
            }
            return new Size(_columns * (tileWidth + Gap) - Gap, rows * (_height + Gap) - Gap);
        }

        protected override Size ArrangeOverride(Size area)
        {
            if (_columns == 0) return area;
            var tileWidth = TileWidth(area.Width);
            for (var i = 0; i < InternalChildren.Count; i++)
                InternalChildren[i].Arrange(new Rect(i % _columns * (tileWidth + Gap), i / _columns * (_height + Gap), tileWidth, _height));
            return area;
        }

        private double TileWidth(double width) => Math.Clamp((width - (_columns - 1) * Gap) / _columns, 0, MaxTileWidth);
    }

    private static RadioButton? FindIncomingChoice(DependencyObject root, int index)
    {
        if (root is RadioButton radio && AutomationProperties.GetAutomationId(radio) == $"SmeechIncomingOption-{index}") return radio;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindIncomingChoice(VisualTreeHelper.GetChild(root, i), index) is { } child) return child;
        return null;
    }

    private FrameworkElement UnitTile(TftPlanUnit unit, string? help = null, bool choice = false)
    {
        var name = UnitName(unit);
        var artSize = choice ? 40 : 36;
        var art = new Grid { Width = artSize, Height = artSize, ClipToBounds = true };
        var initial = new DecorativeText
        {
            Text = System.Globalization.StringInfo.GetNextTextElement(name), Foreground = Muted, FontSize = 14,
            FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var image = new DecorativeImage { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed, Focusable = false };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        art.Children.Add(initial);
        art.Children.Add(image);
        var frame = new Border
        {
            Background = Backdrop, BorderThickness = new Thickness(1), BorderBrush = CostBorder(unit.Cost),
            CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Center, Child = art,
        };
        var caption = Text(name, Ink, TypeRole.UnitName);
        caption.TextAlignment = TextAlignment.Center;
        caption.TextWrapping = TextWrapping.Wrap;
        caption.Margin = new Thickness(0, 3, 0, 0);
        AutomationProperties.SetName(caption, name);
        AutomationProperties.SetHelpText(caption, UnitPrice(unit));
        _imageTargets.Add((unit.Key, false, image, initial));
        var tile = new StackPanel { ToolTip = help ?? $"{name}  ·  {UnitPrice(unit)}", Children = { frame, caption } };
        if (!choice) tile.Width = 64;
        return tile;
    }

    private string UnitPrice(TftPlanUnit unit) => string.Format(_text("unitPrice"), unit.Cost);
    private static Brush CostBorder(int cost) => CostBorders[cost >= 1 && cost < CostBorders.Length ? cost : 0];

    private FrameworkElement TraitTile(TftPlanTrait trait, string count, Brush tint, string? status = null, string? note = null,
        string sign = "", bool showNameWithIcon = false, bool tight = false)
    {
        var name = TraitName(trait);
        var iconSize = tight ? 13 : 16;
        var image = new DecorativeImage { Width = iconSize, Height = iconSize, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed, Focusable = false };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var knownIcon = TftSmitchPlannerPortraits.GetFileForTrait(trait.Key) is not null;
        UIElement fallback = knownIcon
            ? Glyph("M8 2 L14 8 L8 14 L2 8 Z M5 8 L11 8", tint, iconSize)
            : Text(name, tint, TypeRole.Chip);
        var text = string.Join("  ·  ", new[] { name, status, count }.Where(value => !string.IsNullOrWhiteSpace(value)));
        var punctuation = sign.Length > 0 ? sign + (count.Length > 0 ? " " : "") : "";
        var children = new StackPanel { Orientation = Orientation.Horizontal };
        children.Children.Add(image);
        children.Children.Add(fallback);
        if (showNameWithIcon && knownIcon)
        {
            var label = Text(name, tint, TypeRole.Chip);
            label.Margin = new Thickness(3, 0, 0, 0);
            label.VerticalAlignment = VerticalAlignment.Center;
            children.Children.Add(label);
        }
        if (sign.Length + count.Length > 0)
        {
            var stat = Text(punctuation + count, tint, TypeRole.Chip);
            Typography.SetNumeralAlignment(stat, FontNumeralAlignment.Tabular);
            stat.Margin = new Thickness(4, 0, 0, 0);
            stat.VerticalAlignment = VerticalAlignment.Center;
            children.Children.Add(stat);
        }
        _imageTargets.Add((trait.Key, true, image, fallback));
        var badge = new NamedTile
        {
            Padding = tight ? new Thickness(1, 0, 1, 0) : new Thickness(6, 2, 6, 2),
            Margin = tight ? new Thickness(0) : new Thickness(0, 0, 4, 4), MinHeight = tight ? 18 : 23,
            CornerRadius = new CornerRadius(4), Background = tight ? Brushes.Transparent : Selected,
            BorderBrush = Divider, BorderThickness = new Thickness(tight ? 0 : 1),
            ToolTip = note is null ? text : text + "\n" + _text(note), Child = children,
        };
        AutomationProperties.SetName(badge, text);
        return badge;
    }

    internal void RefreshPortraits()
    {
        foreach (var (key, trait, target, placeholder) in _imageTargets)
        {
            if (target.Source is not null || (trait ? _portraits.FindTrait(key) : _portraits.Find(key)) is not { } image) continue;
            target.Source = image;
            target.Visibility = Visibility.Visible;
            if (placeholder is not null) placeholder.Visibility = Visibility.Collapsed;
        }
    }

    private string UnitName(TftPlanUnit unit) => _language == 2 ? unit.English : unit.Chinese;
    private string TraitName(TftPlanTrait trait) => _language == 2 ? trait.English : trait.Chinese;

    private sealed class NamedTile : Border
    {
        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new TilePeer(this);
    }

    private sealed class TilePeer(NamedTile tile) : System.Windows.Automation.Peers.FrameworkElementAutomationPeer(tile)
    {
        protected override string GetClassNameCore() => "Trait";
        protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() =>
            System.Windows.Automation.Peers.AutomationControlType.Text;
    }

    private static BitmapSource? LoadBrandMark()
    {
        using var stream = typeof(TftSmitchPlannerWindow).Assembly.GetManifestResourceStream("OwlRec.TftPlanner.OwlRecMark.png");
        if (stream is null) return null;
        var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        bitmap.Freeze();
        return bitmap;
    }

    private sealed class DecorativeImage : Image
    {
        protected override System.Windows.Automation.Peers.AutomationPeer? OnCreateAutomationPeer() => null;
    }

    private sealed class DecorativeText : TextBlock
    {
        protected override System.Windows.Automation.Peers.AutomationPeer? OnCreateAutomationPeer() => null;
    }

    private enum TypeRole { Title, Section, UnitName, Body, Chip, Caption }

    private static TextBlock Text(string value, Brush color, TypeRole role = TypeRole.Body)
    {
        // Match the WebView's discrete heading/label/body ramp. In native
        // Noto Sans TC WPF maps 600 to 700; select the real 500 and 700 faces.
        var (size, line, weight) = role switch
        {
            TypeRole.Title => (16.0, 24.0, FontWeights.Bold),
            TypeRole.Section => (15.0, 22.0, FontWeights.Bold),
            TypeRole.UnitName => (14.0, 20.0, FontWeights.Medium),
            TypeRole.Chip => (13.0, 18.0, FontWeights.Medium),
            TypeRole.Caption => (12.0, 18.0, FontWeights.Normal),
            _ => (14.0, 21.0, FontWeights.Normal)
        };
        return new TextBlock
        {
            Text = value, Foreground = color, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap,
            LineHeight = line, LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
    }

    private static FontFamily LocalFontStack(params string[] names)
    {
        var stack = string.Join(", ", names.Where(InstalledFonts.Value.Contains));
        return stack.Length == 0 ? SystemFonts.MessageFontFamily : new FontFamily(stack);
    }

    private static System.Windows.Shapes.Path Glyph(string data, Brush stroke, int size) => new()
    {
        Data = Geometry.Parse(data), Stroke = stroke, StrokeThickness = 1.7, Width = size, Height = size,
        Stretch = Stretch.None, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
    };

    private static Brush Paint(string hex)
    {
        var brush = (Brush)new BrushConverter().ConvertFromInvariantString(hex)!;
        brush.Freeze();
        return brush;
    }

    private static Style BuildControlStyle(Type type, bool preserveBorder = false)
    {
        var style = new Style(type);
        style.Setters.Add(new Setter(Control.BackgroundProperty, Card));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Divider));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Ink));
        style.Setters.Add(new Setter(Control.FontSizeProperty, 13d));
        style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Medium));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(FocusVisualStyleProperty, null));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, preserveBorder ? HorizontalAlignment.Stretch : HorizontalAlignment.Center));
        style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        if (type == typeof(RadioButton) && !preserveBorder)
        {
            var label = new FrameworkElementFactory(typeof(TextBlock));
            label.SetBinding(TextBlock.TextProperty, new Binding());
            label.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            label.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
            label.SetValue(TextBlock.LineHeightProperty, 18d);
            label.SetValue(TextBlock.LineStackingStrategyProperty, LineStackingStrategy.BlockLineHeight);
            style.Setters.Add(new Setter(ContentControl.ContentTemplateProperty, new DataTemplate { VisualTree = label }));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(7, 4, 7, 4)));
        }

        var frame = new FrameworkElementFactory(typeof(Border), "Frame");
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        frame.SetBinding(Border.BackgroundProperty, TemplateBinding("Background"));
        frame.SetBinding(Border.BorderBrushProperty, TemplateBinding("BorderBrush"));
        frame.SetBinding(Border.BorderThicknessProperty, TemplateBinding("BorderThickness"));
        frame.SetBinding(Border.PaddingProperty, TemplateBinding("Padding"));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetBinding(ContentPresenter.ContentProperty, TemplateBinding("Content"));
        content.SetBinding(ContentPresenter.ContentTemplateProperty, TemplateBinding("ContentTemplate"));
        content.SetBinding(HorizontalAlignmentProperty, TemplateBinding("HorizontalContentAlignment"));
        content.SetBinding(VerticalAlignmentProperty, TemplateBinding("VerticalContentAlignment"));
        frame.AppendChild(content);
        var template = new ControlTemplate(type);
        if (preserveBorder)
        {
            var layers = new FrameworkElementFactory(typeof(Grid));
            var selection = new FrameworkElementFactory(typeof(Border), "Selection");
            selection.SetValue(Border.IsHitTestVisibleProperty, false);
            selection.SetValue(Border.MarginProperty, new Thickness(4));
            selection.SetValue(Border.WidthProperty, 15d);
            selection.SetValue(Border.HeightProperty, 15d);
            selection.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            selection.SetValue(Border.VerticalAlignmentProperty, VerticalAlignment.Top);
            selection.SetValue(Border.CornerRadiusProperty, new CornerRadius(7.5));
            selection.SetValue(Border.BackgroundProperty, Indigo);
            selection.SetValue(Border.VisibilityProperty, Visibility.Collapsed);
            var check = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
            check.SetValue(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M1 4 L3.5 6.5 L8 1.5"));
            check.SetValue(System.Windows.Shapes.Path.StrokeProperty, Backdrop);
            check.SetValue(System.Windows.Shapes.Path.StrokeThicknessProperty, 1.6d);
            check.SetValue(System.Windows.Shapes.Path.StrokeStartLineCapProperty, PenLineCap.Round);
            check.SetValue(System.Windows.Shapes.Path.StrokeEndLineCapProperty, PenLineCap.Round);
            check.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            check.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            selection.AppendChild(check);
            var focus = new FrameworkElementFactory(typeof(Border), "FocusStroke");
            focus.SetValue(Border.IsHitTestVisibleProperty, false);
            focus.SetValue(Border.MarginProperty, new Thickness(2));
            focus.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            focus.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            layers.AppendChild(frame);
            layers.AppendChild(selection);
            layers.AppendChild(focus);
            template.VisualTree = layers;
        }
        else template.VisualTree = frame;
        AddState(IsMouseOverProperty, Paint("#2192B8E3"), Paint("#6482DBF7"));
        if (type == typeof(RadioButton))
        {
            AddState(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Selected, Indigo);
        }
        AddState(System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Paint("#3682DBF7"), Accent);
        AddState(IsKeyboardFocusedProperty, Paint("#4082DBF7"), Accent);
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        return style;

        static Binding TemplateBinding(string property) =>
            new(property) { RelativeSource = RelativeSource.TemplatedParent };
        void AddState(DependencyProperty property, Brush background, Brush border)
        {
            var state = new Trigger { Property = property, Value = true };
            state.Setters.Add(new Setter(Border.BackgroundProperty, background, "Frame"));
            if (!preserveBorder) state.Setters.Add(new Setter(Border.BorderBrushProperty, border, "Frame"));
            else if (property == IsKeyboardFocusedProperty)
                state.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "FocusStroke"));
            else if (property == System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)
                state.Setters.Add(new Setter(Border.VisibilityProperty, Visibility.Visible, "Selection"));
            template.Triggers.Add(state);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Bounds, Work; public int Flags; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
