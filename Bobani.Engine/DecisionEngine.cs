namespace Bobani.Engine;

public record MoodRow(
    string MoodName,
    double CurrentMood,
    int StartingRankMorning,
    bool PastBedtime
);

public record MoodSelectionResult(
    string SelectedMood,
    List<MoodRow> SortedMoodsLowToHigh,
    List<MoodRow> OutliersLow,
    List<MoodRow> TopOutlierCandidates,
    string SelectionMode, // "LOWEST", "LOWEST_BY_RANK", or "LOWEST_RANDOM"
    List<MoodRow> FilteredOutMoods, // Moods filtered out by past bedtime rule
    bool IsPastBedtimeWindow, // Whether current time is in past bedtime window (10 PM - 4:30 AM)
    Dictionary<string, object> Debug
);

public record ActivityRow(
    string ActivityName,
    double EnergyPoints,
    double NotHangoverPoints,
    double NotBoredomPoints,
    double NotLonelinessPoints,
    double DrunkPoints,
    double HighPoints,
    double SatiaityPoints,
    double EnlightenmentPoints,
    double? MuThreshold,
    double TimeVarianceLow,
    double TimeVarianceHigh,
    bool Defaulted,
    string ActivityType,
    bool DurationActivity,
    bool PastBedtime,
    bool Recursion // Y = can repeat, N = once per day
);

public record ActivityTimeRule(
    string ActivityName,
    TimeSpan? TimeLowerBound, // null means can happen anytime
    TimeSpan? TimeUpperBound,  // null means can happen anytime
    bool DayOverlap // true means range spans from lower bound's day to upper bound's day
);

public record ActivityFilterResult(
    string CurrentActivity,
    ActivityRow? CurrentActivityDetails,
    List<ActivityRow> ActivitiesAfterTimeRuleFilter,
    List<ActivityRow> ActivitiesAfterBedtimeFilter,
    List<ActivityRow> ActivitiesAfterRecursionFilter,
    List<ActivityRow> FinalAvailableActivities,
    DateTime CurrentTime,
    Dictionary<string, object> Debug
);

public record AssetDependency(
    string ActivityName,
    string Object,
    string ParentObject,
    string ObjectLocation
);

public record SecondOrderActivity(
    string ActivityName,
    double EnergyPoints,
    double EnergyMultiplier,
    double NotHangoverPoints,
    double NotHangoverMultiplier,
    double NotBoredomPoints,
    double NotBoredomMultiplier,
    double NotLonelinessPoints,
    double NotLonelinessMultiplier,
    double DrunkPoints,
    double DrunkMultiplier,
    double HighPoints,
    double HighMultiplier,
    double SatiaityPoints,
    double SatiaityMultiplier,
    double EnlightenmentPoints,
    double EnlightenmentMultiplier,
    double? MuThreshold,
    double TimeVarianceLow,
    double TimeVarianceHigh,
    bool Defaulted,
    string ActivityType,
    string AssociatedActivity,
    bool PastBedtime,
    double Likelihood
);

public record ActivityRoutingRow(
    int BusRuleId,
    string Mood,
    string Operator,
    double MoodScore,
    string IntendedActivity,
    string RoutedActivity
);

public record RoutingStep(
    string ActivityBeingChecked,
    int BusRuleId,
    List<(string Mood, string Operator, double Score, double CurrentMoodValue, bool Passed)> Conditions,
    bool AllConditionsPassed,
    string? RoutedToActivity
);

public record ActivityRoutingResult(
    string InitialActivity,
    string FinalActivity,
    bool WasRouted,
    List<RoutingStep> RoutingSteps,
    Dictionary<string, object> Debug
);

public record TieBreakingStep(
    string StepName, // "Step 1: Object", "Step 2: Location", "Step 3: All"
    List<ActivityRow> Activities,
    int ActivityCount,
    bool WasEvaluated, // Whether this step was reached
    bool HadTie, // Whether there were multiple activities requiring tie-breaking
    Dictionary<string, Dictionary<string, double>>? MoodScoresCrosstab,
    Dictionary<string, Dictionary<string, double>>? MoodIncreasesCrosstab,
    Dictionary<string, double>? TotalMoodIncreases
);

public record SecondOrderActivityResult(
    SecondOrderActivity OriginalActivity,
    string RoutedActivity, // Final activity after routing (may be same as OriginalActivity.ActivityName)
    ActivityRoutingResult? RoutingResult,
    List<SecondOrderActivity>? Candidates // Candidates that were filtered and considered
);

public record ActivitySelectionResult(
    string SelectedActivity,
    ActivityRow? SelectedActivityDetails,
    string? CurrentObject,
    string? CurrentParentObject,
    string? CurrentObjectLocation,
    List<ActivityRow> TiedActivities,
    string TieBreakingMethod, // "NONE", "OBJECT", "LOCATION", "ALL"
    Dictionary<string, Dictionary<string, double>>? InitialMoodScoresCrosstab, // All tied activities mood scores
    Dictionary<string, Dictionary<string, double>>? InitialMoodIncreasesCrosstab, // All tied activities mood increases
    Dictionary<string, double>? InitialTotalMoodIncreases, // All tied activities total increases
    TieBreakingStep? Step1Object, // Step 1: Activities at Object
    TieBreakingStep? Step2Location, // Step 2: Activities at Location
    TieBreakingStep? Step3All, // Step 3: All remaining activities
    ActivityRoutingResult? RoutingResult, // Activity routing result
    List<SecondOrderActivityResult>? SecondOrderActivityChain, // Chain of second order activities (recursive)
    Dictionary<string, object> Debug
);

public record ActivityDurationResult(
    string SelectedActivity,
    ActivityRow? SelectedActivityDetails,
    double? MuThreshold,
    double TimeVarianceLow,
    double TimeVarianceHigh,
    double LargestScore,
    int MuThresholdRoundedUp,
    double MeanMu,
    double TotalTimeHours, // Random time between (Mean MU - TVL) and (Mean MU + TVH) in hours
    ActivityTimeRule? TimeRule,
    TimeSpan? TimeLowerBound,
    TimeSpan? TimeUpperBound,
    DateTime TimeOfProcessing,
    double? TimeUpperBoundHoursFromNow, // TUB - Current Time in hours
    double FinalTimeHours,
    Dictionary<string, object> Debug
);

public class DecisionEngine
{
    private readonly Random _rng;

    public DecisionEngine(int seed)
    {
        _rng = new Random(seed);
    }

    // STEP 1 ONLY: mood selection
    // Simple logic: Sort by CurrentMood (lowest first), pick lowest.
    // If tie on CurrentMood, use StartingRankMorning (lower rank wins).
    // If ranking also tied, pick at random.
    public MoodSelectionResult SelectMood(List<MoodRow> moods, DateTime currentTime)
    {
        // Step 1b: Filter moods by past bedtime rule
        // If "Past Bedtime" is N, and time is between 10 PM and 4:30 AM the next day, exclude
        var currentTimeOfDay = currentTime.TimeOfDay;
        var bedtimeStart = TimeSpan.FromHours(22); // 10 PM
        var bedtimeEnd = new TimeSpan(4, 30, 0); // 4:30 AM
        
        // Check if current time is in the bedtime window (10 PM to 4:30 AM next day)
        // This spans midnight, so it's either >= 10 PM OR <= 4:30 AM
        bool isPastBedtimeWindow = currentTimeOfDay >= bedtimeStart || currentTimeOfDay <= bedtimeEnd;
        
        var filteredOutMoods = new List<MoodRow>();
        var availableMoods = new List<MoodRow>();
        
        foreach (var mood in moods)
        {
            // If Past Bedtime = N and we're in the bedtime window, exclude it
            if (!mood.PastBedtime && isPastBedtimeWindow)
            {
                filteredOutMoods.Add(mood);
            }
            else
            {
                availableMoods.Add(mood);
            }
        }
        
        // Ensure we have at least one mood available
        // If all moods were filtered out, use all moods (fallback)
        // But keep the filteredOutMoods list for UI display
        if (availableMoods.Count == 0)
        {
            availableMoods = new List<MoodRow>(moods);
            // Don't clear filteredOutMoods - keep it for UI display
        }
        
        // Sort moods by CurrentMood (lowest first), then by StartingRankMorning (lower rank first)
        var sorted = availableMoods
            .OrderBy(m => m.CurrentMood)
            .ThenBy(m => m.StartingRankMorning)
            .ToList();

        // Get the lowest CurrentMood value
        var lowestMoodValue = sorted[0].CurrentMood;

        // Find all moods with the lowest CurrentMood value
        var tiedMoods = sorted
            .Where(m => m.CurrentMood == lowestMoodValue)
            .ToList();

        MoodRow chosen;
        string selectionMode;

        if (tiedMoods.Count == 1)
        {
            // No tie - pick the lowest mood
            chosen = tiedMoods[0];
            selectionMode = "LOWEST";
        }
        else
        {
            // Tie on CurrentMood - check ranking
            var bestRank = tiedMoods.Min(m => m.StartingRankMorning);
            var rankTiedMoods = tiedMoods
                .Where(m => m.StartingRankMorning == bestRank)
                .ToList();

            if (rankTiedMoods.Count == 1)
            {
                // Tie broken by ranking
                chosen = rankTiedMoods[0];
                selectionMode = "LOWEST_BY_RANK";
            }
            else
            {
                // Both CurrentMood and ranking are tied - pick at random
                chosen = rankTiedMoods[_rng.Next(rankTiedMoods.Count)];
                selectionMode = "LOWEST_RANDOM";
            }
        }

            var debug = new Dictionary<string, object>
            {
            ["Step1"] = new {
                    SortedMoods = sorted.Select(x => new { x.MoodName, x.CurrentMood, x.StartingRankMorning, x.PastBedtime }),
                LowestMoodValue = lowestMoodValue,
                TiedMoods = tiedMoods.Select(x => new { x.MoodName, x.CurrentMood, x.StartingRankMorning, x.PastBedtime }),
                SelectedMood = chosen.MoodName,
                SelectionMode = selectionMode,
                IsPastBedtimeWindow = isPastBedtimeWindow,
                CurrentTimeOfDay = currentTimeOfDay.ToString(@"hh\:mm\:ss"),
                BedtimeStart = bedtimeStart.ToString(@"hh\:mm"),
                BedtimeEnd = bedtimeEnd.ToString(@"hh\:mm"),
                FilteredOutMoods = filteredOutMoods.Select(x => new { x.MoodName, x.PastBedtime }),
                AvailableMoodsCount = availableMoods.Count,
                AllMoodsPastBedtime = moods.Select(x => new { x.MoodName, x.PastBedtime })
                }
            };

            return new MoodSelectionResult(
                SelectedMood: chosen.MoodName,
                SortedMoodsLowToHigh: sorted,
            OutliersLow: new List<MoodRow>(), // Not used in simple logic
            TopOutlierCandidates: new List<MoodRow>(), // Not used in simple logic
            SelectionMode: selectionMode,
            FilteredOutMoods: filteredOutMoods,
            IsPastBedtimeWindow: isPastBedtimeWindow,
                Debug: debug
            );
        }

    /// <summary>
    /// Step 2 - Activity Filtering:
    /// Filters available activities based on time rules and bedtime restrictions.
    /// </summary>
    public ActivityFilterResult FilterActivities(
        string currentActivity,
        List<ActivityRow> allActivities,
        List<ActivityTimeRule> timeRules,
        DateTime currentTime,
        Func<string, DateTime, bool>? hasActivityBeenDoneToday = null)
    {
        // Default current activity if not set
        if (string.IsNullOrWhiteSpace(currentActivity))
        {
            currentActivity = "Moving In";
        }

        // Find current activity details
        var currentActivityDetails = allActivities.FirstOrDefault(a => 
            a.ActivityName.Equals(currentActivity, StringComparison.OrdinalIgnoreCase));

        // Step 1: Filter by time rules
        var activitiesAfterTimeRule = allActivities.Where(activity =>
        {
            var rule = timeRules.FirstOrDefault(r => 
                r.ActivityName.Equals(activity.ActivityName, StringComparison.OrdinalIgnoreCase));
            
            // If no rule, activity can happen anytime Bobani is awake
            if (rule == null || (rule.TimeLowerBound == null && rule.TimeUpperBound == null))
            {
                return true;
            }

            var currentTimeOfDay = currentTime.TimeOfDay;
            var lower = rule.TimeLowerBound ?? TimeSpan.Zero;
            var upper = rule.TimeUpperBound ?? TimeSpan.FromDays(1);

            // Handle time ranges based on Day Overlap flag
            if (rule.DayOverlap)
            {
                // Day Overlap = true: Range spans from lower bound's day to upper bound's day
                // This means: current time must be >= lower OR <= upper
                // Special case: if upper is 00:00 (midnight), treat it as end of day (24:00)
                if (upper == TimeSpan.Zero)
                {
                    // Upper is midnight, so range is from lower to end of day
                    return currentTimeOfDay >= lower;
                }
                else
                {
                    // Range spans midnight: current time must be >= lower OR <= upper
                    return currentTimeOfDay >= lower || currentTimeOfDay <= upper;
                }
            }
            else
            {
                // Day Overlap = false: Normal range within same day
                if (lower > upper)
                {
                    // This shouldn't happen without Day Overlap, but handle it anyway
                    return currentTimeOfDay >= lower || currentTimeOfDay <= upper;
                }
                else
                {
                    // Normal range: current time must be between lower and upper
                    return currentTimeOfDay >= lower && currentTimeOfDay <= upper;
                }
            }
        }).ToList();

        // Step 2: Filter by past bedtime (if between 10 PM and 7 AM)
        var bedtimeStart = new TimeSpan(22, 0, 0); // 10:00 PM
        var bedtimeEnd = new TimeSpan(7, 0, 0);   // 7:00 AM
        var currentTimeOfDay = currentTime.TimeOfDay;
        
        bool isPastBedtime = currentTimeOfDay >= bedtimeStart || currentTimeOfDay <= bedtimeEnd;

        var activitiesAfterBedtime = activitiesAfterTimeRule.Where(activity =>
        {
            // If past bedtime and activity has Past Bedtime = "N", filter it out
            if (isPastBedtime && !activity.PastBedtime)
            {
                return false;
            }
            return true;
        }).ToList();

        // Step 3: Filter by recursion (if Recursion = "N", activity can only be done once per day)
        var activitiesAfterRecursion = activitiesAfterBedtime.Where(activity =>
        {
            // If Recursion = "Y", activity can repeat (no filtering)
            if (activity.Recursion)
            {
                return true;
            }
            
            // If Recursion = "N", check if activity has been done today
            if (hasActivityBeenDoneToday != null && hasActivityBeenDoneToday(activity.ActivityName, currentTime))
            {
                return false; // Already done today, filter it out
            }
            
            return true; // Not done today, allow it
        }).ToList();

        var debug = new Dictionary<string, object>
        {
            ["Step2"] = new
            {
                CurrentActivity = currentActivity,
                CurrentTime = currentTime,
                IsPastBedtime = isPastBedtime,
                TotalActivities = allActivities.Count,
                AfterTimeRuleFilter = activitiesAfterTimeRule.Count,
                AfterBedtimeFilter = activitiesAfterBedtime.Count,
                AfterRecursionFilter = activitiesAfterRecursion.Count,
                FinalAvailable = activitiesAfterRecursion.Count
            }
        };

        return new ActivityFilterResult(
            CurrentActivity: currentActivity,
            CurrentActivityDetails: currentActivityDetails,
            ActivitiesAfterTimeRuleFilter: activitiesAfterTimeRule,
            ActivitiesAfterBedtimeFilter: activitiesAfterBedtime,
            ActivitiesAfterRecursionFilter: activitiesAfterRecursion,
            FinalAvailableActivities: activitiesAfterRecursion,
            CurrentTime: currentTime,
            Debug: debug
        );
    }

    /// <summary>
    /// Step 2d - Decision Making Algorithm:
    /// Selects an activity based on mood points, with tie-breaking logic.
    /// </summary>
    public ActivitySelectionResult SelectActivity(
        MoodSelectionResult moodResult,
        List<ActivityRow> availableActivities,
        List<AssetDependency> assetDependencies,
        List<SecondOrderActivity> secondOrderActivities,
        string currentActivity)
    {
        var selectedMood = moodResult.SelectedMood;
        
        // Get scores for each activity based on selected mood
        var scoredActivities = availableActivities.Select(activity =>
        {
            double score = GetActivityScoreForMood(activity, selectedMood);
            return new { Activity = activity, Score = score };
        }).ToList();

        // Find maximum score
        var maxScore = scoredActivities.Max(sa => sa.Score);
        var topActivities = scoredActivities.Where(sa => Math.Abs(sa.Score - maxScore) < 0.001).ToList();

        // Determine current object from asset dependencies
        var currentDependency = assetDependencies.FirstOrDefault(ad => 
            ad.ActivityName.Equals(currentActivity, StringComparison.OrdinalIgnoreCase));
        
        string? currentObject = currentDependency?.Object;
        string? currentParentObject = currentDependency?.ParentObject;
        string? currentObjectLocation = currentDependency?.ObjectLocation;

        // Always calculate initial crosstabs for all tied activities
        List<ActivityRow> tiedActivities = topActivities.Select(ta => ta.Activity).ToList();
        Dictionary<string, Dictionary<string, double>>? initialMoodScoresCrosstab = null;
        Dictionary<string, Dictionary<string, double>>? initialMoodIncreasesCrosstab = null;
        Dictionary<string, double>? initialTotalMoodIncreases = null;
        
        if (tiedActivities.Count > 1)
        {
            // Calculate initial crosstabs for all tied activities
            var initialResult = CalculateMoodCrosstabs(tiedActivities);
            initialMoodScoresCrosstab = initialResult.MoodScoresCrosstab;
            initialMoodIncreasesCrosstab = initialResult.MoodIncreasesCrosstab;
            initialTotalMoodIncreases = initialResult.TotalMoodIncreases;
        }

        ActivityRow selectedActivity;
        string tieBreakingMethod = "NONE";
        
        TieBreakingStep? step1Object = null;
        TieBreakingStep? step2Location = null;
        TieBreakingStep? step3All = null;

        // If no tie, select directly
        if (topActivities.Count == 1)
        {
            selectedActivity = topActivities[0].Activity;
        }
        else
        {
            // Handle tie
            // Step 1: Check Parent Object first (e.g., "Couch")
            var activitiesAtParentObject = tiedActivities.Where(activity =>
            {
                var dep = assetDependencies.FirstOrDefault(ad => 
                    ad.ActivityName.Equals(activity.ActivityName, StringComparison.OrdinalIgnoreCase));
                return dep != null && !string.IsNullOrEmpty(currentParentObject) && 
                       dep.ParentObject.Equals(currentParentObject, StringComparison.OrdinalIgnoreCase);
            }).ToList();

            step1Object = new TieBreakingStep(
                StepName: "Step 1: Check Parent Object",
                Activities: activitiesAtParentObject,
                ActivityCount: activitiesAtParentObject.Count,
                WasEvaluated: true,
                HadTie: activitiesAtParentObject.Count > 1,
                MoodScoresCrosstab: activitiesAtParentObject.Count > 1 ? CalculateMoodCrosstabs(activitiesAtParentObject).MoodScoresCrosstab : null,
                MoodIncreasesCrosstab: activitiesAtParentObject.Count > 1 ? CalculateMoodCrosstabs(activitiesAtParentObject).MoodIncreasesCrosstab : null,
                TotalMoodIncreases: activitiesAtParentObject.Count > 1 ? CalculateMoodCrosstabs(activitiesAtParentObject).TotalMoodIncreases : null
            );

            if (activitiesAtParentObject.Count > 0)
            {
                tieBreakingMethod = "OBJECT";
                if (activitiesAtParentObject.Count == 1)
                {
                    selectedActivity = activitiesAtParentObject[0];
                }
                else
                {
                    // Multiple activities at the same parent object - calculate mood increases
                    var result = BreakTieWithMoodIncreases(activitiesAtParentObject, availableActivities);
                    selectedActivity = result.SelectedActivity;
                }
                
                // Step 2 and Step 3 were not needed - create placeholders
                step2Location = new TieBreakingStep(
                    StepName: "Step 2: Check Location",
                    Activities: new List<ActivityRow>(),
                    ActivityCount: 0,
                    WasEvaluated: false,
                    HadTie: false,
                    MoodScoresCrosstab: null,
                    MoodIncreasesCrosstab: null,
                    TotalMoodIncreases: null
                );
                
                step3All = new TieBreakingStep(
                    StepName: "Step 3: Check All Remaining Activities",
                    Activities: new List<ActivityRow>(),
                    ActivityCount: 0,
                    WasEvaluated: false,
                    HadTie: false,
                    MoodScoresCrosstab: null,
                    MoodIncreasesCrosstab: null,
                    TotalMoodIncreases: null
                );
            }
            else
            {
                // Step 2: Check ObjectLocation (e.g., "Room")
                var activitiesInLocation = tiedActivities.Where(activity =>
                {
                    var dep = assetDependencies.FirstOrDefault(ad => 
                        ad.ActivityName.Equals(activity.ActivityName, StringComparison.OrdinalIgnoreCase));
                    return dep != null && !string.IsNullOrEmpty(currentObjectLocation) && 
                           dep.ObjectLocation.Equals(currentObjectLocation, StringComparison.OrdinalIgnoreCase);
                }).ToList();

                step2Location = new TieBreakingStep(
                    StepName: "Step 2: Check Location",
                    Activities: activitiesInLocation,
                    ActivityCount: activitiesInLocation.Count,
                    WasEvaluated: true,
                    HadTie: activitiesInLocation.Count > 1,
                    MoodScoresCrosstab: activitiesInLocation.Count > 1 ? CalculateMoodCrosstabs(activitiesInLocation).MoodScoresCrosstab : null,
                    MoodIncreasesCrosstab: activitiesInLocation.Count > 1 ? CalculateMoodCrosstabs(activitiesInLocation).MoodIncreasesCrosstab : null,
                    TotalMoodIncreases: activitiesInLocation.Count > 1 ? CalculateMoodCrosstabs(activitiesInLocation).TotalMoodIncreases : null
                );

                if (activitiesInLocation.Count > 0)
                {
                    tieBreakingMethod = "LOCATION";
                    if (activitiesInLocation.Count == 1)
                    {
                        selectedActivity = activitiesInLocation[0];
                    }
                    else
                    {
                        // Multiple activities in the same location - calculate mood increases
                        var result = BreakTieWithMoodIncreases(activitiesInLocation, availableActivities);
                        selectedActivity = result.SelectedActivity;
                    }
                    
                    // Step 3 was not needed - create placeholder
                    step3All = new TieBreakingStep(
                        StepName: "Step 3: Check All Remaining Activities",
                        Activities: new List<ActivityRow>(),
                        ActivityCount: 0,
                        WasEvaluated: false,
                        HadTie: false,
                        MoodScoresCrosstab: null,
                        MoodIncreasesCrosstab: null,
                        TotalMoodIncreases: null
                    );
                }
                else
                {
                    // Step 3: No activities at object or location - check all remaining tied activities
                    step3All = new TieBreakingStep(
                        StepName: "Step 3: Check All Remaining Activities",
                        Activities: tiedActivities,
                        ActivityCount: tiedActivities.Count,
                        WasEvaluated: true,
                        HadTie: tiedActivities.Count > 1,
                        MoodScoresCrosstab: tiedActivities.Count > 1 ? CalculateMoodCrosstabs(tiedActivities).MoodScoresCrosstab : null,
                        MoodIncreasesCrosstab: tiedActivities.Count > 1 ? CalculateMoodCrosstabs(tiedActivities).MoodIncreasesCrosstab : null,
                        TotalMoodIncreases: tiedActivities.Count > 1 ? CalculateMoodCrosstabs(tiedActivities).TotalMoodIncreases : null
                    );

                    if (tiedActivities.Count == 1)
                    {
                        selectedActivity = tiedActivities[0];
                        tieBreakingMethod = "ALL";
                    }
                    else
                    {
                        // Multiple activities - calculate mood increases to break tie
                        tieBreakingMethod = "ALL";
                        var result = BreakTieWithMoodIncreases(tiedActivities, availableActivities);
                        selectedActivity = result.SelectedActivity;
                    }
                }
            }
        }

        var debug = new Dictionary<string, object>
        {
            ["Step2d"] = new
            {
                SelectedMood = selectedMood,
                MaxScore = maxScore,
                TopActivitiesCount = topActivities.Count,
                TieBreakingMethod = tieBreakingMethod,
                CurrentObject = currentObject,
                CurrentParentObject = currentParentObject,
                CurrentObjectLocation = currentObjectLocation,
                SelectedActivity = selectedActivity.ActivityName
            }
        };

        return new ActivitySelectionResult(
            SelectedActivity: selectedActivity.ActivityName,
            SelectedActivityDetails: selectedActivity,
            CurrentObject: currentObject,
            CurrentParentObject: currentParentObject,
            CurrentObjectLocation: currentObjectLocation,
            TiedActivities: tiedActivities,
            TieBreakingMethod: tieBreakingMethod,
            InitialMoodScoresCrosstab: initialMoodScoresCrosstab,
            InitialMoodIncreasesCrosstab: initialMoodIncreasesCrosstab,
            InitialTotalMoodIncreases: initialTotalMoodIncreases,
            Step1Object: step1Object,
            Step2Location: step2Location,
            Step3All: step3All,
            RoutingResult: null, // Will be set after routing
            SecondOrderActivityChain: null, // Will be set after routing
            Debug: debug
        );
    }

    /// <summary>
    /// Step 2e - Activity Routing:
    /// Applies routing rules to redirect activities based on mood conditions.
    /// Recursively routes until no more routing rules apply.
    /// </summary>
    public ActivityRoutingResult ApplyActivityRouting(
        string initialActivity,
        List<ActivityRoutingRow> routingRules,
        List<MoodRow> moods,
        List<ActivityRow> allActivities)
    {
        var routingSteps = new List<RoutingStep>();
        string currentActivity = initialActivity;
        bool wasRouted = false;

        // Recursive routing loop
        while (true)
        {
            // Find all routing rules for the current activity
            var rulesForActivity = routingRules
                .Where(r => r.IntendedActivity.Equals(currentActivity, StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.BusRuleId) // Check rules in order by Bus Rule ID
            .ToList();

            // If no rules found, stop routing
            if (rulesForActivity.Count == 0)
            {
                break;
            }

            // Group rules by Bus Rule ID (all conditions for a rule must pass)
            var rulesByBusId = rulesForActivity.GroupBy(r => r.BusRuleId).ToList();

            bool foundMatchingRule = false;

            // Check each Bus Rule ID in order
            foreach (var busRuleGroup in rulesByBusId)
            {
                int busRuleId = busRuleGroup.Key;
                var conditions = busRuleGroup.ToList();

                // Evaluate all conditions for this Bus Rule ID
                var conditionResults = new List<(string Mood, string Operator, double Score, double CurrentMoodValue, bool Passed)>();

                bool allConditionsPassed = true;

                foreach (var condition in conditions)
                {
                    // Get current mood value
                    var mood = moods.FirstOrDefault(m => 
                        m.MoodName.Equals(condition.Mood, StringComparison.OrdinalIgnoreCase));
                    
                    double currentMoodValue = mood?.CurrentMood ?? 0;
                    bool conditionPassed = EvaluateCondition(currentMoodValue, condition.Operator, condition.MoodScore);

                    conditionResults.Add((
                        condition.Mood,
                        condition.Operator,
                        condition.MoodScore,
                        currentMoodValue,
                        conditionPassed
                    ));

                    if (!conditionPassed)
                    {
                        allConditionsPassed = false;
                    }
                }

                // Record this routing step
                var routingStep = new RoutingStep(
                    ActivityBeingChecked: currentActivity,
                    BusRuleId: busRuleId,
                    Conditions: conditionResults,
                    AllConditionsPassed: allConditionsPassed,
                    RoutedToActivity: allConditionsPassed ? conditions[0].RoutedActivity : null
                );

                routingSteps.Add(routingStep);

                // If all conditions passed, route to the new activity
                if (allConditionsPassed)
                {
                    string routedActivity = conditions[0].RoutedActivity;
                    
                    // Verify the routed activity exists in available activities
                    var routedActivityExists = allActivities.Any(a => 
                        a.ActivityName.Equals(routedActivity, StringComparison.OrdinalIgnoreCase));
                    
                    if (routedActivityExists)
                    {
                        currentActivity = routedActivity;
                        wasRouted = true;
                        foundMatchingRule = true;
                        break; // Exit the bus rule loop, continue with new activity
                    }
                    else
                    {
                        // Routed activity doesn't exist, stop routing
                        foundMatchingRule = false;
                        break;
                    }
                }
            }

            // If no matching rule was found, stop routing
            if (!foundMatchingRule)
            {
                break;
            }
        }

        var debug = new Dictionary<string, object>
        {
            ["Step2e"] = new
            {
                InitialActivity = initialActivity,
                FinalActivity = currentActivity,
                WasRouted = wasRouted,
                RoutingStepsCount = routingSteps.Count
            }
        };

        return new ActivityRoutingResult(
            InitialActivity: initialActivity,
            FinalActivity: currentActivity,
            WasRouted: wasRouted,
            RoutingSteps: routingSteps,
            Debug: debug
        );
    }

    private bool EvaluateCondition(double moodValue, string op, double score)
    {
        return op.Trim() switch
        {
            ">" => moodValue > score,
            ">=" => moodValue >= score,
            "<" => moodValue < score,
            "<=" => moodValue <= score,
            "==" => Math.Abs(moodValue - score) < 0.001,
            "!=" => Math.Abs(moodValue - score) >= 0.001,
            _ => false // Unknown operator, fail condition
        };
    }

    private (Dictionary<string, Dictionary<string, double>> MoodScoresCrosstab, 
        Dictionary<string, Dictionary<string, double>> MoodIncreasesCrosstab, 
        Dictionary<string, double> TotalMoodIncreases) CalculateMoodCrosstabs(
        List<ActivityRow> activities)
    {
        var moodNames = new[] { "Energy", "Hangover", "Boredom", "Loneliness", "Drunk", "High", "Satiaity", "Enlightenment" };
        
        // Build mood scores crosstab
        var moodScoresCrosstab = new Dictionary<string, Dictionary<string, double>>();
        foreach (var activity in activities)
        {
            moodScoresCrosstab[activity.ActivityName] = new Dictionary<string, double>
            {
                ["Energy"] = activity.EnergyPoints,
                ["Hangover"] = activity.NotHangoverPoints,
                ["Boredom"] = activity.NotBoredomPoints,
                ["Loneliness"] = activity.NotLonelinessPoints,
                ["Drunk"] = activity.DrunkPoints,
                ["High"] = activity.HighPoints,
                ["Satiaity"] = activity.SatiaityPoints,
                ["Enlightenment"] = activity.EnlightenmentPoints
            };
        }

        // Calculate mood increases: Only for positive mood scores (>= 0)
        // For positive scores: 10 - moodScore (capped at 10, minimum 0)
        // For negative scores: exclude (set to 0, don't add to sum)
        var moodIncreasesCrosstab = new Dictionary<string, Dictionary<string, double>>();
        foreach (var activity in activities)
        {
            var scores = moodScoresCrosstab[activity.ActivityName];
            moodIncreasesCrosstab[activity.ActivityName] = new Dictionary<string, double>();
            
            foreach (var moodName in moodNames)
            {
                var moodScore = scores[moodName];
                // Only calculate increase if mood score is positive (>= 0)
                if (moodScore >= 0)
                {
                    moodIncreasesCrosstab[activity.ActivityName][moodName] = Math.Max(0, Math.Min(10, 10 - moodScore));
                }
                else
                {
                    // Negative mood scores are excluded (set to 0, won't contribute to sum)
                    moodIncreasesCrosstab[activity.ActivityName][moodName] = 0;
                }
            }
        }

        // Sum all mood increases (only positive mood scores contribute)
        var totalMoodIncreases = new Dictionary<string, double>();
        foreach (var activity in activities)
        {
            var increases = moodIncreasesCrosstab[activity.ActivityName];
            // Sum only the values (positive mood scores will have values > 0, negative ones are 0)
            totalMoodIncreases[activity.ActivityName] = increases.Values.Sum();
        }

        return (moodScoresCrosstab, moodIncreasesCrosstab, totalMoodIncreases);
    }

    private (ActivityRow SelectedActivity, Dictionary<string, Dictionary<string, double>> MoodScoresCrosstab, 
        Dictionary<string, Dictionary<string, double>> MoodIncreasesCrosstab, 
        Dictionary<string, double> TotalMoodIncreases) BreakTieWithMoodIncreases(
        List<ActivityRow> tiedActivities, List<ActivityRow> allActivities)
    {
        // Use the shared calculation method
        var crosstabs = CalculateMoodCrosstabs(tiedActivities);

        // Select activity with highest total mood increase
        var maxIncrease = crosstabs.TotalMoodIncreases.Values.Max();
        var topCandidates = tiedActivities.Where(activity => 
            Math.Abs(crosstabs.TotalMoodIncreases[activity.ActivityName] - maxIncrease) < 0.001).ToList();
        
        var selected = topCandidates[_rng.Next(topCandidates.Count)];

        return (selected, crosstabs.MoodScoresCrosstab, crosstabs.MoodIncreasesCrosstab, crosstabs.TotalMoodIncreases);
    }

    private double GetActivityScoreForMood(ActivityRow activity, string moodName)
    {
        return moodName switch
        {
            "Energy" => activity.EnergyPoints,
            "Not Hangover" => activity.NotHangoverPoints,
            "Not Boredom" => activity.NotBoredomPoints,
            "Not Loneliness" => activity.NotLonelinessPoints,
            "Drunk" => activity.DrunkPoints,
            "High" => activity.HighPoints,
            "Satiaity" => activity.SatiaityPoints,
            "Enlightenment" => activity.EnlightenmentPoints,
            _ => 0
        };
    }

    /// <summary>
    /// Public method to build a recursive chain of second order activities.
    /// </summary>
    public List<SecondOrderActivityResult> BuildSecondOrderActivityChain(
        string associatedActivity,
        List<SecondOrderActivity> allSecondOrderActivities,
        List<ActivityTimeRule> timeRules,
        List<ActivityRoutingRow> routingRules,
        List<MoodRow> moods,
        List<ActivityRow> allActivities,
        DateTime currentTime)
    {
        return BuildSecondOrderActivityChainRecursive(
            associatedActivity,
            allSecondOrderActivities,
            timeRules,
            routingRules,
            moods,
            allActivities,
            currentTime,
            maxDepth: 10);
    }

    /// <summary>
    /// Recursively builds a chain of second order activities.
    /// For each activity in the chain:
    /// 1. Filters second order activities by time rules
    /// 2. Selects one based on likelihood
    /// 3. Applies activity routing
    /// 4. Recursively checks the routed activity for more second order activities
    /// </summary>
    private List<SecondOrderActivityResult> BuildSecondOrderActivityChainRecursive(
        string associatedActivity,
        List<SecondOrderActivity> allSecondOrderActivities,
        List<ActivityTimeRule> timeRules,
        List<ActivityRoutingRow> routingRules,
        List<MoodRow> moods,
        List<ActivityRow> allActivities,
        DateTime currentTime,
        int maxDepth = 10) // Prevent infinite recursion
    {
        var chain = new List<SecondOrderActivityResult>();
        
        if (maxDepth <= 0)
        {
            return chain; // Prevent infinite recursion
        }

        // Find all second order activities for this associated activity
        var candidates = allSecondOrderActivities
            .Where(soa => soa.AssociatedActivity.Equals(associatedActivity, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (candidates.Count == 0)
        {
            return chain; // No second order activities found
        }

        // Filter by time rules: Check if the second order activity itself is allowed at current time
        var timeFilteredCandidates = candidates.Where(candidate =>
        {
            // Find the second order activity in the activities list to check its time rules
            var activity = allActivities.FirstOrDefault(a => 
                a.ActivityName.Equals(candidate.ActivityName, StringComparison.OrdinalIgnoreCase));
            
            if (activity == null) return false; // Activity doesn't exist, filter out

            // Check time rules for this activity
            var rule = timeRules.FirstOrDefault(r => 
                r.ActivityName.Equals(candidate.ActivityName, StringComparison.OrdinalIgnoreCase));
            
            // If no rule, activity can happen anytime
            if (rule == null || (rule.TimeLowerBound == null && rule.TimeUpperBound == null))
            {
                return true;
            }

            var currentTimeOfDay = currentTime.TimeOfDay;
            var lower = rule.TimeLowerBound ?? TimeSpan.Zero;
            var upper = rule.TimeUpperBound ?? TimeSpan.FromDays(1);

            // Handle time ranges based on Day Overlap flag
            if (rule.DayOverlap)
            {
                if (upper == TimeSpan.Zero)
                {
                    return currentTimeOfDay >= lower;
                }
                else
                {
                    return currentTimeOfDay >= lower || currentTimeOfDay <= upper;
                }
            }
            else
            {
                if (lower > upper)
                {
                    return currentTimeOfDay >= lower || currentTimeOfDay <= upper;
                }
                else
                {
                    return currentTimeOfDay >= lower && currentTimeOfDay <= upper;
                }
            }
        }).ToList();

        if (timeFilteredCandidates.Count == 0)
        {
            return chain; // No candidates pass time filter
        }

        // Select one based on likelihood
        SecondOrderActivity? selected = null;
        foreach (var candidate in timeFilteredCandidates)
        {
            if (_rng.NextDouble() < candidate.Likelihood)
            {
                selected = candidate;
                break;
            }
        }

        if (selected == null)
        {
            return chain; // No activity was selected based on likelihood
        }

        // Apply Activity Routing to the selected second order activity
        var routingResult = ApplyActivityRouting(
            selected.ActivityName,
            routingRules,
            moods,
            allActivities);

        var routedActivity = routingResult.FinalActivity;

        // Add this second order activity to the chain
        chain.Add(new SecondOrderActivityResult(
            OriginalActivity: selected,
            RoutedActivity: routedActivity,
            RoutingResult: routingResult,
            Candidates: timeFilteredCandidates
        ));

        // Recursively check if the routed activity has its own second order activities
        var nextChain = BuildSecondOrderActivityChainRecursive(
            routedActivity,
            allSecondOrderActivities,
            timeRules,
            routingRules,
            moods,
            allActivities,
            currentTime,
            maxDepth - 1);

        // Append the recursive chain
        chain.AddRange(nextChain);

        return chain;
    }

    /// <summary>
    /// Step 3 - Determine Activity Duration:
    /// Calculates the duration of the selected activity based on MU Threshold, TVL, TVH, and time rules.
    /// </summary>
    public ActivityDurationResult CalculateActivityDuration(
        ActivityRow selectedActivity,
        List<ActivityTimeRule> timeRules,
        DateTime currentTime)
    {
        // Get activity fields
        var muThreshold = selectedActivity.MuThreshold;
        var tvl = selectedActivity.TimeVarianceLow;
        var tvh = selectedActivity.TimeVarianceHigh;

        // Special case: If MU Threshold is NA, assign 5 seconds (0.0014 hours)
        if (!muThreshold.HasValue)
        {
            const double fiveSecondsInHours = 0.0014; // 5 seconds = 0.0014 hours
            
            var debugNa = new Dictionary<string, object>
            {
                ["Step3"] = new
                {
                    SelectedActivity = selectedActivity.ActivityName,
                    MuThreshold = (double?)null,
                    TimeVarianceLow = "N/A",
                    TimeVarianceHigh = "N/A",
                    LargestScore = "N/A",
                    MuThresholdRoundedUp = "N/A",
                    MeanMu = "N/A",
                    TotalTimeHours = fiveSecondsInHours,
                    HasTimeRule = false,
                    TimeLowerBound = (string?)null,
                    TimeUpperBound = (string?)null,
                    TimeOfProcessing = currentTime,
                    TimeUpperBoundHoursFromNow = (double?)null,
                    FinalTimeHours = fiveSecondsInHours,
                    SpecialCase = "MU Threshold is NA - using 5 seconds"
                }
            };

            return new ActivityDurationResult(
                SelectedActivity: selectedActivity.ActivityName,
                SelectedActivityDetails: selectedActivity,
                MuThreshold: null,
                TimeVarianceLow: tvl, // Keep original value but will show as N/A in UI
                TimeVarianceHigh: tvh, // Keep original value but will show as N/A in UI
                LargestScore: 0, // Not used when MU Threshold is NA
                MuThresholdRoundedUp: 0, // Not used when MU Threshold is NA
                MeanMu: 0, // Not used when MU Threshold is NA
                TotalTimeHours: fiveSecondsInHours,
                TimeRule: null,
                TimeLowerBound: null,
                TimeUpperBound: null,
                TimeOfProcessing: currentTime,
                TimeUpperBoundHoursFromNow: null,
                FinalTimeHours: fiveSecondsInHours,
                Debug: debugNa
            );
        }

        // Find the largest score that can be gained from the activity (de-duplicate)
        var scores = new[]
        {
            selectedActivity.EnergyPoints,
            selectedActivity.NotHangoverPoints,
            selectedActivity.NotBoredomPoints,
            selectedActivity.NotLonelinessPoints,
            selectedActivity.DrunkPoints,
            selectedActivity.HighPoints,
            selectedActivity.SatiaityPoints,
            selectedActivity.EnlightenmentPoints
        };

        var largestScore = scores.Distinct().Max();

        // Calculate Mean MU (in hours)
        // Always round up MU Threshold to the next highest integer
        int muThresholdRoundedUp = (int)Math.Ceiling(muThreshold.Value);
        double meanMu = largestScore > 0 ? muThresholdRoundedUp / largestScore : 0;

        // Calculate Total Time (in hours): random between (Mean MU - TVL) and (Mean MU + TVH)
        double totalTimeHours = meanMu - tvl + (_rng.NextDouble() * (2 * tvh));
        double totalTimeHoursFinal = Math.Max(0, totalTimeHours);

        // Apply time rules
        var timeRule = timeRules.FirstOrDefault(r => 
            r.ActivityName.Equals(selectedActivity.ActivityName, StringComparison.OrdinalIgnoreCase));
        
        TimeSpan? timeLowerBound = timeRule?.TimeLowerBound;
        TimeSpan? timeUpperBound = timeRule?.TimeUpperBound;

        double finalTimeHours = totalTimeHoursFinal;
        double? timeUpperBoundHoursFromNow = null;

        if (timeUpperBound.HasValue)
        {
            // Calculate TUB - Current Time in hours
            var currentTimeOfDay = currentTime.TimeOfDay;
            var tubTimeOfDay = timeUpperBound.Value;

            // Handle case where TUB might be on the next day
            TimeSpan timeUntilTub;
            if (tubTimeOfDay > currentTimeOfDay)
            {
                timeUntilTub = tubTimeOfDay - currentTimeOfDay;
            }
            else
            {
                // TUB is tomorrow
                timeUntilTub = TimeSpan.FromDays(1) - currentTimeOfDay + tubTimeOfDay;
            }

            timeUpperBoundHoursFromNow = timeUntilTub.TotalHours;

            // If total time is greater than TUB minus Current Time, then Final Time is TUB minus Current Time
            if (totalTimeHoursFinal > timeUpperBoundHoursFromNow.Value)
            {
                finalTimeHours = timeUpperBoundHoursFromNow.Value;
            }
            // Otherwise, Final Time is Total Time (already set)
        }

        var debug = new Dictionary<string, object>
        {
            ["Step3"] = new
            {
                SelectedActivity = selectedActivity.ActivityName,
                MuThreshold = muThreshold,
                TimeVarianceLow = tvl,
                TimeVarianceHigh = tvh,
                LargestScore = largestScore,
                MuThresholdRoundedUp = muThresholdRoundedUp,
                MeanMu = meanMu,
                TotalTimeHours = totalTimeHoursFinal,
                HasTimeRule = timeRule != null,
                TimeLowerBound = timeLowerBound?.ToString(@"hh\:mm"),
                TimeUpperBound = timeUpperBound?.ToString(@"hh\:mm"),
                TimeOfProcessing = currentTime,
                TimeUpperBoundHoursFromNow = timeUpperBoundHoursFromNow,
                FinalTimeHours = finalTimeHours
            }
        };

        return new ActivityDurationResult(
            SelectedActivity: selectedActivity.ActivityName,
            SelectedActivityDetails: selectedActivity,
            MuThreshold: muThreshold,
            TimeVarianceLow: tvl,
            TimeVarianceHigh: tvh,
            LargestScore: largestScore,
            MuThresholdRoundedUp: muThresholdRoundedUp,
            MeanMu: meanMu,
            TotalTimeHours: totalTimeHoursFinal,
            TimeRule: timeRule,
            TimeLowerBound: timeLowerBound,
            TimeUpperBound: timeUpperBound,
            TimeOfProcessing: currentTime,
            TimeUpperBoundHoursFromNow: timeUpperBoundHoursFromNow,
            FinalTimeHours: finalTimeHours,
            Debug: debug
        );
    }
}
