using System.Collections.Concurrent;

namespace Bobani.DebugWeb;

/// <summary>
/// Service to track activities completed per calendar day.
/// Activities with Recursion = "N" can only be done once per day.
/// </summary>
public class DailyActivityTracker
{
    private readonly ConcurrentDictionary<DateOnly, HashSet<string>> _activitiesByDay;
    private readonly object _lock = new object();

    public DailyActivityTracker()
    {
        _activitiesByDay = new ConcurrentDictionary<DateOnly, HashSet<string>>();
    }

    /// <summary>
    /// Records that an activity was completed on a given date.
    /// </summary>
    public void RecordActivity(string activityName, DateTime dateTime)
    {
        var date = DateOnly.FromDateTime(dateTime);
        _activitiesByDay.AddOrUpdate(
            date,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { activityName },
            (key, existingSet) =>
            {
                lock (_lock)
                {
                    existingSet.Add(activityName);
                    return existingSet;
                }
            });
    }

    /// <summary>
    /// Checks if an activity has been completed today (calendar day).
    /// </summary>
    public bool HasActivityBeenDoneToday(string activityName, DateTime currentTime)
    {
        var today = DateOnly.FromDateTime(currentTime);
        if (_activitiesByDay.TryGetValue(today, out var activities))
        {
            return activities.Contains(activityName, StringComparer.OrdinalIgnoreCase);
        }
        return false;
    }

    /// <summary>
    /// Clears all activity history. Useful for testing or reset.
    /// </summary>
    public void ClearHistory()
    {
        _activitiesByDay.Clear();
    }

    /// <summary>
    /// Gets all activities done on a specific date.
    /// </summary>
    public HashSet<string> GetActivitiesForDate(DateTime dateTime)
    {
        var date = DateOnly.FromDateTime(dateTime);
        if (_activitiesByDay.TryGetValue(date, out var activities))
        {
            return new HashSet<string>(activities, StringComparer.OrdinalIgnoreCase);
        }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }
}
