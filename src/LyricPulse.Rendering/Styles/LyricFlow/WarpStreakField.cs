namespace LyricPulse.Rendering.Styles.LyricFlow;

/// <summary>One fine warp streak radiating from the tunnel's vanishing point.</summary>
internal struct WarpStreak
{
    /// <summary>Direction in radians.</summary>
    public float Angle;

    /// <summary>Distance from the vanishing point as a fraction of the half-diagonal.</summary>
    public float Distance;

    /// <summary>Speed in half-diagonals per second; streaks accelerate as they near the lens.</summary>
    public float Speed;

    /// <summary>Peak brightness 0..1.</summary>
    public float Brightness;

    public bool Alive;
}

/// <summary>
/// A fixed pool of radial warp streaks. Vocal bursts and bass kicks fire a burst; a slow trickle keeps a few
/// specks drifting while music plays. Stepping and spawning never allocate.
/// </summary>
internal sealed class WarpStreakField
{
    public const int Capacity = 72;

    private readonly WarpStreak[] _streaks = new WarpStreak[Capacity];
    private int _next;
    private uint _seed = 0x2545F491u;
    private float _trickle;

    public ReadOnlySpan<WarpStreak> Streaks => _streaks;

    public int LiveCount
    {
        get
        {
            var live = 0;
            foreach (ref readonly var streak in _streaks.AsSpan())
            {
                if (streak.Alive)
                {
                    live++;
                }
            }

            return live;
        }
    }

    public void Clear()
    {
        Array.Clear(_streaks);
        _trickle = 0f;
    }

    /// <summary>Fires <paramref name="count"/> streaks at once, brighter and faster with <paramref name="strength"/>.</summary>
    public void Burst(int count, float strength)
    {
        var s = Math.Clamp(strength, 0f, 1.5f);
        for (var i = 0; i < count; i++)
        {
            Spawn(0.18f + (0.55f * s), 0.45f + (0.5f * s), startNear: true);
        }
    }

    /// <summary>Advances every streak and lets the ambient trickle spawn while <paramref name="playing"/>.</summary>
    public void Step(float dt, bool playing, float energy)
    {
        if (!(dt > 0f) || !float.IsFinite(dt))
        {
            return;
        }

        dt = Math.Min(dt, 0.1f);
        if (playing)
        {
            _trickle += dt * (2.5f + (6f * Math.Clamp(energy, 0f, 1f)));
            while (_trickle >= 1f)
            {
                _trickle -= 1f;
                Spawn(0.10f + (0.12f * Next()), 0.18f + (0.2f * Next()), startNear: false);
            }
        }

        foreach (ref var streak in _streaks.AsSpan())
        {
            if (!streak.Alive)
            {
                continue;
            }

            // Ease outward: slow near the vanishing point, rushing as it reaches the edges.
            streak.Distance += streak.Speed * dt * (0.35f + (1.9f * streak.Distance));
            if (streak.Distance >= 1.15f)
            {
                streak.Alive = false;
            }
        }
    }

    private void Spawn(float speed, float brightness, bool startNear)
    {
        ref var streak = ref _streaks[_next];
        _next = (_next + 1) % Capacity;
        streak.Angle = Next() * MathF.Tau;
        streak.Distance = startNear ? 0.04f + (0.18f * Next()) : 0.10f + (0.55f * Next());
        streak.Speed = speed * (0.7f + (0.6f * Next()));
        streak.Brightness = Math.Clamp(brightness, 0f, 1f);
        streak.Alive = true;
    }

    private float Next()
    {
        _seed ^= _seed << 13;
        _seed ^= _seed >> 17;
        _seed ^= _seed << 5;
        return (_seed & 0xFFFFFF) / 16777215f;
    }
}
