using NomadicMethod.Models;

namespace NomadicMethod.Services;

public sealed partial class ExerciseSessionService
{
    // Anatomical coverage is a floor, not a reason to spend unused time on the
    // same movement. Reuse the existing cross-resolution slot mechanism used by
    // duration edits to schedule additional complete, distinct selections.
    private void FillRemainingTimeWithDistinctSelections(WorkoutState state)
    {
        if (state.ActiveCoverageAccountingVersion < 2 || state.ActiveWorkoutSession is not null)
            return;

        while (true)
        {
            bool added = false;
            while (TryAddDistinctSelection(state)) added = true;
            if (!added) break;
            SetActiveLongWorkoutAllocation(state);
            ReconcileLineupWithScheduledPhases(state);
        }
    }

    private bool TryAddDistinctSelection(WorkoutState state, IReadOnlySet<string>? hardFloorLocks = null,
        SelectedSequencePlacement? replacing = null)
    {
        _planningCancellationToken.ThrowIfCancellationRequested();
        WorkoutGroup[] groups = GetSelectionGroups(state).ToArray();
        SelectedSequencePlacement[] placements = GetSelectedSequencePlacements(state);
        // A prospective swap is only committed after checking the whole route.
        var owners = replacing is null ? null : GetRemainingCoverageOwners(replacing, placements, hardFloorLocks!);
        if (replacing is not null && owners is not null)
        {
            placements = placements.Where(p => p.Anchor.Id != replacing.Anchor.Id).ToArray();
            groups = groups.Where(g => owners.ContainsKey(g.Id) || !replacing.CoveredGroups.Any(c => c.Id == g.Id)).ToArray();
        }
        var locked = placements.Where(p => hardFloorLocks?.Contains(p.Anchor.Id) == true).ToArray();
        int reserved = locked.Sum(p => (state.ActiveSetCountsBySelectionGroupId[p.Anchor.Id] - 1) * p.Root.SequenceBlocks.Length);
        int remaining = state.ActiveWorkoutMinutes - reserved - placements.Sum(p => p.Root.SequenceBlocks.Length);
        if (remaining <= 0 || groups.Length >= 63) return false;

        var lockedRoots = locked.SelectMany(p => p.CoveredGroups.Select(g => (g.Id, RootId: p.Root.Id)))
            .ToDictionary(entry => entry.Id, entry => entry.RootId, StringComparer.Ordinal);
        int lineupBudget = GetLineupSidedBlockBudget(state, locked, state.ActiveSetCountsBySelectionGroupId);
        int sidedBudget = lineupBudget - placements.Sum(p => WorkoutSequencePolicy.GetSidedBlockCount(p.Root));
        HashSet<int> usedMovements = placements.Select(p =>
            WorkoutModifierPolicy.GetSessionMovementId(p.Root)).ToHashSet();
        if (replacing is not null) usedMovements.Add(WorkoutModifierPolicy.GetSessionMovementId(replacing.Root));
        Dictionary<int, bool> eligibility = GetFitnessEligibility(state);
        HashSet<int> excluded = GetExcludedMovementIds(state);
        HashSet<int> declined = GetDifficultyDeclinedMovementIds(state);
        Exercise[] available = _exercises.Where(root =>
            root.SequenceBlocks.Length > 0 && root.SequenceBlocks.Length <= remaining &&
            WorkoutSequencePolicy.GetSidedBlockCount(root) <= sidedBudget &&
            GetSequenceRoot(root).Id == root.Id && eligibility.GetValueOrDefault(root.Id) &&
            !usedMovements.Contains(WorkoutModifierPolicy.GetSessionMovementId(root)) &&
            !excluded.Contains(WorkoutModifierPolicy.GetSessionMovementId(root)) &&
            !declined.Contains(WorkoutModifierPolicy.GetSessionMovementId(root)) &&
            Enum.GetValues<WorkoutExercisePhase>().Any(phase => phase != WorkoutExercisePhase.Unknown &&
                GetPhaseRefusalDepth(state, root, phase) == 0) &&
            GetSequenceExercises(root).All(member => IsCompatibleWithModifiers(member, state.ActiveWorkoutModifiers)))
            .ToArray();
        if (available.Length == 0) return false;

        var occupiedGroupIds = groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        LongWorkoutAllocation allocation = hardFloorLocks is null
            ? ChooseLongWorkoutAllocation(state, selectedPlacements: placements)
            : new(state.ActiveExtraSetSelectionGroupIds, state.ActiveSetCountsBySelectionGroupId, state.ActiveUnfilledHardFloorBlocks);
        var load = CalculateScheduledCanonicalLoadEighthUnits(placements, allocation);
        bool isLight = state.ActiveWorkoutModifiers.HasFlag(WorkoutModifiers.Light);
        int LightBlocks(IEnumerable<SelectedSequencePlacement> selections, LongWorkoutAllocation sets) =>
            selections.Where(p => IsDemandZeroSequence(p.Root)).Sum(p =>
                p.Root.SequenceBlocks.Length * sets.SetCountsBySelectionGroupId[p.Anchor.Id]);
        int priorLightBlocks = isLight ? LightBlocks(placements, allocation) : 0;
        if (priorLightBlocks == state.ActiveWorkoutMinutes && !available.Any(IsDemandZeroSequence))
            return false;

        WorkoutGroup[] candidates = KnownWorkoutGroups.Values.Where(g =>
                !occupiedGroupIds.Contains(g.Id) &&
                WorkoutModifierPolicy.IsSelectionGroupAvailable(g, state.ActiveWorkoutModifiers))
            .OrderBy(g => g.CanonicalGroups.Average(m => load.GetValueOrDefault(m)))
            .ThenBy(g => g.CanonicalGroups.Count)
            .ThenBy(g => g.Id, StringComparer.Ordinal).ToArray();
        foreach (WorkoutGroup extraGroup in candidates)
        {
            _planningCancellationToken.ThrowIfCancellationRequested();
            WorkoutGroup[] expanded = [.. groups, extraGroup];
            HashSet<int> allowedRoots = available.Where(root =>
                GetSequenceExercises(root).All(member =>
                    WorkoutCoveragePolicy.GetCanonicalCoverage(member, extraGroup) * 2 >= extraGroup.CanonicalGroups.Count) &&
                IsWorkoutSelectionCandidate(state, root, extraGroup, state.ActiveWorkoutModifiers, [extraGroup]))
                .Select(root => root.Id).ToHashSet();
            if (allowedRoots.Count == 0) continue;
            var carriedKeeps = BuildCrossResolutionKeepPreferences(state, [extraGroup]);
            while (allowedRoots.Count > 0)
            {
                IReadOnlyDictionary<string, int> lineup;
                try
                {
                    EnsurePlannableWorkoutAvailability(state, state.ActiveWorkoutMinutes, state.ActiveWorkoutModifiers,
                        expanded, lockedRoots, reserved, lineupBudget);
                    lineup = ChooseBestDistinctLineup(state, [extraGroup], state.ActiveWorkoutModifiers,
                        carriedKeepRootIdsBySelectionGroupId: carriedKeeps,
                        reservedRepeatMinutes: state.ActiveWorkoutMinutes - remaining,
                        allowedExerciseIds: allowedRoots, sidedBlockBudget: sidedBudget);
                    Exercise extraRoot = _exercisesById[lineup[extraGroup.Id]];
                    if (usedMovements.Contains(WorkoutModifierPolicy.GetSessionMovementId(extraRoot)))
                    { allowedRoots.Remove(extraRoot.Id); continue; }
                    SelectedSequencePlacement[] next = [.. placements, new(extraRoot, extraGroup, [extraGroup])];
                    var ordered = hardFloorLocks is null ? GetScheduleOrderedPlacements(state, next) :
                        OrderEditedPlacements(state, next, state.ActiveSelectionGroupOrder.Where(hardFloorLocks.Contains).ToArray());
                    LongWorkoutAllocation nextAllocation = ChooseLongWorkoutAllocation(state, hardFloorLocks, next,
                        allowUnfilled: allocation.UnfilledBlocks > 0, orderedPlacements: ordered);
                    if (nextAllocation.UnfilledBlocks > allocation.UnfilledBlocks ||
                        isLight && LightBlocks(next, nextAllocation) < priorLightBlocks ||
                        hardFloorLocks is not null && FindHardFloorConflict(state, nextAllocation.SetCountsBySelectionGroupId,
                            hardFloorLocks, ordered) is not null ||
                        GetPhaseRefusalDepth(state, extraRoot, GetAddedSelectionPhase(state, ordered, nextAllocation, extraGroup.Id)) > 0)
                    { allowedRoots.Remove(extraRoot.Id); continue; }
                    if (hardFloorLocks is not null)
                    {
                        state.ActiveSelectionGroupOrder = ordered.Select(p => p.Anchor.Id).ToList();
                        ApplyLongWorkoutAllocation(state, nextAllocation);
                    }
                }
                catch (InvalidOperationException error) when (
                    error.Message == WorkoutVarietyPolicy.UnavailableMessage ||
                    error.Message.Contains("No complete exercise lineup exists", StringComparison.Ordinal) ||
                    error.Message.Contains("selected sequence lengths cannot fill", StringComparison.Ordinal))
                {
                    // A candidate slot may have no unused movement whose complete
                    // sequence fits. Other existing slots can still fill the budget.
                    break;
                }
                state.ActiveDurationSelectionGroupIds = expanded.Select(g => g.Id).ToList();
                if (owners is not null)
                {
                    state.ActiveSimpleRoundSelectionGroupIds = state.ActiveSimpleRoundSelectionGroupIds
                        .Where(state.ActiveDurationSelectionGroupIds.Contains).ToHashSet(StringComparer.Ordinal);
                    foreach (var (id, ownerId) in owners)
                        state.SelectedExerciseIds[GetSelectionStorageKey(id, state.ActiveWorkoutModifiers)] = ownerId;
                }
                if (hardFloorLocks is null) state.ActiveSelectionGroupOrder.Clear();
                state.SelectedExerciseIds[GetSelectionStorageKey(extraGroup.Id, state.ActiveWorkoutModifiers)] = lineup[extraGroup.Id];
                if (carriedKeeps.GetValueOrDefault(extraGroup.Id)?.Contains(lineup[extraGroup.Id]) == true &&
                    GetKeptRootIdsForSlot(state, extraGroup.Id).Add(lineup[extraGroup.Id]))
                    SyncLegacyKeptExerciseIds(state);
                return true;
            }
        }
        return false;
    }

    private WorkoutExercisePhase GetAddedSelectionPhase(WorkoutState state,
        SelectedSequencePlacement[] orderedPlacements, LongWorkoutAllocation allocation, string groupId)
    {
        int blockOrder = 0;
        foreach (var (placement, setNumber, setCount) in GetScheduledSets(state,
                     orderedPlacements, allocation.SetCountsBySelectionGroupId))
        {
            blockOrder += placement.Root.SequenceBlocks.Length;
            if (placement.Anchor.Id == groupId && setNumber == setCount)
                return WorkoutExercisePhasePolicy.FromOneBasedBlockOrder(blockOrder);
        }
        throw new InvalidOperationException("The additional selection is missing from its proposed schedule.");
    }
}
