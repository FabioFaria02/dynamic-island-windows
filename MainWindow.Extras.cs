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
    private readonly List<(string Title, string Text)> _toastGroup = [];
    private int _toastGroupAt;

    /// <summary>
    /// A message from the same chat as the card on screen joins it ("WhatsApp · 3 messages", the newest shown); any other
    /// notice starts a new group.
    /// </summary>
    private void GroupToast(string? app, string title, string text)
    {
        // one card per program while it is on screen: every chat of that app joins it
        string? key = app;
        if (key != null && _mode == Mode.Toast && key == _toastGroupKey) _toastGroup.Add((title, text));
        else
        {
            _toastGroupKey = key;
            _toastGroupApp = app;
            _toastGroup.Clear();
            _toastGroup.Add((title, text));
        }
        _toastGroupAt = _toastGroup.Count - 1;
        if (_toastGroup.Count > 1 && app != null) ToastApp.Text = L.F("{0} · сообщений: {1}", app, _toastGroup.Count) + "  ·  " + L.T("колесо — листать");
    }

    /// <summary>The wheel over a grouped card: the previous / next message of that chat.</summary>
    private bool WheelToastGroup(MouseWheelEventArgs e)
    {
        if (_mode != Mode.Toast || _toastGroup.Count < 2) return false;
        _toastGroupAt = Math.Clamp(_toastGroupAt + (e.Delta < 0 ? 1 : -1), 0, _toastGroup.Count - 1);
        ToastTitle.Text = _toastGroup[_toastGroupAt].Title;
        ToastText.Text = _toastGroup[_toastGroupAt].Text;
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
        if (NotificationsPaused || AppMuted(app)) return true;
        var only = _settings.NotifyOnlyApps;
        return only.Count > 0 && !only.Any(a => app.Contains(a, StringComparison.OrdinalIgnoreCase));
    }

    private void RefreshMoreSettings()
    {
        NotifyOnlyBox.Text = string.Join(", ", _settings.NotifyOnlyApps);
        QuietFromBox.Text = _settings.QuietFrom;
        QuietToBox.Text = _settings.QuietTo;
        BtBatterySwitch.IsChecked = _settings.BluetoothBattery;
        RefreshBusSettings();
        RefreshOsdHint();
        BuildSideItemsUi();
        foreach (RadioButton chip in LineLeaveChips.Children)
            chip.IsChecked = (string)chip.Tag == NearestStep(_settings.LineLeaveSeconds, [0, 1, 2, 3]).ToString();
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

    // ================================================================ Bluetooth devices

    private readonly Dictionary<string, (bool Connected, int? Battery, bool LowWarned)> _bt = new(StringComparer.OrdinalIgnoreCase);
    private bool _btPrimed, _btBusy;

    private async Task PollBluetoothAsync()
    {
        // read for the System tab too; the notices only when they are switched on
        bool notify = _settings.BluetoothBattery;
        if (_btBusy || !notify && !(TabSystem.IsChecked == true && _mode == Mode.Expanded)) return;
        _btBusy = true;
        try
        {
            var devices = await Task.Run(BluetoothBattery.ReadAsync);
            foreach (var d in devices)
            {
                _bt.TryGetValue(d.Name, out var was);
                bool low = d.Battery is { } b && b <= 20;
                bool lowWarned = was.LowWarned && !(d.Battery is > 30);
                if (notify && _btPrimed && d.Connected && !was.Connected)
                    ShowToast("", d.Name, d.Battery is { } lvl ? L.F("Подключено · заряд {0}%", lvl) : L.T("Подключено"),
                        badge: (Brush)FindResource("AccentBlue"), keep: true, app: "Bluetooth");
                else if (notify && d.Connected && low && !lowWarned)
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
            RenderBluetoothTile();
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

    // ================================================================ searching the settings

    /// <summary>
    /// Typing in the box above the sidebar: only the sections with that word stay in the sidebar, the first one opens,
    /// and the first setting with it scrolls into view and lights up for a moment.
    /// </summary>
    private void SettingsSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = SettingsSearchBox.Text.Trim();
        SettingsSearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var navs = SettingsNav.Children.OfType<RadioButton>().ToList();
        if (q.Length == 0)
        {
            foreach (var n in navs) n.Visibility = Visibility.Visible;
            return;
        }
        FrameworkElement? firstHit = null;
        RadioButton? firstNav = null;
        for (int i = 0; i < navs.Count && i < SettingsSections.Children.Count; i++)
        {
            var hit = FindSetting(SettingsSections.Children[i], q);
            bool title = navs[i].Content is string name && name.Contains(q, StringComparison.CurrentCultureIgnoreCase);
            navs[i].Visibility = hit != null || title ? Visibility.Visible : Visibility.Collapsed;
            if ((hit != null || title) && firstNav == null) { firstNav = navs[i]; firstHit = hit; }
        }
        if (firstNav == null) return;
        if (firstNav.IsChecked != true) firstNav.IsChecked = true;
        if (firstHit != null)
            Dispatcher.InvokeAsync(() =>
            {
                firstHit.BringIntoView();
                firstHit.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(700)));
            }, DispatcherPriority.Loaded);
    }

    /// <summary>The first text, switch or button under <paramref name="root"/> that says <paramref name="q"/>.</summary>
    private static FrameworkElement? FindSetting(object root, string q)
    {
        switch (root)
        {
            case TextBlock { Text: { } t } tb when t.Contains(q, StringComparison.CurrentCultureIgnoreCase):
                return tb;
            case ContentControl { Content: string c } cc when c.Contains(q, StringComparison.CurrentCultureIgnoreCase):
                return cc;
        }
        if (root is not DependencyObject d) return null;
        foreach (var child in LogicalTreeHelper.GetChildren(d))
            if (FindSetting(child, q) is { } hit) return hit;
        return null;
    }

    // ================================================================ line mode: how long it stays

    private int LineLeaveMs => Math.Clamp(_settings.LineLeaveSeconds, 0, 10) * 1000;

    private void LineLeave_Checked(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out int secs)) return;
        _settings.LineLeaveSeconds = secs;
        _settings.Save();
    }

    // ================================================================ Bluetooth on the System tab

    /// <summary>Every device Windows knows a battery for (connected first), with a level bar; earbuds that Windows
    /// lists separately (left / right) show as two rows.</summary>
    private void RenderBluetoothTile()
    {
        var devices = _bt.Where(kv => kv.Value.Battery != null || kv.Value.Connected)
            .OrderByDescending(kv => kv.Value.Connected).ThenBy(kv => kv.Key).ToList();
        BtTile.Visibility = devices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtRows.Children.Clear();
        foreach (var (name, (connected, battery, _)) in devices)
        {
            var lower = name.ToLowerInvariant();
            string glyph = lower.Contains("bud") || lower.Contains("pod") || lower.Contains("head") || lower.Contains("fone") || lower.Contains("ear") || lower.Contains("wh-") || lower.Contains("wf-")
                ? "\uE7F6" : lower.Contains("mouse") || lower.Contains("rato") || lower.Contains("mx ") ? "\uE962"
                : lower.Contains("keyboard") || lower.Contains("teclado") ? "\uE765" : lower.Contains("controller") || lower.Contains("xbox") || lower.Contains("dualsense") ? "\uE7FC" : "\uE702";
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Opacity = connected ? 1 : 0.55 };
            var icon = new TextBlock { Text = glyph, FontSize = 15, Width = 26, VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            icon.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
            var pct = new TextBlock { Text = battery is { } b ? $"{b}%" : connected ? L.T("Подключено") : "—", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, MinWidth = 40, TextAlignment = TextAlignment.Right };
            if (battery is <= 20) pct.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)); else pct.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            DockPanel.SetDock(icon, Dock.Left); DockPanel.SetDock(pct, Dock.Right);
            row.Children.Add(icon); row.Children.Add(pct);
            var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { Text = name + (connected ? "" : " · " + L.T("не подключено")), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            middle.Children.Add(title);
            if (battery is { } level)
            {
                var track = new Grid { Height = 4, Margin = new Thickness(0, 4, 0, 0) };
                var bg = new Border { CornerRadius = new CornerRadius(2) };
                bg.SetResourceReference(Border.BackgroundProperty, "TrackBg");
                var fill = new Border { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, RenderTransformOrigin = new Point(0, 0.5),
                    Background = level <= 20 ? new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)) : (Brush)FindResource("Accent"),
                    RenderTransform = new ScaleTransform(Math.Clamp(level / 100.0, 0.02, 1), 1) };
                fill.SetBinding(WidthProperty, new System.Windows.Data.Binding(nameof(ActualWidth)) { Source = track });
                track.Children.Add(bg); track.Children.Add(fill);
                middle.Children.Add(track);
            }
            row.Children.Add(middle);
            BtRows.Children.Add(row);
        }
        if (TabSystem.IsChecked == true && _mode == Mode.Expanded) Remeasure();
    }
}
