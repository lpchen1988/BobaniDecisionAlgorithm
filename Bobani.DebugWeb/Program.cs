using System.Text;
using System.Collections.Concurrent;
using System.Globalization;
using Bobani.Engine;
using Bobani.DebugWeb;

var builder = WebApplication.CreateBuilder(args);

// Seeded engine so results are reproducible (change seed if you want variety)
builder.Services.AddSingleton(new DecisionEngine(seed: 12345));

// Initialize System Table Service (loads all CSV files)
var dataFolder = Path.Combine(Directory.GetCurrentDirectory(), "Data");
if (!Directory.Exists(dataFolder))
{
    dataFolder = Path.Combine(AppContext.BaseDirectory, "Data");
}
if (!Directory.Exists(dataFolder))
{
    dataFolder = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Data");
}

var systemTables = new SystemTableService(dataFolder);
builder.Services.AddSingleton(systemTables);

// Initialize Simulation Service (stores original mood values)
// Note: This must be created after systemTables is initialized
builder.Services.AddSingleton<SimulationService>(sp => new SimulationService(sp.GetRequiredService<SystemTableService>()));

// Initialize Daily Activity Tracker (tracks activities done per calendar day)
builder.Services.AddSingleton<DailyActivityTracker>();

// Isolated prototype simulator (no engine / CSV coupling)
builder.Services.AddSingleton<PrototypeSimulatorService>();

// Track current activity (default: "Moving In")
var currentActivityService = new ConcurrentDictionary<string, string> { ["current"] = "Moving In" };
builder.Services.AddSingleton<ConcurrentDictionary<string, string>>(currentActivityService);

var app = builder.Build();

// Get all moods (for editing)
app.MapGet("/api/moods", (SystemTableService systemTables) =>
{
    return Results.Ok(systemTables.GetMoodsList().OrderBy(m => m.MoodName).ToList());
});

// Update a mood's ranking (now persists to CSV)
app.MapPut("/api/moods/{moodName}/ranking", async (string moodName, HttpRequest request, SystemTableService systemTables) =>
{
    if (!systemTables.Moods.TryGetValue(moodName, out var existingMood))
    {
        return Results.NotFound($"Mood '{moodName}' not found");
    }

    using var reader = new StreamReader(request.Body);
    var body = await reader.ReadToEndAsync();
    if (!int.TryParse(body, out var ranking))
    {
        return Results.BadRequest("Invalid ranking value");
    }

    if (systemTables.UpdateMood(moodName, startingRank: ranking))
    {
        return Results.Ok(systemTables.Moods[moodName]);
    }
    return Results.NotFound($"Mood '{moodName}' not found");
});

// Get editable mood table page
app.MapGet("/edit-moods", () =>
{
    var html = RenderEditableMoodsTable();
    return Results.Content(html, "text/html");
});

// Helper method to apply mood changes from activity completion
static void ApplyActivityMoodChanges(ActivityRow activity, double durationHours, SystemTableService systemTables)
{
    if (durationHours <= 0) return;

    // Calculate total mood changes (points per hour × duration in hours)
    var energyChange = activity.EnergyPoints * durationHours;
    var notHangoverChange = activity.NotHangoverPoints * durationHours;
    var notBoredomChange = activity.NotBoredomPoints * durationHours;
    var notLonelinessChange = activity.NotLonelinessPoints * durationHours;
    var drunkChange = activity.DrunkPoints * durationHours;
    var highChange = activity.HighPoints * durationHours;
    var satiaityChange = activity.SatiaityPoints * durationHours;
    var enlightenmentChange = activity.EnlightenmentPoints * durationHours;

    // Apply changes to each mood (cap at 10, floor at 0)
    // Note: All moods are direct (0-10), no inversions. Lower score = more of the inverse state.
    foreach (var moodName in new[] { "Energy", "Not Hangover", "Not Boredom", "Not Loneliness", "Drunk", "High", "Satiaity", "Enlightenment" })
    {
        if (!systemTables.Moods.TryGetValue(moodName, out var currentMood))
            continue;

        double change = 0;
        switch (moodName)
        {
            case "Energy":
                change = energyChange;
                break;
            case "Not Hangover":
                // Direct application: Not Hangover points increase Not Hangover mood
                change = notHangoverChange;
                break;
            case "Not Boredom":
                // Direct application: Not Boredom points increase Not Boredom mood
                change = notBoredomChange;
                break;
            case "Not Loneliness":
                // Direct application: Not Loneliness points increase Not Loneliness mood
                change = notLonelinessChange;
                break;
            case "Drunk":
                change = drunkChange;
                break;
            case "High":
                change = highChange;
                break;
            case "Satiaity":
                change = satiaityChange;
                break;
            case "Enlightenment":
                change = enlightenmentChange;
                break;
        }

        // Calculate new mood value (cap at 10, floor at 0)
        var newMoodValue = Math.Max(0, Math.Min(10, currentMood.CurrentMood + change));
        
        // Update mood (preserve starting rank)
        systemTables.UpdateMood(moodName, currentMood: newMoodValue);
    }
}

// Human-readable report page
app.MapGet("/", (DecisionEngine engine, SystemTableService systemTables,
    ConcurrentDictionary<string, string> currentActivity, DailyActivityTracker activityTracker) =>
{
    var currentTime = DateTime.Now;
    var moodResult = engine.SelectMood(systemTables.GetMoodsList(), currentTime);
    var currentAct = currentActivity.GetValueOrDefault("current", "Moving In");
    var activities = systemTables.GetActivitiesList();
    var timeRules = systemTables.GetTimeRulesList();
    var assetDependencies = systemTables.GetAssetDependenciesList();
    var secondOrderActivities = systemTables.GetSecondOrderActivitiesList();
    var routingRules = systemTables.GetActivityRoutingList();
    var activityFilterResult = engine.FilterActivities(currentAct, activities, timeRules, currentTime, 
        (activityName, time) => activityTracker.HasActivityBeenDoneToday(activityName, time));
    var activitySelectionResult = engine.SelectActivity(moodResult, activityFilterResult.FinalAvailableActivities, 
        assetDependencies, secondOrderActivities, currentAct);
    
    // Apply Activity Routing (Step 2e) - between activity selection and second order activities
    var routingResult = engine.ApplyActivityRouting(
        activitySelectionResult.SelectedActivity,
        routingRules,
        systemTables.GetMoodsList(),
        activities);
    
    // Update activity selection result with routing
    var finalActivity = routingResult.FinalActivity;
    var finalActivityDetails = activities.FirstOrDefault(a => 
        a.ActivityName.Equals(finalActivity, StringComparison.OrdinalIgnoreCase));
    
    // Handle Second Order Activities recursively based on FINAL routed activity
    var secondOrderChain = engine.BuildSecondOrderActivityChain(
        finalActivity,
        secondOrderActivities,
        timeRules,
        routingRules,
        systemTables.GetMoodsList(),
        activities,
        currentTime);
    
    // Update activity selection result with routing and second order chain
    activitySelectionResult = activitySelectionResult with
    {
        SelectedActivity = finalActivity,
        SelectedActivityDetails = finalActivityDetails,
        RoutingResult = routingResult,
        SecondOrderActivityChain = secondOrderChain.Count > 0 ? secondOrderChain : null
    };
    
    var activityDurationResult = activitySelectionResult.SelectedActivityDetails != null
        ? engine.CalculateActivityDuration(activitySelectionResult.SelectedActivityDetails, timeRules, currentTime)
        : null;
    
    // Apply mood changes if activity and duration are available (temporary: immediate application for testing)
    if (activityDurationResult != null && activityDurationResult.SelectedActivityDetails != null)
    {
        ApplyActivityMoodChanges(activityDurationResult.SelectedActivityDetails, activityDurationResult.FinalTimeHours, systemTables);
    }
    
    var html = RenderReportHtml(moodResult, activityFilterResult, activitySelectionResult, activityDurationResult);
    return Results.Content(html, "text/html");
});

// Keep JSON endpoint for detailed debugging
app.MapGet("/step", (DecisionEngine engine, SystemTableService systemTables,
    ConcurrentDictionary<string, string> currentActivity, DailyActivityTracker activityTracker) =>
{
    var currentTime = DateTime.Now;
    var moodResult = engine.SelectMood(systemTables.GetMoodsList(), currentTime);
    var currentAct = currentActivity.GetValueOrDefault("current", "Moving In");
    var activities = systemTables.GetActivitiesList();
    var timeRules = systemTables.GetTimeRulesList();
    var assetDependencies = systemTables.GetAssetDependenciesList();
    var secondOrderActivities = systemTables.GetSecondOrderActivitiesList();
    var routingRules = systemTables.GetActivityRoutingList();
    var activityFilterResult = engine.FilterActivities(currentAct, activities, timeRules, currentTime,
        (activityName, time) => activityTracker.HasActivityBeenDoneToday(activityName, time));
    var activitySelectionResult = engine.SelectActivity(moodResult, activityFilterResult.FinalAvailableActivities, 
        assetDependencies, secondOrderActivities, currentAct);
    
    // Apply Activity Routing (Step 2e) - between activity selection and second order activities
    var routingResult = engine.ApplyActivityRouting(
        activitySelectionResult.SelectedActivity,
        routingRules,
        systemTables.GetMoodsList(),
        activities);
    
    // Update activity selection result with routing
    var finalActivity = routingResult.FinalActivity;
    var finalActivityDetails = activities.FirstOrDefault(a => 
        a.ActivityName.Equals(finalActivity, StringComparison.OrdinalIgnoreCase));
    
    // Handle Second Order Activities recursively based on FINAL routed activity
    var secondOrderChain = engine.BuildSecondOrderActivityChain(
        finalActivity,
        secondOrderActivities,
        timeRules,
        routingRules,
        systemTables.GetMoodsList(),
        activities,
        currentTime);
    
    // Update activity selection result with routing and second order chain
    activitySelectionResult = activitySelectionResult with
    {
        SelectedActivity = finalActivity,
        SelectedActivityDetails = finalActivityDetails,
        RoutingResult = routingResult,
        SecondOrderActivityChain = secondOrderChain.Count > 0 ? secondOrderChain : null
    };
    
    var activityDurationResult = activitySelectionResult.SelectedActivityDetails != null
        ? engine.CalculateActivityDuration(activitySelectionResult.SelectedActivityDetails, timeRules, currentTime)
        : null;
    
    // Apply mood changes if activity and duration are available (temporary: immediate application for testing)
    if (activityDurationResult != null && activityDurationResult.SelectedActivityDetails != null)
    {
        ApplyActivityMoodChanges(activityDurationResult.SelectedActivityDetails, activityDurationResult.FinalTimeHours, systemTables);
    }
    
    // Track the selected activity as completed for recursion filtering
    activityTracker.RecordActivity(finalActivity, currentTime);
    
    return Results.Ok(new { Mood = moodResult, ActivityFilter = activityFilterResult, ActivitySelection = activitySelectionResult, ActivityDuration = activityDurationResult });
});

app.MapGet("/tables", () =>
{
    // Load all CSV files from Data folder
    var dataFolder = Path.Combine(Directory.GetCurrentDirectory(), "Data");
    if (!Directory.Exists(dataFolder))
    {
        dataFolder = Path.Combine(AppContext.BaseDirectory, "Data");
    }
    if (!Directory.Exists(dataFolder))
    {
        dataFolder = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Data");
    }

    var csvFiles = new List<(string FileName, List<string> Headers, List<List<string>> Rows)>();
    
    if (Directory.Exists(dataFolder))
    {
        var csvFilePaths = Directory.GetFiles(dataFolder, "*.csv");
        foreach (var csvPath in csvFilePaths)
        {
            var fileName = Path.GetFileName(csvPath);
            var csvData = LoadCsvFile(csvPath);
            if (csvData.Headers.Count > 0)
            {
                csvFiles.Add((fileName, csvData.Headers, csvData.Rows));
            }
        }
    }

    // Generate HTML for each table
    var tablesHtml = new StringBuilder();
    foreach (var (fileName, headers, rows) in csvFiles)
    {
        // Add special class for wide tables that need horizontal scroll
        var isWideTable = fileName.Equals("Bobani Activities.csv", StringComparison.OrdinalIgnoreCase) ||
                          fileName.Equals("Second Order Activities.csv", StringComparison.OrdinalIgnoreCase);
        var tableWrapperClass = isWideTable ? "table-wrapper-wide" : "table-wrapper";
        
        tablesHtml.Append($@"
      <div class='card'>
        <h3>{Escape(fileName)}</h3>
        <div class='{tableWrapperClass}'>
          <table>
            <thead>
              <tr>");
        foreach (var header in headers)
        {
            tablesHtml.Append($"<th>{Escape(header)}</th>");
        }
        tablesHtml.Append($@"
              </tr>
            </thead>
            <tbody>");
        
        foreach (var row in rows)
        {
            tablesHtml.Append("<tr>");
            foreach (var cell in row)
            {
                tablesHtml.Append($"<td>{Escape(cell)}</td>");
            }
            // Fill empty cells if row is shorter than headers
            for (int i = row.Count; i < headers.Count; i++)
            {
                tablesHtml.Append("<td></td>");
            }
            tablesHtml.Append("</tr>");
        }
        
        tablesHtml.Append($@"
            </tbody>
          </table>
        </div>
      </div>");
    }

    var html = $@"
<!doctype html>
<html>
<head>
  <meta charset='utf-8' />
  <meta name='viewport' content='width=device-width, initial-scale=1' />
  <title>Tables</title>
  <style>
    body {{ font-family: ui-monospace, Menlo, Consolas, monospace; background:#0b0d12; color:#e9ecf1; padding:18px; }}
    a {{ color:#6ea8ff; }}
    .top {{ display:flex; align-items:center; justify-content:space-between; gap:12px; }}
    .btn {{ display:inline-block; padding:8px 10px; border-radius:12px; border:1px solid #232b3d; background:#1a2033; color:#e9ecf1; text-decoration:none; }}
    .btn:hover {{ border-color:#6ea8ff; }}
    .card {{ background:#121624; border:1px solid #232b3d; border-radius:14px; padding:14px; margin:12px 0; }}
    .table-wrapper {{ margin-top:10px; }}
    .table-wrapper-wide {{ margin-top:10px; overflow-x:auto; width:100%; }}
    table {{ width:100%; border-collapse:collapse; min-width:100%; }}
    th, td {{ text-align:left; padding:8px; border-bottom:1px solid #232b3d; white-space:nowrap; }}
    th {{ color:#a7b0c0; font-weight:600; }}
  </style>
</head>
<body>
  <div class='top'>
    <div>
      <h1 style='margin:0;'>Tables</h1>
    </div>
    <div>
      <a class='btn' href='/'>Debug Main</a>
    </div>
  </div>
  {tablesHtml}
</body>
</html>";
    return Results.Content(html, "text/html");
});

static (List<string> Headers, List<List<string>> Rows) LoadCsvFile(string filePath)
{
    var headers = new List<string>();
    var rows = new List<List<string>>();

    if (!File.Exists(filePath))
    {
        return (headers, rows);
    }

    var lines = File.ReadAllLines(filePath);
    if (lines.Length == 0) return (headers, rows);

    // Parse header
    headers = ParseCsvLine(lines[0]);

    // Parse rows
    for (int i = 1; i < lines.Length; i++)
    {
        if (string.IsNullOrWhiteSpace(lines[i])) continue;
        var row = ParseCsvLine(lines[i]);
        rows.Add(row);
    }

    return (headers, rows);
}

// Simulation endpoints
app.MapGet("/simulation", (SimulationService simulationService, SystemTableService systemTables) =>
{
    var history = simulationService.GetHistory();
    var moods = systemTables.GetMoodsList();
    
    var tableRows = new StringBuilder();
    if (history.Count == 0)
    {
        tableRows.Append("<tr><td colspan='8' class='muted' style='text-align:center;'>No simulation runs yet. Click 'Run Again' to start.</td></tr>");
    }
    else
    {
        foreach (var row in history)
        {
            tableRows.Append($@"
            <tr>
              <td><a href='#' class='decision-link' data-decision-id='{row.DecisionId}' style='color:#6ea8ff; cursor:pointer;'>{row.DecisionId}</a></td>
              <td>{row.Time:yyyy-MM-dd HH:mm:ss}</td>
              <td>{Escape(row.CurrentActivity)}</td>
              <td>{Escape(row.SelectedMood)}</td>
              <td>{Escape(row.ChosenActivity)}</td>
              <td>{(string.IsNullOrEmpty(row.SecondOrderActivity) ? "N/A" : Escape(row.SecondOrderActivity))}</td>
              <td>{row.ActivityDurationHours:0.##} hours</td>
              <td>{row.NewTime:yyyy-MM-dd HH:mm:ss}</td>
            </tr>");
        }
    }
    
    var html = $@"
<!doctype html>
<html>
<head>
  <meta charset='utf-8' />
  <meta name='viewport' content='width=device-width, initial-scale=1' />
  <title>Simulation</title>
  <style>
    body {{ font-family: ui-monospace, Menlo, Consolas, monospace; background:#0b0d12; color:#e9ecf1; padding:18px; }}
    a {{ color:#6ea8ff; text-decoration:none; }}
    .top {{ display:flex; align-items:center; justify-content:space-between; gap:12px; }}
    .btn {{ display:inline-block; padding:8px 10px; border-radius:12px; border:1px solid #232b3d; background:#1a2033; color:#e9ecf1; text-decoration:none; cursor:pointer; }}
    .btn:hover {{ border-color:#6ea8ff; }}
    .btn-danger {{ background:#aa3a3a; border-color:#aa3a3a; }}
    .btn-danger:hover {{ background:#cc4a4a; }}
    .card {{ background:#121624; border:1px solid #232b3d; border-radius:14px; padding:14px; margin:12px 0; }}
    table {{ width:100%; border-collapse:collapse; }}
    th, td {{ text-align:left; padding:8px; border-bottom:1px solid #232b3d; }}
    th {{ color:#a7b0c0; font-weight:600; }}
    .muted {{ color:#a7b0c0; }}
    .slideout {{ position:fixed; top:0; right:-600px; width:600px; height:100vh; background:#121624; border-left:1px solid #232b3d; overflow-y:auto; transition:right 0.3s ease; z-index:1000; padding:18px; }}
    .slideout.open {{ right:0; }}
    .slideout-overlay {{ position:fixed; top:0; left:0; width:100%; height:100%; background:rgba(0,0,0,0.5); z-index:999; display:none; }}
    .slideout-overlay.open {{ display:block; }}
    .slideout-header {{ display:flex; justify-content:space-between; align-items:center; margin-bottom:20px; }}
    .slideout-close {{ background:none; border:none; color:#e9ecf1; font-size:24px; cursor:pointer; padding:0; width:30px; height:30px; }}
    .slideout-close:hover {{ color:#6ea8ff; }}
    .table-wrapper-wide {{ overflow-x:auto; max-width:100%; }}
  </style>
  <script>
    function showDecisionDetails(decisionId) {{
      document.querySelector('#slideout h2').textContent = 'Decision Details';
      fetch(`/simulation/details/${{decisionId}}`)
        .then(response => response.text())
        .then(html => {{
          document.getElementById('slideout-content').innerHTML = html;
          document.getElementById('slideout').classList.add('open');
          document.getElementById('slideout-overlay').classList.add('open');
        }})
        .catch(err => console.error('Error loading details:', err));
    }}
    
    function showCurrentTables() {{
      document.querySelector('#slideout h2').textContent = 'Current Table Values';
      fetch(`/simulation/tables`)
        .then(response => response.text())
        .then(html => {{
          document.getElementById('slideout-content').innerHTML = html;
          document.getElementById('slideout').classList.add('open');
          document.getElementById('slideout-overlay').classList.add('open');
        }})
        .catch(err => console.error('Error loading tables:', err));
    }}
    
    function closeSlideout() {{
      document.getElementById('slideout').classList.remove('open');
      document.getElementById('slideout-overlay').classList.remove('open');
    }}
    
    document.addEventListener('DOMContentLoaded', function() {{
      document.querySelectorAll('.decision-link').forEach(link => {{
        link.addEventListener('click', function(e) {{
          e.preventDefault();
          const decisionId = this.getAttribute('data-decision-id');
          showDecisionDetails(decisionId);
        }});
      }});
      
      document.getElementById('slideout-overlay').addEventListener('click', closeSlideout);
    }});
  </script>
</head>
<body>
  <div id='slideout-overlay' class='slideout-overlay'></div>
  <div id='slideout' class='slideout'>
    <div class='slideout-header'>
      <h2 style='margin:0;'>Decision Details</h2>
      <button class='slideout-close' onclick='closeSlideout()'>&times;</button>
    </div>
    <div id='slideout-content'></div>
  </div>
  <div class='top'>
    <div>
      <h1 style='margin:0;'>Simulation</h1>
    </div>
    <div>
      <form method='post' action='/simulation/run' style='display:inline;'>
        <button type='submit' class='btn'>Run Again</button>
      </form>
      <form method='post' action='/simulation/restart' style='display:inline; margin-left:8px;'>
        <button type='submit' class='btn btn-danger'>Restart</button>
      </form>
      <button type='button' class='btn' onclick='showCurrentTables()' style='margin-left:8px;'>View Current Tables</button>
      <a class='btn' href='/' style='margin-left:8px;'>Debug Main</a>
      <a class='btn' href='/prototype' style='margin-left:8px;'>Prototype Simulator</a>
    </div>
  </div>
  
  <div class='card'>
    <h3>Current Mood Values</h3>
    <table>
      <thead>
        <tr>
          <th>Mood Name</th>
          <th>Current Mood</th>
          <th>Starting Rank Morning</th>
          <th>Past Bedtime</th>
        </tr>
      </thead>
      <tbody>
        {RenderMoodsTableRows(moods)}
      </tbody>
    </table>
  </div>
  
  <div class='card'>
    <h3>Simulation History</h3>
    <table>
      <thead>
        <tr>
          <th>Decision ID</th>
          <th>Time</th>
          <th>Current Activity</th>
          <th>Selected Mood</th>
          <th>Chosen Activity</th>
          <th>Second Order Activity</th>
          <th>Activity Duration</th>
          <th>New Time</th>
        </tr>
      </thead>
      <tbody>
        {tableRows}
      </tbody>
    </table>
  </div>
</body>
</html>";
    
    return Results.Content(html, "text/html");
});

app.MapGet("/simulation/tables", (SystemTableService systemTables) =>
{
    var moods = systemTables.GetMoodsList();
    var activities = systemTables.GetActivitiesList();
    var timeRules = systemTables.GetTimeRulesList();
    var secondOrderActivities = systemTables.GetSecondOrderActivitiesList();
    var routingRules = systemTables.GetActivityRoutingList();
    
    // Render Moods table
    var moodsTable = $@"
      <div class='card'>
        <h3>Moods (Current Values)</h3>
        <table>
          <thead>
            <tr>
              <th>Mood Name</th>
              <th>Current Mood</th>
              <th>Starting Rank Morning</th>
              <th>Past Bedtime</th>
            </tr>
          </thead>
          <tbody>";
    foreach (var mood in moods.OrderBy(m => m.MoodName))
    {
        moodsTable += $@"
            <tr>
              <td>{Escape(mood.MoodName)}</td>
              <td>{mood.CurrentMood:0.##}</td>
              <td>{mood.StartingRankMorning}</td>
              <td>{(mood.PastBedtime ? "Y" : "N")}</td>
            </tr>";
    }
    moodsTable += @"
          </tbody>
        </table>
      </div>";
    
    // Render Activities table
    var activitiesTable = $@"
      <div class='card'>
        <h3>Bobani Activities</h3>
        <div class='table-wrapper-wide'>
          <table>
            <thead>
              <tr>
                <th>Activity</th>
                <th>Energy</th>
                <th>Not Hangover</th>
                <th>Not Boredom</th>
                <th>Not Loneliness</th>
                <th>Drunk</th>
                <th>High</th>
                <th>Satiaty</th>
                <th>Enlightenment</th>
                <th>MU Threshold</th>
                <th>TVL</th>
                <th>TVH</th>
                <th>Defaulted</th>
                <th>Activity Type</th>
                <th>Duration Activity?</th>
                <th>Past Bedtime</th>
                <th>Recursion</th>
              </tr>
            </thead>
            <tbody>";
    foreach (var activity in activities.OrderBy(a => a.ActivityName))
    {
        activitiesTable += $@"
              <tr>
                <td>{Escape(activity.ActivityName)}</td>
                <td>{activity.EnergyPoints:0.##}</td>
                <td>{activity.NotHangoverPoints:0.##}</td>
                <td>{activity.NotBoredomPoints:0.##}</td>
                <td>{activity.NotLonelinessPoints:0.##}</td>
                <td>{activity.DrunkPoints:0.##}</td>
                <td>{activity.HighPoints:0.##}</td>
                <td>{activity.SatiaityPoints:0.##}</td>
                <td>{activity.EnlightenmentPoints:0.##}</td>
                <td>{(activity.MuThreshold.HasValue ? activity.MuThreshold.Value.ToString() : "NA")}</td>
                <td>{activity.TimeVarianceLow:0.##}</td>
                <td>{activity.TimeVarianceHigh:0.##}</td>
                <td>{(activity.Defaulted ? "Y" : "N")}</td>
                <td>{Escape(activity.ActivityType)}</td>
                <td>{(activity.DurationActivity ? "Y" : "N")}</td>
                <td>{(activity.PastBedtime ? "Y" : "N")}</td>
                <td>{(activity.Recursion ? "Y" : "N")}</td>
              </tr>";
    }
    activitiesTable += @"
            </tbody>
          </table>
        </div>
      </div>";
    
    // Render Time Rules table
    var timeRulesTable = $@"
      <div class='card'>
        <h3>Activity Time Rules</h3>
        <table>
          <thead>
            <tr>
              <th>Activity</th>
              <th>Time Lower Bound</th>
              <th>Time Upper Bound</th>
              <th>Day Overlap?</th>
            </tr>
          </thead>
          <tbody>";
    foreach (var rule in timeRules.OrderBy(r => r.ActivityName))
    {
        timeRulesTable += $@"
            <tr>
              <td>{Escape(rule.ActivityName)}</td>
              <td>{(rule.TimeLowerBound.HasValue ? rule.TimeLowerBound.Value.ToString(@"hh\:mm") : "Any")}</td>
              <td>{(rule.TimeUpperBound.HasValue ? rule.TimeUpperBound.Value.ToString(@"hh\:mm") : "Any")}</td>
              <td>{(rule.DayOverlap ? "Y" : "N")}</td>
            </tr>";
    }
    timeRulesTable += @"
          </tbody>
        </table>
      </div>";
    
    var html = $@"
  <div style='padding:10px;'>
    <h2 style='margin-top:0;'>Current Table Values</h2>
    <p class='muted'>These tables show the current state of all values during the simulation.</p>
    {moodsTable}
    {activitiesTable}
    {timeRulesTable}
  </div>";
    
    return Results.Content(html, "text/html");
});

app.MapPost("/simulation/run", (DecisionEngine engine, SystemTableService systemTables, SimulationService simulationService, DailyActivityTracker activityTracker) =>
{
    // Get the time for this simulation step
    var lastNewTime = simulationService.GetLastNewTime();
    var currentTime = lastNewTime ?? DateTime.Now; // Use last row's NewTime, or current time if first run
    
    // Get current activity (from last row, or default)
    var lastChosenActivity = simulationService.GetLastChosenActivity();
    var currentActivity = lastChosenActivity ?? "Moving In";
    
    // Run the decision algorithm
    var moodResult = engine.SelectMood(systemTables.GetMoodsList(), currentTime);
    var activities = systemTables.GetActivitiesList();
    var timeRules = systemTables.GetTimeRulesList();
    var assetDependencies = systemTables.GetAssetDependenciesList();
    var secondOrderActivities = systemTables.GetSecondOrderActivitiesList();
    var routingRules = systemTables.GetActivityRoutingList();
    
    var activityFilterResult = engine.FilterActivities(currentActivity, activities, timeRules, currentTime,
        (activityName, time) => activityTracker.HasActivityBeenDoneToday(activityName, time));
    var activitySelectionResult = engine.SelectActivity(moodResult, activityFilterResult.FinalAvailableActivities, 
        assetDependencies, secondOrderActivities, currentActivity);
    
    // Apply Activity Routing
    var routingResult = engine.ApplyActivityRouting(
        activitySelectionResult.SelectedActivity,
        routingRules,
        systemTables.GetMoodsList(),
        activities);
    
    var finalActivity = routingResult.FinalActivity;
    var finalActivityDetails = activities.FirstOrDefault(a => 
        a.ActivityName.Equals(finalActivity, StringComparison.OrdinalIgnoreCase));
    
    // Handle Second Order Activities recursively based on FINAL routed activity
    var secondOrderChain = engine.BuildSecondOrderActivityChain(
        finalActivity,
        secondOrderActivities,
        timeRules,
        routingRules,
        systemTables.GetMoodsList(),
        activities,
        currentTime);
    
    // Calculate activity duration
    var activityDurationResult = finalActivityDetails != null
        ? engine.CalculateActivityDuration(finalActivityDetails, timeRules, currentTime)
        : null;
    
    if (activityDurationResult == null || finalActivityDetails == null)
    {
        return Results.BadRequest("Could not calculate activity duration");
    }
    
    // Update moods based on activity duration
    ApplyActivityMoodChanges(finalActivityDetails, activityDurationResult.FinalTimeHours, systemTables);
    
    // Track the selected activity as completed for recursion filtering
    activityTracker.RecordActivity(finalActivity, currentTime);
    
    // Calculate new time
    var newTime = currentTime.AddHours(activityDurationResult.FinalTimeHours);
    
    // Update activity selection result with routing and second order chain
    activitySelectionResult = activitySelectionResult with
    {
        SelectedActivity = finalActivity,
        SelectedActivityDetails = finalActivityDetails,
        RoutingResult = routingResult,
        SecondOrderActivityChain = secondOrderChain.Count > 0 ? secondOrderChain : null
    };
    
    // Add row to simulation history
    var decisionId = simulationService.GetNextDecisionId();
    var simulationRow = new SimulationService.SimulationRow(
        DecisionId: decisionId,
        Time: currentTime,
        CurrentActivity: currentActivity,
        SelectedMood: moodResult.SelectedMood,
        ChosenActivity: finalActivity,
        SecondOrderActivity: secondOrderChain.Count > 0 ? string.Join(" → ", secondOrderChain.Select(so => so.RoutedActivity)) : null,
        ActivityDurationHours: activityDurationResult.FinalTimeHours,
        NewTime: newTime,
        MoodResult: moodResult,
        ActivityFilterResult: activityFilterResult,
        ActivitySelectionResult: activitySelectionResult,
        ActivityDurationResult: activityDurationResult
    );
    
    simulationService.AddRow(simulationRow);
    
    // Redirect back to simulation page
    return Results.Redirect("/simulation");
});

app.MapGet("/simulation/details/{decisionId}", (int decisionId, SimulationService simulationService) =>
{
    var history = simulationService.GetHistory();
    var row = history.FirstOrDefault(r => r.DecisionId == decisionId);
    
    if (row == null || row.MoodResult == null || row.ActivityFilterResult == null || 
        row.ActivitySelectionResult == null || row.ActivityDurationResult == null)
    {
        return Results.NotFound("Decision not found or details not available");
    }
    
    // Render the detailed report HTML (reuse the RenderReportHtml function)
    var fullHtml = RenderReportHtml(
        row.MoodResult,
        row.ActivityFilterResult,
        row.ActivitySelectionResult,
        row.ActivityDurationResult
    );
    
    // Extract just the body content (between <body> and </body> tags)
    var bodyStart = fullHtml.IndexOf("<body>");
    var bodyEnd = fullHtml.IndexOf("</body>");
    if (bodyStart >= 0 && bodyEnd > bodyStart)
    {
        var bodyContent = fullHtml.Substring(bodyStart + 6, bodyEnd - bodyStart - 6);
        return Results.Content(bodyContent, "text/html");
    }
    
    // Fallback: return full HTML if parsing fails
    return Results.Content(fullHtml, "text/html");
});

app.MapPost("/simulation/restart", (SystemTableService systemTables, SimulationService simulationService) =>
{
    // Clear simulation history
    simulationService.ClearHistory();
    
    // Restore original mood values
    var originalMoods = simulationService.GetOriginalMoods();
    foreach (var kvp in originalMoods)
    {
        systemTables.UpdateMood(kvp.Key, currentMood: kvp.Value);
    }
    
    // Redirect back to simulation page
    return Results.Redirect("/simulation");
});

// Prototype Simulator — isolated from DecisionEngine and main simulation
app.MapGet("/prototype", (PrototypeSimulatorService proto) =>
{
    var history = proto.GetHistory();
    var tableRows = new StringBuilder();
    if (history.Count == 0)
    {
        tableRows.Append("<tr><td colspan='4' class='muted' style='text-align:center;'>No steps yet. Click Run Again to advance one hour.</td></tr>");
    }
    else
    {
        foreach (var row in history)
        {
            tableRows.Append($@"
            <tr>
              <td>{row.StepId}</td>
              <td>{row.Time:yyyy-MM-dd HH:mm:ss}</td>
              <td>{Escape(row.Activity)}</td>
              <td>{(row.WasSleeping ? "Y" : "N")}</td>
            </tr>");
        }
    }

    var html = $@"
<!doctype html>
<html>
<head>
  <meta charset='utf-8' />
  <meta name='viewport' content='width=device-width, initial-scale=1' />
  <title>Prototype Simulator</title>
  <style>
    body {{ font-family: ui-monospace, Menlo, Consolas, monospace; background:#0b0d12; color:#e9ecf1; padding:18px; }}
    a {{ color:#6ea8ff; text-decoration:none; }}
    .top {{ display:flex; align-items:center; justify-content:space-between; gap:12px; flex-wrap:wrap; }}
    .btn {{ display:inline-block; padding:8px 10px; border-radius:12px; border:1px solid #232b3d; background:#1a2033; color:#e9ecf1; text-decoration:none; cursor:pointer; }}
    .btn:hover {{ border-color:#6ea8ff; }}
    .btn-danger {{ background:#aa3a3a; border-color:#aa3a3a; }}
    .btn-danger:hover {{ background:#cc4a4a; }}
    .card {{ background:#121624; border:1px solid #232b3d; border-radius:14px; padding:14px; margin:12px 0; }}
    table {{ width:100%; border-collapse:collapse; }}
    th, td {{ text-align:left; padding:8px; border-bottom:1px solid #232b3d; }}
    th {{ color:#a7b0c0; font-weight:600; }}
    .muted {{ color:#a7b0c0; }}
  </style>
</head>
<body>
  <div class='top'>
    <div>
      <h1 style='margin:0;'>Prototype Simulator</h1>
      <div class='muted'>Sleep 10:00 PM–8:00 AM. Awake: random among walking, jumping jacks, sitting, laying down, drinking. Each step advances simulated time by {proto.HoursPerStep:0.##} h.</div>
      <div class='muted' style='margin-top:6px;'>Next step uses simulated time: <strong>{proto.SimulatedNow:yyyy-MM-dd HH:mm:ss}</strong></div>
    </div>
    <div>
      <form method='post' action='/prototype/run' style='display:inline;'>
        <button type='submit' class='btn'>Run Again</button>
      </form>
      <form method='post' action='/prototype/restart' style='display:inline; margin-left:8px;'>
        <button type='submit' class='btn btn-danger'>Restart</button>
      </form>
      <a class='btn' href='/simulation' style='margin-left:8px;'>Main Simulation</a>
      <a class='btn' href='/' style='margin-left:8px;'>Debug Main</a>
    </div>
  </div>

  <div class='card'>
    <h3>History</h3>
    <table>
      <thead>
        <tr>
          <th>Step</th>
          <th>Time</th>
          <th>Activity</th>
          <th>Sleep window</th>
        </tr>
      </thead>
      <tbody>
        {tableRows}
      </tbody>
    </table>
  </div>
</body>
</html>";

    return Results.Content(html, "text/html");
});

app.MapPost("/prototype/run", (PrototypeSimulatorService proto) =>
{
    proto.RunStep();
    return Results.Redirect("/prototype");
});

app.MapPost("/prototype/restart", (PrototypeSimulatorService proto) =>
{
    proto.ClearHistory();
    return Results.Redirect("/prototype");
});

// Alternate URL so it is easy to open by name in the browser
app.MapGet("/prototype-simulator", () => Results.Redirect("/prototype"));

app.Run();

static string RenderReportHtml(MoodSelectionResult moodResult, ActivityFilterResult activityFilterResult, ActivitySelectionResult activitySelectionResult, ActivityDurationResult? activityDurationResult)
{
    string Row(MoodRow m) =>
        $"<tr><td>{Escape(m.MoodName)}</td><td>{m.CurrentMood:0.##}</td><td>{m.StartingRankMorning}</td><td>{(m.PastBedtime ? "Y" : "N")}</td></tr>";

    string Table(string title, List<MoodRow> rows)
    {
        if (rows.Count == 0)
            return $@"<div class='card'><h3>{title}</h3><div class='muted'>None</div></div>";

        var sb = new StringBuilder();
        sb.Append($@"<div class='card'><h3>{title}</h3><table><thead>
            <tr><th>Mood</th><th>Current Mood</th><th>Starting Rank (AM)</th><th>Past Bedtime</th></tr>
            </thead><tbody>");
        foreach (var m in rows) sb.Append(Row(m));
        sb.Append("</tbody></table></div>");
        return sb.ToString();
    }

    var pastBedtimeInfo = "";
    if (moodResult.IsPastBedtimeWindow)
    {
        pastBedtimeInfo = $@"
        <div style='margin-top:10px; padding:10px; background:#fff3cd; border-radius:5px; border:1px solid #ffc107;'>
          <b>Past Bedtime Window Active:</b> Current time is between 10:00 PM and 4:30 AM<br/>
          <b>Filtered Out Moods (Past Bedtime = N):</b> {moodResult.FilteredOutMoods.Count} mood(s)
          {(moodResult.FilteredOutMoods.Count > 0 ? $@"
          <table style='margin-top:5px;'><thead><tr><th>Mood Name</th><th>Current Mood</th><th>Past Bedtime</th></tr></thead><tbody>
          {string.Join("", moodResult.FilteredOutMoods.Select(m => $"<tr><td>{Escape(m.MoodName)}</td><td>{m.CurrentMood:0.##}</td><td>N</td></tr>"))}
          </tbody></table>" : "")}
        </div>";
    }
    else
    {
        pastBedtimeInfo = $@"
        <div style='margin-top:10px; padding:10px; background:#d1ecf1; border-radius:5px; border:1px solid #bee5eb;'>
          <b>Past Bedtime Window:</b> Not active (current time is between 4:30 AM and 10:00 PM)<br/>
          <b>All moods available for selection</b>
        </div>";
    }

    var moodSummary = $@"
      <div class='card'>
        <h3>Step 1: Mood Selection</h3>
        <div class='grid2'>
          <div><b>Selected Mood:</b> <span class='pill'>{Escape(moodResult.SelectedMood)}</span></div>
          <div><b>Selection Mode:</b> {Escape(moodResult.SelectionMode)}</div>
        </div>
        {pastBedtimeInfo}
        {Table("Sorted Moods (low → high)", moodResult.SortedMoodsLowToHigh)}
      </div>";


    // Step 2: Activity Section
    var currentActivityName = activityFilterResult.CurrentActivity;
    var currentActivityDetails = activityFilterResult.CurrentActivityDetails;
    
    string FormatActivityDetails(ActivityRow? activity)
    {
        if (activity == null) return "<div class='muted'>Activity not found in database</div>";
        
        return $@"
        <div class='grid2'>
          <div><b>Energy Points:</b> {activity.EnergyPoints}</div>
          <div><b>Not Hangover Points:</b> {activity.NotHangoverPoints}</div>
          <div><b>Not Boredom Points:</b> {activity.NotBoredomPoints}</div>
          <div><b>Not Loneliness Points:</b> {activity.NotLonelinessPoints}</div>
          <div><b>Drunk Points:</b> {activity.DrunkPoints}</div>
          <div><b>High Points:</b> {activity.HighPoints}</div>
          <div><b>Satiaity Points:</b> {activity.SatiaityPoints}</div>
          <div><b>Enlightenment Points:</b> {activity.EnlightenmentPoints}</div>
          <div><b>MU Threshold:</b> {(activity.MuThreshold.HasValue ? activity.MuThreshold.Value.ToString() : "N/A")}</div>
          <div><b>Time Variance Low:</b> {activity.TimeVarianceLow}</div>
          <div><b>Time Variance High:</b> {activity.TimeVarianceHigh}</div>
          <div><b>Defaulted:</b> {(activity.Defaulted ? "Y" : "N")}</div>
          <div><b>Activity Type:</b> {Escape(activity.ActivityType)}</div>
          <div><b>Duration Activity:</b> {(activity.DurationActivity ? "Y" : "N")}</div>
          <div><b>Past Bedtime:</b> {(activity.PastBedtime ? "Y" : "N")}</div>
        </div>";
    }

    string ActivityTable(string title, List<ActivityRow> activities)
    {
        if (activities.Count == 0)
            return $@"<div class='card'><h3>{title}</h3><div class='muted'>None</div></div>";

        var sb = new StringBuilder();
        sb.Append($@"<div class='card'><h3>{title}</h3><table><thead>
            <tr><th>Activity Name</th><th>Activity Type</th><th>Past Bedtime</th></tr>
            </thead><tbody>");
        foreach (var a in activities)
        {
            sb.Append($"<tr><td>{Escape(a.ActivityName)}</td><td>{Escape(a.ActivityType)}</td><td>{(a.PastBedtime ? "Y" : "N")}</td></tr>");
        }
        sb.Append("</tbody></table></div>");
        return sb.ToString();
    }

    var activityFilterSummary = $@"
      <div class='card'>
        <h3>Step 2a-c: Activity Filtering</h3>
        <div class='grid2'>
          <div><b>Current Activity:</b> <span class='pill'>{Escape(currentActivityName)}</span></div>
          <div><b>Current Time:</b> {activityFilterResult.CurrentTime:yyyy-MM-dd HH:mm:ss}</div>
        </div>
        {FormatActivityDetails(currentActivityDetails)}
      </div>";

    var activityFilterExplanation = $@"
      <div class='callout'>
        <b>Activity Filtering Process:</b><br/>
        • After Time Rule Filter: {activityFilterResult.ActivitiesAfterTimeRuleFilter.Count} activities<br/>
        • After Bedtime Filter: {activityFilterResult.ActivitiesAfterBedtimeFilter.Count} activities<br/>
        • After Recursion Filter: {activityFilterResult.ActivitiesAfterRecursionFilter.Count} activities<br/>
        • Final Available: {activityFilterResult.FinalAvailableActivities.Count} activities
      </div>";

    // Step 2d: Decision Making Algorithm
    var selectedActivityName = activitySelectionResult.SelectedActivity;
    var selectedActivityDetails = activitySelectionResult.SelectedActivityDetails;
    
    string FormatCrosstab(string title, Dictionary<string, Dictionary<string, double>> crosstab, List<string> moodNames)
    {
        if (crosstab == null || crosstab.Count == 0)
            return $@"<div class='card'><h3>{title}</h3><div class='muted'>N/A</div></div>";

        var sb = new StringBuilder();
        sb.Append($@"<div class='card'><h3>{title}</h3><table><thead><tr><th>Activity</th>");
        foreach (var mood in moodNames)
        {
            sb.Append($"<th>{Escape(mood)}</th>");
        }
        sb.Append("</tr></thead><tbody>");
        
        foreach (var kvp in crosstab)
        {
            sb.Append($"<tr><td>{Escape(kvp.Key)}</td>");
            foreach (var mood in moodNames)
            {
                var value = kvp.Value.ContainsKey(mood) ? kvp.Value[mood] : 0;
                sb.Append($"<td>{value:0.##}</td>");
            }
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table></div>");
        return sb.ToString();
    }

    string FormatTotalIncreases(Dictionary<string, double>? totals)
    {
        if (totals == null || totals.Count == 0)
            return "";

        var sb = new StringBuilder();
        sb.Append("<div class='grid2'>");
        foreach (var kvp in totals.OrderByDescending(t => t.Value))
        {
            sb.Append($"<div><b>{Escape(kvp.Key)}:</b> {kvp.Value:0.##}</div>");
        }
        sb.Append("</div>");
        return sb.ToString();
    }

    var decisionAlgorithmSection = $@"
      <div class='card'>
        <h3>Step 2d: Decision Making Algorithm</h3>
        <div class='grid2'>
          <div><b>Selected Activity:</b> <span class='pill'>{Escape(selectedActivityName)}</span></div>
          <div><b>Tie Breaking Method:</b> {Escape(activitySelectionResult.TieBreakingMethod)}</div>
        </div>
        {(activitySelectionResult.CurrentObject != null ? $@"
        <div class='grid2' style='margin-top:10px;'>
          <div><b>Current Object:</b> {Escape(activitySelectionResult.CurrentObject)}</div>
          <div><b>Current Activity:</b> {Escape(currentActivityName)}</div>
          <div><b>Parent Object:</b> {Escape(activitySelectionResult.CurrentParentObject ?? "N/A")}</div>
          <div><b>Object Location:</b> {Escape(activitySelectionResult.CurrentObjectLocation ?? "N/A")}</div>
        </div>" : "")}
      </div>";

    var moodNames = new[] { "Energy", "Not Hangover", "Not Boredom", "Not Loneliness", "Drunk", "High", "Satiaity", "Enlightenment" };
    
    // Always show initial tied activities crosstabs if there were ties
    string initialTieSection = "";
    if (activitySelectionResult.TiedActivities.Count > 1)
    {
        initialTieSection = $@"
      <div class='card'>
        <h3>Initial Tied Activities (All Activities with Max Score)</h3>
        <div><b>Tied Activities ({activitySelectionResult.TiedActivities.Count}):</b> {string.Join(", ", activitySelectionResult.TiedActivities.Select(a => a.ActivityName))}</div>
        {(activitySelectionResult.InitialMoodScoresCrosstab != null ? FormatCrosstab("Mood Scores for Tied Activities", activitySelectionResult.InitialMoodScoresCrosstab, moodNames.ToList()) : "")}
        {(activitySelectionResult.InitialMoodIncreasesCrosstab != null ? FormatCrosstab("Mood Increases (capped at 10) for Tied Activities", activitySelectionResult.InitialMoodIncreasesCrosstab, moodNames.ToList()) : "")}
        {(activitySelectionResult.InitialTotalMoodIncreases != null ? $@"
        <div class='card' style='margin-top:10px;'>
          <h3>Total Mood Increases for Tied Activities</h3>
          {FormatTotalIncreases(activitySelectionResult.InitialTotalMoodIncreases)}
        </div>
        " : "")}
      </div>";
    }
    
    // Show tie-breaking steps
    string FormatTieBreakingStep(TieBreakingStep? step)
    {
        if (step == null) return "";
        
        var result = new StringBuilder();
        result.Append($@"
      <div class='card'>
        <h3>{step.StepName}</h3>");
        
        if (!step.WasEvaluated)
        {
            result.Append($@"
        <div class='muted' style='margin-top:10px;'>This step was not needed. Previous step found activities.</div>");
        }
        else
        {
            result.Append($@"
        <div class='grid2'>
          <div><b>Activities Found:</b> {step.ActivityCount}</div>
          <div><b>Had Tie:</b> {(step.HadTie ? "Yes" : "No")}</div>
        </div>");
            
            if (step.ActivityCount > 0)
            {
                result.Append($@"
        <div style='margin-top:10px;'><b>Activities:</b> {string.Join(", ", step.Activities.Select(a => a.ActivityName))}</div>");
            }
            
            if (step.HadTie && step.MoodScoresCrosstab != null)
            {
                result.Append(FormatCrosstab("Mood Scores", step.MoodScoresCrosstab, moodNames.ToList()));
            }
            
            if (step.HadTie && step.MoodIncreasesCrosstab != null)
            {
                result.Append(FormatCrosstab("Mood Increases (capped at 10)", step.MoodIncreasesCrosstab, moodNames.ToList()));
            }
            
            if (step.HadTie && step.TotalMoodIncreases != null)
            {
                result.Append($@"
        <div class='card' style='margin-top:10px;'>
          <h3>Total Mood Increases</h3>
          {FormatTotalIncreases(step.TotalMoodIncreases)}
        </div>");
            }
            
            if (step.ActivityCount == 0)
            {
                result.Append($@"
        <div class='muted' style='margin-top:10px;'>No activities found at this step. Proceeding to next step.</div>");
            }
        }
        
        result.Append("</div>");
        return result.ToString();
    }
    
    var tieBreakingSection = $@"
      {FormatTieBreakingStep(activitySelectionResult.Step1Object)}
      {FormatTieBreakingStep(activitySelectionResult.Step2Location)}
      {FormatTieBreakingStep(activitySelectionResult.Step3All)}";

    // Activity Routing Section
    string routingSection = "";
    if (activitySelectionResult.RoutingResult != null)
    {
        var routing = activitySelectionResult.RoutingResult;
        var routingStepsHtml = new StringBuilder();
        
        if (routing.RoutingSteps.Count > 0)
        {
            foreach (var step in routing.RoutingSteps)
            {
                routingStepsHtml.Append($@"
        <div class='card' style='margin-top:10px;'>
          <h4>Checking: {Escape(step.ActivityBeingChecked)} (Bus Rule ID: {step.BusRuleId})</h4>
          <table><thead><tr><th>Mood</th><th>Operator</th><th>Score</th><th>Current Mood Value</th><th>Passed</th></tr></thead><tbody>");
                
                foreach (var condition in step.Conditions)
                {
                    routingStepsHtml.Append($@"
            <tr>
              <td>{Escape(condition.Mood)}</td>
              <td>{Escape(condition.Operator)}</td>
              <td>{condition.Score:0.##}</td>
              <td>{condition.CurrentMoodValue:0.##}</td>
              <td>{(condition.Passed ? "✓ Yes" : "✗ No")}</td>
            </tr>");
                }
                
                routingStepsHtml.Append("</tbody></table>");
                
                if (step.AllConditionsPassed && step.RoutedToActivity != null)
                {
                    routingStepsHtml.Append($@"
          <div style='margin-top:10px;'><b>All conditions passed → Routed to:</b> <span class='pill'>{Escape(step.RoutedToActivity)}</span></div>");
                }
                else
                {
                    routingStepsHtml.Append($@"
          <div style='margin-top:10px;'><b>Conditions not met → No routing</b></div>");
                }
                
                routingStepsHtml.Append("</div>");
            }
        }
        
        routingSection = $@"
      <div class='card'>
        <h3>Activity Routing</h3>
        <div class='grid2'>
          <div><b>Intended Activity:</b> {(routing.WasRouted || routing.RoutingSteps.Count > 0 ? "Y" : "N")}</div>
          <div><b>Initial Activity:</b> <span class='pill'>{Escape(routing.InitialActivity)}</span></div>
        </div>
        {routingStepsHtml}
        <div style='margin-top:10px;'><b>Final Selected Activity:</b> <span class='pill'>{Escape(routing.FinalActivity)}</span></div>
      </div>";
    }
    else
    {
        routingSection = $@"
      <div class='card'>
        <h3>Activity Routing</h3>
        <div><b>Intended Activity:</b> N</div>
        <div class='muted' style='margin-top:10px;'>Selected activity is not in Activity Routing table.</div>
      </div>";
    }

    var secondOrderSection = "";
    if (activitySelectionResult.SecondOrderActivityChain != null && activitySelectionResult.SecondOrderActivityChain.Count > 0)
    {
        var chainItems = new List<string>();
        for (int i = 0; i < activitySelectionResult.SecondOrderActivityChain.Count; i++)
        {
            var soResult = activitySelectionResult.SecondOrderActivityChain[i];
            var wasRouted = soResult.RoutingResult != null && soResult.RoutingResult.WasRouted;
            var candidatesHtml = soResult.Candidates != null && soResult.Candidates.Count > 0
                ? $@"<div style='margin-top:5px;'><b>Candidates (filtered by time rules):</b>
                    <table style='margin-top:5px;'><thead><tr><th>Activity</th><th>Likelihood</th></tr></thead><tbody>
                    {string.Join("", soResult.Candidates.Select(soa => 
                        $"<tr><td>{Escape(soa.ActivityName)}</td><td>{(soa.Likelihood * 100):0.##}%</td></tr>"))}
                    </tbody></table></div>"
                : "";
            
            chainItems.Add($@"
            <div style='border:1px solid #ddd; padding:10px; margin-bottom:10px; border-radius:5px;'>
              <div><b>Second Order Activity #{i + 1}:</b></div>
              <div style='margin-top:5px;'><b>Original Selected:</b> <span class='pill'>{Escape(soResult.OriginalActivity.ActivityName)}</span></div>
              <div style='margin-top:5px;'><b>After Routing:</b> <span class='pill'>{Escape(soResult.RoutedActivity)}</span> {(wasRouted ? "<span style='color:orange;'>(routed)</span>" : "<span style='color:gray;'>(no routing)</span>")}</div>
              {candidatesHtml}
              {(soResult.RoutingResult != null && soResult.RoutingResult.RoutingSteps.Count > 0 ? $@"
              <div style='margin-top:10px;'><b>Routing Steps:</b>
                {string.Join("", soResult.RoutingResult.RoutingSteps.Select(step => $@"
                <div style='margin-top:5px; padding:5px; background:#f5f5f5; border-radius:3px;'>
                  <div><b>Bus Rule ID {step.BusRuleId}:</b> {string.Join(", ", step.Conditions.Select(c => $"{c.Mood} {c.Operator} {c.Score} (current: {c.CurrentMoodValue:F2}, passed: {c.Passed})"))}</div>
                  <div>All Conditions Passed: {step.AllConditionsPassed}</div>
                  {(step.RoutedToActivity != null ? $"<div>Routed To: {Escape(step.RoutedToActivity)}</div>" : "")}
                </div>"))}
              </div>" : "")}
            </div>");
        }
        
        secondOrderSection = $@"
      <div class='card'>
        <h3>Second Order Activities (Recursive Chain)</h3>
        <div><b>Chain Length:</b> {activitySelectionResult.SecondOrderActivityChain.Count} activity(ies)</div>
        {string.Join("", chainItems)}
      </div>";
    }
    else
    {
        secondOrderSection = $@"
      <div class='card'>
        <h3>Second Order Activities</h3>
        <div class='muted'>No second order activities for selected activity</div>
      </div>";
    }

    // Step 3: Determine Activity Duration
    string durationSection = "";
    if (activityDurationResult != null)
    {
        durationSection = $@"
      <div class='card'>
        <h3>Step 3: Determine Activity Duration</h3>
        <div class='grid2'>
          <div><b>Selected Activity:</b> <span class='pill'>{Escape(activityDurationResult.SelectedActivity)}</span></div>
          <div><b>MU Threshold:</b> {(activityDurationResult.MuThreshold.HasValue ? activityDurationResult.MuThreshold.Value.ToString() : "N/A")}</div>
          <div><b>TVL (Time Variance Low):</b> {(activityDurationResult.MuThreshold.HasValue ? activityDurationResult.TimeVarianceLow.ToString() : "N/A")}</div>
          <div><b>TVH (Time Variance High):</b> {(activityDurationResult.MuThreshold.HasValue ? activityDurationResult.TimeVarianceHigh.ToString() : "N/A")}</div>
        </div>
        {(activityDurationResult.MuThreshold.HasValue ? $@"
        <div style='margin-top:10px;'><b>Largest Score to be gained from activity:</b> {activityDurationResult.LargestScore:0.##}</div>
        <div style='margin-top:10px;'><b>MU Threshold Divided by Largest Score:</b> {activityDurationResult.MuThresholdRoundedUp} / {activityDurationResult.LargestScore:0.##} = {activityDurationResult.MeanMu:0.##} hours</div>
        <div style='margin-top:10px;'><b>Total Time:</b> {activityDurationResult.TotalTimeHours:0.####} hours</div>
        " : $@"
        <div style='margin-top:10px; padding:10px; background:#fff3cd; border-radius:5px; border:1px solid #ffc107;'>
          <b>Special Case:</b> MU Threshold is N/A - Using fixed duration of 5 seconds (0.0014 hours)
        </div>
        <div style='margin-top:10px;'><b>Largest Score to be gained from activity:</b> N/A</div>
        <div style='margin-top:10px;'><b>Total Time:</b> 0.0014 hours (5 seconds)</div>
        ")}
        <div style='margin-top:10px;'><b>Time of Processing:</b> {activityDurationResult.TimeOfProcessing:yyyy-MM-dd HH:mm:ss}</div>
        <div style='margin-top:10px;'><b>Time Lower Bound (TLB):</b> {(activityDurationResult.TimeLowerBound.HasValue ? activityDurationResult.TimeLowerBound.Value.ToString(@"hh\:mm") : "N/A")}</div>
        <div style='margin-top:10px;'><b>Time Upper Bound (TUB):</b> {(activityDurationResult.TimeUpperBound.HasValue ? activityDurationResult.TimeUpperBound.Value.ToString(@"hh\:mm") : "N/A")}</div>
        {(activityDurationResult.TimeUpperBoundHoursFromNow.HasValue ? $@"
        <div style='margin-top:10px;'><b>TUB minus Current Time in hours:</b> {activityDurationResult.TimeUpperBoundHoursFromNow.Value:0.##} hours</div>
        " : "")}
        <div style='margin-top:10px;'><b>Final Time:</b> <span class='pill'>{(activityDurationResult.MuThreshold.HasValue ? $"{activityDurationResult.FinalTimeHours:0.####} hours" : "0.0014 hours (5 seconds)")}</span></div>
      </div>";
    }

    var sortedTable = Table("Sorted Moods (low → high)", moodResult.SortedMoodsLowToHigh);
    
    var activitiesAfterTimeRuleTable = ActivityTable("Activities After Time Rule Filter", activityFilterResult.ActivitiesAfterTimeRuleFilter);
    var activitiesAfterBedtimeTable = ActivityTable("Activities After Bedtime Filter", activityFilterResult.ActivitiesAfterBedtimeFilter);
    var activitiesAfterRecursionTable = ActivityTable("Activities After Recursion Filter", activityFilterResult.ActivitiesAfterRecursionFilter);
    var finalActivitiesTable = ActivityTable("Final Available Activities", activityFilterResult.FinalAvailableActivities);

    var html = $@"
<!doctype html>
<html>
<head>
  <meta charset='utf-8' />
  <meta name='viewport' content='width=device-width, initial-scale=1' />
  <title>Debug Main</title>
  <style>
    body {{ font-family: ui-monospace, Menlo, Consolas, monospace; background:#0b0d12; color:#e9ecf1; padding:18px; }}
    a {{ color:#6ea8ff; }}
    .top {{ display:flex; align-items:center; justify-content:space-between; gap:12px; }}
    .card {{ background:#121624; border:1px solid #232b3d; border-radius:14px; padding:14px; margin:12px 0; }}
    table {{ width:100%; border-collapse:collapse; }}
    th, td {{ text-align:left; padding:8px; border-bottom:1px solid #232b3d; }}
    th {{ color:#a7b0c0; font-weight:600; }}
    .muted {{ color:#a7b0c0; }}
    .pill {{ display:inline-block; padding:3px 8px; border-radius:999px; border:1px solid #6ea8ff55; background:#1a2033; }}
    .grid2 {{ display:grid; grid-template-columns: 1fr 1fr; gap:8px 14px; margin-top:10px; }}
    .callout {{ border:1px solid #232b3d; background:#0f1422; border-radius:14px; padding:12px; }}
    .callout.good {{ border-color:#3aa67566; }}
    .btn {{ display:inline-block; padding:8px 10px; border-radius:12px; border:1px solid #232b3d; background:#1a2033; color:#e9ecf1; text-decoration:none; }}
    .btn:hover {{ border-color:#6ea8ff; }}
    .cols {{ display:grid; grid-template-columns: 1fr 1fr; gap:12px; }}
    @media (max-width: 900px) {{ .cols {{ grid-template-columns: 1fr; }} .grid2 {{ grid-template-columns: 1fr; }} }}
  </style>
</head>
<body>
  <div class='top'>
    <div>
      <h1 style='margin:0;'>Debug Main</h1>
      <div class='muted'>Human-readable Step 1 output. JSON still at <a href='/step'>/step</a>. <a href='/edit-moods'>Edit mood rankings</a>. <a href='/prototype'>Prototype Simulator</a> (<code>/prototype</code>)</div>
    </div>
    <div>
      <a class='btn' href='/'>Run Again</a>
      <a class='btn' href='/tables' style='margin-left:8px;'>Tables</a>
      <a class='btn' href='/simulation' style='margin-left:8px;'>Simulation</a>
      <a class='btn' href='/prototype' style='margin-left:8px;'>Prototype Simulator</a>
    </div>
  </div>

  {moodSummary}

  <div class='cols'>
    {sortedTable}
  </div>

  {activityFilterSummary}
  {activityFilterExplanation}

  <div class='cols'>
    {activitiesAfterTimeRuleTable}
    {activitiesAfterBedtimeTable}
  </div>

  <div class='cols'>
    {activitiesAfterRecursionTable}
    {finalActivitiesTable}
  </div>

  {decisionAlgorithmSection}
  {initialTieSection}
  {tieBreakingSection}
  {routingSection}
  {secondOrderSection}
  {durationSection}
</body>
</html>";

    return html;
}

static string Escape(string s) =>
    s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

static string RenderMoodsTableRows(List<MoodRow> moods)
{
    var rows = new StringBuilder();
    foreach (var mood in moods.OrderBy(m => m.MoodName))
    {
        rows.Append($@"
        <tr>
          <td>{Escape(mood.MoodName)}</td>
          <td>{mood.CurrentMood:0.##}</td>
          <td>{mood.StartingRankMorning}</td>
          <td>{(mood.PastBedtime ? "Y" : "N")}</td>
        </tr>");
    }
    return rows.ToString();
}


static string RenderEditableMoodsTable()
{
    var html = $@"
<!doctype html>
<html>
<head>
  <meta charset='utf-8' />
  <meta name='viewport' content='width=device-width, initial-scale=1' />
  <title>Edit Mood Rankings</title>
  <style>
    body {{ font-family: ui-monospace, Menlo, Consolas, monospace; background:#0b0d12; color:#e9ecf1; padding:18px; }}
    a {{ color:#6ea8ff; text-decoration:none; }}
    a:hover {{ text-decoration:underline; }}
    .top {{ display:flex; align-items:center; justify-content:space-between; gap:12px; margin-bottom:20px; }}
    .card {{ background:#121624; border:1px solid #232b3d; border-radius:14px; padding:14px; margin:12px 0; }}
    table {{ width:100%; border-collapse:collapse; }}
    th, td {{ text-align:left; padding:8px; border-bottom:1px solid #232b3d; }}
    th {{ color:#a7b0c0; font-weight:600; }}
    .muted {{ color:#a7b0c0; }}
    .btn {{ display:inline-block; padding:8px 10px; border-radius:12px; border:1px solid #232b3d; background:#1a2033; color:#e9ecf1; text-decoration:none; cursor:pointer; }}
    .btn:hover {{ border-color:#6ea8ff; }}
    .btn-primary {{ background:#6ea8ff; border-color:#6ea8ff; color:#0b0d12; }}
    .btn-primary:hover {{ background:#5d9eff; }}
    input[type='number'] {{ background:#1a2033; border:1px solid #232b3d; color:#e9ecf1; padding:6px; border-radius:6px; width:60px; }}
    input[type='number']:focus {{ outline:none; border-color:#6ea8ff; }}
    .save-status {{ margin-top:12px; padding:8px; border-radius:6px; display:none; }}
    .save-status.success {{ background:#3aa67533; border:1px solid #3aa67566; color:#3aa675; }}
    .save-status.error {{ background:#aa3a3a33; border:1px solid #aa3a3a66; color:#aa3a3a; }}
  </style>
</head>
<body>
  <div class='top'>
    <div>
      <h1 style='margin:0;'>Edit Mood Rankings</h1>
      <div class='muted'>Update the Starting Rank (AM) for each mood. Lower numbers = higher priority.</div>
    </div>
    <div>
      <a class='btn' href='/'>View Results</a>
      <button class='btn btn-primary' onclick='saveAll()'>Save All Changes</button>
    </div>
  </div>

  <div class='card'>
    <table id='moodsTable'>
      <thead>
        <tr>
          <th>Mood</th>
          <th>Current Mood</th>
          <th>Starting Rank (AM)</th>
        </tr>
      </thead>
      <tbody id='moodsTableBody'>
        <tr><td colspan='3'>Loading...</td></tr>
      </tbody>
    </table>
    <div id='saveStatus' class='save-status'></div>
  </div>

  <script>
    let moods = [];

    async function loadMoods() {{
      try {{
        const response = await fetch('/api/moods');
        moods = await response.json();
        renderTable();
      }} catch (error) {{
        console.error('Error loading moods:', error);
        document.getElementById('moodsTableBody').innerHTML = '<tr><td colspan=""3"">Error loading moods</td></tr>';
      }}
    }}

    function renderTable() {{
      const tbody = document.getElementById('moodsTableBody');
      tbody.innerHTML = moods.map(mood => `
        <tr>
          <td>${{escapeHtml(mood.moodName)}}</td>
          <td>${{mood.currentMood}}</td>
          <td>
            <input type='number' 
                   id='rank_${{mood.moodName}}' 
                   value='${{mood.startingRankMorning}}' 
                   min='1' 
                   data-original='${{mood.startingRankMorning}}'
                   onchange='markChanged(this)' />
          </td>
        </tr>
      `).join('');
    }}

    function markChanged(input) {{
      const original = parseInt(input.dataset.original);
      const current = parseInt(input.value);
      if (current !== original) {{
        input.style.borderColor = '#6ea8ff';
      }} else {{
        input.style.borderColor = '#232b3d';
      }}
    }}

    async function saveAll() {{
      const saveStatus = document.getElementById('saveStatus');
      saveStatus.style.display = 'none';
      
      const inputs = document.querySelectorAll('input[type=""number""]');
      const updates = [];
      
      for (const input of inputs) {{
        const moodName = input.id.replace('rank_', '');
        const newRanking = parseInt(input.value);
        const original = parseInt(input.dataset.original);
        
        if (newRanking !== original) {{
          updates.push({{ moodName, newRanking }});
        }}
      }}

      if (updates.length === 0) {{
        showStatus('No changes to save', 'success');
        return;
      }}

      try {{
        const promises = updates.map(update => 
          fetch(`/api/moods/${{update.moodName}}/ranking`, {{
            method: 'PUT',
            headers: {{ 'Content-Type': 'application/json' }},
            body: JSON.stringify(update.newRanking)
          }})
        );

        await Promise.all(promises);
        
        // Update original values
        updates.forEach(update => {{
          const input = document.getElementById(`rank_${{update.moodName}}`);
          input.dataset.original = update.newRanking;
          input.style.borderColor = '#232b3d';
        }});

        showStatus(`Successfully updated ${{updates.length}} mood(s)`, 'success');
        
        // Reload moods to get updated data
        await loadMoods();
      }} catch (error) {{
        console.error('Error saving:', error);
        showStatus('Error saving changes. Please try again.', 'error');
      }}
    }}

    function showStatus(message, type) {{
      const saveStatus = document.getElementById('saveStatus');
      saveStatus.textContent = message;
      saveStatus.className = `save-status ${{type}}`;
      saveStatus.style.display = 'block';
      
      if (type === 'success') {{
        setTimeout(() => {{
          saveStatus.style.display = 'none';
        }}, 3000);
      }}
    }}

    function escapeHtml(text) {{
      const div = document.createElement('div');
      div.textContent = text;
      return div.innerHTML;
    }}

    // Load moods on page load
    loadMoods();
  </script>
</body>
</html>";

    return html;
}

static List<string> ParseCsvLine(string line)
{
    var result = new List<string>();
    var current = new StringBuilder();
    bool inQuotes = false;

    foreach (char c in line)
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


