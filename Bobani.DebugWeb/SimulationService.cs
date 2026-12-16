using System.Collections.Concurrent;
using Bobani.Engine;

namespace Bobani.DebugWeb;

/// <summary>
/// Service to manage simulation state and history.
/// </summary>
public class SimulationService
{
    public record SimulationRow(
        int DecisionId,
        DateTime Time,
        string CurrentActivity,
        string SelectedMood,
        string ChosenActivity,
        string? SecondOrderActivity,
        double ActivityDurationHours,
        DateTime NewTime,
        MoodSelectionResult? MoodResult,
        ActivityFilterResult? ActivityFilterResult,
        ActivitySelectionResult? ActivitySelectionResult,
        ActivityDurationResult? ActivityDurationResult
    );

    private readonly List<SimulationRow> _history;
    private readonly Dictionary<string, double> _originalMoods; // Store original mood values
    private readonly object _lock = new object();

    public SimulationService(SystemTableService systemTables)
    {
        _history = new List<SimulationRow>();
        
        // Store original mood values for restoration
        _originalMoods = new Dictionary<string, double>();
        foreach (var mood in systemTables.GetMoodsList())
        {
            _originalMoods[mood.MoodName] = mood.CurrentMood;
        }
    }

    public List<SimulationRow> GetHistory()
    {
        lock (_lock)
        {
            return new List<SimulationRow>(_history);
        }
    }

    public void AddRow(SimulationRow row)
    {
        lock (_lock)
        {
            _history.Add(row);
        }
    }

    public void ClearHistory()
    {
        lock (_lock)
        {
            _history.Clear();
        }
    }

    public DateTime? GetLastNewTime()
    {
        lock (_lock)
        {
            return _history.Count > 0 ? _history.Last().NewTime : null;
        }
    }

    public string? GetLastChosenActivity()
    {
        lock (_lock)
        {
            return _history.Count > 0 ? _history.Last().ChosenActivity : null;
        }
    }

    public Dictionary<string, double> GetOriginalMoods()
    {
        return new Dictionary<string, double>(_originalMoods);
    }

    public int GetNextDecisionId()
    {
        lock (_lock)
        {
            return _history.Count + 1;
        }
    }
}
