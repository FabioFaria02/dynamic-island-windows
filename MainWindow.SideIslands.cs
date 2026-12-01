using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// The little islands beside the main one (the next bus, Claude Code's progress): placed where the main island will
/// rest — not where its opening, folding or drop-in animation has it this frame — level with the folded pill, the same
/// height and roundness, and gliding when that place changes. They show only beside the folded pill: an open island or a
/// notification has the room to itself.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<FrameworkElement, Point> _sideAt = [];

    /// <summary>Is there a place for the side islands right now (and the main island settled enough to stand beside).</summary>
    private bool SideRoom => _mode == Mode.Compact && _edge is Edge.Free or Edge.Top && !_hidden && !_fullscreenHidden
                             && !_recording.IsRecording && !_dragging && IsLoaded;

    /// <summary>
    /// Puts a side island at <paramref name="skip"/> past the main pill's right edge. False when there is no room.
    /// Its first place is set at once; later changes glide there.
    /// </summary>
    private bool PlaceSide(FrameworkElement e, double skip, bool shown)
    {
        e.LayoutTransform = Island.LayoutTransform;
        e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = e.DesiredSize;
        if (size.Width < 1 && e.Tag is Size known) size = known; else if (size.Width >= 1) e.Tag = size;

        // the folded pill's final width and its resting top (its drop-in / grow-from-the-line shift taken out)
        double final = Math.Max(_w.Target, 1) * UiScale;
        double x = Math.Round(Root.ActualWidth / 2 + final / 2) + 8 + skip;
        if (x + size.Width > Root.ActualWidth - 4) return false;
        double top = Island.TranslatePoint(new Point(0, 0), Root).Y - IslandShift.Y * UiScale;
        double y = Math.Round(top + Math.Max(0, (CompactHeight * UiScale - size.Height) / 2));

        var to = new Point(x, y);
        bool first = !shown || !_sideAt.ContainsKey(e);
        if (_sideAt.TryGetValue(e, out var was) && Math.Abs(was.X - to.X) < 0.5 && Math.Abs(was.Y - to.Y) < 0.5) return true;
        _sideAt[e] = to;
        if (first || Services.Motion.Reduced)
        {
            e.BeginAnimation(Canvas.LeftProperty, null);
            e.BeginAnimation(Canvas.TopProperty, null);
            Canvas.SetLeft(e, x);
            Canvas.SetTop(e, y);
        }
        else
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            e.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(x, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
            e.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(y, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
        }
        return true;
    }

    /// <summary>A side island's shell: the island's own colour and rim, as tall and as round as the folded pill.</summary>
    private Border SideShell(UIElement content)
    {
        if (_sideLayer == null) { _sideLayer = new Canvas(); Root.Children.Add(_sideLayer); }
        var shell = new Border
        {
            Height = CompactHeight, CornerRadius = new CornerRadius(CompactHeight / 2), Padding = new Thickness(10, 0, 13, 0),
            Child = content, Opacity = 0, BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Point(0, 0.5), RenderTransform = new ScaleTransform(0.6, 0.6),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        shell.SetResourceReference(Border.BackgroundProperty, "IslandBg");
        shell.SetResourceReference(Border.BorderBrushProperty, "GlassRim");
        _sideLayer.Children.Add(shell);
        return shell;
    }

    /// <summary>
    /// Appears out of the main pill's edge (from a little to the left, small, see-through) and settles; leaves the
    /// same way back. A short wait first, so it comes once the main island has landed.
    /// </summary>
    private static void FadeSide(Border pill, bool show, ref bool shownFlag)
    {
        shownFlag = show;
        if (show) pill.Visibility = Visibility.Visible;
        var reduced = Services.Motion.Reduced;
        var begin = TimeSpan.FromMilliseconds(show && !reduced ? 140 : 0);
        var fade = new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(reduced ? 0 : show ? 240 : 150)) { BeginTime = begin };
        var p = pill;
        if (!show) fade.Completed += (_, _) => { if (p.Opacity < 0.05) p.Visibility = Visibility.Collapsed; };
        pill.BeginAnimation(OpacityProperty, fade);
        var st = (ScaleTransform)pill.RenderTransform;
        var ease = show ? (IEasingFunction)new SpringEase { DampingRatio = 0.82 } : new CubicEase { EasingMode = EasingMode.EaseIn };
        var pop = new DoubleAnimation(show ? 1 : 0.7, TimeSpan.FromMilliseconds(reduced ? 0 : show ? 460 : 150)) { BeginTime = begin, EasingFunction = ease };
        st.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        st.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    /// <summary>How much room the side islands before this one take (Discord, then the bus, then Claude Code).</summary>
    private double SideWidth(Border? pill, bool shown) => shown && pill != null && pill.Tag is Size s ? s.Width + 8 : 0;
}
