# Persistent Pots Tracker

A Dalamud plugin for tracking Pot FATEs in FFXIV's Occult Crescent.

Pulls data from [FFXIVTracker](https://tracker.xivstats.com/) to show upcoming pot spawns, countdowns, and instance activity in-game. I made this so I wouldn't have to keep checking the tracker website while playing.
## Installation

Persistent Pots Tracker is available through a custom Dalamud plugin repository.

1. Launch Final Fantasy XIV with Dalamud enabled.
2. Type `/xlsettings` in chat.
3. Go to **Experimental → Custom Plugin Repositories**.
4. Add the following repository URL:

   ```
   https://raw.githubusercontent.com/AdamGithubWork/PersistentPotsTracker/master/pluginmaster.json
   ```

5. Enable the repository and save your settings.
6. Open `/xlplugins` and search for **Persistent Pots Tracker**.
7. Click **Install**.

Once installed, type `/pots` in-game to open the tracker.

**Optional:** Install [Lifestream](https://github.com/NightmareXIV/Lifestream) to use the Travel feature. The pot timers, table, and overlay work without it.
## Features

- **Pot timers** — See the next predicted pot spawn and countdown for South Horn and North Horn.
- **Region filtering** — Supports North America (Aether, Primal, Crystal, Dynamis), Europe (Chaos, Light), and Oceania (Materia).
- **Instance matching** — Attempts to identify your current instance using active FATEs and Critical Engagements. Still experimental, so matches aren't always correct.
- **Instance highlighting** — Highlights your matched instance in the tracker table.
- **Lifestream integration** — Travel directly to the selected datacenter and Horn using Lifestream.
- **Map markers** — Open the in-game map at the predicted pot location, either manually or automatically after traveling.
- **Overlay** — Displays the next upcoming pot for your current region without needing the main window open, with compact NA and EU labels.
- **Sortable table** — Sort instances by region, zone, FATE/CE activity, next pot, or countdown.
- **Automatic refreshing** — Fetches updated tracker data every 45 seconds while the window is open, with additional refreshes based on in-game activity.

## Supported FATEs

| Area | FATEs |
|---|---|
| South Horn | Persistent Pots, Pleading Pots |
| North Horn | Daylight Pottery, In a Pot of Bother |

## Installation

Persistent Pots Tracker is a third-party Dalamud plugin and isn't available through the official plugin repository.

A custom repository URL and installation instructions will be added here when the first release is ready.

## Usage

Type `/pots` in-game to open the tracker or `/potssettings` in game to open up settings.

### Main Window

The main window lists reported instances from your selected regions, including their latest FATE and CE activity, predicted next pot, and countdown.

You can sort the table, toggle the North America, Europe, and Materia filters, and refresh the data manually. The Europe filter loads reports from both Chaos and Light.

Select an instance to access the travel options:

- **Show on Map** — Opens the map with a flag at the predicted pot location.
- **Travel** — Sends a travel request through Lifestream to the selected datacenter and Horn.
- **Clear** — Clears your selection.

You can also double right-click an instance to travel directly.

The Refresh button is temporarily disabled while a request is running or during the API cooldown. Failed requests may take longer to retry.

### Lifestream Integration

Travel requires the [Lifestream](https://github.com/NightmareXIV/Lifestream) plugin to be installed and enabled.

Persistent Pots Tracker uses Lifestream to handle travel between datacenters and to North Horn or South Horn. When returning to your home datacenter, it attempts to use your home world.

After arriving, the plugin waits for the area to finish loading before opening the map at the predicted pot location.

Lifestream handles the actual travel process. Persistent Pots Tracker only sends the request.

### Overlay

The overlay shows the next predicted pot for your current region, along with its zone and countdown. Chaos and Light share the Europe region, displayed as `EU`; North America is displayed as `NA`.

You can keep it open while playing instead of checking the full tracker window. Clicking the overlay opens the main window.

### Automatic Instance Matching

The API uses instance identifiers that aren't directly available through Dalamud.

To work around this, the plugin compares the FATEs and Critical Engagements currently active in your instance against the activity reported by FFXIVTracker.

The strongest matching candidate is highlighted in the table. Matching CE activity takes priority, with recent matching FATEs providing additional evidence. The prediction is rechecked every two seconds against the latest available tracker data and can change or clear as activity changes. Ties retain the current prediction only while it remains among the strongest candidates; otherwise no instance is highlighted.

**This feature is experimental.** It can take some time to find a match, and sometimes it picks the wrong instance. If you're relying on a particular spawn, double-check the instance against the website.

## Things to Know

- Supports North America, Europe (Chaos and Light), and Oceania (Materia).
- Spawn times are estimates based on community-reported data, not guaranteed spawn times.
- Tracker information can be delayed or incomplete.
- Automatic instance matching isn't always accurate.
- Travel requires Lifestream, but the rest of the plugin can be used without it.
- An internet connection is required to retrieve tracker data.
- The plugin makes requests to a public community API and may temporarily stop refreshing if the API is unavailable or rate-limits requests.

## Credits

- [FFXIVTracker](https://tracker.xivstats.com/) — Tracker data and spawn information.
- [Dalamud](https://github.com/goatcorp/Dalamud) — Plugin framework.
- [Lifestream](https://github.com/NightmareXIV/Lifestream) — Optional travel integration.

This is an independent community project and isn't affiliated with Square Enix or FFXIVTracker.
