using NomadicMethod.Models;

namespace NomadicMethod.Services;

public sealed partial class ExerciseSessionService
{
    private (SelectedSequencePlacement Before, SelectedSequencePlacement After)? FindHardFloorConflict(
        WorkoutState state, IReadOnlyDictionary<string, int> setCounts, IReadOnlySet<string> protectedIds,
        SelectedSequencePlacement[]? orderedPlacements = null)
    {
        if (!state.ActiveWorkoutModifiers.HasFlag(WorkoutModifiers.HardFloor)) return null;

        SelectedSequencePlacement[] placements = orderedPlacements ?? GetSelectedSequencePlacements(state);
        var handSelections = placements
            .Where(placement => WorkoutSchedulePolicy.UsesHandsOnFloor(placement.Root, _exercisesById))
            .Select(placement => placement.Anchor.Id).ToHashSet(StringComparer.Ordinal);
        if (handSelections.Count < 2) return null;

        SelectedSequencePlacement? previous = null;
        int setIndex = 0;
        // The prefix ends at the current turn. Completed turns before it
        // belong to the saved workout and are already in their performed order.
        int currentSetIndex = Math.Max(0, state.ActiveSetOrderPrefix.Count - 1);
        foreach (var (placement, _, _) in GetScheduledSets(state,
                     orderedPlacements ?? GetScheduleOrderedPlacements(state, placements), setCounts))
        {
            if (setIndex++ >= currentSetIndex && previous is not null &&
                previous.Anchor.Id != placement.Anchor.Id &&
                (!protectedIds.Contains(previous.Anchor.Id) || !protectedIds.Contains(placement.Anchor.Id)) &&
                handSelections.Contains(previous.Anchor.Id) && handSelections.Contains(placement.Anchor.Id))
            {
                return (previous, placement);
            }
            previous = placement;
        }
        return null;
    }

    private void ResolveHardFloorAdjacency(WorkoutState state, IReadOnlySet<string>? protectedIds = null)
    {
        if (!state.ActiveWorkoutModifiers.HasFlag(WorkoutModifiers.HardFloor)) return;
        protectedIds ??= new HashSet<string>(StringComparer.Ordinal);
        bool changedSelections = false;

        while (FindHardFloorConflict(state, state.ActiveSetCountsBySelectionGroupId, protectedIds) is { } conflict)
        {
            SelectedSequencePlacement[] placements = GetSelectedSequencePlacements(state);
            if (state.ActiveSetCountsBySelectionGroupId[conflict.Before.Anchor.Id] > 1 ||
                state.ActiveSetCountsBySelectionGroupId[conflict.After.Anchor.Id] > 1)
            {
                HashSet<string>[] limits =
                [
                    placements.Where(placement => WorkoutSchedulePolicy.UsesHandsOnFloor(placement.Root, _exercisesById))
                        .Select(placement => placement.Anchor.Id).ToHashSet(StringComparer.Ordinal),
                    [conflict.After.Anchor.Id],
                    [conflict.Before.Anchor.Id],
                ];
                bool redistributedSets = false;
                foreach (HashSet<string> singleSets in limits)
                {
                    var redistributed = ChooseLongWorkoutAllocation(state, protectedIds,
                        singleSetSelectionIds: singleSets, allowUnfilled: true);
                    if (redistributed.UnfilledBlocks <= state.ActiveUnfilledHardFloorBlocks &&
                        FindHardFloorConflict(state, redistributed.SetCountsBySelectionGroupId, protectedIds) is null)
                    {
                        ApplyLongWorkoutAllocation(state, redistributed);
                        redistributedSets = true;
                        break;
                    }
                }
                if (redistributedSets) break;
            }

            changedSelections = true;
            SelectedSequencePlacement[] removable = new[] { conflict.After, conflict.Before }
                .Where(placement => !protectedIds.Contains(placement.Anchor.Id))
                .OrderBy(placement => IsSequenceKept(state, placement.Anchor.Id, placement.Root))
                .ToArray();
            if (removable.Any(placement => TryReplaceHandSelection(state, placement, placements, protectedIds)))
                continue;

            // Remove the whole sequence. Retain coverage another selection
            // genuinely supplies without changing its anchor or protected work.
            SelectedSequencePlacement dropped = removable.MinBy(placement =>
                ChooseLongWorkoutAllocation(state, protectedIds,
                    placements.Where(other => other.Anchor.Id != placement.Anchor.Id).ToArray(),
                    allowUnfilled: true).UnfilledBlocks)!;
            // The repeat-only estimate can prefer discarding a complete pair
            // because the pair cannot fill a single spare block by itself.
            // Give an unused movement a chance to fill that gap first.
            if (state.ActiveCoverageAccountingVersion >= 2 &&
                removable.FirstOrDefault(p => p.Root.SequenceBlocks.Length < dropped.Root.SequenceBlocks.Length &&
                    !state.ActiveSetOrderPrefix.Contains(p.Anchor.Id)) is { } shorter &&
                TryAddDistinctSelection(state, protectedIds, shorter))
                break;
            HashSet<string> droppedGroups = dropped.CoveredGroups.Select(group => group.Id)
                .ToHashSet(StringComparer.Ordinal);
            if (state.ActiveCoverageAccountingVersion >= 2)
            {
                state.ActiveSelectionGroupOrder = GetScheduleOrderedPlacements(state, placements)
                    .Where(p => p.Anchor.Id != dropped.Anchor.Id).Select(p => p.Anchor.Id).ToList();
                foreach (var (groupId, ownerId) in GetRemainingCoverageOwners(dropped, placements, protectedIds))
                {
                    state.SelectedExerciseIds[GetSelectionStorageKey(groupId, state.ActiveWorkoutModifiers)] = ownerId;
                    droppedGroups.Remove(groupId);
                }
            }
            state.ActiveDurationSelectionGroupIds = GetSelectionGroups(state)
                .Where(group => !droppedGroups.Contains(group.Id)).Select(group => group.Id).ToList();
            state.ActiveSimpleRoundSelectionGroupIds = state.ActiveSimpleRoundSelectionGroupIds
                .Where(id => !droppedGroups.Contains(id)).ToHashSet(StringComparer.Ordinal);
            state.ActiveSetOrderPrefix = state.ActiveSetOrderPrefix.Where(id => id != dropped.Anchor.Id).ToList();
            RegroupHardFloorSelections(state, protectedIds);
            ApplyLongWorkoutAllocation(state, ChooseLongWorkoutAllocation(state, protectedIds, allowUnfilled: true));
        }

        // Removal or a shorter replacement can free time after the normal
        // variety pass. Each accepted addition consumes at least one block
        // and must leave the entire schedule conflict-free.
        if (changedSelections && state.ActiveCoverageAccountingVersion >= 2)
            while (TryAddDistinctSelection(state, protectedIds)) { }
    }

    private bool TryReplaceHandSelection(WorkoutState state, SelectedSequencePlacement placement,
        SelectedSequencePlacement[] placements, IReadOnlySet<string> protectedIds)
    {
        var excludedMovements = GetExcludedMovementIds(state);
        excludedMovements.UnionWith(GetDifficultyDeclinedMovementIds(state));
        excludedMovements.UnionWith(placements.Select(other => WorkoutModifierPolicy.GetSessionMovementId(other.Root)));
        int freeBlocks = state.ActiveWorkoutMinutes - placements.Where(other => other.Anchor.Id != placement.Anchor.Id)
            .Sum(other => other.Root.SequenceBlocks.Length * (protectedIds.Contains(other.Anchor.Id)
                ? state.ActiveSetCountsBySelectionGroupId[other.Anchor.Id] : 1));
        int sidedBudget = GetLineupSidedBlockBudget(state, placements.Where(p => protectedIds.Contains(p.Anchor.Id)),
            state.ActiveSetCountsBySelectionGroupId) - placements.Where(p => p.Anchor.Id != placement.Anchor.Id)
                .Sum(p => WorkoutSequencePolicy.GetSidedBlockCount(p.Root));
        var scheduledPhases = GetScheduledPhaseByGroupId(state, state.ActiveSetCountsBySelectionGroupId);
        WorkoutExercisePhase phase = scheduledPhases[placement.Anchor.Id];
        var candidatesByCost = _exercises.Where(root => root.SequenceBlocks.Length > 0 &&
                root.SequenceBlocks.Length <= freeBlocks &&
                !excludedMovements.Contains(WorkoutModifierPolicy.GetSessionMovementId(root)) &&
                !WorkoutSchedulePolicy.UsesHandsOnFloor(root, _exercisesById) &&
                GetPhaseRefusalDepth(state, root, phase) == 0)
            .GroupBy(root => root.SequenceBlocks.Length)
            .OrderBy(group => group.Key != placement.Root.SequenceBlocks.Length)
            .ThenBy(group => group.Key);
        foreach (var candidates in candidatesByCost)
        {
            HashSet<int> allowedRoots = candidates.Select(root => root.Id).ToHashSet();
            while (allowedRoots.Count > 0)
            {
                IReadOnlyDictionary<string, int> replacements;
                try
                {
                    replacements = ChooseBestDistinctLineup(state, placement.CoveredGroups, state.ActiveWorkoutModifiers,
                        scheduledPhaseByGroupId: scheduledPhases,
                        reservedRepeatMinutes: state.ActiveWorkoutMinutes - candidates.Key,
                        allowedExerciseIds: allowedRoots,
                        selectionGeometryOverride: [placement], preserveGeometryBlockLengths: false, sidedBlockBudget: sidedBudget);
                }
                catch (InvalidOperationException error) when (
                    error.Message.Contains("No complete exercise lineup exists", StringComparison.Ordinal))
                {
                    break;
                }
                if (replacements.Values.Distinct().Count() != 1) break;

                List<string> previousOrder = state.ActiveSelectionGroupOrder;
                ApplyDistinctLineup(state, placement.CoveredGroups, replacements, clearChangedProgress: false);
                RegroupHardFloorSelections(state, protectedIds);
                SelectedSequencePlacement[] updated = GetSelectedSequencePlacements(state);
                var allocation = ChooseLongWorkoutAllocation(state, protectedIds, updated, allowUnfilled: true);
                bool fillsTime = allocation.UnfilledBlocks <= state.ActiveUnfilledHardFloorBlocks;
                int replacementId = replacements[placement.Anchor.Id];
                if (fillsTime && GetPhaseRefusalDepth(state, _exercisesById[replacementId],
                    GetAddedSelectionPhase(state, GetScheduleOrderedPlacements(state, updated), allocation, placement.Anchor.Id)) == 0)
                {
                    ApplyLongWorkoutAllocation(state, allocation);
                    return true;
                }

                state.ActiveSelectionGroupOrder = previousOrder;
                foreach (WorkoutGroup group in placement.CoveredGroups)
                    state.SelectedExerciseIds[GetSelectionStorageKey(group.Id, state.ActiveWorkoutModifiers)] = placement.Root.Id;
                if (!fillsTime) break;
                allowedRoots.Remove(replacementId);
            }
        }
        return false;
    }

    private void RegroupHardFloorSelections(WorkoutState state, IReadOnlySet<string> protectedIds)
    {
        string[] prefix = state.ActiveSelectionGroupOrder.Where(protectedIds.Contains).ToArray();
        SetEditedSelectionOrder(state, prefix);
    }
}
