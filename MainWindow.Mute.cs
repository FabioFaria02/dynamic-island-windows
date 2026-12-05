using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// Notifications off for a while (or until switched on again) from the bell in the open island's header, and one
/// program silenced for 10 minutes to 3 hours from its own notification. Silenced messages still count as unread.
/// </summary>
public partial class MainWindow
{
    private static readonly int[] MuteMinutes = [10, 20, 60, 120, 180];

    private bool NotificationsPaused
    {
        get
        {
            if (_settings.NotificationsPausedUntil is not { } until) return false;
            if (until > DateTime.Now) return true;
            _settings.NotificationsPausedUntil = null;   // the time is up: back on
            _settings.SaveSoon();
            RefreshMuteButton();
            return false;
        }
    }

    private bool AppMuted(string app)
    {
        var key = _settings.AppMutedUntil.Keys.FirstOrDefault(k => app.Contains(k, StringComparison.OrdinalIgnoreCase) || k.Contains(app, StringComparison.OrdinalIgnoreCase));
        if (key == null) return false;
        if (_settings.AppMutedUntil[key] > DateTime.Now) return true;
        _settings.AppMutedUntil.Remove(key);
        _settings.SaveSoon();
        return false;
    }

    private static string Minutes(int m) => m < 60 ? L.F("{0} мин", m) : L.F("{0} ч", m / 60);

    /// <summary>The bell: off for a while / until switched on, or back on; and the silenced programs, each to un-silence.</summary>
    private void NotifyMuteButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = NotifyMuteButton, Placement = PlacementMode.Bottom };
        if (NotificationsPaused)
        {
            var until = _settings.NotificationsPausedUntil!.Value;
            menu.Items.Add(new MenuItem { Header = until == DateTime.MaxValue ? L.T("Уведомления выключены") : L.F("Уведомления выключены до {0:HH:mm}", until), IsEnabled = false });
            var on = new MenuItem { Header = L.T("Включить уведомления") };
            on.Click += (_, _) => PauseNotifications(null);
            menu.Items.Add(on);
        }
        else
        {
            menu.Items.Add(new MenuItem { Header = L.T("Выключить уведомления"), IsEnabled = false });
            foreach (int m in MuteMinutes)
            {
                var item = new MenuItem { Header = L.F("на {0}", Minutes(m)) };
                item.Click += (_, _) => PauseNotifications(DateTime.Now.AddMinutes(m));
                menu.Items.Add(item);
            }
            var forever = new MenuItem { Header = L.T("пока не включу") };
            forever.Click += (_, _) => PauseNotifications(DateTime.MaxValue);
            menu.Items.Add(forever);
        }
        var muted = _settings.AppMutedUntil.Where(kv => kv.Value > DateTime.Now).ToList();
        if (muted.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var (app, until) in muted)
            {
                var item = new MenuItem { Header = L.F("{0}: без звука до {1:HH:mm} — включить", app, until) };
                var name = app;
                item.Click += (_, _) => { _settings.AppMutedUntil.Remove(name); _settings.Save(); RefreshMuteButton(); };
                menu.Items.Add(item);
            }
        }
        menu.IsOpen = true;
    }

    private void PauseNotifications(DateTime? until)
    {
        _settings.NotificationsPausedUntil = until;
        _settings.Save();
        RefreshMuteButton();
        ShowToast(until == null ? "" : "",
            until == null ? L.T("Уведомления включены") : until == DateTime.MaxValue ? L.T("Уведомления выключены") : L.F("Уведомления выключены до {0:HH:mm}", until.Value),
            until == null ? null : L.T("Сообщения только увеличивают счётчик"), ms: 2200);
    }

    /// <summary>Silences one program (from its notification) for a while.</summary>
    private void MuteApp(string app, int minutes)
    {
        _settings.AppMutedUntil[app] = DateTime.Now.AddMinutes(minutes);
        _settings.Save();
        RefreshMuteButton();
        ShowToast("", L.F("{0} без звука", app), L.F("на {0} · до {1:HH:mm}", Minutes(minutes), DateTime.Now.AddMinutes(minutes)), ms: 2200);
    }

    /// <summary>The menu of times for silencing <paramref name="app"/>, opened from the bell on its notification.</summary>
    private void OpenMuteAppMenu(FrameworkElement from, string app)
    {
        var menu = new ContextMenu { PlacementTarget = from, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = L.F("Без звука: {0}", app), IsEnabled = false });
        foreach (int m in MuteMinutes)
        {
            var item = new MenuItem { Header = L.F("на {0}", Minutes(m)) };
            int mins = m;
            item.Click += (_, _) => { DismissToast(); MuteApp(app, mins); };
            menu.Items.Add(item);
        }
        _toastTimer.Stop();   // it waits while the menu is open
        menu.Closed += (_, _) => { if (_mode == Mode.Toast && !Island.IsMouseOver) _toastTimer.Start(); };
        menu.IsOpen = true;
    }

    /// <summary>The bell in the header: crossed out (and lit) while notifications are off or a program is silenced.</summary>
    private void RefreshMuteButton()
    {
        if (NotifyMuteButton == null) return;
        bool off = _settings.NotificationsPausedUntil is { } u && u > DateTime.Now;
        bool some = _settings.AppMutedUntil.Values.Any(v => v > DateTime.Now);
        NotifyMuteButton.Content = off ? "" : "";
        if (off || some) NotifyMuteButton.SetResourceReference(ForegroundProperty, "Warm");
        else NotifyMuteButton.SetResourceReference(ForegroundProperty, "Fg");
        NotifyMuteButton.ToolTip = off ? L.T("Уведомления выключены") : some ? L.T("Некоторые приложения без звука") : L.T("Уведомления");
    }
}
