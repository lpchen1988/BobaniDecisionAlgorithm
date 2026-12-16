using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Bobani.Engine;

namespace Bobani.DebugWeb;

/// <summary>
/// Service that manages all CSV-backed system tables with persistence.
/// All data is loaded from CSV files and can be written back to CSV files.
/// </summary>
public class SystemTableService
{
    private readonly string _dataFolder;
    private readonly ConcurrentDictionary<string, MoodRow> _moods;
    private readonly ConcurrentDictionary<string, ActivityRow> _activities;
    private readonly ConcurrentDictionary<string, ActivityTimeRule> _timeRules;
    private readonly ConcurrentDictionary<string, List<AssetDependency>> _assetDependencies; // Key: ActivityName
    private readonly ConcurrentDictionary<string, List<SecondOrderActivity>> _secondOrderActivities; // Key: PrimaryActivityName
    private readonly List<ActivityRoutingRow> _activityRouting; // List of all routing rules
    private readonly object _saveLock = new object();

    public SystemTableService(string dataFolder)
    {
        _dataFolder = dataFolder;
        _moods = new ConcurrentDictionary<string, MoodRow>();
        _activities = new ConcurrentDictionary<string, ActivityRow>();
        _timeRules = new ConcurrentDictionary<string, ActivityTimeRule>();
        _assetDependencies = new ConcurrentDictionary<string, List<AssetDependency>>();
        _secondOrderActivities = new ConcurrentDictionary<string, List<SecondOrderActivity>>();
        _activityRouting = new List<ActivityRoutingRow>();
        
        LoadAllTables();
    }

    #region Load Methods

    private void LoadAllTables()
    {
        LoadMoods();
        LoadActivities();
        LoadTimeRules();
        LoadAssetDependencies();
        LoadSecondOrderActivities();
        LoadActivityRouting();
    }

    private void LoadMoods()
    {
        var csvPath = Path.Combine(_dataFolder, "Moods.csv");
        if (!File.Exists(csvPath))
        {
            Console.WriteLine($"Warning: Moods.csv not found at {csvPath}. Using default values.");
            return;
        }

        var lines = File.ReadAllLines(csvPath);
        if (lines.Length < 2) return; // Need at least header + 1 row

        var headers = ParseCsvLine(lines[0]);
        var moodNameIdx = headers.IndexOf("Mood Name");
        var currentMoodIdx = headers.IndexOf("Current Mood");
        var startingRankIdx = headers.IndexOf("Starting Rank Morning");
        var pastBedtimeIdx = headers.IndexOf("Past Bedtime");

        if (moodNameIdx < 0 || currentMoodIdx < 0 || startingRankIdx < 0)
        {
            Console.WriteLine("Warning: Moods.csv missing required columns.");
            return;
        }

        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var row = ParseCsvLine(lines[i]);
            if (row.Count <= Math.Max(moodNameIdx, Math.Max(currentMoodIdx, startingRankIdx))) continue;

            var moodName = row[moodNameIdx].Trim();
            if (string.IsNullOrEmpty(moodName)) continue;

            if (double.TryParse(row[currentMoodIdx], NumberStyles.Any, CultureInfo.InvariantCulture, out var currentMood) &&
                int.TryParse(row[startingRankIdx], out var startingRank))
            {
                var pastBedtime = pastBedtimeIdx >= 0 && row.Count > pastBedtimeIdx && 
                    row[pastBedtimeIdx].Trim().Equals("Y", StringComparison.OrdinalIgnoreCase);
                _moods[moodName] = new MoodRow(moodName, currentMood, startingRank, pastBedtime);
            }
        }
    }

    private void LoadActivities()
    {
        var csvPath = Path.Combine(_dataFolder, "Bobani Activities.csv");
        if (!File.Exists(csvPath))
        {
            Console.WriteLine($"Warning: Bobani Activities.csv not found at {csvPath}");
            return;
        }

        var lines = File.ReadAllLines(csvPath);
        if (lines.Length < 2) return;

        var headers = ParseCsvLine(lines[0]);
        var activityNameIdx = headers.IndexOf("Activity");
        var energyIdx = headers.IndexOf("Energy (pts|mult)");
        var notHangoverIdx = headers.IndexOf("Not Hangover (pts|mult)");
        var notBoredomIdx = headers.IndexOf("Not Boredom (pts|mult)");
        var notLonelinessIdx = headers.IndexOf("Not Loneliness (pts|mult)");
        var drunkIdx = headers.IndexOf("Drunk (pts|mult)");
        var highIdx = headers.IndexOf("High (pts|mult)");
        var satiaityIdx = headers.IndexOf("Satiaty");
        var enlightenmentIdx = headers.IndexOf("Enlightenment");
        var muThresholdIdx = headers.IndexOf("MU Threshold");
        var tvlIdx = headers.IndexOf("TVL");
        var tvhIdx = headers.IndexOf("TVH");
        var defaultedIdx = headers.IndexOf("Defaulted");
        var activityTypeIdx = headers.IndexOf("Activity Type");
        var durationActivityIdx = headers.IndexOf("Duration Activity?");
        var pastBedtimeIdx = headers.IndexOf("Past Bedtime");
        var recursionIdx = headers.IndexOf("Recursion");

        if (activityNameIdx < 0) return;

        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var row = ParseCsvLine(lines[i]);
            if (row.Count <= activityNameIdx || string.IsNullOrWhiteSpace(row[activityNameIdx])) continue;

            var activityName = row[activityNameIdx].Trim();
            var activity = new ActivityRow(
                ActivityName: activityName,
                EnergyPoints: ParseDouble(row, energyIdx),
                NotHangoverPoints: ParseDouble(row, notHangoverIdx),
                NotBoredomPoints: ParseDouble(row, notBoredomIdx),
                NotLonelinessPoints: ParseDouble(row, notLonelinessIdx),
                DrunkPoints: ParseDouble(row, drunkIdx),
                HighPoints: ParseDouble(row, highIdx),
                SatiaityPoints: ParseDouble(row, satiaityIdx),
                EnlightenmentPoints: ParseDouble(row, enlightenmentIdx),
                MuThreshold: ParseDoubleOrNull(row, muThresholdIdx),
                TimeVarianceLow: ParseDouble(row, tvlIdx),
                TimeVarianceHigh: ParseDouble(row, tvhIdx),
                Defaulted: defaultedIdx >= 0 && row.Count > defaultedIdx && row[defaultedIdx].Trim().Equals("Y", StringComparison.OrdinalIgnoreCase),
                ActivityType: activityTypeIdx >= 0 && row.Count > activityTypeIdx ? row[activityTypeIdx].Trim() : "",
                DurationActivity: durationActivityIdx >= 0 && row.Count > durationActivityIdx && row[durationActivityIdx].Trim().Equals("Y", StringComparison.OrdinalIgnoreCase),
                PastBedtime: pastBedtimeIdx >= 0 && row.Count > pastBedtimeIdx && row[pastBedtimeIdx].Trim().Equals("Y", StringComparison.OrdinalIgnoreCase),
                Recursion: recursionIdx >= 0 && row.Count > recursionIdx && row[recursionIdx].Trim().Equals("Y", StringComparison.OrdinalIgnoreCase)
            );
            _activities[activityName] = activity;
        }
    }

    private void LoadTimeRules()
    {
        var csvPath = Path.Combine(_dataFolder, "Activity Time Rule.csv");
        if (!File.Exists(csvPath)) return;

        var lines = File.ReadAllLines(csvPath);
        if (lines.Length < 2) return;

        var headers = ParseCsvLine(lines[0]);
        var activityIdx = headers.IndexOf("Activity");
        var tlbIdx = headers.IndexOf("Time Lower Bound (TLB)");
        var tubIdx = headers.IndexOf("Time Upper Bound (TUB)");
        var dayOverlapIdx = headers.IndexOf("Day Overlap?");

        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var row = ParseCsvLine(lines[i]);
            if (row.Count <= activityIdx || string.IsNullOrWhiteSpace(row[activityIdx])) continue;

            var activityName = row[activityIdx].Trim();
            var tlb = ParseTimeSpan(row, tlbIdx);
            var tub = ParseTimeSpan(row, tubIdx);
            var dayOverlap = dayOverlapIdx >= 0 && row.Count > dayOverlapIdx && 
                            row[dayOverlapIdx].Trim().Equals("y", StringComparison.OrdinalIgnoreCase);
            _timeRules[activityName] = new ActivityTimeRule(activityName, tlb, tub, dayOverlap);
        }
    }

    private void LoadAssetDependencies()
    {
        var csvPath = Path.Combine(_dataFolder, "Asset Dependencies.csv");
        if (!File.Exists(csvPath)) return;

        var lines = File.ReadAllLines(csvPath);
        if (lines.Length < 2) return;

        var headers = ParseCsvLine(lines[0]);
        var activityIdx = headers.IndexOf("Activity");
        var objectIdx = headers.IndexOf("Object");
        var parentObjectIdx = headers.IndexOf("Parent Object");
        var locationIdx = headers.IndexOf("Object Location");

        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var row = ParseCsvLine(lines[i]);
            if (row.Count <= activityIdx || string.IsNullOrWhiteSpace(row[activityIdx])) continue;

            var activityName = row[activityIdx].Trim();
            var dep = new AssetDependency(
                ActivityName: activityName,
                Object: objectIdx >= 0 && row.Count > objectIdx ? row[objectIdx].Trim() : "",
                ParentObject: parentObjectIdx >= 0 && row.Count > parentObjectIdx ? row[parentObjectIdx].Trim() : "",
                ObjectLocation: locationIdx >= 0 && row.Count > locationIdx ? row[locationIdx].Trim() : ""
            );

            if (!_assetDependencies.ContainsKey(activityName))
            {
                _assetDependencies[activityName] = new List<AssetDependency>();
            }
            _assetDependencies[activityName].Add(dep);
        }
    }

    private void LoadSecondOrderActivities()
    {
        var csvPath = Path.Combine(_dataFolder, "Second Order Activities.csv");
        if (!File.Exists(csvPath)) return;

        var lines = File.ReadAllLines(csvPath);
        if (lines.Length < 2) return;

        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            
            var values = ParseCsvLine(lines[i]);
            if (values.Count < 25) continue; // Expecting 25 columns with Likelihood

            try
            {
                // Parse Likelihood from column 24 (after Past Bedtime)
                double likelihood = ParseDouble(values, 24);
                // Ensure likelihood is between 0 and 1
                if (likelihood < 0) likelihood = 0;
                if (likelihood > 1) likelihood = 1;
                
                var secondOrder = new SecondOrderActivity(
                    ActivityName: values[0].Trim(),
                    EnergyPoints: ParseDouble(values, 1),
                    EnergyMultiplier: ParseDouble(values, 2),
                    NotHangoverPoints: ParseDouble(values, 3),
                    NotHangoverMultiplier: ParseDouble(values, 4),
                    NotBoredomPoints: ParseDouble(values, 5),
                    NotBoredomMultiplier: ParseDouble(values, 6),
                    NotLonelinessPoints: ParseDouble(values, 7),
                    NotLonelinessMultiplier: ParseDouble(values, 8),
                    DrunkPoints: ParseDouble(values, 9),
                    DrunkMultiplier: ParseDouble(values, 10),
                    HighPoints: ParseDouble(values, 11),
                    HighMultiplier: ParseDouble(values, 12),
                    SatiaityPoints: ParseDouble(values, 13),
                    SatiaityMultiplier: ParseDouble(values, 14),
                    EnlightenmentPoints: ParseDouble(values, 15),
                    EnlightenmentMultiplier: ParseDouble(values, 16),
                    MuThreshold: ParseDoubleOrNull(values, 17),
                    TimeVarianceLow: ParseDouble(values, 18),
                    TimeVarianceHigh: ParseDouble(values, 19),
                    Defaulted: values.Count > 20 && values[20].Trim().Equals("Y", StringComparison.OrdinalIgnoreCase),
                    ActivityType: values.Count > 21 ? values[21].Trim() : "",
                    AssociatedActivity: values.Count > 22 ? values[22].Trim() : "",
                    PastBedtime: values.Count > 23 && values[23].Trim().Equals("Y", StringComparison.OrdinalIgnoreCase),
                    Likelihood: likelihood
                );

                // Key by AssociatedActivity (the primary activity)
                var primaryActivity = secondOrder.AssociatedActivity;
                if (!string.IsNullOrEmpty(primaryActivity))
                {
                    if (!_secondOrderActivities.ContainsKey(primaryActivity))
                    {
                        _secondOrderActivities[primaryActivity] = new List<SecondOrderActivity>();
                    }
                    _secondOrderActivities[primaryActivity].Add(secondOrder);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error parsing second order activity row {i}: {ex.Message}");
            }
        }
    }

    private void LoadActivityRouting()
    {
        var csvPath = Path.Combine(_dataFolder, "Activity Routing.csv");
        if (!File.Exists(csvPath)) return;

        var lines = File.ReadAllLines(csvPath);
        if (lines.Length < 2) return;

        _activityRouting.Clear();

        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            
            var values = ParseCsvLine(lines[i]);
            if (values.Count < 6) continue; // Expecting: Bus Rule ID, Mood, Operator, Mood Score, Intended Activity, Routed Activity

            try
            {
                var routing = new ActivityRoutingRow(
                    BusRuleId: int.Parse(values[0].Trim()),
                    Mood: values[1].Trim(),
                    Operator: values[2].Trim(),
                    MoodScore: ParseDouble(values, 3),
                    IntendedActivity: values[4].Trim(),
                    RoutedActivity: values[5].Trim()
                );

                _activityRouting.Add(routing);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error parsing activity routing row {i}: {ex.Message}");
            }
        }
    }

    #endregion

    #region Get Methods (Read-Only Access)

    public ConcurrentDictionary<string, MoodRow> Moods => _moods;
    public List<MoodRow> GetMoodsList() => _moods.Values.ToList();
    
    public List<ActivityRow> GetActivitiesList() => _activities.Values.ToList();
    public ActivityRow? GetActivity(string activityName) => 
        _activities.TryGetValue(activityName, out var activity) ? activity : null;
    
    public List<ActivityTimeRule> GetTimeRulesList() => _timeRules.Values.ToList();
    public ActivityTimeRule? GetTimeRule(string activityName) => 
        _timeRules.TryGetValue(activityName, out var rule) ? rule : null;
    
    public List<AssetDependency> GetAssetDependenciesList() => 
        _assetDependencies.Values.SelectMany(list => list).ToList();
    public List<AssetDependency> GetAssetDependenciesForActivity(string activityName) => 
        _assetDependencies.TryGetValue(activityName, out var deps) ? deps : new List<AssetDependency>();
    
    public List<SecondOrderActivity> GetSecondOrderActivitiesList() => 
        _secondOrderActivities.Values.SelectMany(list => list).ToList();
    public List<SecondOrderActivity> GetSecondOrderActivitiesForPrimary(string primaryActivityName) => 
        _secondOrderActivities.TryGetValue(primaryActivityName, out var activities) ? activities : new List<SecondOrderActivity>();
    
    public List<ActivityRoutingRow> GetActivityRoutingList() => _activityRouting.ToList();

    #endregion

    #region Update Methods

    public bool UpdateMood(string moodName, double? currentMood = null, int? startingRank = null)
    {
        if (!_moods.TryGetValue(moodName, out var existing))
        {
            return false;
        }

        var updated = new MoodRow(
            moodName,
            currentMood ?? existing.CurrentMood,
            startingRank ?? existing.StartingRankMorning,
            existing.PastBedtime
        );
        _moods[moodName] = updated;
        SaveMoods();
        return true;
    }

    public bool UpdateActivity(ActivityRow activity)
    {
        _activities[activity.ActivityName] = activity;
        SaveActivities();
        return true;
    }

    public bool UpdateTimeRule(ActivityTimeRule rule)
    {
        _timeRules[rule.ActivityName] = rule;
        SaveTimeRules();
        return true;
    }

    public bool UpdateAssetDependency(AssetDependency dependency)
    {
        if (!_assetDependencies.ContainsKey(dependency.ActivityName))
        {
            _assetDependencies[dependency.ActivityName] = new List<AssetDependency>();
        }
        
        // Check if this exact dependency already exists (same Activity, Object, Parent Object, Location)
        var existingList = _assetDependencies[dependency.ActivityName];
        var existing = existingList.FirstOrDefault(d => 
            d.Object.Equals(dependency.Object, StringComparison.OrdinalIgnoreCase) &&
            d.ParentObject.Equals(dependency.ParentObject, StringComparison.OrdinalIgnoreCase) &&
            d.ObjectLocation.Equals(dependency.ObjectLocation, StringComparison.OrdinalIgnoreCase));
        
        if (existing != null)
        {
            // Update existing
            existingList.Remove(existing);
        }
        
        existingList.Add(dependency);
        SaveAssetDependencies();
        return true;
    }

    public bool RemoveAssetDependency(string activityName, string? objectName = null, string? parentObjectName = null, string? location = null)
    {
        if (!_assetDependencies.TryGetValue(activityName, out var list))
        {
            return false;
        }

        if (objectName == null && parentObjectName == null && location == null)
        {
            // Remove all dependencies for this activity
            _assetDependencies.Remove(activityName, out _);
        }
        else
        {
            // Remove specific dependency
            var toRemove = list.Where(d =>
                (objectName == null || d.Object.Equals(objectName, StringComparison.OrdinalIgnoreCase)) &&
                (parentObjectName == null || d.ParentObject.Equals(parentObjectName, StringComparison.OrdinalIgnoreCase)) &&
                (location == null || d.ObjectLocation.Equals(location, StringComparison.OrdinalIgnoreCase))
            ).ToList();
            
            foreach (var item in toRemove)
            {
                list.Remove(item);
            }
            
            if (list.Count == 0)
            {
                _assetDependencies.Remove(activityName, out _);
            }
        }
        
        SaveAssetDependencies();
        return true;
    }

    public bool UpdateSecondOrderActivity(SecondOrderActivity activity)
    {
        var primaryActivity = activity.AssociatedActivity;
        if (string.IsNullOrEmpty(primaryActivity))
        {
            return false;
        }

        if (!_secondOrderActivities.ContainsKey(primaryActivity))
        {
            _secondOrderActivities[primaryActivity] = new List<SecondOrderActivity>();
        }

        // Check if this exact activity already exists (same ActivityName and AssociatedActivity)
        var existingList = _secondOrderActivities[primaryActivity];
        var existing = existingList.FirstOrDefault(a => 
            a.ActivityName.Equals(activity.ActivityName, StringComparison.OrdinalIgnoreCase));
        
        if (existing != null)
        {
            // Update existing
            existingList.Remove(existing);
        }
        
        existingList.Add(activity);
        SaveSecondOrderActivities();
        return true;
    }

    public bool RemoveSecondOrderActivity(string activityName, string? associatedActivity = null)
    {
        if (associatedActivity == null)
        {
            // Remove from all primary activities
            var found = false;
            foreach (var kvp in _secondOrderActivities.ToList())
            {
                var removed = kvp.Value.RemoveAll(a => 
                    a.ActivityName.Equals(activityName, StringComparison.OrdinalIgnoreCase));
                if (removed > 0)
                {
                    found = true;
                    if (kvp.Value.Count == 0)
                    {
                        _secondOrderActivities.Remove(kvp.Key, out _);
                    }
                }
            }
            if (found)
            {
                SaveSecondOrderActivities();
            }
            return found;
        }
        else
        {
            // Remove from specific primary activity
            if (!_secondOrderActivities.TryGetValue(associatedActivity, out var list))
            {
                return false;
            }

            var removed = list.RemoveAll(a => 
                a.ActivityName.Equals(activityName, StringComparison.OrdinalIgnoreCase));
            
            if (list.Count == 0)
            {
                _secondOrderActivities.Remove(associatedActivity, out _);
            }
            
            if (removed > 0)
            {
                SaveSecondOrderActivities();
            }
            return removed > 0;
        }
    }

    #endregion

    #region Persistence Methods

    public void SaveMoods()
    {
        lock (_saveLock)
        {
            var csvPath = Path.Combine(_dataFolder, "Moods.csv");
            var sb = new StringBuilder();
            sb.AppendLine("Mood Name,Current Mood,Starting Rank Morning,Past Bedtime");
            
            foreach (var mood in _moods.Values.OrderBy(m => m.MoodName))
            {
                var pastBedtime = mood.PastBedtime ? "Y" : "N";
                sb.AppendLine($"{EscapeCsv(mood.MoodName)},{mood.CurrentMood.ToString(CultureInfo.InvariantCulture)},{mood.StartingRankMorning},{pastBedtime}");
            }
            
            File.WriteAllText(csvPath, sb.ToString(), Encoding.UTF8);
        }
    }

    public void SaveActivities()
    {
        lock (_saveLock)
        {
            var csvPath = Path.Combine(_dataFolder, "Bobani Activities.csv");
            var sb = new StringBuilder();
            sb.AppendLine("Activity,Energy (pts|mult),Not Hangover (pts|mult),Not Boredom (pts|mult),Not Loneliness (pts|mult),Drunk (pts|mult),High (pts|mult),Satiaty,Enlightenment,MU Threshold,TVL,TVH,Defaulted,Activity Type,Duration Activity?,Past Bedtime,Recursion");
            
            foreach (var activity in _activities.Values.OrderBy(a => a.ActivityName))
            {
                sb.AppendLine($"{EscapeCsv(activity.ActivityName)}," +
                    $"{activity.EnergyPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.NotHangoverPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.NotBoredomPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.NotLonelinessPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.DrunkPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.HighPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.SatiaityPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.EnlightenmentPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{(activity.MuThreshold.HasValue ? activity.MuThreshold.Value.ToString(CultureInfo.InvariantCulture) : "")}," +
                    $"{activity.TimeVarianceLow.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.TimeVarianceHigh.ToString(CultureInfo.InvariantCulture)}," +
                    $"{(activity.Defaulted ? "Y" : "N")}," +
                    $"{EscapeCsv(activity.ActivityType)}," +
                    $"{(activity.DurationActivity ? "Y" : "N")}," +
                    $"{(activity.PastBedtime ? "Y" : "N")}," +
                    $"{(activity.Recursion ? "Y" : "N")}");
            }
            
            File.WriteAllText(csvPath, sb.ToString(), Encoding.UTF8);
        }
    }

    public void SaveTimeRules()
    {
        lock (_saveLock)
        {
            var csvPath = Path.Combine(_dataFolder, "Activity Time Rule.csv");
            var sb = new StringBuilder();
            sb.AppendLine("Activity,Time Lower Bound (TLB),Time Upper Bound (TUB),Day Overlap?");
            
            foreach (var rule in _timeRules.Values.OrderBy(r => r.ActivityName))
            {
                var tlb = rule.TimeLowerBound.HasValue ? rule.TimeLowerBound.Value.ToString(@"hh\:mm") : "";
                var tub = rule.TimeUpperBound.HasValue ? rule.TimeUpperBound.Value.ToString(@"hh\:mm") : "";
                var dayOverlap = rule.DayOverlap ? "y" : "";
                sb.AppendLine($"{EscapeCsv(rule.ActivityName)},{tlb},{tub},{dayOverlap}");
            }
            
            File.WriteAllText(csvPath, sb.ToString(), Encoding.UTF8);
        }
    }

    public void SaveAssetDependencies()
    {
        lock (_saveLock)
        {
            var csvPath = Path.Combine(_dataFolder, "Asset Dependencies.csv");
            var sb = new StringBuilder();
            sb.AppendLine("Activity,Object,Parent Object,Object Location");
            
            // Flatten all dependencies and sort by Activity, then Object
            var allDeps = _assetDependencies.Values
                .SelectMany(list => list)
                .OrderBy(d => d.ActivityName)
                .ThenBy(d => d.Object)
                .ThenBy(d => d.ParentObject)
                .ThenBy(d => d.ObjectLocation);
            
            foreach (var dep in allDeps)
            {
                sb.AppendLine($"{EscapeCsv(dep.ActivityName)},{EscapeCsv(dep.Object)},{EscapeCsv(dep.ParentObject)},{EscapeCsv(dep.ObjectLocation)}");
            }
            
            File.WriteAllText(csvPath, sb.ToString(), Encoding.UTF8);
        }
    }

    public void SaveSecondOrderActivities()
    {
        lock (_saveLock)
        {
            var csvPath = Path.Combine(_dataFolder, "Second Order Activities.csv");
            var sb = new StringBuilder();
            sb.AppendLine("Activity,Energy (pts|mult),Energy M,Not Hangover (pts|mult),Not Hangover M,Not Boredom (pts|mult),Not Boredom M,Not Loneliness (pts|mult),Not Loneliness M,Drunk (pts|mult),Drunk M,High (pts|mult),High M,Satiaty,Satiaty M,Enlightenment,Enlightenment M,MU Threshold,Time Variance Low,Time Variance High,Defaulted,Activity Type,Associated Activity,Past Bedtime,Likelihood");
            
            // Flatten all second order activities and sort by AssociatedActivity, then ActivityName
            var allActivities = _secondOrderActivities.Values
                .SelectMany(list => list)
                .OrderBy(a => a.AssociatedActivity)
                .ThenBy(a => a.ActivityName);
            
            foreach (var activity in allActivities)
            {
                sb.AppendLine($"{EscapeCsv(activity.ActivityName)}," +
                    $"{activity.EnergyPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.EnergyMultiplier.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.NotHangoverPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.NotHangoverMultiplier.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.NotBoredomPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.NotBoredomMultiplier.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.NotLonelinessPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.NotLonelinessMultiplier.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.DrunkPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.DrunkMultiplier.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.HighPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.HighMultiplier.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.SatiaityPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.SatiaityMultiplier.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.EnlightenmentPoints.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.EnlightenmentMultiplier.ToString(CultureInfo.InvariantCulture)}," +
                    $"{(activity.MuThreshold.HasValue ? activity.MuThreshold.Value.ToString(CultureInfo.InvariantCulture) : "")}," +
                    $"{activity.TimeVarianceLow.ToString(CultureInfo.InvariantCulture)}," +
                    $"{activity.TimeVarianceHigh.ToString(CultureInfo.InvariantCulture)}," +
                    $"{(activity.Defaulted ? "Y" : "N")}," +
                    $"{EscapeCsv(activity.ActivityType)}," +
                    $"{EscapeCsv(activity.AssociatedActivity)}," +
                    $"{(activity.PastBedtime ? "Y" : "N")}," +
                    $"{activity.Likelihood.ToString(CultureInfo.InvariantCulture)}");
            }
            
            File.WriteAllText(csvPath, sb.ToString(), Encoding.UTF8);
        }
    }

    public void SaveAll()
    {
        SaveMoods();
        SaveActivities();
        SaveTimeRules();
        SaveAssetDependencies();
        SaveSecondOrderActivities();
    }

    #endregion

    #region Helper Methods

    private static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        foreach (var c in line)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == ',' && !inQuotes)
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        result.Add(current.ToString());
        return result;
    }

    private static double ParseDouble(List<string> row, int index)
    {
        if (index < 0 || index >= row.Count) return 0;
        if (double.TryParse(row[index], NumberStyles.Any, CultureInfo.InvariantCulture, out var value))
            return value;
        return 0;
    }

    private static double? ParseDoubleOrNull(List<string> row, int index)
    {
        if (index < 0 || index >= row.Count) return null;
        if (string.IsNullOrWhiteSpace(row[index])) return null;
        if (double.TryParse(row[index], NumberStyles.Any, CultureInfo.InvariantCulture, out var value))
            return value;
        return null;
    }

    private static TimeSpan? ParseTimeSpan(List<string> row, int index)
    {
        if (index < 0 || index >= row.Count) return null;
        if (string.IsNullOrWhiteSpace(row[index])) return null;
        
        var value = row[index].Trim();
        // Handle formats like "10:00 p.m." or "7:00 a.m."
        value = value.Replace(" a.m.", "").Replace(" p.m.", "");
        if (value.Contains("p.m.") || value.Contains("pm", StringComparison.OrdinalIgnoreCase))
        {
            value = value.Replace("p.m.", "").Replace("pm", "").Trim();
            if (TimeSpan.TryParse(value, out var ts))
            {
                if (ts.Hours < 12) ts = ts.Add(TimeSpan.FromHours(12));
                return ts;
            }
        }
        else if (TimeSpan.TryParse(value, out var ts))
        {
            return ts;
        }
        
        return null;
    }

    private static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.Contains(",") || value.Contains("\"") || value.Contains("\n"))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }
        return value;
    }

    #endregion
}
