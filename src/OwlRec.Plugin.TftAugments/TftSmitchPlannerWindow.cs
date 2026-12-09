using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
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
    // Match the bundled recording toast and mode-picker OSD without depending on host assets.
    private static readonly Brush Shell = Gradient(new(0, 0), new(1, 1),
            ("#F4111729", 0), ("#F00B0F1B", .60), ("#F4090C16", 1)),
        Wash = Gradient(new(0, .5), new(.72, .5), ("#1882DBF7", 0), ("#0082DBF7", 1)),
        Backdrop = Paint("#090D18"), Card = Paint("#12FFFFFF"), Ink = Paint("#F8FAFC"),
        Muted = Paint("#B9C5DA"), Accent = Paint("#82DBF7"), Indigo = Paint("#A6B0F2"),
        Divider = Paint("#25FFFFFF"), Edge = Paint("#59A6B0F2"), Hairline = Paint("#35FFFFFF"),
        Gain = Paint("#A6EDCC"), Bench = Paint("#F7B7C8"),
        GainSurface = Paint("#1571BDAD"), BenchSurface = Paint("#12D08CA3");
    // Same TFT cost palette as the review's shop cards. Selection adds an inset
    // mark; it never replaces the price color.
    private static readonly Brush[] CostBorders =
    [
        Divider, Paint("#9AA4B2"), Paint("#37B878"), Paint("#459EF4"), Paint("#CB70F2"),
        Paint("#F5C55D"), Paint("#F5C55D"), Paint("#F5C55D"),
    ];
    // Match theme.css: Plus Jakarta Sans and locale Noto Sans, with JetBrains
    // Mono for stats. Only locally available families enter the native stack.
    private static readonly Lazy<HashSet<string>> InstalledFonts = new(() => new(
        Fonts.SystemFontFamilies.SelectMany(family => family.FamilyNames.Values.Append(family.Source)),
        StringComparer.OrdinalIgnoreCase));
    private static readonly Lazy<FontFamily[]> InterfaceFonts = new(() =>
    [
        LocalFontStack("Plus Jakarta Sans", "Noto Sans TC", "Noto Sans SC", "Microsoft JhengHei UI", "PingFang TC", "Segoe UI"),
        LocalFontStack("Plus Jakarta Sans", "Noto Sans SC", "Microsoft YaHei UI", "Noto Sans TC", "Microsoft JhengHei UI", "Segoe UI"),
        LocalFontStack("Plus Jakarta Sans", "Segoe UI", "Noto Sans TC", "Noto Sans SC", "Microsoft JhengHei UI", "Microsoft YaHei UI")
    ]);
    private static readonly Lazy<FontFamily> StatsFont = new(() => LocalFontStack("JetBrains Mono", "Consolas"));
    private static readonly Regex StatDigits = new("([0-9]+)", RegexOptions.CultureInvariant);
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
    private readonly Grid _header = new() { Margin = new Thickness(15, 11, 11, 9) };
    private readonly TextBlock _context = Text("", Muted);
    private readonly Border _headerRule = new() { Height = 1, Background = Divider, Margin = new Thickness(14, 0, 14, 0) };
    private readonly StackPanel _content = new() { Margin = new Thickness(15, 8, 13, 10) };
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
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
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
                Name = "OwlRecMark", Source = mark, Width = 24, Height = 24,
                Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0),
                IsHitTestVisible = false, Focusable = false,
                Effect = new DropShadowEffect { Color = Color.FromRgb(130, 219, 247), BlurRadius = 8, ShadowDepth = 1, Opacity = .34 }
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
            CornerRadius = ChromeRadius, Background = Shell, BorderBrush = Edge,
            BorderThickness = new Thickness(1), IsHitTestVisible = false
        });
        layers.Children.Add(new Border
        {
            CornerRadius = ChromeRadius, Background = Wash, Margin = new Thickness(1), IsHitTestVisible = false
        });
        layers.Children.Add(new Border
        {
            Background = Hairline, Height = 1, Margin = new Thickness(14, 1, 14, 0),
            VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false
        });
        layers.Children.Add(new Border
        {
            Background = Indigo, Width = 7, CornerRadius = new CornerRadius(3.5), Margin = new Thickness(2, 14, 0, 14),
            Opacity = .50, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false,
            Effect = new BlurEffect { Radius = 8 }
        });
        layers.Children.Add(new Border
        {
            Background = Indigo, Width = 2, CornerRadius = new CornerRadius(1), Margin = new Thickness(2, 12, 0, 12),
            HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false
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
                        MinHeight = 30, Margin = new Thickness(i == 0 ? 0 : 5, 0, 0, 0)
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
        var heading = GoalText(string.Format(_text("goal"), option.Traits.Length, TftSmitchPlannerLogic.RequiredTraits));
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        var badge = Text(option.ChangeCount == 0 ? _text("noChange") : string.Format(_text("editCount"), option.ChangeCount), Accent, TypeRole.Chip);
        badge.VerticalAlignment = VerticalAlignment.Center;
        badge.Margin = new Thickness(0, 0, 10, 0);
        var condition = Text(_text("battleConditionShort"), Muted, TypeRole.Caption);
        condition.VerticalAlignment = VerticalAlignment.Center;
        condition.ToolTip = _text("condition");
        var metrics = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        heading.Margin = new Thickness(0, 0, 10, 0);
        metrics.Children.Add(heading);
        metrics.Children.Add(badge);
        metrics.Children.Add(condition);
        target.Children.Add(metrics);

        var swaps = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        var display = _displayGroups.First(group => group.OptionIndices.Contains(_selectionIndex));
        var hasRemoved = display.Removed.Length > 0;
        var add = UnitGroup(true, display.FixedAdded, display.OptionIndices.Length > 1 ? display : null, target);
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
            if (!hasRemoved)
            {
                var kept = Text(_text("benchNone"), Muted, TypeRole.Caption);
                kept.Margin = new Thickness(2, -3, 0, 5);
                target.Children.Add(kept);
            }
            var deltas = SummaryDeltas(option, display);
            AddComparison(target, "traitResult", deltas, "retainedHint", limit: 5);
            if (deltas.Length == 0 && display.OptionIndices.Length > 1 &&
                display.OptionIndices.Any(index => SummaryDeltas(_options[index], display).Length > 0))
                target.Children.Add(new Border { MinHeight = 30 });
            AddComparison(target, "sharedSwapTraits", shared, "sharedSwapNote", limit: 5);
        }

        var expand = new Button
        {
            Style = _darkButton, Padding = new Thickness(9, 4, 9, 4), HorizontalAlignment = HorizontalAlignment.Left,
            Content = _text("details"), MinHeight = 28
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
        if (shared.Length > 5) AddComparison(details, "sharedSwapTraits", shared, "sharedSwapNote");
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
        target.Children.Add(expand);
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

    private Border UnitGroup(bool add, IReadOnlyList<TftPlanUnit> units, TftSmitchPlannerDisplayGroups.Group? choices, StackPanel result)
    {
        var tint = add ? Gain : Bench;
        var rows = new StackPanel();
        var title = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var sign = Glyph(add ? "M3 8 L13 8 M8 3 L8 13" : "M3 8 L13 8", tint, 17);
        sign.Margin = new Thickness(0, 0, 6, 0);
        DockPanel.SetDock(sign, Dock.Left);
        title.Children.Add(sign);
        var label = Text(_text(add ? "field" : "bench"), tint, TypeRole.Section);
        AutomationProperties.SetHeadingLevel(label, AutomationHeadingLevel.Level3);
        title.Children.Add(label);
        rows.Children.Add(title);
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
            var labelPrompt = Text(_text("pickOne"), tint, TypeRole.Chip);
            labelPrompt.VerticalAlignment = VerticalAlignment.Center;
            labelPrompt.Margin = new Thickness(0, 0, 5, 4);
            labelPrompt.ToolTip = _text("pickOneHelp");
            var pickHeading = new WrapPanel { Children = { labelPrompt } };
            if (mainTraits.Length == 1)
            {
                var key = mainTraits[0];
                pickHeading.Children.Add(TraitTile(key.Trait, $"{key.BeforeCount} → {key.AfterCount}", Gain, _text("newTraits"),
                    showNameWithIcon: true));
            }
            rows.Children.Add(pickHeading);
            var available = new WrapPanel();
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
                var art = UnitTile(candidate, tooltip);
                art.IsHitTestVisible = false;
                var face = new StackPanel { Children = { art } };
                if (differences.FirstOrDefault() is { BeforeCount: { } was } delta)
                {
                    var stat = TraitTile(delta.Trait, $"{was} → {delta.AfterCount}", delta.AfterCount > was ? Gain : Bench,
                        _text("traitResult"), tight: true);
                    stat.HorizontalAlignment = HorizontalAlignment.Center;
                    face.Children.Add(stat);
                    art.HorizontalAlignment = HorizontalAlignment.Center;
                }
                else
                {
                    face.Children.Add(new Border { MinHeight = 19 });
                }
                var radio = new RadioButton
                {
                    Style = _unitChoice, GroupName = groupName, Content = face, IsChecked = index == _selectionIndex,
                    BorderBrush = CostBorder(candidate.Cost), Width = 62, MinHeight = 82, Padding = new Thickness(2, 4, 2, 4),
                    Margin = new Thickness(0, 0, 4, 3), ToolTip = tooltip,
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
            Background = add ? GainSurface : BenchSurface, CornerRadius = new CornerRadius(8), BorderBrush = Divider,
            BorderThickness = new Thickness(1), Padding = new Thickness(9, 6, 9, 6), Child = rows
        };
    }

    private static RadioButton? FindIncomingChoice(DependencyObject root, int index)
    {
        if (root is RadioButton radio && AutomationProperties.GetAutomationId(radio) == $"SmeechIncomingOption-{index}") return radio;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindIncomingChoice(VisualTreeHelper.GetChild(root, i), index) is { } child) return child;
        return null;
    }

    private FrameworkElement UnitTile(TftPlanUnit unit, string? help = null)
    {
        var name = UnitName(unit);
        var art = new Grid { Width = 34, Height = 34, ClipToBounds = true };
        var initial = new DecorativeText
        {
            Text = System.Globalization.StringInfo.GetNextTextElement(name), Foreground = Muted, FontSize = 14,
            FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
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
        caption.LineHeight = 16;
        caption.Margin = new Thickness(0, 3, 0, 0);
        AutomationProperties.SetName(caption, name);
        AutomationProperties.SetHelpText(caption, UnitPrice(unit));
        _imageTargets.Add((unit.Key, false, image, initial));
        return new StackPanel { Width = 52, ToolTip = help ?? $"{name}  ·  {UnitPrice(unit)}", Children = { frame, caption } };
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
            stat.Margin = new Thickness(4, 0, 0, 0);
            stat.VerticalAlignment = VerticalAlignment.Center;
            children.Children.Add(stat);
        }
        _imageTargets.Add((trait.Key, true, image, fallback));
        var badge = new NamedTile
        {
            Padding = tight ? new Thickness(2, 0, 2, 0) : new Thickness(5, 2, 5, 2),
            Margin = tight ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 4, 4), MinHeight = tight ? 17 : 23,
            CornerRadius = new CornerRadius(4), Background = Card, BorderBrush = Divider, BorderThickness = new Thickness(1),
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

    private enum TypeRole { Title, Result, Section, UnitName, Body, Chip, Caption }

    private static TextBlock Text(string value, Brush color, TypeRole role = TypeRole.Body)
    {
        var (size, weight) = role switch
        {
            TypeRole.Title => (18.0, FontWeights.SemiBold),
            TypeRole.Result => (14.0, FontWeights.SemiBold),
            TypeRole.Section => (13.0, FontWeights.SemiBold),
            TypeRole.UnitName => (12.5, FontWeights.SemiBold),
            TypeRole.Chip => (12.0, FontWeights.Medium),
            TypeRole.Caption => (12.0, FontWeights.Normal),
            _ => (12.5, FontWeights.Normal)
        };
        return new TextBlock { Text = value, Foreground = color, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };
    }

    private static TextBlock GoalText(string value)
    {
        var heading = Text("", Ink, TypeRole.Result);
        var parts = StatDigits.Split(value);
        for (var index = 0; index < parts.Length; index++)
        {
            if (parts[index].Length == 0) continue;
            var run = new Run(parts[index]);
            if (index % 2 == 1)
            {
                run.FontFamily = StatsFont.Value;
                run.FontSize = 16;
                run.FontWeight = FontWeights.Bold;
                run.Foreground = Indigo;
                Typography.SetNumeralAlignment(run, FontNumeralAlignment.Tabular);
            }
            heading.Inlines.Add(run);
        }
        AutomationProperties.SetName(heading, value);
        return heading;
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

    private static Brush Gradient(Point start, Point end, params (string Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        foreach (var stop in stops)
            brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(stop.Color), stop.Offset));
        brush.Freeze();
        return brush;
    }

    private static Style BuildControlStyle(Type type, bool preserveBorder = false)
    {
        var style = new Style(type);
        style.Setters.Add(new Setter(Control.BackgroundProperty, Card));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Divider));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Ink));
        style.Setters.Add(new Setter(Control.FontSizeProperty, 12.5d));
        style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Medium));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(FocusVisualStyleProperty, null));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
        style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));

        var frame = new FrameworkElementFactory(typeof(Border), "Frame");
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        frame.SetBinding(Border.BackgroundProperty, TemplateBinding("Background"));
        frame.SetBinding(Border.BorderBrushProperty, TemplateBinding("BorderBrush"));
        frame.SetBinding(Border.BorderThicknessProperty, TemplateBinding("BorderThickness"));
        frame.SetBinding(Border.PaddingProperty, TemplateBinding("Padding"));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetBinding(ContentPresenter.ContentProperty, TemplateBinding("Content"));
        content.SetBinding(HorizontalAlignmentProperty, TemplateBinding("HorizontalContentAlignment"));
        content.SetBinding(VerticalAlignmentProperty, TemplateBinding("VerticalContentAlignment"));
        frame.AppendChild(content);
        var template = new ControlTemplate(type);
        if (preserveBorder)
        {
            var layers = new FrameworkElementFactory(typeof(Grid));
            var selection = new FrameworkElementFactory(typeof(Border), "Selection");
            selection.SetValue(Border.IsHitTestVisibleProperty, false);
            selection.SetValue(Border.MarginProperty, new Thickness(2));
            selection.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            selection.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            layers.AppendChild(frame);
            layers.AppendChild(selection);
            template.VisualTree = layers;
        }
        else template.VisualTree = frame;
        AddState(IsMouseOverProperty, Paint("#2192B8E3"), Paint("#6482DBF7"));
        if (type == typeof(RadioButton))
        {
            AddState(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Paint("#34A6B0F2"), Indigo);
            var selected = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
            selected.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            style.Triggers.Add(selected);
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
            else if (property == IsKeyboardFocusedProperty || property == System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)
                state.Setters.Add(new Setter(Border.BorderBrushProperty, property == IsKeyboardFocusedProperty ? Accent : Ink, "Selection"));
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
