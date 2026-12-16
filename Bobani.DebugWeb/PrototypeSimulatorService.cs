namespace Bobani.DebugWeb;

/// <summary>
/// Isolated prototype simulator: sleep 10pm–8am; when awake, random cycle among fixed activities.
/// Does not interact with DecisionEngine, CSV data, or the main simulation.
/// </summary>
public class PrototypeSimulatorService
{
    public record PrototypeRow(
        int StepId,
        DateTime Time,
        string Activity,
        bool WasSleeping);

    private readonly List<PrototypeRow> _history = new();
    private readonly object _lock = new();
    private readonly Random _rng = new();

    private static readonly string[] AwakeActivities =
    {
        "Walking",
        "Jumping Jacks",
        "Sitting",
        "Laying Down",
        "Drinking"
    };

    private const string SleepActivity = "Sleeping";

    /// <summary>Simulated clock for the prototype (independent of system time).</summary>
    public DateTime SimulatedNow { get; private set; }

    private static readonly TimeSpan SleepStart = new(22, 0, 0); // 10 PM
    private static readonly TimeSpan WakeEnd = new(8, 0, 0); // 8 AM

    /// <summary>Hours to advance each step (simple, predictable).</summary>
    public double HoursPerStep { get; set; } = 1.0;

    public PrototypeSimulatorService()
    {
        SimulatedNow = DateTime.Today.AddHours(8); // Start at 8 AM same day
    }

    public static bool IsSleepWindow(DateTime t)
    {
        var tod = t.TimeOfDay;
        return tod >= SleepStart || tod < WakeEnd;
    }

    public List<PrototypeRow> GetHistory()
    {
        lock (_lock)
        {
            return new List<PrototypeRow>(_history);
        }
    }

    public void ClearHistory()
    {
        lock (_lock)
        {
            _history.Clear();
            SimulatedNow = DateTime.Today.AddHours(8);
        }
    }

    /// <summary>Run one step: sleeping or random awake activity, then advance time.</summary>
    public PrototypeRow RunStep()
    {
        lock (_lock)
        {
            var time = SimulatedNow;
            string activity;
            bool sleeping = IsSleepWindow(time);

            if (sleeping)
            {
                activity = SleepActivity;
            }
            else
            {
                activity = AwakeActivities[_rng.Next(AwakeActivities.Length)];
            }

            var stepId = _history.Count + 1;
            var row = new PrototypeRow(stepId, time, activity, sleeping);
            _history.Add(row);

            SimulatedNow = time.AddHours(HoursPerStep);
            return row;
        }
    }
}
