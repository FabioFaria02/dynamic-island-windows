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
    private double? _untuckTop;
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
        if (!_settings.LineMode || _hidden || !IsLoaded || _mode != Mode.Compact || _dragging || _editMode || _pinnedOpen || _menusOpen > 0) return;
        if (CursorOnIsland()) { ScheduleTuck(); return; }   // still under the cursor: look again shortly
        _tucked = true;
        _untuckTop = Top;
        HideIsland(animate: true);
    }

    /// <summary>The cursor rested on the line (or clicked it): bring the island down open.</summary>
    private void OpenFromLine()
    {
        _lineHover?.Stop();
        if (!_tucked) return;
        ShowIsland();
        OpenSmart();
    }

    /// <summary>Line mode turned on or off in the settings.</summary>
    private void ApplyLineMode()
    {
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
        if (++_lineAway < 2) return;
        _lineAway = 0;
        TryCollapse();
    }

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
        _lineHover ??= NewTimer(110, OpenFromLine);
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
}
