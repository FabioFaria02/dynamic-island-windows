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
    // what Claude Code is doing without a task list: since when it works, its last tool, when it was last heard of
    private DateTime? _claudeSince;
    private DateTime _claudeHeard;
    private string? _claudeTool, _claudeProject;
    private double? _claudeContext;
    private DateTime? _claudePlanSince;

    /// <summary>" · 45% ctx" when the context is known.</summary>
    private string ContextText => _claudeContext is { } c ? " · " + L.F("контекст {0:0}%", c * 100) : "";

    /// <summary>From the hooks: a prompt sent (it starts), a tool used, or it stopped.</summary>
    private void OnClaudeActivity(string agent, string project, string kind, string? detail)
    {
        if (agent != "Claude Code") return;
        _claudeHeard = DateTime.Now;
        _claudeProject = project;
        switch (kind)
        {
            case "start": _claudeSince = DateTime.Now; _claudeTool = null; _claudeDoneAt = null; _claudePlanSince = null; break;
            case "tool": _claudeSince ??= DateTime.Now; _claudeTool = detail; break;
            case "stop": if (_claudeSince != null) _claudeDoneAt = DateTime.Now; _claudeSince = null; break;
        }
    }

    /// <summary>From ShowClaudePlan: the newest plan.</summary>
    private void TrackClaudePlan(ClaudePlan.Snapshot plan)
    {
        _claudePlanNow = plan;
        bool done = plan.Tasks.Count > 0 && plan.Tasks.All(t => t.Status == ClaudePlan.Status.Completed);
        _claudeDoneAt = done ? _claudeDoneAt ?? DateTime.Now : null;
    }

    /// <summary>
    /// What the side bar shows for Claude Code right now: its task list (done / all, what it does), or — without one —
    /// how long it has been working and its last tool; a tick for a few seconds when it finished. Null: nothing.
    /// </summary>
    private (string Count, double Ring, string Doing, string Tip)? ClaudeState()
    {
        var plan = _claudePlanNow;
        bool planFresh = plan != null && plan.Tasks.Count > 0 && (DateTime.Now - plan.At).TotalMinutes < 30;
        bool working = _claudeSince != null && (DateTime.Now - _claudeHeard).TotalMinutes < 4;
        bool justDone = _claudeDoneAt != null && (DateTime.Now - _claudeDoneAt.Value).TotalSeconds < 8;
        bool fresh = (planFresh && (_claudeDoneAt == null || justDone || working)) || working || justDone;
        if (!_settings.ClaudeProgress || !fresh) return null;
        if (planFresh)
        {
            int total = plan!.Tasks.Count, done = plan.Tasks.Count(t => t.Status == ClaudePlan.Status.Completed);
            var now = plan.Tasks.FirstOrDefault(t => t.Status == ClaudePlan.Status.InProgress);
            string doing = justDone ? L.T("готово") : now != null ? Shorten(string.IsNullOrWhiteSpace(now.ActiveForm) ? now.Subject : now.ActiveForm!, 30)
                         : _claudeTool ?? L.T("думает…");
            // the time still needed, by the pace so far: time spent over the tasks done, times the ones left
            _claudePlanSince ??= _claudeSince ?? DateTime.Now;
            if (!justDone && done > 0 && done < total)
            {
                var spent = DateTime.Now - _claudePlanSince.Value;
                var left = TimeSpan.FromTicks(spent.Ticks / done * (total - done));
                doing += " · " + L.F("~{0} мин", Math.Max(1, (int)Math.Round(left.TotalMinutes)));
            }
            doing += ContextText;
            var tip = string.Join("\n", plan.Tasks.Select(t => (t.Status switch
            {
                ClaudePlan.Status.Completed => "✓ ",
                ClaudePlan.Status.InProgress => "▸ ",
                _ => "· ",
            }) + t.Subject));
            return ($"{done}/{total}", (double)done / total, doing, tip);
        }
        var len = DateTime.Now - (_claudeSince ?? DateTime.Now);
        string count = justDone ? "✓" : len.TotalHours >= 1 ? len.ToString(@"h\:mm\:ss") : len.ToString(@"m\:ss");
        return (count, justDone ? 1 : -1, (justDone ? L.T("готово") : Shorten(_claudeTool ?? L.T("думает…"), 30)) + ContextText,
                "Claude Code" + (string.IsNullOrEmpty(_claudeProject) ? "" : " · " + _claudeProject));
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
