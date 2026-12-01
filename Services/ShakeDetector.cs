using System.Windows;

namespace DynamicIsland.Services;

/// <summary>
/// A shake of the mouse: the cursor going left and right (or up and down) quickly a few times. Fed the cursor ~30 times
/// a second; true once per shake.
/// </summary>
public sealed class ShakeDetector
{
    /// <summary>How many turns make a shake, within how long, and how far each stroke has to go.</summary>
    public const int Turns = 4;
    public const int WindowMs = 900;
    public const double StrokePx = 28;

    private readonly List<long> _turns = [];
    private Point _from;
    private int _dirX, _dirY;
    private long _lastShake = -10_000;
    private bool _started;

    public bool Step(long ms, Point p)
    {
        if (!_started) { _started = true; _from = p; return false; }
        double dx = p.X - _from.X, dy = p.Y - _from.Y;
        // a stroke counts once it has gone far enough one way; turning back starts the next one
        if (Math.Abs(dx) >= StrokePx)
        {
            int d = Math.Sign(dx);
            if (_dirX != 0 && d != _dirX) _turns.Add(ms);
            _dirX = d;
            _from = p;
        }
        else if (Math.Abs(dy) >= StrokePx)
        {
            int d = Math.Sign(dy);
            if (_dirY != 0 && d != _dirY) _turns.Add(ms);
            _dirY = d;
            _from = p;
        }
        _turns.RemoveAll(t => ms - t > WindowMs);
        if (_turns.Count < Turns || ms - _lastShake < 1500) return false;
        _turns.Clear();
        _lastShake = ms;
        return true;
    }
}
