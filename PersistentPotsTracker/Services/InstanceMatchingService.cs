using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PersistentPotsTracker.Services;

public class InstanceMatchingService
{
    // Briefly tolerate recent spawn reports marked ended, since tracker data
    // can lag local activity. FATEs still reported active have no spawn-age cutoff.
    private const long RecentFateWindowSeconds = 90;
    private const long EndedCEGraceSeconds = 60;

    private readonly IFateTable fateTable;
    private readonly IPluginLog pluginLog;

    private bool hasActivitySnapshot;
    private HashSet<int> previousFateIds = new();
    private HashSet<int> previousCEIds = new();
    private readonly Dictionary<int, long> recentlyEndedCEs = new();

    public int? MatchedTrackerId { get; private set; }

    public InstanceMatchingService(IFateTable fateTable, IPluginLog pluginLog)
    {
        this.fateTable = fateTable;
        this.pluginLog = pluginLog;
    }

    public HashSet<int> GetLocalFateIds() => fateTable.Select(f => (int)f.FateId).ToHashSet();

    public unsafe HashSet<int> GetLocalCEIds()
    {
        var ceIds = new HashSet<int>();
        var container = DynamicEventContainer.GetInstance();

        if (container == null)
            return ceIds;

        foreach (ref var ce in container->Events)
        {
            if (ce.DynamicEventId != 0 && ce.IsActive())
                ceIds.Add(ce.DynamicEventId);
        }

        return ceIds;
    }

    // True if anything showed up that wasn't in the previous snapshot.
    // The first call only records a baseline, so it never reports new activity.
    public bool CheckForNewActivity(HashSet<int> currentFates, HashSet<int> currentCEs)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var ceId in previousCEIds)
        {
            if (!currentCEs.Contains(ceId))
                recentlyEndedCEs[ceId] = now;
        }

        foreach (var ceId in recentlyEndedCEs.Keys.ToArray())
        {
            if (currentCEs.Contains(ceId) || now - recentlyEndedCEs[ceId] >= EndedCEGraceSeconds)
                recentlyEndedCEs.Remove(ceId);
        }

        bool hasNewActivity = hasActivitySnapshot &&
            (currentFates.Any(id => !previousFateIds.Contains(id)) ||
             currentCEs.Any(id => !previousCEIds.Contains(id)));

        previousFateIds = currentFates;
        previousCEIds = currentCEs;
        hasActivitySnapshot = true;

        return hasNewActivity;
    }

    public bool TryMatch(IReadOnlyCollection<TrackerData> trackers, HashSet<int> localFates, HashSet<int> localCEs, string datacenter, uint territoryId)
    {
        var match = FindMatch(trackers, localFates, localCEs, datacenter, territoryId, MatchedTrackerId, out int candidateCount, recentlyEndedCEs);

        if (match == MatchedTrackerId)
            return match.HasValue;

        MatchedTrackerId = match;

        if (match.HasValue)
        {
            pluginLog.Information(
                $"Predicted tracker {match.Value} on {datacenter} ({localFates.Count} fates, {localCEs.Count} CEs locally)");
            return true;
        }

        pluginLog.Debug("Cleared instance prediction: current evidence no longer supports it.");

        if (candidateCount > 1)
            pluginLog.Debug($"{candidateCount} trackers fit the local activity, waiting for more to go on.");

        return false;
    }

    public void Reset()
    {
        if (MatchedTrackerId.HasValue)
            pluginLog.Information($"Cleared match for tracker {MatchedTrackerId}.");

        MatchedTrackerId = null;
        hasActivitySnapshot = false;
        previousFateIds = new();
        previousCEIds = new();
        recentlyEndedCEs.Clear();
    }

    private static int? FindMatch(
        IReadOnlyCollection<TrackerData> trackers,
        HashSet<int> localFates,
        HashSet<int> localCEs,
        string datacenter,
        uint territoryId,
        int? currentTrackerId,
        out int candidateCount,
        IReadOnlyDictionary<int, long>? recentlyEndedCEs = null)
    {
        candidateCount = 0;

        if (localFates.Count == 0 && localCEs.Count == 0)
            return null;

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int? matchingTrackerId = null;
        var bestScore = (CEs: 0, Fates: 0);
        var currentIsBest = false;

        foreach (var tracker in trackers)
        {
            // Activity from the other Horn must never identify our instance.
            if (tracker.Territory != territoryId)
                continue;

            // Match within the current region's tracker pool. EU reports can
            // use either Chaos or Light; unknown datacenters remain unfiltered.
            var matchesDatacenter = datacenter switch
            {
                "Aether" or "Primal" or "Crystal" or "Dynamis" or "North America" => tracker.Datacenter == 4,
                "Chaos" or "Light" or "Europe" => tracker.Datacenter is 6 or 7,
                "Materia" => tracker.Datacenter == 9,
                _ => true
            };

            if (!matchesDatacenter)
                continue;

            var score = GetMatchScore(tracker, localFates, localCEs, now, recentlyEndedCEs);
            if (score == (0, 0))
                continue;

            var comparison = score.CompareTo(bestScore);
            if (comparison > 0)
            {
                bestScore = score;
                matchingTrackerId = tracker.Id;
                candidateCount = 1;
                currentIsBest = tracker.Id == currentTrackerId;
            }
            else if (comparison == 0)
            {
                candidateCount++;
                currentIsBest |= tracker.Id == currentTrackerId;
            }
        }

        // Prefer stronger evidence immediately. A tie can retain a supported
        // prediction, but must not choose an arbitrary new instance.
        return candidateCount == 1 ? matchingTrackerId : currentIsBest ? currentTrackerId : null;
    }

    private static (int CEs, int Fates) GetMatchScore(TrackerData tracker, HashSet<int> localFates, HashSet<int> localCEs, long now, IReadOnlyDictionary<int, long>? recentlyEndedCEs)
    {
        bool hasActiveCE = false;
        var matchingCEs = new HashSet<int>();
        bool hasConflictingCE = false;

        foreach (var ce in tracker.GetEncounters())
        {
            if (ce.SpawnTime <= 0 || ce.SpawnTime > now || ce.DeathTime != 0)
                continue;

            // A CE we just saw disappear may still be active in a delayed
            // report. Ignore that old report briefly; it adds no match evidence.
            if (!localCEs.Contains(ce.FateId) &&
                recentlyEndedCEs != null &&
                recentlyEndedCEs.TryGetValue(ce.FateId, out var endedAt) &&
                ce.SpawnTime <= endedAt &&
                now >= endedAt && now - endedAt < EndedCEGraceSeconds)
                continue;

            hasActiveCE = true;

            if (localCEs.Contains(ce.FateId))
                matchingCEs.Add(ce.FateId);
            else
                hasConflictingCE = true;
        }

        // Contradictory CE activity rules a candidate out. Matching CEs rank
        // ahead of FATE evidence, with FATE overlap breaking ties.
        if (hasConflictingCE ||
            (localCEs.Count > 0 && matchingCEs.Count == 0) ||
            (localCEs.Count == 0 && hasActiveCE))
            return (0, 0);

        var matchingFates = tracker.GetFates().Where(fate =>
            fate.SpawnTime > 0 &&
            fate.SpawnTime <= now &&
            (fate.DeathTime == 0 || now - fate.SpawnTime <= RecentFateWindowSeconds) &&
            localFates.Contains(fate.FateId))
            .Select(fate => fate.FateId)
            .Distinct()
            .Count();

        return (matchingCEs.Count, matchingFates);
    }
}
