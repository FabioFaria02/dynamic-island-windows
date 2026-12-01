using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// STCP buses (Porto): several stops, each with its own lines. The next bus shows as a second little island beside the
/// main one (the main pill keeps the character), or in the main pill, or nowhere; a notification comes a few minutes
/// before a bus arrives; the Home tab has a small card per bus; there is a desktop widget.
/// </summary>
public partial class MainWindow
{
    private sealed record BusSeen(StcpService.Arrival A, string Stop, string StopCode);

    private readonly Dictionary<string, StcpService.Stop> _busStops = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _busAt;
    private bool _busBusy;
    private string? _busProblem;
    private readonly HashSet<string> _busAlerted = [];

    /// <summary>Every stop followed, with its lines: the first one, then the others.</summary>
    private List<StcpStopPick> BusPicks()
    {
        var list = new List<StcpStopPick>();
        if (_settings.StcpStop.Length > 0) list.Add(new StcpStopPick { Stop = _settings.StcpStop, Lines = _settings.StcpLines });
        list.AddRange(_settings.StcpMoreStops.Where(p => p.Stop.Trim().Length > 0));
        return list;
    }

    private bool BusOn => BusPicks().Count > 0;
    private bool InBusHours => TimeWindows.InAny(DateTime.Now.TimeOfDay, _settings.StcpHours);

    /// <summary>The next bus may show on or beside the island now (where it goes is <see cref="Settings.StcpPlace"/>).</summary>
    private bool BusActive => BusOn && (_settings.StcpShowWhen == "always" || InBusHours);

    /// <summary>Something shows the buses whatever the hours: the desktop widget or the Home card.</summary>
    private bool BusShown => BusOn && (_widgets.ContainsKey("stcp") || _settings.HomeBus);

    private async Task PollBusAsync()
    {
        if (_busBusy) return;
        bool alerts = BusOn && _settings.StcpAlertMinutes > 0 && InBusHours;
        if (!BusActive && !BusShown && !alerts) { _busStops.Clear(); return; }
        _busBusy = true;
        try
        {
            _busProblem = null;
            foreach (var pick in BusPicks())
            {
                try
                {
                    var stop = await StcpService.FetchAsync(pick.Stop);
                    if (stop == null) { _busProblem = L.F("Остановка {0} не найдена", pick.Stop); _busStops.Remove(pick.Stop); continue; }
                    _busStops[pick.Stop.Trim().ToUpperInvariant()] = stop;
                }
                catch (Exception ex) { Log.Write("stcp " + pick.Stop + ": " + ex.Message); _busProblem = L.T("Нет связи с STCP"); }
            }
            _busAt = DateTime.Now;
            if (alerts) AlertBus();
        }
        finally
        {
            _busBusy = false;
            RefreshBusStatus();
            RefreshHomeBus();
            if (_widgets.ContainsKey("stcp")) TickWidgets();
        }
    }

    /// <summary>Minutes until it comes: by its estimated time when the API gives one (it counts down by itself).</summary>
    private int MinutesLeft(StcpService.Arrival a) => a.At is { } at
        ? (int)Math.Floor((at - DateTimeOffset.Now).TotalMinutes)
        : (int)Math.Round(a.Minutes - (DateTime.Now - _busAt).TotalMinutes);

    /// <summary>The buses still to come at every followed stop (on their chosen lines), soonest first.</summary>
    private List<(BusSeen B, int Min)> BusesNow()
    {
        if ((DateTime.Now - _busAt).TotalMinutes > 5) return [];   // nothing fresh for a while: no old times
        var all = new List<(BusSeen, int)>();
        foreach (var pick in BusPicks())
        {
            if (!_busStops.TryGetValue(pick.Stop.Trim().ToUpperInvariant(), out var stop)) continue;
            foreach (var a in StcpService.OnLines(stop.Arrivals, pick.Lines))
            {
                int min = MinutesLeft(a);
                if (min >= 0) all.Add((new BusSeen(a, stop.Name, stop.Code), min));
            }
        }
        return all.OrderBy(x => x.Item2).ToList();
    }

    private string MinText(int min) => min <= 0 ? L.T("сейчас") : L.F("{0} мин", min);

    /// <summary>In the main pill — only when that is where it was asked for.</summary>
    private (string Id, string? Icon, string? Text, double Ring, Brush Brush)? BusLive()
    {
        if (_settings.StcpPlace != "island" || !BusActive) return null;
        var next = BusesNow().FirstOrDefault();
        if (next.B == null || next.Min > Math.Max(1, _settings.StcpShowMinutes)) return null;
        return ("bus", "", $"{next.B.A.Line} {Shorten(next.B.A.Headsign, 18)} · {MinText(next.Min)}", -1, RouteBrush(next.B.A));
    }

    private static Brush RouteBrush(StcpService.Arrival a)
    {
        try { if (a.Color != null && ColorConverter.ConvertFromString(a.Color) is Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; } }
        catch { /* a colour we can't read */ }
        return new SolidColorBrush(Color.FromRgb(0xE7, 0x33, 0x24));   // STCP red
    }

    private void AlertBus()
    {
        int at = _settings.StcpAlertMinutes;
        foreach (var (b, min) in BusesNow())
        {
            if (min > at || !_busAlerted.Add(b.A.TripId)) continue;
            ShowToast("", $"{b.A.Line} → {b.A.Headsign}",
                (min <= 0 ? L.T("Подъезжает") : L.F("Через {0} мин", min)) + (b.A.Delayed ? " · " + L.T("опаздывает") : ""),
                () => SafeShell.OpenUrl("https://horariostcp.pt"), RouteBrush(b.A), keep: true, app: "STCP · " + b.Stop);
            break;   // one at a time: the next one gets its turn on the next reading
        }
        if (_busAlerted.Count > 300) _busAlerted.Clear();
    }

    // ================================================================ the second island

    private Border? _busPill;
    private StackPanel? _busPillRow;
    private bool _busPillShown;
    private string _busPillKey = "";

    /// <summary>Every 250 ms (from UpdateLive): the little bus island beside the main one, while the island shows.</summary>
    private void UpdateBusPill()
    {
        var next = _settings.StcpPlace == "side" && BusActive ? BusesNow().Take(2).ToList() : [];
        bool want = next.Count > 0 && next[0].Min <= Math.Max(1, _settings.StcpShowMinutes)
                    && !_hidden && !_fullscreenHidden && !_recording.IsRecording && IsLoaded;
        if (!want)
        {
            if (_busPillShown) FadeBusPill(false);
            return;
        }
        EnsureBusPill();
        // the soonest bus, and the one after it when it is close too
        var key = string.Join("|", next.Select(x => x.B.A.TripId + ":" + x.Min));
        if (key != _busPillKey)
        {
            _busPillKey = key;
            _busPillRow!.Children.Clear();
            for (int i = 0; i < next.Count; i++)
            {
                if (i > 0 && next[i].Min > _settings.StcpShowMinutes) break;
                var (b, min) = next[i];
                if (i > 0) _busPillRow.Children.Add(new Border { Width = 1, Height = 16, Margin = new Thickness(8, 0, 8, 0), Background = (Brush)FindResource("TrackBg") });
                var badge = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 1, 6, 1), Background = RouteBrush(b.A), VerticalAlignment = VerticalAlignment.Center };
                badge.Child = new TextBlock { Text = b.A.Line, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
                var when = new TextBlock { Text = MinText(min), FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                if (b.A.Delayed) when.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x0A));
                else when.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
                _busPillRow.Children.Add(badge);
                _busPillRow.Children.Add(when);
            }
            _busPill!.ToolTip = string.Join("\n", next.Select(x => $"{x.B.A.Line} → {x.B.A.Headsign} · {MinText(x.Min)} ({x.B.Stop})"));
        }
        if (!PlaceBeside(_busPill!, SideTaken)) { if (_busPillShown) FadeBusPill(false); return; }
        if (!_busPillShown) FadeBusPill(true);
    }

    private void EnsureBusPill()
    {
        if (_busPill != null) return;
        if (_sideLayer == null) { _sideLayer = new Canvas(); Root.Children.Add(_sideLayer); }
        var icon = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 13, Margin = new Thickness(4, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        _busPillRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(icon);
        row.Children.Add(_busPillRow);
        _busPill = new Border
        {
            CornerRadius = new CornerRadius(18), Padding = new Thickness(8, 6, 12, 6), Child = row, Opacity = 0, Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1), RenderTransformOrigin = new Point(0, 0.5), RenderTransform = new ScaleTransform(0.6, 0.6),
            Visibility = Visibility.Collapsed,
        };
        _busPill.SetResourceReference(Border.BackgroundProperty, "IslandBg");
        _busPill.SetResourceReference(Border.BorderBrushProperty, "GlassRim");
        _busPill.MouseLeftButtonUp += (_, e) => { if (!e.Handled) OpenTab(TabHome); };
        _sideLayer.Children.Add(_busPill);
    }

    private void FadeBusPill(bool show)
    {
        if (_busPill == null) return;
        _busPillShown = show;
        if (show) _busPill.Visibility = Visibility.Visible;
        var fade = new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 220 : 160));
        if (!show) fade.Completed += (_, _) => { if (!_busPillShown) _busPill.Visibility = Visibility.Collapsed; };
        _busPill.BeginAnimation(OpacityProperty, fade);
        var pop = new DoubleAnimation(show ? 1 : 0.7, TimeSpan.FromMilliseconds(show ? 420 : 160))
        { EasingFunction = show ? new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } : null };
        ((ScaleTransform)_busPill.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        ((ScaleTransform)_busPill.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    /// <summary>The quick switch (island menu, Home card, Alt+Space "autocarro"): the second island on or off.</summary>
    private void ToggleBusSide()
    {
        if (!BusOn) { OpenTab(TabSettings); ShowToast("", L.T("Автобусы STCP"), L.T("Выберите остановку в настройках → Автобусы STCP")); return; }
        _settings.StcpPlace = _settings.StcpPlace == "side" ? "off" : "side";
        if (_settings.StcpPlace == "side") _settings.StcpShowWhen = "always";   // switched on by hand: show it now
        _settings.Save();
        RefreshBusSettings();
        _ = PollBusAsync();
        ShowToast("", _settings.StcpPlace == "side" ? L.T("Автобус рядом с островом") : L.T("Автобус скрыт"), null);
    }

    private void BusMenu_Click(object sender, RoutedEventArgs e) => ToggleBusSide();

    private void HomeBusPin_Click(object sender, RoutedEventArgs e) => ToggleBusSide();

    // ================================================================ Home: a small card per bus

    private void RefreshHomeBus()
    {
        bool show = _settings.HomeBus && BusOn;
        if (HomeBus.Visibility != (show ? Visibility.Visible : Visibility.Collapsed))
        {
            HomeBus.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (TabHome.IsChecked == true) Remeasure();
        }
        BusMenuItem.IsChecked = _settings.StcpPlace == "side";
        HomeBusPin.IsChecked = _settings.StcpPlace == "side";
        if (!show) return;
        var picks = BusPicks();
        HomeBusStop.Text = picks.Count == 1
            ? (_busStops.TryGetValue(picks[0].Stop.Trim().ToUpperInvariant(), out var s) ? s.Name : picks[0].Stop)
            : L.F("{0} остановки", picks.Count);
        var next = BusesNow().Take(6).ToList();
        HomeBusList.Children.Clear();
        if (next.Count == 0)
        {
            HomeBusList.Children.Add(new TextBlock { Text = _busStops.Count == 0 ? L.T("Загружаю…") : L.T("автобусов пока нет"), Style = (Style)FindResource("Muted") });
            return;
        }
        int i = 0;
        foreach (var (b, min) in next) HomeBusList.Children.Add(BusCard(b, min, picks.Count > 1, i++));
    }

    /// <summary>One bus: the line in its colour, the minutes large, where it goes (and from which stop) small.</summary>
    private FrameworkElement BusCard(BusSeen b, int min, bool showStop, int index)
    {
        var line = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(6, 1, 6, 1), Background = RouteBrush(b.A), HorizontalAlignment = HorizontalAlignment.Left };
        line.Child = new TextBlock { Text = b.A.Line, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
        var when = new TextBlock { Text = min <= 0 ? L.T("сейчас") : $"{min}", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) };
        when.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        if (b.A.Delayed) when.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x0A)); else when.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        var unit = new TextBlock { Text = min <= 0 ? "" : L.T("мин"), FontSize = 11, Margin = new Thickness(3, 0, 0, 3), VerticalAlignment = VerticalAlignment.Bottom };
        unit.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var whenRow = new StackPanel { Orientation = Orientation.Horizontal };
        whenRow.Children.Add(when); whenRow.Children.Add(unit);
        var to = new TextBlock { Text = b.A.Headsign, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        to.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var body = new StackPanel();
        body.Children.Add(line); body.Children.Add(whenRow); body.Children.Add(to);
        if (showStop)
        {
            var from = new TextBlock { Text = b.Stop, FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.75 };
            from.SetResourceReference(TextBlock.ForegroundProperty, "Fg3");
            body.Children.Add(from);
        }
        var card = new Border
        {
            Width = 100, Padding = new Thickness(9, 7, 9, 7), Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(12), Child = body,
            ToolTip = $"{b.A.Line} → {b.A.Headsign} · {b.Stop}" + (b.A.Delayed ? " · " + L.T("опаздывает") : ""),
        };
        card.SetResourceReference(Border.BackgroundProperty, "ChipBg");
        if (!Services.Motion.Reduced)
        {
            // they slide in one after another
            card.Opacity = 0;
            var tt = new TranslateTransform(0, 6);
            card.RenderTransform = tt;
            var begin = TimeSpan.FromMilliseconds(40 * index);
            card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = begin });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(320)) { BeginTime = begin, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        return card;
    }

    private void HomeBus_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<CheckBox>(d) != null) return;   // the switch, not the card
        SafeShell.OpenUrl("https://horariostcp.pt");
    }

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private void HomeBus_Click(object sender, RoutedEventArgs e)
    {
        _settings.HomeBus = HomeBusSwitch.IsChecked == true;
        _settings.Save();
        RefreshHomeBus();
        _ = PollBusAsync();
    }

    private void AddBusWidget_Click(object sender, RoutedEventArgs e)
    {
        AddWidget("stcp");
        _ = PollBusAsync();
    }

    // ================================================================ the desktop widget

    private Action BusWidget(Grid body)
    {
        bool big = _buildSize != WidgetSize.Small;
        var accent = Solid(0xE7, 0x33, 0x24);
        var head = Caption("", "STCP", accent);
        var stopName = W("", 12, null, Dim);
        stopName.Margin = new Thickness(0, 2, 0, 6);
        var list = new StackPanel();
        var s = new StackPanel();
        s.Children.Add(head); s.Children.Add(stopName); s.Children.Add(list);
        body.Children.Add(s);
        body.Cursor = Cursors.Hand;
        body.MouseLeftButtonUp += (_, _) => SafeShell.OpenUrl("https://horariostcp.pt");
        string last = "-";
        return () =>
        {
            if (!BusOn)
            {
                if (last == "none") return;
                last = "none";
                stopName.Text = "";
                list.Children.Clear();
                list.Children.Add(new TextBlock { Text = L.T("Выберите остановку в настройках → Автобусы STCP"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = Dim });
                return;
            }
            var picks = BusPicks();
            var next = BusesNow().Take(big ? 4 : 2).ToList();
            var key = string.Join("|", next.Select(x => x.B.A.TripId + x.Min)) + _busStops.Count;
            if (key == last) return;
            last = key;
            stopName.Text = picks.Count == 1 && _busStops.TryGetValue(picks[0].Stop.Trim().ToUpperInvariant(), out var st) ? st.Name : L.F("{0} остановки", picks.Count);
            list.Children.Clear();
            if (next.Count == 0)
                list.Children.Add(W(_busStops.Count == 0 ? L.T("Загружаю…") : L.T("автобусов пока нет"), 13, null, Dim));
            foreach (var (b, min) in next)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var line = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(6, 1, 6, 1), Background = RouteBrush(b.A), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                line.Child = new TextBlock { Text = b.A.Line, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
                var when = W(MinText(min), big ? 15 : 13, FontWeights.SemiBold, b.A.Delayed ? Solid(0xFF, 0x9F, 0x0A) : null, big: true);
                when.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(line, Dock.Left); DockPanel.SetDock(when, Dock.Right);
                row.Children.Add(line); row.Children.Add(when);
                if (big) { var to = W(b.A.Headsign, 12.5); to.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(to); }
                list.Children.Add(row);
            }
        };
    }

    // ================================================================ settings tab

    private void RefreshBusSettings()
    {
        BuildStopRows();
        StcpHoursBox.Text = _settings.StcpHours;
        foreach (RadioButton chip in StcpAlertChips.Children)
            chip.IsChecked = (string)chip.Tag == NearestStep(_settings.StcpAlertMinutes, [0, 3, 5, 10]).ToString();
        foreach (RadioButton chip in StcpPlaceChips.Children) chip.IsChecked = (string)chip.Tag == _settings.StcpPlace;
        foreach (RadioButton chip in StcpWhenChips.Children) chip.IsChecked = (string)chip.Tag == _settings.StcpShowWhen;
        HomeBusSwitch.IsChecked = _settings.HomeBus;
        RefreshBusStatus();
        RefreshHomeBus();
    }

    /// <summary>One row per stop: its code, its lines, and a cross to remove it.</summary>
    private void BuildStopRows()
    {
        StcpStopsList.Children.Clear();
        var picks = BusPicks();
        if (picks.Count == 0) picks.Add(new StcpStopPick());
        foreach (var p in picks)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var stop = new TextBox { Text = p.Stop, Width = 84, Height = 30, Style = (Style)FindResource("SoftBox"), ToolTip = L.T("Код остановки, например CF2") };
            var lines = new TextBox { Text = p.Lines, Height = 30, Style = (Style)FindResource("SoftBox"), Margin = new Thickness(6, 0, 6, 0), ToolTip = L.T("Линии через запятую; пусто — все") };
            var remove = new Button { Style = (Style)FindResource("IconButton"), Width = 28, Height = 28, FontSize = 10, Content = "", ToolTip = L.T("Убрать") };
            DockPanel.SetDock(stop, Dock.Left); DockPanel.SetDock(remove, Dock.Right);
            stop.LostFocus += (_, _) => SaveStopRows();
            lines.LostFocus += (_, _) => SaveStopRows();
            remove.Click += (_, _) => { StcpStopsList.Children.Remove(row); SaveStopRows(); if (StcpStopsList.Children.Count == 0) BuildStopRows(); };
            row.Children.Add(stop); row.Children.Add(remove); row.Children.Add(lines);
            StcpStopsList.Children.Add(row);
        }
    }

    private void SaveStopRows()
    {
        var picks = StcpStopsList.Children.OfType<DockPanel>()
            .Select(r => r.Children.OfType<TextBox>().ToList())
            .Select(b => new StcpStopPick { Stop = b[0].Text.Trim().ToUpperInvariant(), Lines = b[1].Text.Trim() })
            .Where(p => p.Stop.Length > 0)
            .ToList();
        _settings.StcpStop = picks.FirstOrDefault()?.Stop ?? "";
        _settings.StcpLines = picks.FirstOrDefault()?.Lines ?? "";
        _settings.StcpMoreStops = picks.Skip(1).ToList();
        _settings.Save();
        foreach (var r in StcpStopsList.Children.OfType<DockPanel>())
            if (r.Children.OfType<TextBox>().FirstOrDefault() is { } box) box.Text = box.Text.Trim().ToUpperInvariant();
        foreach (var code in _busStops.Keys.ToList())
            if (picks.All(p => !p.Stop.Equals(code, StringComparison.OrdinalIgnoreCase))) _busStops.Remove(code);
        RefreshBusStatus();
        _ = PollBusAsync();
    }

    private void StcpAddStop_Click(object sender, RoutedEventArgs e)
    {
        SaveStopRows();
        _settings.StcpMoreStops.Add(new StcpStopPick());
        BuildStopRows();
        _settings.StcpMoreStops.RemoveAll(p => p.Stop.Length == 0);
        if (StcpStopsList.Children.Count > 0 && StcpStopsList.Children[^1] is DockPanel last && last.Children.OfType<TextBox>().FirstOrDefault() is { } box)
            Dispatcher.InvokeAsync(() => box.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void Stcp_LostFocus(object sender, RoutedEventArgs e)
    {
        _settings.StcpHours = StcpHoursBox.Text.Trim();
        _settings.Save();
        RefreshBusStatus();
        _ = PollBusAsync();
    }

    private void StcpAlert_Checked(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out int min)) return;
        _settings.StcpAlertMinutes = min;
        _settings.Save();
    }

    private void StcpPlace_Checked(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading || sender is not RadioButton { Tag: string tag }) return;
        _settings.StcpPlace = tag;
        _settings.Save();
        RefreshHomeBus();
    }

    private void StcpWhen_Checked(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading || sender is not RadioButton { Tag: string tag }) return;
        _settings.StcpShowWhen = tag;
        _settings.Save();
        _ = PollBusAsync();
    }

    private void RefreshBusStatus()
    {
        if (StcpStatus == null) return;
        if (!BusOn)
        {
            StcpStatus.Text = L.T("Код остановки как на horariostcp.pt (например CF2). Линии и часы — по желанию: «702, 701», «07:30-09:30, 17:00-19:00». Ближайший автобус появляется на острове за 20 минут.");
            return;
        }
        if (_busProblem != null) { StcpStatus.Text = _busProblem; return; }
        if (_busStops.Count == 0) { StcpStatus.Text = L.T("Загружаю…"); return; }
        var next = BusesNow().Take(4).Select(x => $"{x.B.A.Line} · {MinText(x.Min)}");
        var list = string.Join(", ", next);
        var names = string.Join(", ", _busStops.Values.Select(s => s.Name));
        StcpStatus.Text = names + (list.Length > 0 ? " — " + list : " — " + L.T("автобусов пока нет"))
            + (InBusHours ? "" : " · " + L.T("Сейчас вне выбранных часов."));
    }
}
