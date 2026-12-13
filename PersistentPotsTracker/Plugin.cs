using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using PersistentPotsTracker.Models;
using PersistentPotsTracker.Services;
using PersistentPotsTracker.Windows;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PersistentPotsTracker;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/pots";
    private const string SettingsCommandName = "/potssettings";
    private const uint SouthHornTerritory = 1252;
    private const uint NorthHornTerritory = 1346;

    // The local FATE/CE scan and match attempt run on this interval rather
    // than every frame.
    private static readonly TimeSpan MatchInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MemberListRefreshInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MemberListRetryInterval = TimeSpan.FromSeconds(5);

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IFramework framework;
    private readonly IPlayerState playerState;

    private readonly TrackerService trackerService;
    private readonly InstanceMatchingService instanceMatchingService;
    private readonly LifestreamService lifestreamService;
    private readonly PotMapService potMapService;

    private readonly WindowSystem windowSystem = new("PersistentPotsTracker");
    private readonly MainWindow mainWindow;
    private readonly ConfigWindow configWindow;
    private readonly PotOverlayWindow potOverlayWindow;

    private DateTime lastMatchCheck = DateTime.MinValue;
    private DateTime nextMemberListRequest = DateTime.MinValue;
    public string InstancePlayerCountStatus { get; private set; } = "Waiting for member data.";
    private string memberListRequestStatus = "No request attempted yet.";
    private bool disposed;

    public IClientState ClientState { get; }
    public Configuration Configuration { get; }

    public bool InsideHorn { get; private set; }
    public string? LastTravelMessage { get; private set; }

    // Tracker state, passed through for the windows.
    public List<TrackerData> Trackers => trackerService.Trackers;
    public List<PotTableRow> PotRows => trackerService.PotRows;
    public bool IsRefreshing => trackerService.IsRefreshing;
    public bool CanRefresh => trackerService.CanRefresh;
    public string? ApiError => trackerService.ApiError;
    public int? MatchedTrackerId => instanceMatchingService.MatchedTrackerId;
    public bool IsLifestreamAvailable => lifestreamService.IsAvailable;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IFramework framework,
        IClientState clientState,
        IDataManager dataManager,
        IFateTable fateTable,
        IPluginLog pluginLog,
        IPlayerState playerState,
        IGameGui gameGui)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.framework = framework;
        this.playerState = playerState;

        ClientState = clientState;

        Configuration = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Configuration.Initialize(pluginInterface);

        instanceMatchingService = new InstanceMatchingService(fateTable, pluginLog);
        trackerService = new TrackerService(Configuration, pluginLog, new PotPredictionService(dataManager));
        lifestreamService = new LifestreamService(pluginInterface, pluginLog);
        potMapService = new PotMapService(gameGui, dataManager, pluginLog);

        mainWindow = new MainWindow(this);
        configWindow = new ConfigWindow(this);
        potOverlayWindow = new PotOverlayWindow(this);

        windowSystem.AddWindow(mainWindow);
        windowSystem.AddWindow(configWindow);
        windowSystem.AddWindow(potOverlayWindow);

        commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Persistent Pots Tracker."
        });

        commandManager.AddHandler(SettingsCommandName, new CommandInfo(OnSettingsCommand)
        {
            HelpMessage = "Open the Persistent Pots Tracker settings."
        });

        pluginInterface.UiBuilder.Draw += windowSystem.Draw;
        pluginInterface.UiBuilder.OpenMainUi += OpenTrackerWindow;
        pluginInterface.UiBuilder.OpenConfigUi += OpenConfigUI;

        framework.Update += OnFrameworkUpdate;
        ClientState.TerritoryChanged += OnTerritoryChanged;

        // The plugin can load while the player is already inside a Horn.
        InsideHorn = IsHornTerritory(ClientState.TerritoryType);
        if (InsideHorn)
            trackerService.OnTerritoryChanged(true);
    }

    public void OpenTrackerWindow() => mainWindow.IsOpen = true;

    public void DatacenterSelectionChanged() => trackerService.DatacenterSelectionChanged();

    public Task RefreshTrackersAsync() => trackerService.RefreshAsync();

    // This is the game's cached member list, not a live API population count.
    public unsafe int? GetCurrentInstancePlayerCount()
    {
        if (!InsideHorn || !playerState.IsLoaded)
        {
            InstancePlayerCountStatus = "Waiting for the Horn to finish loading.";
            return null;
        }

        var members = InfoProxyContentMember.Instance();
        if (members == null)
        {
            InstancePlayerCountStatus = "The game's member list is not available yet.";
            return null;
        }

        var entryCount = members->GetEntryCount();
        if (entryCount == 0 || entryCount > members->MemberData.Length)
        {
            InstancePlayerCountStatus = $"Waiting for member rows (count {entryCount}, raw {members->EntryCount}).\n{memberListRequestStatus}";
            return null;
        }

        // The list already reports the instance total; individual rows need
        // not contain usable character IDs or territory information.
        InstancePlayerCountStatus = "Showing the game's reported instance member count.";
        return (int)entryCount;
    }

    public string GetCurrentDatacenter()
    {
        if (!playerState.IsLoaded || !playerState.CurrentWorld.IsValid)
            return "Unknown";

        return GetDatacenterName(playerState.CurrentWorld.Value.DataCenter.RowId);
    }

    public string GetHomeWorld()
    {
        if (!playerState.IsLoaded || !playerState.HomeWorld.IsValid)
            return "";

        return playerState.HomeWorld.Value.Name.ToString();
    }

    public string GetHomeDatacenter()
    {
        if (!playerState.IsLoaded || !playerState.HomeWorld.IsValid)
            return "Unknown";

        return GetDatacenterName(playerState.HomeWorld.Value.DataCenter.RowId);
    }

    public void TravelToTracker(PotTableRow row)
    {
        if (!Configuration.UseLifestream)
        {
            LastTravelMessage = "Lifestream travel is turned off in settings.";
            return;
        }

        var requested = lifestreamService.TryTravel(
            row,
            GetCurrentDatacenter(),
            GetHomeDatacenter(),
            GetHomeWorld(),
            out var message);

        LastTravelMessage = message;

        if (requested)
            potMapService.BeginTravel(row, ClientState.TerritoryType);
    }

    public void ShowPotOnMap(PotTableRow row)
    {
        var opened = potMapService.ShowOnMap(row);

        LastTravelMessage = opened
            ? "Opened the predicted pot location on the map."
            : "Could not open the predicted pot location.";
    }

    private void OnCommand(string command, string args) => mainWindow.Toggle();

    private void OnSettingsCommand(string command, string args) => configWindow.Toggle();

    private void OpenConfigUI() => configWindow.IsOpen = true;

    private static string GetDatacenterName(uint id) => id switch
    {
        4 => "Aether",
        5 => "Primal",
        6 => "Chaos",
        7 => "Light",
        8 => "Crystal",
        9 => "Materia",
        11 => "Dynamis",
        _ => "Unknown"
    };

    private static bool IsHornTerritory(uint territoryId) =>
        territoryId is SouthHornTerritory or NorthHornTerritory;

    private void OnTerritoryChanged(uint territoryId)
    {
        InsideHorn = IsHornTerritory(territoryId);
        nextMemberListRequest = DateTime.MinValue;
        memberListRequestStatus = "No request attempted for this area yet.";
        instanceMatchingService.Reset();
        trackerService.OnTerritoryChanged(InsideHorn);
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (disposed)
            return;

        var now = DateTime.UtcNow;

        UpdateInstanceMembers(now);

        // Lifestream is only polled while a travel is pending.
        if (potMapService.HasPendingTravel)
            UpdatePendingTravel(now);

        if (InsideHorn && now - lastMatchCheck >= MatchInterval)
        {
            lastMatchCheck = now;
            UpdateInstanceMatch(now);
        }

        trackerService.Update(now, InsideHorn, MatchedTrackerId.HasValue, mainWindow.IsOpen);
    }

    private unsafe void UpdateInstanceMembers(DateTime now)
    {
        if (!InsideHorn || !playerState.IsLoaded || playerState.ContentId == 0)
        {
            nextMemberListRequest = DateTime.MinValue;
            return;
        }

        if (now < nextMemberListRequest)
            return;

        // Request the list directly on the game thread; no UI needs to open.
        // Throttle unsuccessful requests too while the zone is loading.
        nextMemberListRequest = now + MemberListRetryInterval;
        var members = InfoProxyContentMember.Instance();
        if (members != null)
        {
            var sent = members->RequestData();
            memberListRequestStatus = sent ? "Member request accepted." : "Member request returned false; retrying automatically.";
            nextMemberListRequest = now + (sent ? MemberListRefreshInterval : MemberListRetryInterval);
        }
    }

    private void UpdatePendingTravel(DateTime now)
    {
        bool? lifestreamBusy = lifestreamService.TryGetBusy(out var busy) ? busy : null;

        potMapService.Update(
            now,
            ClientState.TerritoryType,
            GetCurrentDatacenter(),
            playerState.IsLoaded,
            lifestreamBusy);
    }

    private void UpdateInstanceMatch(DateTime now)
    {
        var localFates = instanceMatchingService.GetLocalFateIds();
        var localCEs = instanceMatchingService.GetLocalCEIds();

        // Once we've matched, new activity is expected and shouldn't trigger refetches.
        if (instanceMatchingService.CheckForNewActivity(localFates, localCEs) && !MatchedTrackerId.HasValue)
            trackerService.OnNewActivity(now);

        if (instanceMatchingService.TryMatch(Trackers, localFates, localCEs, GetCurrentDatacenter(), ClientState.TerritoryType))
            trackerService.OnMatchFound();
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;

        framework.Update -= OnFrameworkUpdate;
        ClientState.TerritoryChanged -= OnTerritoryChanged;

        commandManager.RemoveHandler(CommandName);
        commandManager.RemoveHandler(SettingsCommandName);

        pluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        pluginInterface.UiBuilder.OpenMainUi -= OpenTrackerWindow;
        pluginInterface.UiBuilder.OpenConfigUi -= OpenConfigUI;

        windowSystem.RemoveAllWindows();

        trackerService.Dispose();
    }
}
