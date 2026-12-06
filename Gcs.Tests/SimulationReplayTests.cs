using Gcs.Core.Parsing;
using Gcs.Simulation;

namespace Gcs.Tests;

/// <summary>
/// Replay behaviour, ported from base Form1.cs: SendCSV (line 644) fills the list,
/// timerSimulation_Tick (line 715) writes "#CMD,2722,SIMP,{value}~" to the serial port
/// and "CMD,2722,SIMP,{value}\n" to the console every timerSimulation.Interval ms
/// (Form1.Designer.cs line 3258: Interval = 1000).
/// </summary>
[Collection("Simulation")]
public class SimulationReplayTests : SimulationTestBase
{
    private static readonly string Frame3 = TestData.WithField(TestData.InoLine8, 2, "0102");

    [Fact]
    public void Interval_Defaults_To_The_Legacy_Timer_Interval()
    {
        var engine = new ReplayEngine();

        // base Form1.Designer.cs line 3258: this.timerSimulation.Interval = 1000;
        Assert.Equal(1000, engine.Interval);
        Assert.Equal(ReplayEngine.DefaultIntervalMilliseconds, engine.Interval);

        engine.Interval = 0; // nonsense input falls back instead of throwing
        Assert.Equal(1000, engine.Interval);
    }

    [Fact]
    public void Replay_Emits_Every_Row_In_Order_And_Advances_CurrentIndex()
    {
        ReplayEngine engine = CreateEngine(TestData.InoLine8, TestData.InoLine10, Frame3);
        var seen = new List<ReplayFrameEventArgs>();
        engine.FrameEmitted += (_, args) => seen.Add(args);

        Assert.Equal(0, engine.CurrentIndex);
        Assert.True(engine.StepOnce());
        Assert.Equal(1, engine.CurrentIndex);
        Assert.True(engine.StepOnce());
        Assert.True(engine.StepOnce());
        Assert.False(engine.StepOnce()); // past the end

        Assert.Equal(3, engine.CurrentIndex);
        Assert.Equal(new[] { 0, 1, 2 }, seen.Select(frame => frame.Index));
        Assert.Equal(
            new[] { TestData.InoLine8, TestData.InoLine10, Frame3 },
            seen.Select(frame => frame.TelemetryLine));
        Assert.Equal(
            new[] { "C", "C", "C" },
            seen.Select(frame => frame.PacketType));
    }

    [Fact]
    public void Command_And_Console_Line_Match_The_Legacy_Tick_Byte_For_Byte()
    {
        ReplayEngine engine = CreateEngine(TestData.InoLine8);
        ReplayFrameEventArgs? seen = null;
        engine.FrameEmitted += (_, args) => seen = args;

        Assert.True(engine.StepOnce());
        Assert.NotNull(seen);

        // base Form1.cs line 719: string cmd = "#CMD,2722,SIMP," + Col4[timerCSV] + "~";
        Assert.Equal("#CMD,2722,SIMP,C~", seen!.Command);
        Assert.Equal("#CMD,2722,SIMP,C~", engine.BuildCommand(seen.PacketType));

        // base Form1.cs line 723: SerialDataTextBox.Text += "CMD,2722,SIMP," + Col4[timerCSV] + "\n";
        Assert.Equal("CMD,2722,SIMP,C\n", seen.ConsoleLine);
        Assert.Equal("CMD,2722,SIMP,C\n", engine.BuildConsoleLine(seen.PacketType));

        Assert.Equal(ReplayEngine.FormatCommand(ReplayEngine.DefaultTeamId, "C"), seen.Command);
        Assert.Equal(ReplayEngine.FormatConsoleLine(ReplayEngine.DefaultTeamId, "C"), seen.ConsoleLine);
    }

    [Fact]
    public void Simulation_Banner_Constant_Matches_The_Legacy_String()
    {
        // base Form1.cs line 683: CMDTextBox.Text += "-------------------Pressure Simulated--------------------";
        Assert.Equal("-------------------Pressure Simulated--------------------", ReplayEngine.SimulationBanner);
        Assert.Equal(57, ReplayEngine.SimulationBanner.Length);
        Assert.Contains("Pressure Simulated", ReplayEngine.SimulationBanner, StringComparison.Ordinal);
    }

    [Fact]
    public void Reaching_The_End_Stops_The_Replay_And_Raises_Finished_Once()
    {
        ReplayEngine engine = CreateEngine(TestData.InoLine8, TestData.InoLine10);
        int finished = 0;
        engine.Finished += (_, _) => finished++;

        Assert.True(engine.StepOnce());
        Assert.Equal(0, finished);
        Assert.False(engine.IsFinished);

        Assert.True(engine.StepOnce()); // last row
        Assert.Equal(2, engine.CurrentIndex);
        Assert.True(engine.IsFinished);
        Assert.False(engine.IsRunning);
        Assert.Equal(1, finished);

        // Extra ticks after the end stay silent and never raise Finished again —
        // the legacy tick instead swallowed an out-of-range exception forever.
        Assert.False(engine.StepOnce());
        Assert.False(engine.StepOnce());
        Assert.Equal(2, engine.CurrentIndex);
        Assert.Equal(1, finished);
    }

    [Fact]
    public void Reset_Restarts_From_The_First_Row()
    {
        ReplayEngine engine = CreateEngine(TestData.InoLine8, TestData.InoLine10);
        var order = new List<string>();
        engine.FrameEmitted += (_, args) => order.Add(args.TelemetryLine);

        Assert.True(engine.StepOnce());
        Assert.True(engine.StepOnce());
        Assert.True(engine.IsFinished);
        Assert.Equal(2, engine.CurrentIndex);

        engine.Reset(); // the legacy form-close / SIMP-disable path did timerCSV = 0

        Assert.Equal(0, engine.CurrentIndex);
        Assert.False(engine.IsFinished);
        Assert.False(engine.IsRunning);

        Assert.True(engine.StepOnce());
        Assert.Equal(1, engine.CurrentIndex);
        Assert.Equal(new[] { TestData.InoLine8, TestData.InoLine10, TestData.InoLine8 }, order);
    }

    [Fact]
    public void Every_Emitted_Line_Parses_With_TelemetryParser()
    {
        ReplayEngine engine = CreateEngine(TestData.InoLine8, TestData.InoLine10, Frame3);
        var parser = new TelemetryParser();
        var failures = new List<string>();

        engine.FrameEmitted += (_, args) =>
        {
            ParseResult result = parser.Parse(args.TelemetryLine);
            if (!result.Success)
                failures.Add($"row {args.Index}: {result.Message}");
        };

        while (engine.StepOnce())
        {
        }

        Assert.Empty(failures);
        Assert.Equal(3, parser.AcceptedCount);
        Assert.Equal(0, parser.RejectedCount);
    }

    [Fact]
    public void Pause_Keeps_The_Replay_Active_And_Resume_Continues_From_The_Same_Row()
    {
        ReplayEngine engine = CreateEngine(TestData.InoLine8, TestData.InoLine10, Frame3);
        engine.Interval = 60_000;

        Assert.True(engine.Start(), engine.LastError);
        Assert.True(engine.StepOnce());
        Assert.Equal(1, engine.CurrentIndex);

        Assert.True(engine.Pause());
        Assert.True(engine.IsRunning);
        Assert.True(engine.IsPaused);
        Assert.Equal(1, engine.CurrentIndex);

        Assert.True(engine.Resume());
        Assert.True(engine.IsRunning);
        Assert.False(engine.IsPaused);
        Assert.Equal(1, engine.CurrentIndex);

        Assert.True(engine.StepOnce());
        Assert.Equal(2, engine.CurrentIndex);

        engine.Stop();
        Assert.False(engine.IsRunning);
        Assert.False(engine.IsPaused);
    }

    [Fact]
    public void Seek_Moves_The_Play_Head_And_Clears_A_Finished_Run()
    {
        ReplayEngine engine = CreateEngine(TestData.InoLine8, TestData.InoLine10, Frame3);
        var seen = new List<int>();
        engine.FrameEmitted += (_, args) => seen.Add(args.Index);

        Assert.True(engine.Seek(2));
        Assert.Equal(2, engine.CurrentIndex);
        Assert.False(engine.IsFinished);

        Assert.True(engine.StepOnce());
        Assert.Equal(new[] { 2 }, seen);
        Assert.True(engine.IsFinished);

        Assert.True(engine.Seek(0));
        Assert.Equal(0, engine.CurrentIndex);
        Assert.False(engine.IsFinished);

        Assert.True(engine.StepOnce());
        Assert.Equal(new[] { 2, 0 }, seen);
    }

    [Fact]
    public void Seek_Clamps_To_The_Loaded_Rows()
    {
        ReplayEngine engine = CreateEngine(TestData.InoLine8, TestData.InoLine10);

        Assert.True(engine.Seek(-5));
        Assert.Equal(0, engine.CurrentIndex);

        Assert.True(engine.Seek(99));
        Assert.Equal(2, engine.CurrentIndex);
        Assert.True(engine.IsFinished);
        Assert.False(engine.IsRunning);

        Assert.False(new ReplayEngine().Seek(0));
    }

    [Fact]
    public void Loop_Wraps_At_The_End_Without_Finishing()
    {
        ReplayEngine engine = CreateEngine(TestData.InoLine8, TestData.InoLine10);
        engine.Loop = true;
        engine.Interval = 60_000;

        int finished = 0;
        var seen = new List<int>();
        engine.Finished += (_, _) => finished++;
        engine.FrameEmitted += (_, args) => seen.Add(args.Index);

        Assert.True(engine.Start(), engine.LastError);
        Assert.True(engine.StepOnce());
        Assert.True(engine.StepOnce());
        Assert.True(engine.IsRunning);
        Assert.False(engine.IsFinished);
        Assert.Equal(0, engine.CurrentIndex);

        Assert.True(engine.StepOnce());
        Assert.Equal(new[] { 0, 1, 0 }, seen);
        Assert.Equal(0, finished);

        engine.Stop();
        Assert.False(engine.IsRunning);
    }

    [Fact]
    public void Start_Resumes_A_Paused_Replay_Without_Rewinding()
    {
        ReplayEngine engine = CreateEngine(TestData.InoLine8, TestData.InoLine10);
        engine.Interval = 60_000;

        Assert.True(engine.Start(), engine.LastError);
        Assert.True(engine.StepOnce());
        Assert.True(engine.Pause());

        Assert.True(engine.Start(), engine.LastError);
        Assert.False(engine.IsPaused);
        Assert.True(engine.IsRunning);
        Assert.Equal(1, engine.CurrentIndex);

        engine.Stop();
    }

    [Fact]
    public void Start_Without_Rows_Fails_Instead_Of_Throwing()
    {
        var engine = new ReplayEngine();

        Assert.False(engine.Start());
        Assert.NotNull(engine.LastError);
        Assert.False(engine.IsRunning);

        string path = WriteCsv("header-only.csv", CsvHeader);
        var source = new CsvTelemetrySource();
        Assert.True(source.Load(path), source.LastError);

        Assert.False(engine.Load(source));
        Assert.NotNull(engine.LastError);
        Assert.False(engine.Start());
    }

    [Fact]
    public void Start_After_The_Run_Finished_Says_To_Reset_First()
    {
        ReplayEngine engine = CreateEngine(TestData.InoLine8);

        Assert.True(engine.StepOnce());
        Assert.True(engine.IsFinished);

        Assert.False(engine.Start());
        Assert.NotNull(engine.LastError);
        Assert.False(engine.IsRunning);

        engine.Reset();
        Assert.True(engine.Start(), engine.LastError);
        Assert.True(engine.IsRunning);
        engine.Stop();
    }

    [Fact]
    public async Task Stop_Cancels_The_Timer_Ticks()
    {
        var engine = new ReplayEngine { Interval = 100 };
        Assert.True(engine.Load(new[] { Row(TestData.InoLine8), Row(TestData.InoLine10), Row(Frame3) }));

        int frames = 0;
        engine.FrameEmitted += (_, _) => Interlocked.Increment(ref frames);

        try
        {
            Assert.True(engine.Start(), engine.LastError);
            engine.Stop();

            Assert.False(engine.IsRunning);

            // Awaited rather than slept: a blocked test thread starves the worker pool
            // that other tests' background workers need.
            await Task.Delay(300);

            Assert.Equal(0, frames);
            Assert.Equal(0, engine.CurrentIndex);
        }
        finally
        {
            engine.Dispose();
        }
    }

    [Fact]
    public void Start_Resumes_From_CurrentIndex_Without_Rewinding()
    {
        var engine = new ReplayEngine { Interval = 250 };
        Assert.True(engine.Load(new[] { Row(TestData.InoLine8), Row(TestData.InoLine10), Row(Frame3) }));

        try
        {
            Assert.True(engine.Start(), engine.LastError);
            engine.Stop();

            Assert.True(engine.StepOnce());
            Assert.True(engine.StepOnce());
            Assert.Equal(2, engine.CurrentIndex);

            Assert.True(engine.Start(), engine.LastError);
            Assert.True(engine.IsRunning);
            Assert.Equal(2, engine.CurrentIndex); // no rewind on resume
            engine.Stop();
        }
        finally
        {
            engine.Dispose();
        }
    }

    [Fact]
    public async Task The_Timer_Drives_The_Whole_Replay_Without_A_UI_Thread()
    {
        var engine = new ReplayEngine { Interval = 60 };
        Assert.True(engine.Load(new[] { Row(TestData.InoLine8), Row(TestData.InoLine10) }));

        int frames = 0;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.FrameEmitted += (_, _) => Interlocked.Increment(ref frames);
        engine.Finished += (_, _) => done.TrySetResult();

        try
        {
            Assert.True(engine.Start(), engine.LastError);
            Assert.True(engine.IsRunning);

            Task winner = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.True(winner == done.Task, "replay did not finish in time");
            Assert.Equal(2, frames);
            Assert.Equal(2, engine.CurrentIndex);
            Assert.True(engine.IsFinished);
            Assert.False(engine.IsRunning);
        }
        finally
        {
            engine.Dispose();
        }
    }

    [Fact]
    public async Task A_Failing_Subscriber_Stops_The_Replay_Instead_Of_Crashing_The_Timer()
    {
        var engine = new ReplayEngine { Interval = 30 };
        Assert.True(engine.Load(new[] { Row(TestData.InoLine8), Row(TestData.InoLine10) }));

        engine.FrameEmitted += (_, _) => throw new InvalidOperationException("subscriber blew up");

        try
        {
            Assert.True(engine.Start(), engine.LastError);

            // The subscriber throws from the timer callback. Poll instead of a fixed
            // 300 ms sleep: a loaded CI runner can delay the first tick past it.
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (engine.IsRunning && DateTime.UtcNow < deadline)
                await Task.Delay(25);

            Assert.False(engine.IsRunning);
            Assert.NotNull(engine.LastError);
            Assert.Contains("subscriber blew up", engine.LastError!, StringComparison.Ordinal);
        }
        finally
        {
            engine.Dispose();
        }
    }

    [Fact]
    public void A_Team_Less_Replay_Drops_The_Team_Segment()
    {
        Assert.Equal("#CMD,SIMP,C~", ReplayEngine.FormatCommand(null, "C"));
        Assert.Equal("CMD,SIMP,C\n", ReplayEngine.FormatConsoleLine(null, "C"));
    }
}
