using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// The side bar: one little island beside the folded pill, made of the parts chosen in Settings → Side bar, in that
/// order — the next bus (any stop, or one stop), Claude Code's progress, the weather, a Bluetooth battery. A part with
/// nothing to say right now is left out; the bar is as wide as what it shows and goes when it has nothing.
/// </summary>
public partial class MainWindow
{
    private Border? _sideBar;
    private StackPanel? _sideRow;
    private bool _sideShown;
    private string _sideKey = "";
    private Path? _sideClaudeRing;

    /// <summary>The parts one can add: id → its name in Settings (a stop's own part is "bus:CODE").</summary>
    private IEnumerable<(string Id, string Name)> SideParts()
    {
        yield return ("bus", L.T("Ближайший автобус"));
        foreach (var p in BusPicks())
            yield return ("bus:" + p.Stop.Trim().ToUpperInvariant(), L.F("Автобус · {0}", _busStops.TryGetValue(p.Stop.Trim().ToUpperInvariant(), out var s) ? s.Name : p.Stop));
        yield return ("claude", L.T("Прогресс Claude Code"));
        yield return ("weather", L.T("Погода"));
        yield return ("bt", L.T("Заряд Bluetooth"));
    }

    /// <summary>One part's content now (a key that changes when it should be drawn again), or null when it has nothing.</summary>
    private (string Key, Func<UIElement> Build, string Tip)? SidePart(string id)
    {
        if (id == "bus" || id.StartsWith("bus:"))
        {
            if (_settings.StcpPlace != "side" || !BusActive) return null;
            string? stop = id.Length > 4 ? id[4..] : null;
            var next = BusesNow().Where(x => stop == null || x.B.StopCode.Equals(stop, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            if (next.Count == 0 || next[0].Min > Math.Max(1, _settings.StcpShowMinutes)) return null;
            var shown = next.Where((x, i) => i == 0 || x.Min <= _settings.StcpShowMinutes).ToList();
            return (id + string.Join(",", shown.Select(x => x.B.A.TripId + ":" + x.Min)), () =>
            {
                var row = Row();
                row.Children.Add(Glyph(""));
                for (int i = 0; i < shown.Count; i++)
                {
                    var (b, min) = shown[i];
                    if (i > 0) row.Children.Add(new TextBlock { Text = "·", Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.5 });
                    var badge = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 1, 6, 1), Background = RouteBrush(b.A), VerticalAlignment = VerticalAlignment.Center };
                    badge.Child = new TextBlock { Text = b.A.Line, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
                    var when = Text(MinText(min), b.A.Delayed ? new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x0A)) : null);
                    when.Margin = new Thickness(6, 0, 0, 0);
                    row.Children.Add(badge); row.Children.Add(when);
                }
                return row;
            }, string.Join("\n", shown.Select(x => $"{x.B.A.Line} → {x.B.A.Headsign} · {MinText(x.Min)} ({x.B.Stop})")));
        }
        switch (id)
        {
            case "claude":
            {
                if (ClaudeState() is not { } c) return null;
                return ("claude" + c.Count + c.Doing + c.Ring.ToString("0.00"), () =>
                {
                    var track = new Ellipse { Width = 16, Height = 16, StrokeThickness = 2.2 };
                    track.SetResourceReference(Shape.StrokeProperty, "TrackBg");
                    _sideClaudeRing = new Path { Stroke = (Brush)FindResource("ClaudeOrange"), StrokeThickness = 2.2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                        Data = c.Ring < 0 ? RingGeometry(16, 2.2, 0.3) : c.Ring <= 0 ? null : RingGeometry(16, 2.2, Math.Max(0.02, c.Ring)) };
                    var ring = new Grid { Width = 16, Height = 16, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
                    ring.Children.Add(track); ring.Children.Add(_sideClaudeRing);
                    var row = Row();
                    row.Children.Add(ring);
                    row.Children.Add(Text(c.Count));
                    var doing = Text(c.Doing, (Brush)FindResource("Fg2"), 12, FontWeights.Normal);
                    doing.Margin = new Thickness(7, 0, 0, 0);
                    doing.MaxWidth = 200;
                    row.Children.Add(doing);
                    return row;
                }, c.Tip);
            }
            case "weather":
            {
                var icon = CompactWeatherIcon.Text;
                var temp = CompactTemp.Text;
                if (string.IsNullOrWhiteSpace(temp) || temp == "—") return null;
                return ("weather" + icon + temp, () =>
                {
                    var row = Row();
                    var g = new TextBlock { Text = icon, FontSize = 13, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
                    g.SetResourceReference(TextBlock.FontFamilyProperty, "SymbolFont");
                    g.SetResourceReference(TextBlock.ForegroundProperty, "Warm");
                    row.Children.Add(g);
                    row.Children.Add(Text(temp));
                    return row;
                }, L.T("Погода"));
            }
            case "bt":
            {
                // the connected device lowest on battery (the one that will need the charger first)
                var dev = _bt.Where(kv => kv.Value.Connected && kv.Value.Battery != null).OrderBy(kv => kv.Value.Battery).FirstOrDefault();
                if (dev.Key == null) return null;
                int level = dev.Value.Battery!.Value;
                return ("bt" + dev.Key + level, () =>
                {
                    var row = Row();
                    row.Children.Add(Glyph(dev.Key.Contains("bud", StringComparison.OrdinalIgnoreCase) || dev.Key.Contains("head", StringComparison.OrdinalIgnoreCase) ? "" : ""));
                    row.Children.Add(Text($"{level}%", level <= 20 ? new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)) : null));
                    return row;
                }, dev.Key);
            }
        }
        return null;

        StackPanel Row() => new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        TextBlock Glyph(string g)
        {
            var t = new TextBlock { Text = g, FontSize = 13, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            t.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
            return t;
        }
        TextBlock Text(string s, Brush? fg = null, double size = 13, FontWeight? weight = null)
        {
            var t = new TextBlock { Text = s, FontSize = size, FontWeight = weight ?? FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            if (fg != null) t.Foreground = fg; else t.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            return t;
        }
    }

    /// <summary>Every 250 ms (from UpdateLive): the side bar, rebuilt only when what it shows changes.</summary>
    private void UpdateSideBar()
    {
        var parts = _settings.SideItems.Select(SidePart).Where(p => p != null).Select(p => p!.Value).ToList();
        // line mode, tucked away: Claude Code's progress still shows, on its own, just under the line
        bool underLine = _tucked && !_fullscreenHidden && IsLoaded;
        if (underLine) parts = parts.Where(p => p.Key.StartsWith("claude")).ToList();
        bool want = parts.Count > 0 && (SideRoom || underLine);
        if (want && !underLine && !_sideShown && !(_w.IsSettled && _h.IsSettled)) return;   // it comes once the island has landed
        if (!want)
        {
            if (_sideShown) FadeSide(_sideBar!, false, ref _sideShown);
            return;
        }
        if (_sideBar == null)
        {
            _sideRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _sideBar = SideShell(_sideRow);
            _sideBar.MouseLeftButtonUp += (_, e) => { if (!e.Handled) OpenTab(TabHome); };
        }
        var key = string.Join("|", parts.Select(p => p.Key));
        if (key != _sideKey)
        {
            _sideKey = key;
            _sideClaudeRing = null;
            _sideRow!.Children.Clear();
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0)
                {
                    var bar = new Border { Width = 1, Height = 16, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                    bar.SetResourceReference(Border.BackgroundProperty, "TrackBg");
                    _sideRow.Children.Add(bar);
                }
                _sideRow.Children.Add(parts[i].Build());
            }
            _sideBar.ToolTip = string.Join("\n\n", parts.Select(p => p.Tip));
            _sideBar.Tag = null;   // its width changed: measured again
        }
        // Claude working without a measurable progress: its ring breathes
        if (_sideClaudeRing != null && ClaudeState() is { Ring: < 0 }) _sideClaudeRing.Opacity = 0.55 + 0.45 * Math.Sin(_tickCount * 0.5);
        bool placed = underLine ? PlaceUnderLine(_sideBar) : PlaceSide(_sideBar, SideTaken, _sideShown);
        if (!placed) { if (_sideShown) FadeSide(_sideBar, false, ref _sideShown); return; }
        if (!_sideShown) FadeSide(_sideBar, true, ref _sideShown);
    }

    /// <summary>Tucked into the line: the bar sits centred just under it.</summary>
    private bool PlaceUnderLine(FrameworkElement e)
    {
        e.LayoutTransform = Island.LayoutTransform;
        e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = e.DesiredSize;
        if (size.Width < 1) return false;
        e.BeginAnimation(Canvas.LeftProperty, null);
        e.BeginAnimation(Canvas.TopProperty, null);
        Canvas.SetLeft(e, Math.Round((Root.ActualWidth - size.Width) / 2));
        Canvas.SetTop(e, 10);
        _sideAt.Remove(e);
        return true;
    }

    // ================================================================ settings: the side bar's parts

    /// <summary>The chosen parts in order (each with ↑ and ×), and the ones that can still be added.</summary>
    private void BuildSideItemsUi()
    {
        SideItemsList.Children.Clear();
        var names = SideParts().ToDictionary(p => p.Id, p => p.Name);
        var items = _settings.SideItems;
        for (int i = 0; i < items.Count; i++)
        {
            var id = items[i];
            int at = i;
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var up = new Button { Style = (Style)FindResource("IconButton"), Width = 26, Height = 26, FontSize = 10, Content = "", ToolTip = L.T("Выше"), IsEnabled = i > 0 };
            var remove = new Button { Style = (Style)FindResource("IconButton"), Width = 26, Height = 26, FontSize = 10, Content = "", ToolTip = L.T("Убрать") };
            up.Click += (_, _) => { (items[at - 1], items[at]) = (items[at], items[at - 1]); SaveSideItems(); };
            remove.Click += (_, _) => { items.RemoveAt(at); SaveSideItems(); };
            DockPanel.SetDock(remove, Dock.Right); DockPanel.SetDock(up, Dock.Right);
            row.Children.Add(remove); row.Children.Add(up);
            row.Children.Add(new TextBlock { Text = names.TryGetValue(id, out var n) ? n : id, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
            SideItemsList.Children.Add(row);
        }
        if (items.Count == 0) SideItemsList.Children.Add(new TextBlock { Text = L.T("Пусто — панель не показывается"), Style = (Style)FindResource("Muted") });
        SideItemsAdd.Children.Clear();
        foreach (var (id, name) in SideParts().Where(p => !items.Contains(p.Id)))
        {
            var b = new Button { Style = (Style)FindResource("ToolChip"), Content = "+ " + name, Margin = new Thickness(0, 0, 6, 6) };
            b.Click += (_, _) => { items.Add(id); SaveSideItems(); };
            SideItemsAdd.Children.Add(b);
        }
    }

    private void SaveSideItems()
    {
        _settings.Save();
        _sideKey = "";
        BuildSideItemsUi();
    }
}
