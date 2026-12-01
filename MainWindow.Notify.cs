using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// The notification card (HyperIsland-like): the app's icon, "App · now", title and two lines of text, buttons
/// (open, copy the code from a one-time-code message…), a close cross, and a thin line running down its time.
/// </summary>
public partial class MainWindow
{
    /// <summary>The notice shown is a notification card, not a short answer pill.</summary>
    private bool _toastRich;

    private void FillToastCard(string? app, bool appIcon, IReadOnlyList<(string Label, Action Run)>? actions)
    {
        bool rich = _toastRich;
        ToastApp.Text = app == null ? "" : app + " · " + L.T("сейчас");
        ToastApp.Visibility = app == null ? Visibility.Collapsed : Visibility.Visible;

        // a program's icon sits in a rounded square, like on a phone; a glyph stays in its circle
        ToastBadge.Width = ToastBadge.Height = rich ? 40 : 36;
        ToastBadge.CornerRadius = new CornerRadius(appIcon ? 11 : rich ? 20 : 18);
        ToastTitle.FontSize = rich ? 13.5 : 13;

        // a message's text: up to two lines on the card
        ToastText.TextWrapping = rich ? TextWrapping.Wrap : TextWrapping.NoWrap;
        ToastText.MaxHeight = rich ? 34 : double.PositiveInfinity;
        ToastText.FontSize = rich ? 12 : 11.5;

        ToastClose.Visibility = rich ? Visibility.Visible : Visibility.Collapsed;
        ToastTrack.Visibility = rich && !Services.Motion.Reduced ? Visibility.Visible : Visibility.Collapsed;

        ToastActions.Children.Clear();
        if (actions is { Count: > 0 })
        {
            bool first = true;
            foreach (var (label, run) in actions)
            {
                var b = new Button
                {
                    Content = label,
                    Style = (Style)FindResource(first ? "AccentPill" : "Pill"),
                    Padding = new Thickness(13, 5, 13, 5),
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 6, 0),
                };
                var act = run;
                b.Click += (_, e) =>
                {
                    e.Handled = true;
                    DismissToast();
                    act();
                };
                ToastActions.Children.Add(b);
                first = false;
            }
            ToastActions.Visibility = Visibility.Visible;
        }
        else ToastActions.Visibility = Visibility.Collapsed;
    }

    /// <summary>The line under the card runs down the time the notice stays.</summary>
    private void RunToastProgress()
    {
        if (ToastTrack.Visibility != Visibility.Visible) return;
        ToastProgress.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1, 0, _toastTimer.Interval) { FillBehavior = FillBehavior.HoldEnd });
    }

    /// <summary>The cursor is on the notice: it waits, full, until the cursor leaves.</summary>
    private void HoldToastProgress()
    {
        _toastTimer.Stop();
        if (ToastTrack.Visibility != Visibility.Visible) return;
        ToastProgress.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>Closed by hand (the cross or a button): seen, so not kept among the missed ones.</summary>
    private void DismissToast()
    {
        _toastTimer.Stop();
        _toastAction = null;
        if (_toastKept != null) HomeMissed.Forget(_toastKept);
        _toastKept = null;
        if (_mode == Mode.Toast) SetMode(Mode.Compact);
    }

    private void ToastClose_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        DismissToast();
    }

    /// <summary>The buttons a mirrored message gets: open the app, and copy the code when there is one.</summary>
    private List<(string Label, Action Run)> MessageActions(NotificationMirror.Message msg)
    {
        var list = new List<(string, Action)> { (L.T("Открыть"), () => FocusApp(msg.App)) };
        if (OneTimeCode.Find(msg.Title + " " + msg.Body) is { } code)
            list.Insert(0, (L.F("Копировать код {0}", code), () =>
            {
                try { Clipboard.SetText(code); } catch (Exception ex) { Log.Write("copy code: " + ex.Message); return; }
                Dispatcher.InvokeAsync(() => ShowToast("", L.T("Код скопирован"), code, ms: 1600));
            }));
        return list;
    }
}
