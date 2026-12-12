using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NomadicMethod.Models;
using NomadicMethod.Services;

namespace NomadicMethod.Tests;

public sealed class WorkoutPlanningRestorationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };
    private const WorkoutModifiers Profile = WorkoutModifiers.Mirror | WorkoutModifiers.TallMirror |
        WorkoutModifiers.HardFloor | WorkoutModifiers.Wall;
    private static readonly DateTimeOffset Now = new(2026, 9, 26, 4, 0, 0, TimeSpan.Zero);
    private static Exercise[] Catalog() => JsonSerializer.Deserialize<Exercise[]>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "exercises.json")), JsonOptions)!;
    private static WorkoutState Reload(WorkoutState state) =>
        JsonSerializer.Deserialize<WorkoutState>(JsonSerializer.Serialize(state))!;
    private static WorkoutState RejectedState() => new()
    {
        ExerciseScoreAdjustmentsByPhase = new()
        {
            [WorkoutExercisePhase.Warmup] = new() { [130] = -4, [118] = -2, [132] = -2, [1028] = -2, [1031] = -2 },
        },
    };

    public static IEnumerable<object[]> Cases() => JsonSerializer.Deserialize<PlanningCase[]>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "workout-planning-cases.json")),
        JsonOptions)!.SelectMany(item => new[] { 1, 2, 3 }.Select(seed => new object[] { item, seed }));

    [Theory]
    [MemberData(nameof(Cases))]
    public void SharedContractKeepsExactDurationWholeCoverageAndTruthfulFeedback(PlanningCase item, int seed)
    {
        Exercise[] catalog = Catalog();
        foreach (Exercise exercise in catalog) exercise.Score = item.LegacyScore;
        var state = new WorkoutState { ExerciseScoreAdjustmentsByPhase = item.Adjustments };
        var service = new ExerciseSessionService(catalog, new Random(seed), () => Now);
        service.Initialize(state);
        string feedback = JsonSerializer.Serialize(state.ExerciseScoreAdjustmentsByPhase);
        service.StartWorkout(state, item.Minutes, (WorkoutModifiers)item.Modifiers);
        Assert.Equal(item.Minutes, service.GetActiveGroups(state).Count);
        Assert.Equal(item.Minutes, state.ActiveWorkoutSession!.WorkoutMinutes);
        Assert.Equal(feedback, JsonSerializer.Serialize(state.ExerciseScoreAdjustmentsByPhase));
        Assert.All(catalog, e => Assert.Equal(item.LegacyScore, e.Score));
        Assert.Empty(state.WorkoutHistory);
        var selections = state.ActiveWorkoutSession.InitialSelections;
        Assert.All(MassGroupingTaxonomy.GetResolution(item.ExpectedResolution).Groups, group =>
            Assert.Contains(group.Id, selections.SelectMany(s => s.CoveredWorkoutGroupIds)));
        Assert.Equal(item.ExpectedRejectedBlocks, selections.Where(s => s.SelectionScoreAtStart < 0)
            .Sum(s => s.SequenceBlockCount * s.SetCount));
        Assert.DoesNotContain(selections, s => item.ExcludedRoots.Contains(s.RootExerciseId));
        Assert.Equal(item.Minutes, selections.Sum(s => s.SequenceBlockCount * s.SetCount));
        foreach (var selection in selections)
        {
            Exercise root = service.GetSelectedExercise(state, service.GetActiveGroups(state)
                .First(g => g.SelectionKey == selection.SelectionGroupId));
            Assert.Equal(root.SequenceBlocks.Length, selection.SequenceBlockCount);
            var rounds = service.GetActiveGroups(state).Where(g => g.SelectionKey == selection.SelectionGroupId).ToArray();
            Assert.Equal(selection.SequenceBlockCount * selection.SetCount, rounds.Length);
            Assert.All(rounds, g => Assert.True(WorkoutModifierPolicy.IsCompatible(service.GetSelectedExercise(state, g), (WorkoutModifiers)item.Modifiers)));
        }
    }

    [Fact]
    public void LightAdaptationCannotSpendMoreBlocksOnDemandingWork()
    {
        Exercise[] catalog = Catalog();
        var baseline = new WorkoutState();
        var service = new ExerciseSessionService(catalog, new Random(5), () => Now);
        service.Initialize(baseline);
        service.StartWorkout(baseline, 7, Profile | WorkoutModifiers.Light);
        var state = RejectedState();
        service.Initialize(state);
        service.StartWorkout(state, 7, Profile | WorkoutModifiers.Light);
        int LightBlocks(WorkoutState s) => s.ActiveWorkoutSession!.InitialSelections
            .Where(p => catalog.Single(e => e.Id == p.RootExerciseId).SequenceBlocks
                .All(b => catalog.Single(e => e.Id == b.ExerciseId).MuscularDemand == 0))
            .Sum(p => p.SequenceBlockCount * p.SetCount);
        Assert.True(LightBlocks(state) >= LightBlocks(baseline));
        Assert.True(state.ActiveWorkoutIsLightDay);
        Assert.Equal(7, service.GetActiveGroups(state).Count);
    }

    private sealed record SquatFixture(int Minutes, WorkoutModifiers Modifiers, int[] ExerciseIds,
        int KeptCalfRaise, SquatCase[] Cases);
    private sealed record SquatCase(Dictionary<int, int> Warmup, int ExpectedPair, string ExpectedTarget);
    private static SquatFixture Squats() => JsonSerializer.Deserialize<SquatFixture>(File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "Assets", "rejected-squat.json")), JsonOptions)!;

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(7)]
    public void KeptSkaterSquatNeedsRoomForBothLegs(int minutes)
    {
        var fixture = Squats();
        var catalog = Catalog().Where(e => fixture.ExerciseIds.Contains(e.Id) && e.Id != 145).ToArray();
        var service = new ExerciseSessionService(catalog, new Random(12), () => Now);
        var state = new WorkoutState();
        service.Initialize(state);
        state.KeptExerciseRootIdsBySelectionGroupId["r7.knee-extensors"] = [1755];
        state.ExerciseScoreAdjustmentsByPhase[WorkoutExercisePhase.Warmup] = new() { [1755] = 6 };
        service.StartWorkout(state, minutes, fixture.Modifiers);
        var rounds = service.GetActiveGroups(state).ToArray();
        Assert.Equal(minutes, rounds.Length);
        var legs = rounds.Where(g => service.GetSelectedExercise(state, g).Id == 1755).ToArray();
        Assert.Equal(minutes == 7 ? 2 : 0, legs.Length);
        if (legs.Length == 0) return;
        Assert.Equal(Array.IndexOf(rounds, legs[0]) + 1, Array.IndexOf(rounds, legs[1]));
        Assert.Equal(new[] { ExerciseSequenceSideCue.ScreenLeft, ExerciseSequenceSideCue.ScreenRight },
            legs.Select(g => g.SequenceSideCue));
        Assert.True(service.IsIntermediateSequenceBlock(state, legs[0]));
        Assert.False(service.IsIntermediateSequenceBlock(state, legs[1]));
        Assert.Equal(2, rounds.Count(g => g.SequenceSideCue != ExerciseSequenceSideCue.None));
        var selection = Assert.Single(state.ActiveWorkoutSession!.InitialSelections, s => s.RootExerciseId == 1755);
        Assert.Equal(2, selection.SequenceBlockCount);
        Assert.Equal(1, selection.SetCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void DownvotedSquatsDoNotReturnWhenPairsCompeteForTime(int caseIndex)
    {
        var fixture = Squats();
        var item = fixture.Cases[caseIndex];
        var catalog = Catalog().Where(e => fixture.ExerciseIds.Contains(e.Id)).ToArray();
        var service = new ExerciseSessionService(catalog, new Random(12), () => Now);
        var state = new WorkoutState();
        service.Initialize(state);
        state.ExerciseScoreAdjustmentsByPhase[WorkoutExercisePhase.Warmup] = new(item.Warmup);
        state.KeptExerciseRootIdsBySelectionGroupId["r7.lower-legs-feet"] = [fixture.KeptCalfRaise];
        service.StartWorkout(state, fixture.Minutes, fixture.Modifiers);

        var rounds = service.GetActiveGroups(state).ToArray();
        Assert.Equal(fixture.Minutes, rounds.Length);
        Assert.Equal(2, rounds.Count(g => service.GetSelectedExercise(state, g).Id == item.ExpectedPair));
        var selections = state.ActiveWorkoutSession!.InitialSelections;
        Assert.Contains(item.ExpectedTarget, selections.SelectMany(s => s.CoveredWorkoutGroupIds));
        Assert.All(selections, s =>
        {
            Assert.DoesNotContain(s.RootExerciseId, item.Warmup.Keys);
            Assert.Equal(1, s.SetCount);
        });
        Assert.Equal(item.Warmup, state.ExerciseScoreAdjustmentsByPhase[WorkoutExercisePhase.Warmup]);
        Assert.Contains(fixture.KeptCalfRaise, state.KeptExerciseRootIdsBySelectionGroupId["r7.lower-legs-feet"]);
        var saved = Reload(state);
        service.RestoreAfterReopen(saved);
        Assert.Equal(rounds, service.GetActiveGroups(saved));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExhaustedChoicesRotateByLastDownvoteInThisPhase(bool shuffle)
    {
        var catalog = Catalog().Where(e => e.Id is 101 or 130 or 1130 or 1402).ToArray();
        var service = new ExerciseSessionService(catalog, new Random(12), () => Now);
        var state = new WorkoutState();
        service.Initialize(state);
        state.ExerciseScoreAdjustmentsByPhase[WorkoutExercisePhase.Warmup] = new() { [101] = -3, [130] = -2 };
        state.ExerciseScoreAdjustmentsByPhase[WorkoutExercisePhase.PeakPerformance] = new() { [101] = -1 };
        foreach (int id in new[] { 101, 101, 101, 130, 130, 101 })
        {
            var log = new WorkoutSessionLog { SessionId = state.NextWorkoutSessionId++, Status = WorkoutSessionStatus.Interrupted };
            var phase = state.WorkoutHistory.Count == 5 ? WorkoutExercisePhase.PeakPerformance : WorkoutExercisePhase.Warmup;
            if (shuffle && id == 130)
                log.SelectionChanges.Add(new() { RejectedRootExerciseId = id, ExercisePhase = phase });
            else
                log.Decisions.Add(new() { RootExerciseId = id, ExercisePhase = phase, Outcome = ExerciseOutcome.X });
            state.WorkoutHistory.Add(log);
        }
        service.StartWorkout(state, 3, WorkoutModifiers.Floor | WorkoutModifiers.Elevation);
        var selections = state.ActiveWorkoutSession!.InitialSelections;
        Assert.Contains(selections, s => s.RootExerciseId == 101);
        Assert.DoesNotContain(selections, s => s.RootExerciseId == 130);
        Assert.Equal(3, service.GetActiveGroups(state).Count);
        Assert.Equal(6, state.WorkoutHistory.Count);
        Assert.Equal(-2, state.ExerciseScoreAdjustmentsByPhase[WorkoutExercisePhase.Warmup][130]);
    }

    public static IEnumerable<object[]> RejectedSlotCases() =>
        JsonSerializer.Deserialize<RejectedSlotCase[]>(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "Assets", "rejected-slot-fallback-cases.json")), JsonOptions)!
            .Select(item => new object[] { item });

    [Theory]
    [MemberData(nameof(RejectedSlotCases))]
    public void RejectedSingletonCanUseABroaderSiblingTarget(RejectedSlotCase item)
    {
        // Retain the historical singleton scenario after genuine catalog gaps
        // are filled. The current full catalog has separate five-choice tests.
        JsonArray legacy = JsonSerializer.SerializeToNode(Catalog().Where(e => e.Id < 1730),
            new JsonSerializerOptions(JsonOptions) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!.AsArray();
        legacy.Single(e => e!["id"]!.GetValue<int>() == 1069)!["hardFloorCompatibility"] = "Incompatible";
        Exercise[] catalog = legacy.Deserialize<Exercise[]>(JsonOptions)!;
        var state = new WorkoutState
        {
            CatalogRevision = CatalogMigrationRules.CurrentCatalogRevision,
            ExerciseScoreAdjustmentsByPhase = Enum.GetValues<WorkoutExercisePhase>()
                .Where(p => p != WorkoutExercisePhase.Unknown).ToDictionary(p => p,
                    _ => new Dictionary<int, int> { [item.RejectedRoot] = -2 }),
            KeptExerciseRootIdsBySelectionGroupId = new()
            {
                ["r30.pelvic-floor-perineum"] = [item.RejectedRoot],
            },
        };
        string feedback = JsonSerializer.Serialize(state.ExerciseScoreAdjustmentsByPhase);
        var service = new ExerciseSessionService(catalog, new Random(5), () => Now);
        service.Initialize(state);
        service.StartWorkout(state, item.Minutes, (WorkoutModifiers)item.Modifiers);
        var selections = state.ActiveWorkoutSession!.InitialSelections;
        Assert.DoesNotContain(selections, s => s.RootExerciseId == item.RejectedRoot);
        Assert.Equal(!item.Broaden, selections.Any(s => s.CoveredWorkoutGroupIds.Contains("r30.pelvic-floor-perineum")));
        if (item.Broaden)
            Assert.Contains(service.GetActiveGroups(state), group =>
                group.CanonicalGroups.Contains(CanonicalMuscleGroup.PelvicFloorAndPerineum) &&
                group.CanonicalGroups.Count > 1);
        Assert.Equal(item.Minutes, service.GetActiveGroups(state).Count);
        Assert.Equal(item.Minutes, selections.Sum(s => s.SequenceBlockCount * s.SetCount));
        Assert.Equal(feedback, JsonSerializer.Serialize(state.ExerciseScoreAdjustmentsByPhase));
        Assert.Contains(item.RejectedRoot, state.KeptExerciseRootIdsBySelectionGroupId["r30.pelvic-floor-perineum"]);
        Assert.Empty(state.WorkoutHistory);
        Assert.Empty(state.ActiveWorkoutSession.Blocks);
        Assert.Empty(state.ActiveWorkoutSession.Decisions);
        Assert.All(service.GetActiveGroups(state), round => Assert.True(
            WorkoutModifierPolicy.IsCompatible(service.GetSelectedExercise(state, round), (WorkoutModifiers)item.Modifiers)));
        WorkoutGroup[] rounds = service.GetActiveGroups(state).ToArray();
        string log = JsonSerializer.Serialize(state.ActiveWorkoutSession);
        state = Reload(state);
        service.RestoreAfterReopen(state);
        Assert.Equal(rounds, service.GetActiveGroups(state));
        Assert.Equal(log, JsonSerializer.Serialize(state.ActiveWorkoutSession));
    }

    [Fact]
    public void DurationExtensionAvoidsARejectedFutureSlotWithoutChangingCurrentWork()
    {
        var service = new ExerciseSessionService(Catalog(), new Random(5), () => Now);
        var state = new WorkoutState
        {
            CatalogRevision = CatalogMigrationRules.CurrentCatalogRevision,
            ExerciseScoreAdjustmentsByPhase = Enum.GetValues<WorkoutExercisePhase>()
                .Where(p => p != WorkoutExercisePhase.Unknown).ToDictionary(p => p,
                    _ => new Dictionary<int, int> { [918] = -2 }),
        };
        service.Initialize(state);
        service.StartWorkout(state, 15, (WorkoutModifiers)5232);
        WorkoutGroup current = service.GetNextGroup(state)!;
        WorkoutGroup[] currentSequence = service.GetActiveGroups(state)
            .Where(g => g.SelectionKey == current.SelectionKey).ToArray();
        string feedback = JsonSerializer.Serialize(state.ExerciseScoreAdjustmentsByPhase);
        long sessionId = state.ActiveWorkoutSession!.SessionId;
        service.ResizeActiveWorkout(state, 45);
        Assert.Equal(currentSequence, service.GetActiveGroups(state).Take(currentSequence.Length));
        Assert.Equal(current.Id, service.GetNextGroup(state)!.Id);
        Assert.Equal(sessionId, state.ActiveWorkoutSession.SessionId);
        Assert.Equal(45, service.GetActiveGroups(state).Count);
        Assert.DoesNotContain(state.ActiveWorkoutSession.DurationChanges.Single().PlannedSelections,
            s => s.RootExerciseId == 918);
        Assert.Equal(feedback, JsonSerializer.Serialize(state.ExerciseScoreAdjustmentsByPhase));
        Assert.Empty(state.ActiveWorkoutSession.Blocks);
        Assert.Empty(state.ActiveWorkoutSession.Decisions);
    }

    [Fact]
    public void StillKeptSingletonRetainsPriorityOverItsOldGlobalNegativeScore()
    {
        Exercise[] catalog = Catalog();
        catalog.Single(e => e.Id == 918).Score = -2;
        var state = new WorkoutState
        {
            CatalogRevision = CatalogMigrationRules.CurrentCatalogRevision,
            KeptExerciseRootIdsBySelectionGroupId = new() { ["r30.pelvic-floor-perineum"] = [918] },
        };
        var service = new ExerciseSessionService(catalog, new Random(5), () => Now);
        service.Initialize(state);
        service.StartWorkout(state, 30, (WorkoutModifiers)5232);
        Assert.Contains(state.ActiveWorkoutSession!.InitialSelections,
            s => s.CoveredWorkoutGroupIds.Contains("r30.pelvic-floor-perineum"));
        Assert.Contains(state.ActiveWorkoutSession!.InitialSelections, s => s.RootExerciseId == 918);
        Assert.Equal(-2, catalog.Single(e => e.Id == 918).Score);
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(5, false)]
    [InlineData(7, false)]
    [InlineData(3, true)]
    [InlineData(5, true)]
    [InlineData(7, true)]
    public void ShortWorkoutsKeepMuscleGroupsAndCompletePreferredSequences(int minutes, bool light)
    {
        Exercise[] catalog = Catalog();
        foreach (Exercise exercise in catalog)
            exercise.Score = exercise.SequenceBlocks.Length == 1 ? -5 : 50;
        var state = new WorkoutState();
        var service = new ExerciseSessionService(catalog, new Random(5), () => Now);
        WorkoutModifiers modifiers = Profile | (light ? WorkoutModifiers.Light : WorkoutModifiers.None);
        service.Initialize(state);
        service.StartWorkout(state, minutes, modifiers);
        AssertCompleteGroups();
        service.ShuffleNextExercise(state, service.GetNextGroup(state)!);
        AssertCompleteGroups();
        service.ReconfigureActiveWorkout(state,
            modifiers ^ WorkoutModifiers.Mirror ^ WorkoutModifiers.TallMirror,
            service.GetNextGroup(state)!.Id);
        AssertCompleteGroups();

        void AssertCompleteGroups()
        {
            var rounds = service.GetActiveGroups(state);
            Assert.Equal(minutes, rounds.Count);
            foreach (var selection in rounds.GroupBy(g => g.SelectionKey))
            {
                int blocks = selection.First().SequenceBlockCount;
                Assert.Equal(0, selection.Count() % blocks);
                Assert.Equal(Enumerable.Range(0, selection.Count()).Select(i => i % blocks), selection.Select(g => g.SequenceBlockIndex));
            }
            Assert.All(MassGroupingTaxonomy.GetResolution(minutes).Groups, group =>
                Assert.Contains(group.Id, state.ActiveWorkoutSession!.InitialSelections.SelectMany(s => s.CoveredWorkoutGroupIds)));
        }
    }

    [Fact]
    public void ExistingReadyWorkoutDoesNotReplanItsGroupsOnUpgrade()
    {
        var service = new ExerciseSessionService(Catalog(), new Random(5), () => Now);
        var state = new WorkoutState();
        service.Initialize(state);
        service.StartWorkout(state, 7, Profile);
        state.ExerciseScoreAdjustmentsByPhase = RejectedState().ExerciseScoreAdjustmentsByPhase;
        WorkoutGroup[] rounds = service.GetActiveGroups(state).ToArray();
        string session = JsonSerializer.Serialize(state.ActiveWorkoutSession);
        string groups = JsonSerializer.Serialize(state.ActiveDurationSelectionGroupIds);
        state = Reload(state);
        service.RestoreAfterReopen(state);
        Assert.Equal(rounds, service.GetActiveGroups(state));
        Assert.Equal(session, JsonSerializer.Serialize(state.ActiveWorkoutSession));
        Assert.Equal(groups, JsonSerializer.Serialize(state.ActiveDurationSelectionGroupIds));
    }

    [Fact]
    public void LegacyBroaderWorkoutRestoresPausedSidesAndRetainsCompletedWorkThroughEdits()
    {
        Exercise[] catalog = Catalog();
        var service = new ExerciseSessionService(catalog, new Random(5), () => Now);
        var state = JsonSerializer.Deserialize<WorkoutState>(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Assets", "legacy-adaptive-session.json")), JsonOptions)!;
        Assert.NotNull(state.ActiveDurationSelectionGroupIds);
        WorkoutGroup current = service.GetNextGroup(state)!;
        WorkoutGroup[] rounds = service.GetActiveGroups(state).ToArray();
        string blocks = JsonSerializer.Serialize(state.ActiveWorkoutSession!.Blocks);
        string feedback = JsonSerializer.Serialize(state.ExerciseScoreAdjustmentsByPhase);
        long sessionId = state.ActiveWorkoutSession.SessionId;
        state = Reload(state);
        service.RestoreAfterReopen(state);
        Assert.Equal(rounds, service.GetActiveGroups(state));
        Assert.Equal(25_000, state.PendingMovementMillisecondsRemaining);
        Assert.Equal(current.Id, state.PendingMovementGroupId);
        service.ResizeActiveWorkout(state, 15);
        Assert.Equal(15, service.GetActiveGroups(state).Count);
        Assert.Equal(current.Id, service.GetNextGroup(state)!.Id);
        service.ReconfigureActiveWorkout(state, Profile ^ WorkoutModifiers.Mirror ^ WorkoutModifiers.TallMirror, current.Id);
        Assert.Equal(15, service.GetActiveGroups(state).Count);
        Assert.Equal(blocks, JsonSerializer.Serialize(state.ActiveWorkoutSession!.Blocks));
        Assert.Equal(feedback, JsonSerializer.Serialize(state.ExerciseScoreAdjustmentsByPhase));
        Assert.Equal(sessionId, state.ActiveWorkoutSession.SessionId);
        Assert.Single(state.ActiveWorkoutSession.DurationChanges);
    }

    public sealed record PlanningCase(string Name, int Minutes, int Modifiers,
        Dictionary<WorkoutExercisePhase, Dictionary<int, int>> Adjustments, int LegacyScore,
        int ExpectedResolution, int ExpectedRejectedBlocks, int[] ExcludedRoots);
    public sealed record RejectedSlotCase(string Name, int Minutes, int Modifiers, int RejectedRoot, bool Broaden);
}
