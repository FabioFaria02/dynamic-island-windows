using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// Line mode (Settings > Behaviour): folded, the island tucks away into a thin line at the top edge of the screen.
/// The cursor resting on the line opens the island; leaving the open island folds it at once and it tucks away again.
/// A notification still drops the island down for as long as it is shown.
/// Tucked is a soft kind of hidden: <see cref="_hidden"/> is set (so everything that rests while hidden rests),
/// but nothing is saved, and the line opens the island instead of just bringing it back.
/// </summary>
public partial class MainWindow
{
    private bool _tucked;
    private DispatcherTimer? _tuckTimer, _lineHover, _lineWatch;
    private int _lineAway;

    private DispatcherTimer NewTimer(int ms, Action tick)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => tick();
        return t;
    }

    /// <summary>Tuck the island away after a short pause (the fold plays first). Only in line mode.</summary>
    private void ScheduleTuck(int ms = 380)
    {
        if (!_settings.LineMode) return;
        _tuckTimer ??= NewTimer(ms, () => { _tuckTimer!.Stop(); TuckNow(); });
        _tuckTimer.Stop();
        _tuckTimer.Interval = TimeSpan.FromMilliseconds(ms);
        _tuckTimer.Start();
    }

    private void CancelTuck() => _tuckTimer?.Stop();

    private void TuckNow()
    {
        if (!_settings.LineMode || _edge is not (Edge.Free or Edge.Top) || _hidden || !IsLoaded || _mode != Mode.Compact || _dragging || _editMode || _pinnedOpen || _menusOpen > 0) return;
        if (CursorNearIsland()) { ScheduleTuck(); return; }   // still under the cursor: look again shortly
        _tucked = true;
        HideIsland(animate: true);
    }

    /// <summary>
    /// The cursor rested on the line (or clicked it): the island grows out of the line, straight to open ("open"), or to
    /// the folded pill that a click opens ("show"). A click on the line always opens it.
    /// </summary>
    private void OpenFromLine(bool click = false)
    {
        _lineHover?.Stop();
        if (!_tucked) return;
        bool open = click || _settings.LineHover != "show";
        ShowIsland();
        if (open) OpenSmart();
        else
        {
            MorphIn(CompactView);
            ScheduleTuck(Math.Max(900, LineLeaveMs + 400));   // the pill goes back into the line once the cursor is away from it
        }
    }

    // the island's shape as it melts into the line (its body can't be thinner than 20 px: it fades out on the way)
    private const double LineShapeW = 110, LineShapeH = 20;

    /// <summary>Tucking away: the island shrinks into the line and fades, in one movement with whatever it was doing.</summary>
    private void TuckMorph(Action finish)
    {
        MorphSprings(grow: false);
        _hShrinking = true;
        _w.Target = LineShapeW;
        _h.Target = LineShapeH;
        _y.Target = -(IslandTopMargin + 6);
        StartRendering();
        Fade(Island, 0, 200, 110, () => { if (_hidden) finish(); });
    }

    /// <summary>Coming out of the line: the shape starts as the line and grows to what the mode needs.</summary>
    private void GrowFromLine()
    {
        _y.Snap(-(IslandTopMargin + 6));
        _y.Target = 0;
        _w.Snap(LineShapeW);
        _h.Snap(LineShapeH);
        _hShrinking = false;
        _sx.Snap(1);
        _sy.Snap(1);
        Island.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        MorphTo(TargetSize(_mode));
    }

    /// <summary>Ctrl+Alt+L: the island always shown, or tucked into the line until the cursor comes.</summary>
    private void ToggleLineMode()
    {
        _settings.LineMode = !_settings.LineMode;
        _settings.Save();
        ApplyLineMode();
        if (LineModeSwitch != null)
        {
            LineModeSwitch.IsChecked = _settings.LineMode;
            LineHoverRow.IsEnabled = LineAfterRow.IsEnabled = _settings.LineMode;
        }
        RefreshLineButton();
        ShowToast("", _settings.LineMode ? L.T("Режим линии включён") : L.T("Остров всегда на виду"), L.T("Ctrl+Alt+L — переключить"));
    }

    private void LineModeButton_Click(object sender, RoutedEventArgs e) => ToggleLineMode();

    /// <summary>The header's line-mode button lights up while line mode is on.</summary>
    private void RefreshLineButton()
    {
        if (_settings.LineMode) LineModeButton.SetResourceReference(ForegroundProperty, "Accent");
        else LineModeButton.SetResourceReference(ForegroundProperty, "Fg");
        LineModeButton.ToolTip = (_settings.LineMode ? L.T("Режим линии включён") : L.T("Остров всегда на виду")) + " · Ctrl+Alt+L";
    }

    /// <summary>Line mode turned on or off in the settings.</summary>
    private void ApplyLineMode()
    {
        RefreshLineButton();
        if (_settings.LineMode)
        {
            if (_mode == Mode.Compact) ScheduleTuck();
        }
        else
        {
            CancelTuck();
            _lineWatch?.Stop();
            if (_tucked) ShowIsland();
        }
    }

    // ---------------------------------------------------------------- folding as soon as the cursor leaves

    /// <summary>
    /// While open in line mode, the island folds as soon as the cursor is away from it (two looks 90 ms apart, so a
    /// cursor flicking across the edge doesn't fold it). <see cref="TryCollapse"/> still keeps it open while typing,
    /// chatting or with a menu open.
    /// </summary>
    private void StartLineWatch()
    {
        if (!_settings.LineMode) return;
        _lineAway = 0;
        _lineWatch ??= NewTimer(90, LineWatchTick);
        if (!_lineWatch.IsEnabled) _lineWatch.Start();
    }

    private void LineWatchTick()
    {
        if (!_settings.LineMode || _hidden || _mode != Mode.Expanded) { _lineWatch!.Stop(); return; }
        if (CursorNearIsland() || _menusOpen > 0) { _lineAway = 0; return; }
        if (++_lineAway < Math.Max(2, LineLeaveMs / 90)) return;   // Settings: how long it stays after the cursor leaves
        _lineAway = 0;
        TryCollapse();
    }

    /// <summary>
    /// The cursor still counts as on the open island. In line mode the gap between a floating island and the top edge
    /// counts too: the cursor comes down from the line through it, and folding there brought the line back under the
    /// cursor, which opened the island again, over and over.
    /// </summary>
    private bool CursorKeepsOpen() => _settings.LineMode ? CursorNearIsland() : CursorOnIsland();

    /// <summary>On the island, or in the gap between it and the top edge of the screen (where the line was).</summary>
    private bool CursorNearIsland()
    {
        if (Island.IsMouseOver) return true;   // also true over the island's own drop-downs
        if (PresentationSource.FromVisual(Island) == null) return false;
        Native.GetCursorPos(out var p);
        var at = Island.PointFromScreen(new Point(p.X, p.Y));
        return at.X >= -6 && at.X < Island.ActualWidth + 6 && at.Y >= -(IslandTopMargin + 12) && at.Y < Island.ActualHeight + 4;
    }

    // ---------------------------------------------------------------- the line

    /// <summary>The handle: a thin line when tucked, the usual small pill after a swipe up.</summary>
    private void ApplyHandleLook()
    {
        bool line = _tucked;
        HandlePill.BeginAnimation(WidthProperty, null);
        HandlePill.BeginAnimation(HeightProperty, null);
        HandlePill.BeginAnimation(OpacityProperty, null);
        Handle.Width = line ? 260 : 150;
        Handle.Height = line ? 7 : 20;
        HandlePill.Width = line ? 110 : 56;
        HandlePill.Height = line ? 4 : 6;
        HandlePill.CornerRadius = new CornerRadius(line ? 2 : 3);
        HandlePill.Margin = new Thickness(0, line ? 1 : 3, 0, 0);
        HandlePill.Opacity = line ? 0.75 : 0.85;
        // messages came while it was tucked away: the line takes the accent colour
        if (line && _unread > 0) HandlePill.SetResourceReference(Border.BackgroundProperty, "AccentBlue");
        else HandlePill.SetResourceReference(Border.BackgroundProperty, "IslandBg");
    }

    private void LineHoverEnter()
    {
        var ease = new SpringEase { DampingRatio = 0.8 };
        HandlePill.BeginAnimation(WidthProperty, new DoubleAnimation(170, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease });
        HandlePill.BeginAnimation(HeightProperty, new DoubleAnimation(5, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease });
        HandlePill.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
        // a short wait: a cursor just passing along the top edge (to a browser tab) doesn't open it
        _lineHover ??= NewTimer(280, () => OpenFromLine());
        _lineHover.Stop();
        _lineHover.Start();
    }

    private void LineHoverLeave()
    {
        _lineHover?.Stop();
        var ease = new SpringEase { DampingRatio = 0.85 };
        HandlePill.BeginAnimation(WidthProperty, new DoubleAnimation(110, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease });
        HandlePill.BeginAnimation(HeightProperty, new DoubleAnimation(4, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease });
        HandlePill.BeginAnimation(OpacityProperty, new DoubleAnimation(0.75, TimeSpan.FromMilliseconds(200)));
    }

    // ---------------------------------------------------------------- settings

    private void LineHover_Checked(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading || LineHoverShow == null) return;
        _settings.LineHover = LineHoverShow.IsChecked == true ? "show" : "open";
        _settings.Save();
    }

    private int NearestNotifyTime() => NearestStep(_settings.NotificationSeconds, [3, 6, 10, 15]);

    private static int NearestStep(int value, int[] steps) => steps.MinBy(v => Math.Abs(v - value));

    private void LineAfter_Checked(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out int secs)) return;
        _settings.LineAfterNotificationSeconds = secs;
        _settings.Save();
    }

    /// <summary>How long the folded island waits before going into the line, by what it just did.</summary>
    private int TuckDelayAfter(Mode old) => old switch
    {
        Mode.Expanded => 40,   // folding from open: straight on into the line
        Mode.Toast => Math.Max(40, Math.Clamp(_settings.LineAfterNotificationSeconds, 0, 60) * 1000),
        _ => 380,
    };

    private void NotifyTime_Checked(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out int secs)) return;
        _settings.NotificationSeconds = secs;
        _settings.Save();
    }
}
