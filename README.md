# BobaniSim

A behavioral simulation system that models decision-making for "Bobani" - an AI agent that makes choices based on mood states, activity availability, time constraints, and various rules. The system uses a multi-step decision-making algorithm to select activities and track how they affect mood states over time.

## Overview

BobaniSim simulates the daily life of Bobani, an agent that:
- Has multiple mood states (Not Hangover, Not Boredom, Not Loneliness, etc.)
- Selects activities based on current mood priorities
- Follows time-based rules for when activities can occur
- Tracks activity history to prevent repetition (when configured)
- Updates mood values based on activity outcomes
- Can run step-by-step simulations to see how decisions evolve over time

## Features

### Core Decision-Making Algorithm
- **Mood Selection**: Selects the mood with the lowest current value (or highest priority)
- **Activity Filtering**: Filters activities based on:
  - Time rules (when activities can occur)
  - Past bedtime restrictions
  - Recursion rules (whether activities can repeat in a day)
- **Activity Selection**: Chooses activities based on mood scores and asset dependencies
- **Activity Routing**: Routes activities through conditional rules (e.g., bus routes)
- **Second Order Activities**: Recursively selects follow-up activities
- **Duration Calculation**: Calculates activity duration based on MU Threshold and time variance

### Simulation System
- **Step-by-Step Simulation**: Run multiple decision cycles and see how moods change
- **Simulation History**: Track all decisions with full details
- **Decision Details**: Click any Decision ID to see the complete decision-making process
- **Current State Viewing**: View current mood values and table states during simulation
- **Restart Capability**: Reset simulation and restore original mood values

### Data Management
- **CSV-Based Configuration**: All data stored in CSV files for easy editing
- **Real-Time Updates**: Changes to CSV files require server restart to load
- **Mood Tracking**: Current mood values persist during simulation runs
- **Activity History**: Tracks which activities have been completed per calendar day

## Project Structure

```
BobaniSim/
├── Bobani.Engine/           # Core decision-making engine
│   └── DecisionEngine.cs    # Main algorithm implementation
├── Bobani.DebugWeb/          # Web interface and services
│   ├── Program.cs            # Main web application
│   ├── SystemTableService.cs # CSV loading/saving
│   ├── SimulationService.cs  # Simulation state management
│   ├── DailyActivityTracker.cs # Activity history tracking
│   └── Data/                 # CSV data files
│       ├── Moods.csv
│       ├── Bobani Activities.csv
│       ├── Activity Time Rule.csv
│       ├── Activity Routing.csv
│       ├── Second Order Activities.csv
│       ├── Asset Dependencies.csv
│       └── Assets.csv
└── README.md
```

## Prerequisites

- .NET 8.0 SDK or later
- A text editor or spreadsheet application for editing CSV files

## Setup

1. **Clone or download the repository**

2. **Navigate to the project directory**
   ```bash
   cd BobaniSim
   ```

3. **Restore dependencies** (usually automatic on first run)
   ```bash
   dotnet restore
   ```

4. **Run the application**
   ```bash
   cd Bobani.DebugWeb
   dotnet run
   ```

5. **Access the web interface**
   - Open your browser to: `http://localhost:5080`
   - The main debug page will show the current decision-making process

## Usage

### Main Debug Page (`/`)
- Shows a single decision-making cycle
- Displays mood selection, activity filtering, activity selection, and duration calculation
- Updates mood values immediately after activity selection

### Simulation Page (`/simulation`)
- **Run Again**: Execute a new decision cycle
  - Uses the previous step's "New Time" as the current time
  - Uses the previous step's "Chosen Activity" as the current activity
  - Updates mood values based on activity duration
- **Restart**: Clear simulation history and restore original mood values
- **View Current Tables**: Open a slide-out panel showing current mood values and other table states
- **Decision Details**: Click any Decision ID to see the complete decision-making process for that step

### Tables Page (`/tables`)
- View all CSV data in a readable format
- Useful for verifying data changes

### Edit Mood Rankings (`/edit-moods`)
- Adjust the "Starting Rank Morning" for each mood
- Lower numbers = higher priority in the morning

## Data Files

### Moods.csv
Defines all mood states that Bobani can experience:
- **Mood Name**: Name of the mood
- **Current Mood**: Current value (0-10 scale, lower = worse)
- **Starting Rank Morning**: Priority ranking (lower = higher priority)
- **Past Bedtime**: Whether this mood can be selected between 10 PM - 4:30 AM (Y/N)

### Bobani Activities.csv
Defines all activities Bobani can perform:
- **Activity**: Activity name
- **Energy/Not Hangover/Not Boredom/etc. (pts|mult)**: Mood points per hour
- **MU Threshold**: Mean utility threshold for duration calculation (or "NA" for 5 seconds)
- **TVL/TVH**: Time variance low/high for duration randomization
- **Defaulted**: Whether activity is a default option (Y/N)
- **Activity Type**: Category of activity
- **Duration Activity?**: Whether activity has a duration (Y/N)
- **Past Bedtime**: Whether activity can occur past bedtime (Y/N)
- **Recursion**: Whether activity can repeat in the same day (Y/N)

### Activity Time Rule.csv
Defines when activities can occur:
- **Activity**: Activity name
- **Time Lower Bound**: Earliest time (HH:mm format)
- **Time Upper Bound**: Latest time (HH:mm format)
- **Day Overlap?**: Whether time range spans midnight (Y/N)

### Activity Routing.csv
Defines conditional routing rules (e.g., bus routes):
- Contains conditions based on mood values
- Routes activities to different outcomes based on current state

### Second Order Activities.csv
Defines follow-up activities that can occur after primary activities:
- **Associated Activity**: The primary activity that triggers this
- **Likelihood**: Probability of selection
- Other fields similar to Bobani Activities.csv

### Asset Dependencies.csv
Defines which assets are required for activities:
- Links activities to required assets

### Assets.csv
Defines available assets:
- Lists all assets Bobani has access to

## Decision-Making Algorithm

The algorithm follows these steps:

### Step 1: Mood Selection
1. Filter moods by "Past Bedtime" rule:
   - If current time is between 10:00 PM and 4:30 AM
   - Exclude moods where "Past Bedtime = N"
2. Select mood with lowest current value (or highest priority if tied)
3. Display filtered moods and selection rationale

### Step 2: Activity Filtering
1. **Time Rule Filter**: Filter activities based on Activity Time Rules
   - Check if current time falls within allowed time range
   - Handle "Day Overlap" flag for ranges spanning midnight
2. **Bedtime Filter**: Filter activities based on past bedtime restrictions
3. **Recursion Filter**: Filter activities based on whether they've been done today
   - If "Recursion = N" and activity was done today, exclude it
   - If "Recursion = Y", allow repetition

### Step 3: Activity Selection
1. Calculate mood scores for each available activity
2. Consider asset dependencies
3. Select activity with highest score for the selected mood
4. Apply activity routing rules if applicable

### Step 4: Second Order Activities
1. Find second order activities associated with the selected activity
2. Filter by time rules
3. Select based on likelihood
4. Apply routing if needed
5. Recursively check if the routed activity can have its own second order activities
6. Build a chain of second order activities

### Step 5: Duration Calculation
1. Find the largest score that can be gained from the activity
2. Calculate Mean MU: `MU Threshold / Largest Score` (rounded up)
3. Add random variance: `Mean MU ± (TVL to TVH)`
4. Apply time rule constraints if applicable
5. Special case: If MU Threshold is "NA", duration is fixed at 5 seconds (0.0014 hours)

### Step 6: Mood Updates
1. Apply mood changes based on activity points per hour
2. Multiply points by activity duration
3. Update mood values directly (no inversion for "Not" moods)

## API Endpoints

- `GET /` - Main debug page (single decision cycle)
- `GET /step` - JSON API for single decision cycle
- `GET /simulation` - Simulation page
- `POST /simulation/run` - Execute a simulation step
- `POST /simulation/restart` - Reset simulation
- `GET /simulation/details/{decisionId}` - Get decision details for a specific step
- `GET /simulation/tables` - Get current table values (for slide-out)
- `GET /tables` - View all CSV data
- `GET /edit-moods` - Edit mood rankings
- `POST /api/moods` - Update mood values (JSON API)

## Development Notes

### Making Changes to Data
1. Edit the CSV files in `Bobani.DebugWeb/Data/`
2. **Important**: Close any applications (like Excel) that have the CSV files open
3. Restart the server to load changes:
   ```bash
   # Stop the server (Ctrl+C or kill process)
   # Then restart:
   cd Bobani.DebugWeb
   dotnet run
   ```

### Architecture
- **DecisionEngine**: Pure decision-making logic, no side effects
- **SystemTableService**: Manages CSV loading/saving and in-memory state
- **SimulationService**: Tracks simulation history and original mood values
- **DailyActivityTracker**: Tracks which activities have been completed per calendar day

### Random Seed
The DecisionEngine uses a seeded random number generator (seed: 12345) for reproducible results. Change the seed in `Program.cs` for different random outcomes.

## Troubleshooting

### Server won't start - "file is being used by another process"
- Close Excel or any other application that has CSV files open
- Stop any other instances of the server

### Mood values not updating
- Ensure the server has been restarted after CSV changes
- Check that activities have non-zero mood point values
- Verify activity duration is being calculated correctly

### Activities not appearing in simulation
- Check Activity Time Rules - current time must be within allowed range
- Check Past Bedtime flag if running during 10 PM - 4:30 AM
- Check Recursion flag if activity was already done today

## Future Enhancements

Potential features for making Bobani grow and change:
- Dynamic mood priorities based on selection frequency
- Long-term mood trend tracking
- Activity effectiveness changes over time
- Personality traits system
- Mood decay/recovery rates
- Life milestones and events
- Time-based learning and adaptation

## License

[Add your license information here]

## Contributing

[Add contribution guidelines here]
