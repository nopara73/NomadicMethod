using System.Numerics;

namespace NomadicMethod.Services;

internal sealed record AtomicSequenceCandidate(
    int ExerciseId,
    int MovementId,
    ulong CoverageMask,
    int BlockCount,
    BigInteger[] UtilitiesByGroup,
    int TieOrder,
    int SidedBlocks = 0)
{
    public BigInteger Utility => UtilitiesByGroup
        .Where((_, groupIndex) =>
            (CoverageMask & (1UL << groupIndex)) != 0)
        .Aggregate(BigInteger.Zero, (sum, value) => sum + value);
}

internal sealed record AtomicSequenceLineup(
    IReadOnlyDictionary<int, int> ExerciseIdByGroupIndex,
    BigInteger Utility,
    int SidedBlocks);

internal static class AtomicSequenceLineupSolver
{
    public static AtomicSequenceLineup? SolveAllowingRepeatedMovements(
        int groupCount,
        int workoutMinutes,
        IReadOnlyList<AtomicSequenceCandidate> sourceCandidates,
        CancellationToken cancellationToken = default,
        int sidedBlockBudget = int.MaxValue)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Separate complete placements may repeat a movement. Only the solver's
        // occupancy keys change: exercise identities, blocks and utilities stay
        // intact, and aliases still compete for the same placement.
        var occupancyKeys = new Dictionary<(int MovementId, ulong CoverageMask), int>();
        AtomicSequenceCandidate[] repeatableCandidates = sourceCandidates
            .Select(candidate =>
            {
                var key = (candidate.MovementId, candidate.CoverageMask);
                if (!occupancyKeys.TryGetValue(key, out int occupancyKey))
                {
                    occupancyKey = occupancyKeys.Count;
                    occupancyKeys[key] = occupancyKey;
                }
                return candidate with { MovementId = occupancyKey };
            })
            .ToArray();
        return Solve(groupCount, workoutMinutes, repeatableCandidates, cancellationToken, sidedBlockBudget);
    }

    public static AtomicSequenceLineup? Solve(
        int groupCount,
        int workoutMinutes,
        IReadOnlyList<AtomicSequenceCandidate> sourceCandidates,
        CancellationToken cancellationToken = default,
        int sidedBlockBudget = int.MaxValue,
        AtomicSequenceLineup? sharedCoverageBaseline = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(groupCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groupCount, 63);
        ArgumentOutOfRangeException.ThrowIfLessThan(workoutMinutes, 1);
        ArgumentNullException.ThrowIfNull(sourceCandidates);
        ulong allGroupsMask = (1UL << groupCount) - 1UL;
        AtomicSequenceCandidate[] candidates = sourceCandidates
            .Where(candidate =>
                candidate.CoverageMask != 0 &&
                (candidate.CoverageMask & ~allGroupsMask) == 0 &&
                candidate.BlockCount > 0 &&
                candidate.SidedBlocks <= sidedBlockBudget &&
                candidate.UtilitiesByGroup.Length == groupCount)
            .ToArray();

        AtomicSequenceCandidate[][] singletonCandidatesByGroup =
            Enumerable.Range(0, groupCount)
                .Select(groupIndex => candidates
                    .Where(candidate =>
                        candidate.CoverageMask == (1UL << groupIndex))
                    .ToArray())
                .ToArray();
        AtomicSequenceCandidate[] multiGroupCandidates = candidates
            .Where(candidate => BitOperations.PopCount(candidate.CoverageMask) > 1)
            .OrderByDescending(candidate => candidate.Utility)
            .ThenBy(candidate => candidate.BlockCount)
            .ToArray();

        if (sharedCoverageBaseline is not null)
        {
            // Improving an already valid short plan needs only one compound
            // substitution at a time. An exhaustive combination of shared
            // placements is reserved for the ordinary no-lineup fallback.
            AtomicSequenceLineup improved = sharedCoverageBaseline;
            foreach (AtomicSequenceCandidate shared in multiGroupCandidates
                .Where(c => c.SidedBlocks > 0 || c.BlockCount < BitOperations.PopCount(c.CoverageMask))
                .DistinctBy(c => (c.CoverageMask, c.BlockCount, c.SidedBlocks)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                ulong remainingMask = allGroupsMask & ~shared.CoverageMask;
                var usedMovements = new HashSet<int> { shared.MovementId };
                int spareBlocks = workoutMinutes - shared.BlockCount - BitOperations.PopCount(remainingMask);
                int sidesLeft = sidedBlockBudget - shared.SidedBlocks;
                if (spareBlocks < 0) continue;
                BigInteger upperBound = shared.Utility;
                bool sidesCanFit = shared.SidedBlocks > 0;
                for (int i = 0; i < groupCount; i++)
                {
                    if ((remainingMask & (1UL << i)) == 0) continue;
                    BigInteger bestForGroup = 0;
                    foreach (AtomicSequenceCandidate option in singletonCandidatesByGroup[i])
                    {
                        if (option.BlockCount > spareBlocks + 1 || option.SidedBlocks > sidesLeft ||
                            usedMovements.Contains(option.MovementId)) continue;
                        sidesCanFit |= option.SidedBlocks > 0;
                        bestForGroup = BigInteger.Max(bestForGroup, option.UtilitiesByGroup[i]);
                    }
                    upperBound += bestForGroup;
                }
                if (!sidesCanFit || upperBound <= improved.Utility) continue;
                AtomicSequenceLineup? alternative = CompleteWithSingletons(groupCount,
                    workoutMinutes, remainingMask, [shared], usedMovements,
                    singletonCandidatesByGroup, cancellationToken, sidedBlockBudget);
                if (alternative is { SidedBlocks: > 0 } && alternative.Utility > improved.Utility)
                    improved = alternative;
            }
            return improved;
        }

        if (multiGroupCandidates.Length == 0)
        {
            return CompleteWithSingletons(
                groupCount,
                workoutMinutes,
                allGroupsMask,
                [],
                new HashSet<int>(),
                singletonCandidatesByGroup, cancellationToken, sidedBlockBudget);
        }

        AtomicSequenceCandidate[][] candidatesByGroup = Enumerable.Range(0, groupCount)
            .Select(groupIndex => candidates
                .Where(candidate =>
                    (candidate.CoverageMask & (1UL << groupIndex)) != 0)
                .ToArray())
            .ToArray();
        BigInteger[] maximumUtilityByGroup = candidatesByGroup
            .Select((group, index) => group.Aggregate(BigInteger.Zero,
                (maximum, candidate) => BigInteger.Max(maximum, candidate.UtilitiesByGroup[index])))
            .ToArray();

        // The singleton matcher is polynomial and usually reaches the exact
        // per-group utility ceiling by itself. Seed branch-and-bound with that
        // complete lineup so multi-group placements are explored only when
        // they can genuinely improve the result.
        AtomicSequenceLineup? best = CompleteWithSingletons(
            groupCount,
            workoutMinutes,
            allGroupsMask,
            [],
            new HashSet<int>(),
            singletonCandidatesByGroup, cancellationToken, sidedBlockBudget);
        var selected = new List<AtomicSequenceCandidate>();
        var selectedMovementIds = new HashSet<int>();

        void Search(ulong decidedMask, ulong coveredMask, BigInteger utility)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Keep the cheap ceiling for ordinary singleton-optimal plans.
            // Only ambiguous branches need the tighter availability/cost scan.
            if (best is not null)
            {
                BigInteger ceiling = utility;
                for (int index = 0; index < groupCount; index++)
                    if ((coveredMask & (1UL << index)) == 0) ceiling += maximumUtilityByGroup[index];
                if (ceiling <= best.Utility) return;
            }
            BigInteger upperBound = utility;
            int remainingBlocks = workoutMinutes - selected.Sum(candidate => candidate.BlockCount);
            int remainingSidedBlocks = sidedBlockBudget - selected.Sum(candidate => candidate.SidedBlocks);
            if (remainingSidedBlocks < 0) return;
            long minimumScaledBlocks = 0;
            for (int groupIndex = 0; groupIndex < groupCount; groupIndex++)
            {
                ulong groupMask = 1UL << groupIndex;
                if ((coveredMask & groupMask) != 0) continue;
                BigInteger? maximum = null;
                long minimumCost = long.MaxValue;
                foreach (AtomicSequenceCandidate candidate in candidatesByGroup[groupIndex])
                {
                    if (selectedMovementIds.Contains(candidate.MovementId) ||
                        candidate.BlockCount > remainingBlocks ||
                        candidate.SidedBlocks > remainingSidedBlocks ||
                        candidate.CoverageMask != groupMask &&
                            (candidate.CoverageMask & decidedMask) != 0) continue;
                    BigInteger value = candidate.UtilitiesByGroup[groupIndex];
                    maximum = maximum is null ? value : BigInteger.Max(maximum.Value, value);
                    minimumCost = Math.Min(minimumCost,
                        (long)candidate.BlockCount * groupCount / BitOperations.PopCount(candidate.CoverageMask));
                }
                // A singleton decision rules out every overlapping atomic
                // placement, and a used movement cannot supply another slot.
                // Only still-possible choices may contribute to this bound.
                if (maximum is null) return;
                upperBound += maximum.Value;
                minimumScaledBlocks += minimumCost;
            }
            // Split each candidate's cost across its covered groups, rounding
            // down. This is a lower bound, so it cannot reject a fitting plan.
            if (minimumScaledBlocks > (long)remainingBlocks * groupCount) return;
            if (best is not null && upperBound <= best.Utility)
            {
                return;
            }

            if (decidedMask == allGroupsMask)
            {
                AtomicSequenceLineup? completed = CompleteWithSingletons(
                    groupCount,
                    workoutMinutes,
                    allGroupsMask & ~coveredMask,
                    selected,
                    selectedMovementIds,
                    singletonCandidatesByGroup, cancellationToken, sidedBlockBudget);
                if (completed is not null &&
                    (best is null || completed.Utility > best.Utility))
                {
                    best = completed;
                }
                return;
            }

            int nextGroupIndex = Enumerable.Range(0, groupCount)
                .Where(groupIndex =>
                    (decidedMask & (1UL << groupIndex)) == 0)
                .OrderBy(groupIndex => multiGroupCandidates.Count(candidate =>
                    (candidate.CoverageMask & (1UL << groupIndex)) != 0 &&
                    (candidate.CoverageMask & decidedMask) == 0 &&
                    !selectedMovementIds.Contains(candidate.MovementId)))
                .First();
            ulong nextGroupMask = 1UL << nextGroupIndex;

            foreach (AtomicSequenceCandidate candidate in multiGroupCandidates)
            {
                if ((candidate.CoverageMask & nextGroupMask) == 0 ||
                    (candidate.CoverageMask & decidedMask) != 0 ||
                    !selectedMovementIds.Add(candidate.MovementId))
                {
                    continue;
                }

                selected.Add(candidate);
                Search(
                    decidedMask | candidate.CoverageMask,
                    coveredMask | candidate.CoverageMask,
                    utility + candidate.Utility);
                selected.RemoveAt(selected.Count - 1);
                selectedMovementIds.Remove(candidate.MovementId);
            }

            // Explore high-utility atomic placements before the singleton-only
            // branch. That establishes a strong exact incumbent early, so the
            // lexicographic upper bound can prune equivalent catalog choices
            // instead of enumerating them combinatorially.
            Search(decidedMask | nextGroupMask, coveredMask, utility);
        }

        Search(0, 0, BigInteger.Zero);
        return best;
    }

    private static AtomicSequenceLineup? CompleteWithSingletons(
        int groupCount,
        int workoutMinutes,
        ulong singletonGroupsMask,
        IReadOnlyList<AtomicSequenceCandidate> fixedCandidates,
        IReadOnlySet<int> fixedMovementIds,
        IReadOnlyList<AtomicSequenceCandidate[]> singletonCandidatesByGroup,
        CancellationToken cancellationToken,
        int sidedBlockBudget)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int[] singletonGroupIndexes = Enumerable.Range(0, groupCount)
            .Where(groupIndex =>
                (singletonGroupsMask & (1UL << groupIndex)) != 0)
            .ToArray();
        var selectedByGroupIndex = new Dictionary<int, AtomicSequenceCandidate>();
        int fixedBlockCount = fixedCandidates.Sum(candidate => candidate.BlockCount);
        int availableSingletonBlocks = workoutMinutes - fixedBlockCount;
        int availableSidedBlocks = sidedBlockBudget - fixedCandidates.Sum(candidate => candidate.SidedBlocks);
        if (availableSingletonBlocks < singletonGroupIndexes.Length || availableSidedBlocks < 0)
        {
            return null;
        }
        if (singletonGroupIndexes.Length > 0)
        {
            var minimumBlocksByGroup = new int[groupCount];
            int spareBlocks = availableSingletonBlocks;
            foreach (int groupIndex in singletonGroupIndexes)
            {
                int minimum = singletonCandidatesByGroup[groupIndex]
                    .Where(candidate => !fixedMovementIds.Contains(candidate.MovementId) &&
                        candidate.SidedBlocks <= availableSidedBlocks)
                    .Select(candidate => candidate.BlockCount)
                    .DefaultIfEmpty(int.MaxValue)
                    .Min();
                spareBlocks -= minimum;
                if (spareBlocks < 0) return null;
                minimumBlocksByGroup[groupIndex] = minimum;
            }

            // Every match must leave at least the minimum number of blocks
            // for each other slot. Filter before assigning movement IDs so
            // over-budget choices cannot occupy a slot's only fitting movement.
            bool Fits(AtomicSequenceCandidate candidate, int groupIndex) =>
                !fixedMovementIds.Contains(candidate.MovementId) &&
                candidate.SidedBlocks <= availableSidedBlocks &&
                candidate.BlockCount <= minimumBlocksByGroup[groupIndex] + spareBlocks;

            int[] movementIds = singletonGroupIndexes
                .SelectMany(groupIndex => singletonCandidatesByGroup[groupIndex]
                    .Where(candidate => Fits(candidate, groupIndex)))
                .GroupBy(candidate => candidate.MovementId)
                .OrderBy(movement => movement.Min(candidate => candidate.TieOrder))
                .Select(movement => movement.Key)
                .ToArray();
            if (movementIds.Length < singletonGroupIndexes.Length)
            {
                return null;
            }

            Dictionary<int, int> movementIndexes = movementIds
                .Select((movementId, movementIndex) => (movementId, movementIndex))
                .ToDictionary(entry => entry.movementId, entry => entry.movementIndex);
            var allowed = new bool[singletonGroupIndexes.Length, movementIds.Length];
            var utilities = new BigInteger[
                singletonGroupIndexes.Length,
                movementIds.Length];
            var chosenCandidates = new AtomicSequenceCandidate?[
                singletonGroupIndexes.Length,
                movementIds.Length];
            BigInteger maximumUtility = BigInteger.Zero;

            for (int row = 0; row < singletonGroupIndexes.Length; row++)
            {
                int groupIndex = singletonGroupIndexes[row];
                foreach (AtomicSequenceCandidate candidate in
                         singletonCandidatesByGroup[groupIndex])
                {
                    if (!Fits(candidate, groupIndex))
                    {
                        continue;
                    }
                    int column = movementIndexes[candidate.MovementId];
                    BigInteger utility = candidate.UtilitiesByGroup[groupIndex];
                    if (!allowed[row, column] || utility > utilities[row, column])
                    {
                        allowed[row, column] = true;
                        utilities[row, column] = utility;
                        chosenCandidates[row, column] = candidate;
                        maximumUtility = BigInteger.Max(maximumUtility, utility);
                    }
                }
            }

            int[] assignment = SolveMaximumWeightAssignment(
                utilities,
                allowed,
                maximumUtility, cancellationToken);
            for (int row = 0; row < singletonGroupIndexes.Length; row++)
            {
                int column = assignment[row];
                if (column < 0 || !allowed[row, column] ||
                    chosenCandidates[row, column] is not AtomicSequenceCandidate chosen)
                {
                    return null;
                }
                selectedByGroupIndex[singletonGroupIndexes[row]] = chosen;
            }
        }

        if (!ReduceToBlockCapacity(
                workoutMinutes,
                sidedBlockBudget,
                fixedCandidates,
                selectedByGroupIndex,
                singletonCandidatesByGroup))
        {
            return null;
        }

        var exerciseIdByGroupIndex = new Dictionary<int, int>();
        BigInteger utilityTotal = BigInteger.Zero;
        foreach (AtomicSequenceCandidate candidate in fixedCandidates)
        {
            utilityTotal += candidate.Utility;
            for (int groupIndex = 0; groupIndex < groupCount; groupIndex++)
            {
                if ((candidate.CoverageMask & (1UL << groupIndex)) != 0)
                {
                    exerciseIdByGroupIndex[groupIndex] = candidate.ExerciseId;
                }
            }
        }
        foreach ((int groupIndex, AtomicSequenceCandidate candidate) in
                 selectedByGroupIndex)
        {
            exerciseIdByGroupIndex[groupIndex] = candidate.ExerciseId;
            utilityTotal += candidate.UtilitiesByGroup[groupIndex];
        }

        return exerciseIdByGroupIndex.Count == groupCount
            ? new AtomicSequenceLineup(exerciseIdByGroupIndex, utilityTotal,
                fixedCandidates.Concat(selectedByGroupIndex.Values).Sum(candidate => candidate.SidedBlocks))
            : null;
    }

    private static bool ReduceToBlockCapacity(
        int workoutMinutes,
        int sidedBlockBudget,
        IReadOnlyList<AtomicSequenceCandidate> fixedCandidates,
        IDictionary<int, AtomicSequenceCandidate> selectedByGroupIndex,
        IReadOnlyList<AtomicSequenceCandidate[]> singletonCandidatesByGroup)
    {
        bool CanAllocate()
        {
            AtomicSequenceCandidate[] placements = fixedCandidates
                .Concat(selectedByGroupIndex.Values)
                .ToArray();
            int baseBlockCount = placements.Sum(candidate => candidate.BlockCount);
            int sidesLeft = sidedBlockBudget - placements.Sum(candidate => candidate.SidedBlocks);
            if (baseBlockCount > workoutMinutes || sidesLeft < 0)
            {
                return false;
            }
            int remainingBlocks = workoutMinutes - baseBlockCount;
            if (remainingBlocks == 0)
            {
                return true;
            }
            if (placements.Any(candidate => candidate.BlockCount == 1 && candidate.SidedBlocks == 0))
                return true;
            bool budgetBinds = sidesLeft < remainingBlocks && placements.Any(candidate => candidate.SidedBlocks > 0);
            int budget = budgetBinds ? sidesLeft : 0;
            var fillable = WorkoutSequencePolicy.GetSequenceFillTable(remainingBlocks, budget,
                placements.Select(candidate => (candidate.BlockCount, budgetBinds ? candidate.SidedBlocks : 0, 0)));
            return fillable[remainingBlocks, budget] >= 0;
        }

        while (!CanAllocate())
        {
            int spareSidedBlocks = sidedBlockBudget - fixedCandidates.Concat(selectedByGroupIndex.Values)
                .Sum(candidate => candidate.SidedBlocks);
            HashSet<int> usedMovementIds = fixedCandidates
                .Concat(selectedByGroupIndex.Values)
                .Select(candidate => candidate.MovementId)
                .ToHashSet();
            (int GroupIndex, AtomicSequenceCandidate Candidate,
                BigInteger UtilityLoss, int SavedBlocks)? best = null;
            foreach ((int groupIndex, AtomicSequenceCandidate current) in
                     selectedByGroupIndex)
            {
                foreach (AtomicSequenceCandidate alternative in
                         singletonCandidatesByGroup[groupIndex])
                {
                    int savedBlocks = current.BlockCount - alternative.BlockCount;
                    int savedSidedBlocks = current.SidedBlocks - alternative.SidedBlocks;
                    if ((spareSidedBlocks < 0
                            ? savedSidedBlocks <= 0
                            : savedSidedBlocks < -spareSidedBlocks ||
                                savedBlocks < 0 || savedBlocks == 0 &&
                                (savedSidedBlocks <= 0 || sidedBlockBudget == int.MaxValue)) ||
                        alternative.MovementId != current.MovementId &&
                        usedMovementIds.Contains(alternative.MovementId))
                    {
                        continue;
                    }
                    BigInteger utilityLoss =
                        current.UtilitiesByGroup[groupIndex] -
                        alternative.UtilitiesByGroup[groupIndex];
                    if (best is null ||
                        utilityLoss < best.Value.UtilityLoss ||
                        utilityLoss == best.Value.UtilityLoss &&
                            savedBlocks < best.Value.SavedBlocks)
                    {
                        best = (groupIndex, alternative, utilityLoss, savedBlocks);
                    }
                }
            }

            if (best is null)
            {
                return false;
            }
            selectedByGroupIndex[best.Value.GroupIndex] = best.Value.Candidate;
        }

        return true;
    }

    private static int[] SolveMaximumWeightAssignment(
        BigInteger[,] utilities,
        bool[,] allowed,
        BigInteger maximumUtility,
        CancellationToken cancellationToken)
    {
        int rowCount = utilities.GetLength(0);
        int columnCount = utilities.GetLength(1);
        if (columnCount < rowCount)
        {
            return Enumerable.Repeat(-1, rowCount).ToArray();
        }

        BigInteger invalidCost =
            (maximumUtility + BigInteger.One) * (rowCount + 1);
        var costs = new BigInteger[rowCount, columnCount];
        for (int row = 0; row < rowCount; row++)
        {
            for (int column = 0; column < columnCount; column++)
            {
                costs[row, column] = allowed[row, column]
                    ? maximumUtility - utilities[row, column]
                    : invalidCost;
            }
        }

        var rowPotential = new BigInteger[rowCount + 1];
        var columnPotential = new BigInteger[columnCount + 1];
        var matchedRowByColumn = new int[columnCount + 1];
        var previousColumn = new int[columnCount + 1];
        for (int row = 1; row <= rowCount; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            matchedRowByColumn[0] = row;
            int column = 0;
            var minimumReducedCost = new BigInteger?[columnCount + 1];
            var visitedColumns = new bool[columnCount + 1];
            do
            {
                visitedColumns[column] = true;
                int currentRow = matchedRowByColumn[column];
                BigInteger? delta = null;
                int nextColumn = 0;
                for (int candidateColumn = 1;
                     candidateColumn <= columnCount;
                     candidateColumn++)
                {
                    if (visitedColumns[candidateColumn])
                    {
                        continue;
                    }
                    BigInteger reducedCost =
                        costs[currentRow - 1, candidateColumn - 1] -
                        rowPotential[currentRow] -
                        columnPotential[candidateColumn];
                    if (minimumReducedCost[candidateColumn] is null ||
                        reducedCost < minimumReducedCost[candidateColumn]!.Value)
                    {
                        minimumReducedCost[candidateColumn] = reducedCost;
                        previousColumn[candidateColumn] = column;
                    }
                    if (delta is null ||
                        minimumReducedCost[candidateColumn]!.Value < delta.Value)
                    {
                        delta = minimumReducedCost[candidateColumn];
                        nextColumn = candidateColumn;
                    }
                }
                if (delta is null)
                {
                    return Enumerable.Repeat(-1, rowCount).ToArray();
                }
                for (int candidateColumn = 0;
                     candidateColumn <= columnCount;
                     candidateColumn++)
                {
                    if (visitedColumns[candidateColumn])
                    {
                        rowPotential[matchedRowByColumn[candidateColumn]] +=
                            delta.Value;
                        columnPotential[candidateColumn] -= delta.Value;
                    }
                    else if (minimumReducedCost[candidateColumn] is not null)
                    {
                        minimumReducedCost[candidateColumn] =
                            minimumReducedCost[candidateColumn]!.Value - delta.Value;
                    }
                }
                column = nextColumn;
            }
            while (matchedRowByColumn[column] != 0);

            do
            {
                int priorColumn = previousColumn[column];
                matchedRowByColumn[column] = matchedRowByColumn[priorColumn];
                column = priorColumn;
            }
            while (column != 0);
        }

        var assignment = Enumerable.Repeat(-1, rowCount).ToArray();
        for (int column = 1; column <= columnCount; column++)
        {
            int row = matchedRowByColumn[column];
            if (row != 0)
            {
                assignment[row - 1] = column - 1;
            }
        }
        return assignment;
    }
}
