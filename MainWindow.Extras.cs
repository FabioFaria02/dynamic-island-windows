using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// Grouped notifications (several messages from one chat on one card, the wheel goes through them), notifications only
/// from chosen apps and quiet hours, STCP buses as a live activity, Bluetooth devices (connected, battery low), and
/// sending dropped files with Blip.
/// </summary>
public partial class MainWindow
{
    private DispatcherTimer? _busTimer, _btTimer;

    /// <summary>Started with the other live activities.</summary>
    private void InitMore()
    {
        if (IsToolRun) return;
        _busTimer = NewTimer(30_000, () => _ = PollBusAsync());
        _busTimer.Start();
        _btTimer = NewTimer(45_000, () => _ = PollBluetoothAsync());
        _btTimer.Start();
        Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(8));
            await PollBusAsync();
            await PollBluetoothAsync();
        });
    }

    // ================================================================ grouped notifications

    private string? _toastGroupKey;
    private string? _toastGroupApp;
    private readonly List<string> _toastGroup = [];
    private int _toastGroupAt;

    /// <summary>
    /// A message from the same chat as the card on screen joins it ("WhatsApp · 3 messages", the newest shown); any other
    /// notice starts a new group.
    /// </summary>
    private void GroupToast(string? app, string title, string text)
    {
        string? key = app == null ? null : app + "\n" + title;
        if (key != null && _mode == Mode.Toast && key == _toastGroupKey) _toastGroup.Add(text);
        else
        {
            _toastGroupKey = key;
            _toastGroupApp = app;
            _toastGroup.Clear();
            _toastGroup.Add(text);
        }
        _toastGroupAt = _toastGroup.Count - 1;
        if (_toastGroup.Count > 1 && app != null) ToastApp.Text = L.F("{0} · сообщений: {1}", app, _toastGroup.Count);
    }

    /// <summary>The wheel over a grouped card: the previous / next message of that chat.</summary>
    private bool WheelToastGroup(MouseWheelEventArgs e)
    {
        if (_mode != Mode.Toast || _toastGroup.Count < 2) return false;
        _toastGroupAt = Math.Clamp(_toastGroupAt + (e.Delta < 0 ? 1 : -1), 0, _toastGroup.Count - 1);
        ToastText.Text = _toastGroup[_toastGroupAt];
        ToastText.Visibility = ToastText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToastApp.Text = $"{_toastGroupApp} · {_toastGroupAt + 1}/{_toastGroup.Count}";
        HoldToastProgress();
        MorphTo(TargetSize(Mode.Toast));
        e.Handled = true;
        return true;
    }

    // ================================================================ which notifications show

    /// <summary>A message that only adds to the unread count: quiet hours, or not one of the chosen apps.</summary>
    private bool Silenced(string app)
    {
        if (TimeWindows.Between(DateTime.Now.TimeOfDay, _settings.QuietFrom, _settings.QuietTo)) return true;
        var only = _settings.NotifyOnlyApps;
        return only.Count > 0 && !only.Any(a => app.Contains(a, StringComparison.OrdinalIgnoreCase));
    }

    private void RefreshMoreSettings()
    {
        NotifyOnlyBox.Text = string.Join(", ", _settings.NotifyOnlyApps);
        QuietFromBox.Text = _settings.QuietFrom;
        QuietToBox.Text = _settings.QuietTo;
        BtBatterySwitch.IsChecked = _settings.BluetoothBattery;
        StcpStopBox.Text = _settings.StcpStop;
        StcpLinesBox.Text = _settings.StcpLines;
        StcpHoursBox.Text = _settings.StcpHours;
        foreach (RadioButton chip in StcpAlertChips.Children)
            chip.IsChecked = (string)chip.Tag == NearestStep(_settings.StcpAlertMinutes, [0, 3, 5, 10]).ToString();
        RefreshBusStatus();
    }

    private void NotifyFilter_LostFocus(object sender, RoutedEventArgs e)
    {
        _settings.NotifyOnlyApps = NotifyOnlyBox.Text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        string Time(TextBox box) => TimeWindows.ParseTime(box.Text) is { } t ? $"{(int)t.TotalHours:00}:{t.Minutes:00}" : "";
        _settings.QuietFrom = Time(QuietFromBox);
        _settings.QuietTo = Time(QuietToBox);
        QuietFromBox.Text = _settings.QuietFrom;
        QuietToBox.Text = _settings.QuietTo;
        QuietHint.Text = _settings.QuietFrom.Length > 0 && _settings.QuietTo.Length > 0
            ? L.F("Тихо с {0} до {1}: сообщения только увеличивают счётчик.", _settings.QuietFrom, _settings.QuietTo)
            : L.T("Например 22:00 и 08:00. Пусто — выключено.");
        _settings.Save();
    }

    private void BtBattery_Click(object sender, RoutedEventArgs e)
    {
        _settings.BluetoothBattery = BtBatterySwitch.IsChecked == true;
        _settings.Save();
        if (_settings.BluetoothBattery) _ = PollBluetoothAsync();
    }

    // ================================================================ STCP buses

    private StcpService.Stop? _bus;
    private DateTime _busAt;
    private bool _busBusy;
    private readonly HashSet<string> _busAlerted = [];

    private bool BusActive => _settings.StcpStop.Length > 0 && TimeWindows.InAny(DateTime.Now.TimeOfDay, _settings.StcpHours);

    private async Task PollBusAsync()
    {
        if (_busBusy) return;
        if (!BusActive) { _bus = null; return; }
        _busBusy = true;
        try
        {
            var stop = await StcpService.FetchAsync(_settings.StcpStop);
            _bus = stop;
            _busAt = DateTime.Now;
            if (stop == null) { RefreshBusStatus(L.F("Остановка {0} не найдена", _settings.StcpStop)); return; }
            AlertBus(stop);
            RefreshBusStatus();
        }
        catch (Exception ex)
        {
            Log.Write("stcp: " + ex.Message);
            RefreshBusStatus(L.T("Нет связи с STCP"));
        }
        finally { _busBusy = false; }
    }

    /// <summary>The arrivals still to come, minutes counted down since they were read.</summary>
    private List<(StcpService.Arrival A, int Min)> BusesNow()
    {
        if (_bus == null || !BusActive) return [];
        double gone = (DateTime.Now - _busAt).TotalMinutes;
        if (gone > 5) return [];   // nothing fresh for a while: don't show old times
        return StcpService.OnLines(_bus.Arrivals, _settings.StcpLines)
            .Select(a => (a, Min: (int)Math.Round(a.Minutes - gone)))
            .Where(x => x.Min >= 0)
            .ToList();
    }

    /// <summary>The pill's live activity: the next bus, once it is close enough.</summary>
    private (string Id, string? Icon, string? Text, double Ring, Brush Brush)? BusLive()
    {
        var next = BusesNow().FirstOrDefault();
        if (next.A == null || next.Min > Math.Max(1, _settings.StcpShowMinutes)) return null;
        string when = next.Min <= 0 ? L.T("сейчас") : L.F("{0} мин", next.Min);
        return ("bus", "", $"{next.A.Line} {Shorten(next.A.Headsign, 18)} · {when}", -1, RouteBrush(next.A));
    }

    private static Brush RouteBrush(StcpService.Arrival a)
    {
        try { if (a.Color != null && ColorConverter.ConvertFromString(a.Color) is Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; } }
        catch { /* a colour we can't read */ }
        return new SolidColorBrush(Color.FromRgb(0xE7, 0x33, 0x24));   // STCP red
    }

    private void AlertBus(StcpService.Stop stop)
    {
        int at = _settings.StcpAlertMinutes;
        if (at <= 0) return;
        foreach (var (a, min) in BusesNow())
        {
            if (min > at || !_busAlerted.Add(a.TripId)) continue;
            ShowToast("", $"{a.Line} → {a.Headsign}",
                (min <= 0 ? L.T("Подъезжает") : L.F("Через {0} мин", min)) + (a.Delayed ? " · " + L.T("опаздывает") : ""),
                () => SafeShell.OpenUrl("https://horariostcp.pt"), RouteBrush(a), keep: true, app: "STCP · " + stop.Name);
            break;   // one at a time: the next one gets its turn on the next reading
        }
        if (_busAlerted.Count > 200) _busAlerted.Clear();
    }

    private void RefreshBusStatus(string? problem = null)
    {
        if (StcpStatus == null) return;
        if (_settings.StcpStop.Length == 0)
        {
            StcpStatus.Text = L.T("Код остановки как на horariostcp.pt (например CF2). Линии и часы — по желанию: «702, 701», «07:30-09:30, 17:00-19:00». Ближайший автобус появляется на острове за 20 минут.");
            return;
        }
        if (problem != null) { StcpStatus.Text = problem; return; }
        if (_bus == null) { StcpStatus.Text = BusActive ? L.T("Загружаю…") : L.T("Сейчас вне выбранных часов."); return; }
        var next = BusesNow().Take(3).Select(x => $"{x.A.Line} · {(x.Min <= 0 ? L.T("сейчас") : L.F("{0} мин", x.Min))}");
        var list = string.Join(", ", next);
        StcpStatus.Text = _bus.Name + (list.Length > 0 ? " — " + list : " — " + L.T("автобусов пока нет"));
    }

    private void Stcp_LostFocus(object sender, RoutedEventArgs e)
    {
        var stop = StcpStopBox.Text.Trim().ToUpperInvariant();
        bool changed = stop != _settings.StcpStop;
        _settings.StcpStop = stop;
        _settings.StcpLines = StcpLinesBox.Text.Trim();
        _settings.StcpHours = StcpHoursBox.Text.Trim();
        StcpStopBox.Text = stop;
        _settings.Save();
        if (changed) { _bus = null; _busAlerted.Clear(); }
        RefreshBusStatus();
        _ = PollBusAsync();
    }

    private void StcpAlert_Checked(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out int min)) return;
        _settings.StcpAlertMinutes = min;
        _settings.Save();
    }

    // ================================================================ Bluetooth devices

    private readonly Dictionary<string, (bool Connected, int? Battery, bool LowWarned)> _bt = new(StringComparer.OrdinalIgnoreCase);
    private bool _btPrimed, _btBusy;

    private async Task PollBluetoothAsync()
    {
        if (!_settings.BluetoothBattery || _btBusy) return;
        _btBusy = true;
        try
        {
            var devices = await Task.Run(BluetoothBattery.ReadAsync);
            foreach (var d in devices)
            {
                _bt.TryGetValue(d.Name, out var was);
                bool low = d.Battery is { } b && b <= 20;
                bool lowWarned = was.LowWarned && !(d.Battery is > 30);
                if (_btPrimed && d.Connected && !was.Connected)
                    ShowToast("", d.Name, d.Battery is { } lvl ? L.F("Подключено · заряд {0}%", lvl) : L.T("Подключено"),
                        badge: (Brush)FindResource("AccentBlue"), keep: true, app: "Bluetooth");
                else if (d.Connected && low && !lowWarned)
                {
                    ShowToast("", L.F("Низкий заряд · {0}", d.Name), L.F("Осталось {0}%", d.Battery!.Value),
                        badge: (Brush)FindResource("Warm"), keep: true, app: "Bluetooth");
                    lowWarned = true;
                }
                _bt[d.Name] = (d.Connected, d.Battery ?? was.Battery, lowWarned);
            }
            foreach (var name in _bt.Keys.ToList())
                if (devices.All(d => !d.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || !d.Connected))
                    _bt[name] = _bt[name] with { Connected = false };
            _btPrimed = true;
        }
        catch (Exception ex) { Log.Write("bluetooth: " + ex.Message); }
        finally { _btBusy = false; }
    }

    // ================================================================ Blip

    /// <summary>
    /// Sends dropped files with Blip: the files go on the clipboard and Blip opens (with them, when it takes files on its
    /// command line) — paste them into Blip with Ctrl+V, or pick the phone there.
    /// </summary>
    private async Task SendWithBlip(string[] files)
    {
        await _apps.EnsureLoadedAsync();
        var blip = _apps.Search("Blip", 5).FirstOrDefault(a => a.Name.Equals("Blip", StringComparison.OrdinalIgnoreCase) || a.Name.StartsWith("Blip ", StringComparison.OrdinalIgnoreCase));
        if (blip == null)
        {
            ShowToast("", L.T("Blip не найден"), L.T("Установите Blip с blip.net"), () => SafeShell.OpenUrl("https://blip.net"));
            return;
        }
        FileDropActions.CopyFiles(files);
        try
        {
            if (Path.GetExtension(blip.Path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                var psi = new System.Diagnostics.ProcessStartInfo(blip.Path) { UseShellExecute = false };
                foreach (var f in files) psi.ArgumentList.Add(f);
                using var _ = System.Diagnostics.Process.Start(psi);
            }
            else AppIndex.Launch(blip.Path);
        }
        catch (Exception ex) { Log.Write("blip: " + ex.Message); AppIndex.Launch(blip.Path); }
        _dropped = [];
        SetMode(Mode.Compact);
        ShowToast("", L.T("Blip открыт"), L.T("Файлы в буфере: вставьте в Blip (Ctrl+V) или выберите телефон"));
    }
}
