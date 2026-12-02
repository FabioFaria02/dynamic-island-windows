using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// Claude Code's progress as a little island beside the main one: a ring of how much of its task list is done, "3/7",
/// and what it is doing now. Finished, it shows a tick for a while and goes.
/// </summary>
public partial class MainWindow
{
    private ClaudePlan.Snapshot? _claudePlanNow;
    private DateTime? _claudeDoneAt;
    private Border? _claudePill;
    private Path? _claudeRing;
    private TextBlock? _claudeCount, _claudeDoing;
    private bool _claudePillShown;
    private string _claudePillKey = "";

    /// <summary>From ShowClaudePlan: the newest plan.</summary>
    private void TrackClaudePlan(ClaudePlan.Snapshot plan)
    {
        _claudePlanNow = plan;
        bool done = plan.Tasks.Count > 0 && plan.Tasks.All(t => t.Status == ClaudePlan.Status.Completed);
        _claudeDoneAt = done ? _claudeDoneAt ?? DateTime.Now : null;
    }

    /// <summary>Every 250 ms (from UpdateLive).</summary>
    private void UpdateClaudePill()
    {
        var plan = _claudePlanNow;
        bool fresh = plan != null && plan.Tasks.Count > 0 && (DateTime.Now - plan.At).TotalMinutes < 30
                     && (_claudeDoneAt == null || (DateTime.Now - _claudeDoneAt.Value).TotalSeconds < 20);
        bool want = _settings.ClaudeProgress && fresh && SideRoom;
        if (want && !_claudePillShown && !(_w.IsSettled && _h.IsSettled)) return;
        if (!want)
        {
            if (_claudePillShown) FadeSide(_claudePill!, false, ref _claudePillShown);
            return;
        }
        EnsureClaudePill();
        int total = plan!.Tasks.Count, done = plan.Tasks.Count(t => t.Status == ClaudePlan.Status.Completed);
        var now = plan.Tasks.FirstOrDefault(t => t.Status == ClaudePlan.Status.InProgress);
        string doing = _claudeDoneAt != null ? L.T("готово") : now == null ? L.T("думает…")
            : Shorten(string.IsNullOrWhiteSpace(now.ActiveForm) ? now.Subject : now.ActiveForm!, 30);
        var key = $"{done}/{total}|{doing}";
        if (key != _claudePillKey)
        {
            _claudePillKey = key;
            _claudeCount!.Text = $"{done}/{total}";
            _claudeDoing!.Text = doing;
            _claudeRing!.Data = done == 0 ? null : RingGeometry(18, 2.4, Math.Max(0.02, (double)done / total));
            _claudePill!.ToolTip = string.Join("\n", plan.Tasks.Select(t => (t.Status switch
            {
                ClaudePlan.Status.Completed => "✓ ",
                ClaudePlan.Status.InProgress => "▸ ",
                _ => "· ",
            }) + t.Subject));
            _claudePill.Tag = null;
        }
        double skip = SideTaken + SideWidth(_busPill, _busPillShown);
        if (!PlaceSide(_claudePill!, skip, _claudePillShown)) { if (_claudePillShown) FadeSide(_claudePill!, false, ref _claudePillShown); return; }
        if (!_claudePillShown) FadeSide(_claudePill!, true, ref _claudePillShown);
    }

    private void EnsureClaudePill()
    {
        if (_claudePill != null) return;
        var orange = (Brush)FindResource("ClaudeOrange");
        var track = new Ellipse { Width = 18, Height = 18, StrokeThickness = 2.4 };
        track.SetResourceReference(Shape.StrokeProperty, "TrackBg");
        _claudeRing = new Path { Stroke = orange, StrokeThickness = 2.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        var ring = new Grid { Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        ring.Children.Add(track);
        ring.Children.Add(_claudeRing);
        _claudeCount = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _claudeCount.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        _claudeDoing = new TextBlock { FontSize = 12, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis };
        _claudeDoing.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(ring); row.Children.Add(_claudeCount); row.Children.Add(_claudeDoing);
        _claudePill = SideShell(row);
        _claudePill.MouseLeftButtonUp += (_, e) => { if (!e.Handled) OpenTab(TabHome); };
    }

    private void ClaudeProgress_Click(object sender, RoutedEventArgs e)
    {
        _settings.ClaudeProgress = ClaudeProgressSwitch.IsChecked == true;
        _settings.Save();
    }

    // ---------------------------------------------------------------- Windows' own volume pop-up

    private int _osdTries;

    /// <summary>Every few seconds: keep Windows' volume pop-up hidden while the setting is on (it is made on the first key).</summary>
    private void KeepWindowsOsd()
    {
        if (!_settings.HideWindowsOsd || !WindowsOsd.Supported) return;
        if (WindowsOsd.Set(true)) _osdTries = 0; else _osdTries++;
    }

    private void HideWindowsOsd_Click(object sender, RoutedEventArgs e)
    {
        _settings.HideWindowsOsd = HideWindowsOsdSwitch.IsChecked == true;
        _settings.Save();
        if (!_settings.HideWindowsOsd) WindowsOsd.Set(false);
        else KeepWindowsOsd();
        RefreshOsdHint();
    }

    private void RefreshOsdHint()
    {
        HideWindowsOsdSwitch.IsChecked = _settings.HideWindowsOsd;
        HideWindowsOsdSwitch.IsEnabled = WindowsOsd.Supported;
        HideWindowsOsdHint.Text = WindowsOsd.Supported
            ? L.T("Индикатор острова остаётся. Caps Lock сама Windows не показывает: если он появляется, это программа производителя ноутбука — его выключают там.")
            : L.T("В Windows 11 системный индикатор громкости нельзя скрыть из другой программы. Caps Lock сама Windows не показывает: если он появляется, это программа производителя ноутбука — его выключают там.");
        ClaudeProgressSwitch.IsChecked = _settings.ClaudeProgress;
    }
}
