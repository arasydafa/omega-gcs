namespace Gcs.Simulation;

/// <summary>
/// Replays a loaded CSV row by row on a background timer — the plain-class port of the
/// legacy <c>timerSimulation</c> / <c>SendCSV</c> / <c>timerSimulation_Tick</c> trio in
/// base Form1.cs (lines 644, 715) with no UI and no code-behind.
///
/// Behaviour notes versus the legacy WinForms code:
/// <list type="bullet">
/// <item>The legacy tick swallowed the out-of-range exception forever once it ran past
/// the end of its list, leaving the timer spinning. This engine stops cleanly and raises
/// <see cref="Finished"/> exactly once per run instead.</item>
/// <item>Events are raised on the timer (thread-pool) thread, not a UI thread; marshal
/// to the dispatcher in the view model, as with <c>SerialTelemetrySource.LineReceived</c>.</item>
/// <item>Exceptions thrown by a subscriber never reach the timer thread: they stop the
/// replay and land in <see cref="LastError"/> instead of killing the process.</item>
/// </list>
/// </summary>
public sealed class ReplayEngine : IDisposable
{
    /// <summary>base Form1.Designer.cs line 3258: <c>this.timerSimulation.Interval = 1000;</c>.</summary>
    public const int DefaultIntervalMilliseconds = 1000;

    /// <summary>Team id hard-coded into the legacy SIMP command (base Form1.cs line 719).</summary>
    public const int DefaultTeamId = 2722;

    /// <summary>CMD console banner printed when simulation starts (base Form1.cs line 683, 57 chars).</summary>
    public const string SimulationBanner = "-------------------Pressure Simulated--------------------";

    private readonly object _gate = new();
    private readonly List<CsvRow> _rows = new();

    private System.Threading.Timer? _timer;
    private int _currentIndex;
    private int _interval = DefaultIntervalMilliseconds;
    private bool _isRunning;
    private bool _isPaused;
    private bool _loop;
    private bool _finished;
    private bool _disposed;

    public ReplayEngine()
    {
    }

    public ReplayEngine(CsvTelemetrySource source)
        => Load(source);

    /// <summary>
    /// Tick period in milliseconds; defaults to the legacy timer interval (1000).
    /// Non-positive values fall back to the default instead of throwing. When the replay
    /// is running the new value is picked up on the next tick.
    /// </summary>
    public int Interval
    {
        get => Volatile.Read(ref _interval);
        set => Volatile.Write(ref _interval, value > 0 ? value : DefaultIntervalMilliseconds);
    }

    /// <summary>Team id embedded in the command strings; the legacy GUI always used 2722.</summary>
    /// <summary>Station team stamped into simulated frames; null renders them without a team segment.</summary>
    public int? TeamId { get; set; } = DefaultTeamId;

    /// <summary>
    /// When true, reaching the last row wraps to row 0 and keeps the timer running
    /// instead of stopping and raising <see cref="Finished"/>.
    /// </summary>
    public bool Loop
    {
        get
        {
            lock (_gate)
            {
                return _loop;
            }
        }
        set
        {
            lock (_gate)
            {
                _loop = value;
            }
        }
    }

    /// <summary>Rows to replay, in load order.</summary>
    public IReadOnlyList<CsvRow> Rows
    {
        get
        {
            lock (_gate)
            {
                return _rows.ToArray();
            }
        }
    }

    /// <summary>Number of rows loaded.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _rows.Count;
            }
        }
    }

    /// <summary>Next row index to emit — the legacy <c>timerCSV</c> counter.</summary>
    public int CurrentIndex
    {
        get
        {
            lock (_gate)
            {
                return _currentIndex;
            }
        }
    }

    /// <summary>True while the internal timer is driving the replay.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _isRunning;
            }
        }
    }

    /// <summary>
    /// True while the replay is loaded and active but its timer is suspended. A paused
    /// replay is still "running" for the station: the chips and REPLAY marker stay put.
    /// </summary>
    public bool IsPaused
    {
        get
        {
            lock (_gate)
            {
                return _isPaused;
            }
        }
    }

    /// <summary>True once the last row has been emitted for the current run (cleared by <see cref="Reset"/>/<see cref="Load(IReadOnlyList{CsvRow}?)"/>).</summary>
    public bool IsFinished
    {
        get
        {
            lock (_gate)
            {
                return _finished;
            }
        }
    }

    /// <summary>Last failure (nothing to replay, tick failure), surfaced instead of thrown.</summary>
    public string? LastError { get; private set; }

    /// <summary>Raised once per emitted row, on the timer thread.</summary>
    public event EventHandler<ReplayFrameEventArgs>? FrameEmitted;

    /// <summary>Raised once per run, right after the last row's <see cref="FrameEmitted"/>.</summary>
    public event EventHandler? Finished;

    /// <summary>Copies the rows out of <paramref name="source"/>. Fails (no throw) when nothing is replayable.</summary>
    public bool Load(CsvTelemetrySource? source)
        => source is not null && Load(source.Rows);

    /// <summary>Replaces the replay content and rewinds the counter to 0.</summary>
    public bool Load(IReadOnlyList<CsvRow>? rows)
    {
        lock (_gate)
        {
            StopLocked();
            _rows.Clear();
            _currentIndex = 0;
            _isPaused = false;
            _finished = false;
            LastError = null;

            if (rows is not null)
            {
                foreach (CsvRow row in rows)
                {
                    if (row is not null)
                        _rows.Add(row);
                }
            }

            if (_rows.Count == 0)
            {
                LastError = "No simulation rows to replay.";
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Starts the timer at <see cref="Interval"/>. Returns false (with
    /// <see cref="LastError"/>) when there is nothing to replay or the run already
    /// finished — call <see cref="Reset"/> first in the latter case. A stopped engine
    /// resumes from <see cref="CurrentIndex"/>.
    /// </summary>
    public bool Start()
    {
        lock (_gate)
        {
            if (_disposed)
                return FailLocked("Simulation engine is disposed.");

            if (_rows.Count == 0)
                return FailLocked("No simulation rows to replay.");

            if (_finished || _currentIndex >= _rows.Count)
                return FailLocked("Replay already finished; call Reset() to start again.");

            if (_isRunning)
            {
                // Start doubles as resume: a paused replay keeps its position.
                _isPaused = false;
                ScheduleLocked();
                return true;
            }

            LastError = null;
            _isRunning = true;
            _isPaused = false;
            ScheduleLocked();
            return true;
        }
    }

    /// <summary>
    /// Suspends the timer without losing the current position. <see cref="IsRunning"/>
    /// stays true so the station keeps its replay state; <see cref="Resume"/> or
    /// <see cref="Start"/> continues from the same row.
    /// </summary>
    public bool Pause()
    {
        lock (_gate)
        {
            if (!_isRunning || _isPaused)
                return false;

            StopTimerLocked();
            _isPaused = true;
            return true;
        }
    }

    /// <summary>Resumes a paused replay; false when it is not paused or has finished.</summary>
    public bool Resume()
    {
        lock (_gate)
        {
            if (!_isRunning || !_isPaused)
                return false;

            if (_finished || _currentIndex >= _rows.Count)
                return FailLocked("Replay already finished; call Reset() to start again.");

            _isPaused = false;
            ScheduleLocked();
            return true;
        }
    }

    /// <summary>
    /// Moves the play head to <paramref name="index"/> (clamped to the loaded rows) and
    /// clears a finished run. The timer, when running, picks up the new position on its
    /// next tick. False only when there is nothing loaded.
    /// </summary>
    public bool Seek(int index)
    {
        lock (_gate)
        {
            if (_rows.Count == 0)
                return false;

            _currentIndex = Math.Clamp(index, 0, _rows.Count);
            _finished = _currentIndex >= _rows.Count;
            if (_finished)
            {
                // Dragging the scrubber to the end is an explicit stop, not a jump to
                // the last row that would play one more frame.
                StopLocked();
                _isPaused = false;
            }

            LastError = null;
            return true;
        }
    }

    /// <summary>Stops the timer without rewinding; the replay can be started again.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            StopLocked();
            _isPaused = false;
        }
    }

    /// <summary>Stops the timer and rewinds to row 0 (the legacy <c>timerCSV = 0</c>).</summary>
    public void Reset()
    {
        lock (_gate)
        {
            StopLocked();
            _isPaused = false;
            _currentIndex = 0;
            _finished = false;
            LastError = null;
        }
    }

    /// <summary>
    /// Emits exactly one row — the body of a legacy timer tick, callable without a
    /// running timer so tests and the UI stay deterministic. Returns false when there was
    /// nothing left to emit. Reaching the last row stops the replay and raises
    /// <see cref="Finished"/> after the frame.
    /// </summary>
    public bool StepOnce() => StepOnceCore(requireRunning: false);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            StopLocked();
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>The legacy serial frame: <c>#CMD,2722,SIMP,&lt;value&gt;~</c>; a team-less station drops the team segment.</summary>
    public string BuildCommand(string packetType) => FormatCommand(TeamId, packetType);

    /// <summary>The legacy console line: <c>CMD,2722,SIMP,&lt;value&gt;\n</c>.</summary>
    public string BuildConsoleLine(string packetType) => FormatConsoleLine(TeamId, packetType);

    public static string FormatCommand(int? teamId, string packetType)
        => teamId is int team
            ? "#CMD," + team + ",SIMP," + packetType + "~"
            : "#CMD,SIMP," + packetType + "~";

    public static string FormatConsoleLine(int? teamId, string packetType)
        => teamId is int team
            ? "CMD," + team + ",SIMP," + packetType + "\n"
            : "CMD,SIMP," + packetType + "\n";

    private bool StepOnceCore(bool requireRunning)
    {
        ReplayFrameEventArgs? frame = null;
        bool raiseFinished = false;

        try
        {
            lock (_gate)
            {
                if (_disposed || (requireRunning && !_isRunning))
                    return false;

                if (_rows.Count == 0 || _currentIndex >= _rows.Count)
                {
                    if (_rows.Count > 0 && _loop)
                    {
                        // Loop mode wraps instead of finishing; the timer keeps going.
                        _currentIndex = 0;
                        _finished = false;
                    }
                    else
                    {
                        // Nothing left: stop instead of spinning like the legacy tick did.
                        StopLocked();
                        raiseFinished = _rows.Count > 0 && MarkFinishedLocked();
                        return false;
                    }
                }

                CsvRow row = _rows[_currentIndex];
                string packetType = row.PacketType;

                frame = new ReplayFrameEventArgs(
                    _currentIndex,
                    row.TelemetryLine,
                    packetType,
                    FormatCommand(TeamId, packetType),
                    FormatConsoleLine(TeamId, packetType));

                _currentIndex++;

                if (_currentIndex >= _rows.Count)
                {
                    if (_loop)
                    {
                        _currentIndex = 0;
                        _finished = false;
                    }
                    else
                    {
                        StopLocked();
                        raiseFinished = MarkFinishedLocked();
                    }
                }
            }

            if (frame is not null)
                FrameEmitted?.Invoke(this, frame);

            return frame is not null;
        }
        finally
        {
            // Raised even when a subscriber throws, so the app never misses the stop.
            if (raiseFinished)
                Finished?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnTimerTick(object? state)
    {
        try
        {
            if (!StepOnceCore(requireRunning: true))
                return;

            lock (_gate)
            {
                if (_isRunning && !_disposed)
                    ScheduleLocked();
            }
        }
        catch (Exception ex)
        {
            // A subscriber blew up on the timer thread: never take the process down.
            lock (_gate)
            {
                StopLocked();
                LastError = $"Simulation tick failed: {ex.Message}";
            }
        }
    }

    private void ScheduleLocked()
    {
        if (_disposed)
            return;

        _timer ??= new System.Threading.Timer(OnTimerTick, null, Timeout.Infinite, Timeout.Infinite);
        _timer.Change(Interval, Timeout.Infinite);
    }

    private void StopLocked()
    {
        _isRunning = false;
        StopTimerLocked();
    }

    private void StopTimerLocked()
    {
        _timer?.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private bool MarkFinishedLocked()
    {
        if (_finished)
            return false;

        _finished = true;
        return true;
    }

    private bool FailLocked(string message)
    {
        LastError = message;
        return false;
    }
}
