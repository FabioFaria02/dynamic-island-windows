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

    private void FillToastCard(string? app, Brush? badge, IReadOnlyList<(string Label, Action Run)>? actions)
    {
        bool rich = _toastRich;
        // a program's icon: drawn on a soft tile (many app icons are a white shape on nothing)
        bool appIcon = badge is ImageBrush;
        ToastBuddy.Visibility = Visibility.Collapsed;   // only Claude Code's "finished" shows it (ShowClaudeDone)
        if (badge is ImageBrush ib)
        {
            ToastLogo.Source = ib.ImageSource;
            ToastLogo.Visibility = Visibility.Visible;
            ToastIcon.Visibility = Visibility.Collapsed;
            ToastBadge.SetResourceReference(Border.BackgroundProperty, "ChipBg");
        }
        else
        {
            ToastLogo.Source = null;
            ToastLogo.Visibility = Visibility.Collapsed;
            ToastIcon.Visibility = Visibility.Visible;
        }
        ToastApp.Text = app == null ? "" : app + " · " + L.T("сейчас");
        ToastApp.Visibility = app == null ? Visibility.Collapsed : Visibility.Visible;

        // a program's icon sits in a rounded square, like on a phone; a glyph stays in its circle
        ToastBadge.Width = ToastBadge.Height = rich ? 44 : 36;
        ToastBadge.CornerRadius = new CornerRadius(appIcon ? 12 : rich ? 22 : 18);
        ToastTitle.FontSize = rich ? 14 : 13;
        ToastBody.Margin = new Thickness(rich ? 4 : 0, rich ? 13 : 9, rich ? 2 : 0, rich ? 13 : 9);

        // a message's text: up to three lines on the card
        ToastText.TextWrapping = rich ? TextWrapping.Wrap : TextWrapping.NoWrap;
        ToastText.MaxHeight = rich ? 50 : double.PositiveInfinity;
        ToastText.FontSize = rich ? 12 : 11.5;

        ToastClose.Visibility = rich ? Visibility.Visible : Visibility.Collapsed;
        ToastTrack.Visibility = Visibility.Collapsed;   // no countdown line: the notice just goes when its time is up

        // actions with an icon of their own sit beside the cross as small round buttons (the card stays one row high);
        // any other one gets a pill under the text
        ToastActions.Children.Clear();
        ToastIconActions.Children.Clear();
        if (actions is { Count: > 0 })
        {
            foreach (var (label, run) in actions)
            {
                var act = run;
                void Go(RoutedEventArgs e) { e.Handled = true; DismissToast(); act(); }
                if (ActionIcon(label) is { } glyph)
                {
                    var iconBtn = new Button { Style = (Style)FindResource("IconButton"), Width = 30, Height = 30, FontSize = 12, Content = glyph, ToolTip = label, Margin = new Thickness(2, 0, 2, 0) };
                    iconBtn.SetResourceReference(BackgroundProperty, "ChipBg");
                    iconBtn.Click += (_, e) => Go(e);
                    ToastIconActions.Children.Add(iconBtn);
                    continue;
                }
                var b = new Button
                {
                    Content = label,
                    Style = (Style)FindResource(ToastActions.Children.Count == 0 ? "AccentPill" : "Pill"),
                    Padding = new Thickness(13, 5, 13, 5),
                    FontSize = 11.5,
                    Margin = new Thickness(3, 0, 3, 0),
                };
                b.Click += (_, e) => Go(e);
                ToastActions.Children.Add(b);
            }
        }
        // a program's message: a bell to silence that program for a while
        if (app != null && app is not ("Claude Code" or "Codex" or "STCP" or "Bluetooth") && !app.StartsWith("STCP"))
        {
            var bell = new Button { Style = (Style)FindResource("IconButton"), Width = 30, Height = 30, FontSize = 12, Content = "\uE7ED",
                                    ToolTip = L.F("Без звука: {0}", app), Margin = new Thickness(2, 0, 2, 0) };
            bell.SetResourceReference(BackgroundProperty, "ChipBg");
            var name = app;
            bell.Click += (_, e) => { e.Handled = true; OpenMuteAppMenu(bell, name); };
            ToastIconActions.Children.Add(bell);
        }
        ToastActions.Visibility = ToastActions.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToastIconActions.Margin = new Thickness(4, 0, rich ? 30 : 0, 0);
    }

    /// <summary>
    /// Text as messengers send it, made fit to show: WhatsApp and others wrap names and messages in invisible direction
    /// marks and zero-width characters (they showed as gaps or boxes), and line breaks become spaces.
    /// </summary>
    internal static string CleanNotificationText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is '\u200B' or '\u200C' or '\u200E' or '\u200F' or '\uFEFF' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')) continue;
            sb.Append(c is '\r' or '\n' or '\t' ? ' ' : c);
        }
        return System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @" {2,}", " ").Trim();
    }

    /// <summary>The icon for an action that has one (open, copy, show, update), else null (it stays a pill).</summary>
    private static string? ActionIcon(string label) =>
        label == L.T("Открыть") ? "\uE8A7"
        : label.StartsWith(L.T("Копировать код {0}").Split('{')[0].Trim(), StringComparison.Ordinal) ? "\uE8C8"
        : label == L.T("Показать ответ") ? "\uE8BD"
        : label == L.T("Обновить") || label == L.T("Скачать") ? "\uE896"
        : null;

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
        ScheduleTuck(40);   // closed by hand: line mode goes straight back into the line
    }

    private void ToastClose_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        DismissToast();
    }

    /// <summary>The buttons a mirrored message gets: open the app, and copy the code when there is one.</summary>
    private List<(string Label, Action Run)> MessageActions(NotificationMirror.Message msg)
    {
        var list = new List<(string, Action)> { (L.T("Открыть"), () => FocusApp(msg.App, msg.AppId)) };
        if (OneTimeCode.Find(msg.Title + " " + msg.Body) is { } code)
            list.Insert(0, (L.F("Копировать код {0}", code), () =>
            {
                try { Clipboard.SetText(code); } catch (Exception ex) { Log.Write("copy code: " + ex.Message); return; }
                Dispatcher.InvokeAsync(() => ShowToast("", L.T("Код скопирован"), code, ms: 1600));
            }));
        return list;
    }
}
