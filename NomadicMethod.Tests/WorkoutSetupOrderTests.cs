using System.Text.Json;
using System.Text.Json.Serialization;
using NomadicMethod.Models;
using NomadicMethod.Services;

namespace NomadicMethod.Tests;

public sealed class WorkoutSetupOrderTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };
    private const WorkoutModifiers Profile = WorkoutModifiers.Wall | WorkoutModifiers.Mirror |
        WorkoutModifiers.TallMirror | WorkoutModifiers.Floor | WorkoutModifiers.UpperBodyClothing |
        WorkoutModifiers.Elevation | WorkoutModifiers.RoomLocomotion;

    public static IEnumerable<object[]> Cases() => JsonDocument.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Assets", "setup-order-cases.json")))
        .RootElement.EnumerateArray().Select(item => new object[] { item.GetRawText() });

    [Theory]
    [MemberData(nameof(Cases))]
    public void BothPlatformsFollowTheSameSetupContract(string json)
    {
        SetupCase entry = JsonSerializer.Deserialize<SetupCase>(json, Options)!;
        Exercise[] exercises = entry.Exercises.Select(MakeExercise).ToArray();
        Dictionary<int, Exercise> byId = exercises.ToDictionary(e => e.Id);
        Exercise[] selected = exercises.Where(e => e.SequenceBlocks.Length > 0 &&
            e.Id != entry.CurrentId).ToArray();
        Exercise[] ordered = WorkoutSchedulePolicy.OrderBySetup(selected,
            e => e, e => e.Id, byId, entry.Modifiers, byId.GetValueOrDefault(entry.CurrentId));
        Assert.Equal(entry.Expected, ordered.Select(e => e.Id));
        Assert.Equal(selected.OrderBy(e => e.Id), ordered.OrderBy(e => e.Id));
        Assert.Equal(selected, exercises.Where(e => e.SequenceBlocks.Length > 0 && e.Id != entry.CurrentId));
    }

    [Theory]
    [InlineData(2, -1)]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    [InlineData(8, -1)]
    [InlineData(8, 0)]
    [InlineData(8, 1)]
    [InlineData(8, 2)]
    public void EquipmentAndLocomotionGroupsStayContiguousAcrossSurfaces(
        int equipmentCount, int currentSpace)
    {
        // Six stations exercise exact routing; twenty-four exercise its bounded
        // fallback. Each travel class has standing and floor/surface variants.
        Exercise[] exercises = Enumerable.Range(0, equipmentCount * 6).Select(i =>
            MakeExercise(new ExerciseSpec
            {
                Id = i + 1, Wall = (i / 6 & 1) != 0, Mirror = (i / 6 & 2) != 0,
                Elevation = (i / 6 & 4) != 0, Demand = i % 2,
                Floor = i % 2 != 0, Soft = i % 2 != 0,
                Locomotion = (LocomotionSpace)(i / 2 % 3),
            })).ToArray();
        var byId = exercises.ToDictionary(e => e.Id);
        Exercise[] ordered = WorkoutSchedulePolicy.OrderBySetup(exercises,
            e => e, e => e.Id, byId, Profile | WorkoutModifiers.FieldLocomotion,
            currentSpace >= 0 ? exercises[currentSpace * 2] : null);
        int[] equipment = ordered.Select(e => (e.Id - 1) / 6).ToArray();
        int[] visits = equipment.Where((value, i) => i == 0 || value != equipment[i - 1]).ToArray();
        Assert.Equal(equipmentCount, visits.Length);
        Assert.Equal(equipmentCount, visits.Distinct().Count());
        foreach (var group in ordered.GroupBy(e => (e.Id - 1) / 6))
        {
            int[] spaces = group.Select(e => (e.Id - 1) / 2 % 3).ToArray();
            int[] spaceVisits = spaces.Where((value, i) => i == 0 || value != spaces[i - 1]).ToArray();
            Assert.Equal(3, spaceVisits.Length);
            Assert.Equal(3, spaceVisits.Distinct().Count());
            Assert.Single(spaces.Where((value, i) => value != 0 && (i == 0 || spaces[i - 1] == 0)));
        }
        Assert.Equal(exercises.OrderBy(e => e.Id), ordered.OrderBy(e => e.Id));
        if (currentSpace >= 0)
        {
            Assert.Equal(0, visits[0]);
            Assert.Equal(currentSpace, (ordered[0].Id - 1) / 2 % 3);
        }
    }

    [Theory]
    [InlineData(15, false)]
    [InlineData(45, false)]
    [InlineData(90, false)]
    [InlineData(15, true)]
    [InlineData(45, true)]
    [InlineData(90, true)]
    public void ActualPreparedWorkoutsKeepEquipmentAndTravelGroupsTogether(int minutes, bool equipment)
    {
        Exercise[] catalog = Catalog();
        var byId = catalog.ToDictionary(e => e.Id);
        WorkoutModifiers modifiers = WorkoutModifiers.RoomLocomotion | WorkoutModifiers.FieldLocomotion;
        if (equipment) modifiers |= Profile | WorkoutModifiers.SoleWallContact;
        var service = new ExerciseSessionService(catalog, new Random(0));
        var state = new WorkoutState();
        service.Initialize(state);
        service.StartWorkout(state, minutes, modifiers);
        var setups = state.ActiveWorkoutSession!.InitialSelections.Select(s =>
            WorkoutSchedulePolicy.GetSequenceSetup(byId[s.RootExerciseId], byId, modifiers)).ToArray();
        int[] equipmentGroups = setups.Select(s => s.Station & 7).ToArray();
        int[] equipmentVisits = equipmentGroups.Where((value, i) => i == 0 || value != equipmentGroups[i - 1]).ToArray();
        Assert.Equal(equipmentVisits.Length, equipmentVisits.Distinct().Count());
        foreach (int group in equipmentGroups.Distinct())
        {
            int[] travel = setups.Where(s => (s.Station & 7) == group).Select(s => s.Station & 24).ToArray();
            int[] visits = travel.Where((value, i) => i == 0 || value != travel[i - 1]).ToArray();
            Assert.Equal(visits.Length, visits.Distinct().Count());
            Assert.True(travel.Where((value, i) => value != 0 && (i == 0 || travel[i - 1] == 0)).Count() <= 1);
        }
        Assert.Equal(minutes, service.GetActiveGroups(state).Count);
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("movement")]
    [InlineData("rest")]
    public void SetupOrderAndProgressSurviveColdReopen(string checkpoint)
    {
        Exercise[] catalog = Catalog();
        var service = new ExerciseSessionService(catalog, new Random(0));
        var state = new WorkoutState();
        service.Initialize(state);
        service.StartWorkout(state, 15, Profile);
        WorkoutGroup current = service.GetNextGroup(state)!;
        if (checkpoint == "movement") service.BeginMovement(state, current, 20_000,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 20_000);
        if (checkpoint == "rest") service.BeginRest(state, current,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 15_000);
        WorkoutGroup[] before = service.GetActiveGroups(state).ToArray();
        string log = JsonSerializer.Serialize(state.ActiveWorkoutSession);
        state = JsonSerializer.Deserialize<WorkoutState>(JsonSerializer.Serialize(state))!;
        service.RestoreAfterReopen(state);
        Assert.Equal(before, service.GetActiveGroups(state));
        Assert.Equal(log, JsonSerializer.Serialize(state.ActiveWorkoutSession));
        Assert.Equal(WorkoutSchedulePolicy.CircuitOrderVersion, state.ActiveSetupOrderVersion);
        if (checkpoint == "movement")
        {
            Assert.Equal(current.Id, state.PendingMovementGroupId);
            Assert.Equal(20_000, state.PendingMovementMillisecondsRemaining);
            Assert.Equal(0, state.PendingMovementEndsAtUnixMilliseconds);
        }
    }

    [Fact]
    public void PreLoggingReadyWorkoutRetainsItsOldDemandOrder()
    {
        var service = new ExerciseSessionService(Catalog(), new Random(0));
        var state = new WorkoutState();
        service.Initialize(state);
        service.StartWorkout(state, 15, Profile);
        state.ActiveSetupOrderVersion = 0;
        state.ActiveWorkoutSession = null;
        WorkoutGroup[] before = service.GetActiveGroups(state).ToArray();
        state = JsonSerializer.Deserialize<WorkoutState>(JsonSerializer.Serialize(state))!;
        service.RestoreAfterReopen(state);
        Assert.Equal(before, service.GetActiveGroups(state));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(WorkoutSchedulePolicy.CircuitOrderVersion)]
    public void CircuitsRotateWholeSetsOnlyWithinTheirSetupAndSurviveReopen(int setupOrderVersion)
    {
        var (service, state, fixture) = CircuitWorkout(setupOrderVersion);
        WorkoutGroup[] rounds = service.GetActiveGroups(state).ToArray();
        string[] expected = setupOrderVersion == 1
            ? fixture.Exercises.SelectMany(spec => fixture.Expected.Where(block =>
                block.StartsWith($"{spec.Id}/", StringComparison.Ordinal))).ToArray()
            : fixture.Expected;
        Assert.Equal(expected, rounds.Select(round =>
            $"{service.GetSelectedExercise(state, round).Id}/{round.SetNumber}/{round.SequenceBlockIndex + 1}"));
        Assert.Equal(Enumerable.Range(1, fixture.Minutes), rounds.Select(round => round.Order));
        Assert.Equal(ExerciseSequenceSideCue.ScreenRight, rounds[2].SequenceSideCue);
        Assert.Equal(ExerciseSequenceSideCue.ScreenLeft, rounds[3].SequenceSideCue);
        for (int i = 0; i < 3; i++) CompleteBlock(service, state);
        WorkoutGroup current = service.GetNextGroup(state)!;
        service.BeginRest(state, current, DateTimeOffset.UtcNow.AddSeconds(15).ToUnixTimeMilliseconds());
        Assert.False(service.KeepPendingRest(state));
        WorkoutGroup next = service.GetNextSequenceBlock(state, current)!;
        if (setupOrderVersion == WorkoutSchedulePolicy.CircuitOrderVersion)
        {
            Assert.Equal(2003, service.GetSelectedExercise(state, next).Id);
            Assert.False(service.IsSequenceContinuationBlock(state, next));
            Assert.Equal(new WorkoutDisplayProgress(3, 8), WorkoutDisplayPolicy.GetProgress(rounds, next));
            Assert.Equal(new[] { 3, 6, 9 }, state.ActiveWorkoutSession!.InitialSelections
                .Single(selection => selection.RootExerciseId == 2002).SetStartBlockOrders);
        }
        else
        {
            Assert.Equal(2002, service.GetSelectedExercise(state, next).Id);
            Assert.True(service.IsSequenceContinuationBlock(state, next));
        }

        state = Reload(state);
        service.RestoreAfterReopen(state);
        Assert.Equal(rounds, service.GetActiveGroups(state));
        Assert.Equal(current.Id, service.GetPendingRestGroup(state)?.Id);
        Assert.Equal(next.Id, service.GetNextSequenceBlock(state, current)?.Id);
        service.AdvanceSequence(state, current);
        service.ClearPendingRest(state);
        while (!state.WorkoutCompleted) CompleteBlock(service, state);
        Assert.Equal(fixture.Minutes, state.WorkoutHistory[^1].Blocks.Count);
        Assert.Equal(fixture.Exercises.Length, state.WorkoutHistory[^1].Decisions.Count);
    }

    [Fact]
    public void ShorteningACircuitKeepsCompletedSetsAndAllSetsOfThePausedExercise()
    {
        var (service, state, _) = CircuitWorkout(WorkoutSchedulePolicy.CircuitOrderVersion);
        for (int i = 0; i < 4; i++) CompleteBlock(service, state);
        WorkoutGroup current = service.GetNextGroup(state)!;
        WorkoutGroup[] before = service.GetActiveGroups(state).ToArray();
        service.BeginMovement(state, current, 25_000, DateTimeOffset.UtcNow.AddSeconds(25).ToUnixTimeMilliseconds());
        service.PauseMovement(state, current, 25_000, pausedByUser: true);
        string blocks = JsonSerializer.Serialize(state.ActiveWorkoutSession!.Blocks);

        Assert.Equal(7, service.GetMinimumActiveWorkoutMinutes(state));
        service.ResizeActiveWorkout(state, 10);
        WorkoutGroup[] after = service.GetActiveGroups(state).ToArray();
        Assert.Equal(10, after.Length);
        Assert.Equal(before.Take(5).Select(round => round.Id), after.Take(5).Select(round => round.Id));
        Assert.Equal(before.Where(round => round.SelectionKey == current.SelectionKey).Select(round => round.Id),
            after.Where(round => round.SelectionKey == current.SelectionKey).Select(round => round.Id));
        Assert.Equal(blocks, JsonSerializer.Serialize(state.ActiveWorkoutSession!.Blocks));
        WorkoutDurationChangeLog edit = Assert.Single(state.ActiveWorkoutSession.DurationChanges);
        Assert.Equal(after.Where(round => round.SelectionKey == current.SelectionKey).Select(round => round.Order),
            edit.PlannedSelections.Single(selection => selection.SelectionGroupId == current.SelectionKey).SetStartBlockOrders);

        state = Reload(state);
        service.RestoreAfterReopen(state);
        Assert.Equal(after, service.GetActiveGroups(state));
        Assert.Equal(current.Id, service.GetNextGroup(state)?.Id);
        Assert.Equal(25_000, state.PendingMovementMillisecondsRemaining);
    }

    [Fact]
    public void TurningOffFloorKeepsCompletedCircuitWorkAndRegroupsFutureSets()
    {
        var (service, state, _) = CircuitWorkout(WorkoutSchedulePolicy.CircuitOrderVersion);
        for (int i = 0; i < 4; i++) CompleteBlock(service, state);
        WorkoutGroup current = service.GetNextGroup(state)!;
        WorkoutGroup[] before = service.GetActiveGroups(state).ToArray();
        string blocks = JsonSerializer.Serialize(state.ActiveWorkoutSession!.Blocks);
        service.ReconfigureActiveWorkout(state, Profile & ~WorkoutModifiers.Floor, current.Id);
        WorkoutGroup[] after = service.GetActiveGroups(state).ToArray();

        Assert.Equal(before.Take(4).Select(round => round.Id), after.Take(4).Select(round => round.Id));
        Assert.Equal(15, after.Length);
        Assert.Equal(blocks, JsonSerializer.Serialize(state.ActiveWorkoutSession!.Blocks));
        Assert.All(after.Skip(4), round => Assert.True(service.GetSelectedExercise(state, round).OnlyFeetTouchGround));
        state = Reload(state);
        service.RestoreAfterReopen(state);
        Assert.Equal(after, service.GetActiveGroups(state));
        Assert.Equal(blocks, JsonSerializer.Serialize(state.ActiveWorkoutSession!.Blocks));
    }

    [Fact]
    public void HardFloorRefillsSevenMinutesWithoutRepeatingInclinePushUps()
    {
        var fixture = JsonSerializer.Deserialize<HardFloorVarietyCase>(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Assets", "hard-floor-variety.json")), Options)!;
        var catalog = Catalog().Where(e => fixture.ExerciseIds.Contains(e.Id)).ToArray();
        var service = new ExerciseSessionService(catalog, new Random(12));
        var state = new WorkoutState();
        state.ExerciseScoreAdjustmentsByPhase[WorkoutExercisePhase.Warmup] = fixture.WarmupScores;
        service.StartWorkout(state, fixture.Minutes, fixture.Modifiers);

        // Keep both calf-raise sides. Bodyweight Squats cover the hip slot vacated
        // by Reverse Tabletop. High Plank would recreate the hand conflict.
        var rounds = service.GetActiveGroups(state).ToArray();
        Assert.Equal(fixture.ExpectedBlocks, rounds.Select(r => service.GetSelectedExercise(state, r).Id).Order());
        var selections = state.ActiveWorkoutSession!.InitialSelections;
        Assert.All(selections, s => Assert.Equal(1, s.SetCount));
        Assert.Empty(MassGroupingTaxonomy.GetResolution(fixture.Minutes).Groups.Select(g => g.Id)
            .Except(selections.SelectMany(s => s.CoveredWorkoutGroupIds)));
        var saved = Reload(state);
        service.RestoreAfterReopen(saved);
        Assert.Equal(rounds, service.GetActiveGroups(saved));
    }

    private sealed record HardFloorVarietyCase(int Minutes, WorkoutModifiers Modifiers, int[] ExerciseIds,
        Dictionary<int, int> WarmupScores, int[] ExpectedBlocks);

    public static IEnumerable<object[]> HardFloorCases() => JsonDocument.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Assets", "hard-floor-schedule.json")))
        .RootElement.EnumerateArray().Select(item => new object[] { item.GetRawText() });

    [Theory]
    [MemberData(nameof(HardFloorCases))]
    public void HardFloorSchedulesPreserveFloorGroupingAndWholeSets(string json)
    {
        HardFloorCase fixture = JsonSerializer.Deserialize<HardFloorCase>(json, Options)!;
        var (service, state) = HardFloorWorkout(fixture);
        WorkoutGroup[] rounds = service.GetActiveGroups(state).ToArray();
        int[] ids = rounds.Select(round => service.GetSelectedExercise(state, round).Id).ToArray();
        if (fixture.Expected is { } expected)
            Assert.Equal(expected, ids);
        else
        {
            Assert.Equal(fixture.ExpectedSelections, ids.Distinct().Order());
            Assert.Equal(fixture.ExpectedBlockCount, ids.Length);
        }
        foreach (var set in rounds.GroupBy(round => (round.SelectionKey, round.SetNumber)))
        {
            Assert.Equal(Enumerable.Range(0, set.First().SequenceBlockCount), set.Select(round => round.SequenceBlockIndex));
            Assert.Equal(Enumerable.Range(set.First().Order, set.First().SequenceBlockCount), set.Select(round => round.Order));
        }

        state = Reload(state);
        service.RestoreAfterReopen(state);
        Assert.Equal(rounds, service.GetActiveGroups(state));
        if (rounds.Length < fixture.Minutes)
        {
            while (!state.WorkoutCompleted) CompleteBlock(service, state);
            Assert.Equal(rounds.Length, state.WorkoutHistory.Last().WorkoutMinutes);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void EnablingHardFloorPreservesPerformedWorkAndRemovesTheConflict(bool availableExtra, bool inRest)
    {
        HardFloorCase fixture = HardFloorCases().Select(entry =>
            JsonSerializer.Deserialize<HardFloorCase>((string)entry[0], Options)!).Single(entry => !entry.HardFloor);
        if (availableExtra)
            fixture = fixture with { Exercises = [.. fixture.Exercises, new ExerciseSpec
                { Id = 2107, Primary = CanonicalMuscleGroup.HipFlexors, AvailableOnly = true }] };
        var (service, state) = HardFloorWorkout(fixture);
        CompleteBlock(service, state);
        CompleteBlock(service, state);
        if (inRest)
            service.BeginRest(state, service.GetNextGroup(state)!, DateTimeOffset.UtcNow.AddSeconds(15).ToUnixTimeMilliseconds());
        WorkoutGroup[] performed = service.GetActiveGroups(state).Take(2).ToArray();
        string blocks = JsonSerializer.Serialize(state.ActiveWorkoutSession!.Blocks);

        service.ReconfigureActiveWorkout(state, state.ActiveWorkoutModifiers | WorkoutModifiers.HardFloor,
            service.GetNextGroup(state)!.Id);

        WorkoutGroup[] replanned = service.GetActiveGroups(state).ToArray();
        Assert.Equal(performed, replanned.Take(2));
        Assert.Equal(blocks, JsonSerializer.Serialize(state.ActiveWorkoutSession!.Blocks));
        int[] remaining = replanned.Skip(2).Select(round => service.GetSelectedExercise(state, round).Id).ToArray();
        if (availableExtra) Assert.Equal(new[] { 2102, 2102, 2107 }, remaining.Order());
        else Assert.Single(remaining.Distinct());
        var saved = Reload(state);
        service.RestoreAfterReopen(saved);
        Assert.Equal(replanned, service.GetActiveGroups(saved));
    }

    [Fact]
    public void ShuffleCannotIntroduceConsecutiveHandsOnFloorSelections()
    {
        HardFloorCase fixture = HardFloorCases().Select(entry =>
            JsonSerializer.Deserialize<HardFloorCase>((string)entry[0], Options)!)
            .Single(entry => entry.ExpectedSelections?.Contains(2105) == true);
        var (service, state) = HardFloorWorkout(fixture);
        WorkoutGroup current = service.GetNextGroup(state)!;
        while (service.GetSelectedExercise(state, current).Id != 2105)
        {
            CompleteBlock(service, state);
            current = Assert.IsType<WorkoutGroup>(service.GetNextGroup(state));
        }
        Assert.False(service.CanShuffleNextExercise(state, current));
    }

    private static (ExerciseSessionService Service, WorkoutState State) HardFloorWorkout(HardFloorCase fixture)
    {
        var service = new ExerciseSessionService(fixture.Exercises.Select(MakeExercise).ToArray(), new Random(12));
        WorkoutModifiers modifiers = Profile | (fixture.HardFloor ? WorkoutModifiers.HardFloor : WorkoutModifiers.None);
        var state = new WorkoutState
        {
            ActiveWorkoutMinutes = fixture.Minutes,
            ActiveWorkoutModifiers = modifiers,
            CatalogRevision = CatalogMigrationRules.CurrentCatalogRevision,
            ActiveCatalogRevision = CatalogMigrationRules.CurrentCatalogRevision,
            ActiveCoverageAccountingVersion = 2,
            ActiveSetupOrderVersion = WorkoutSchedulePolicy.CircuitOrderVersion,
            ActiveDurationSelectionGroupIds = [],
        };
        foreach (ExerciseSpec spec in fixture.Exercises.Where(spec => !spec.AvailableOnly))
        {
            string groupId = MassGroupingTaxonomy.GetGroup(30, spec.Primary).Id;
            state.ActiveDurationSelectionGroupIds.Add(groupId);
            state.SelectedExerciseIds[$"p{(int)modifiers}|{groupId}"] = spec.Id;
            state.ActiveSetCountsBySelectionGroupId[groupId] = spec.SetCount;
            if (spec.SetCount > 1) state.ActiveExtraSetSelectionGroupIds.Add(groupId);
        }
        service.ActivatePreparedWorkout(state);
        return (service, state);
    }

    private static (ExerciseSessionService Service, WorkoutState State, CircuitCase Fixture)
        CircuitWorkout(int setupOrderVersion)
    {
        CircuitCase fixture = JsonSerializer.Deserialize<CircuitCase>(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Assets", "circuit-schedule.json")), Options)!;
        var service = new ExerciseSessionService(Catalog().Concat(fixture.Exercises.Select(MakeExercise)).ToArray(), new Random(12));
        var state = new WorkoutState
        {
            ActiveWorkoutMinutes = fixture.Minutes,
            ActiveWorkoutModifiers = Profile,
            CatalogRevision = CatalogMigrationRules.CurrentCatalogRevision,
            ActiveCatalogRevision = CatalogMigrationRules.CurrentCatalogRevision,
            ActiveCoverageAccountingVersion = 2,
            ActiveSetupOrderVersion = setupOrderVersion,
            ActiveDurationSelectionGroupIds = [],
        };
        foreach (ExerciseSpec spec in fixture.Exercises)
        {
            string groupId = MassGroupingTaxonomy.GetGroup(30, spec.Primary).Id;
            state.ActiveDurationSelectionGroupIds.Add(groupId);
            state.ActiveSelectionGroupOrder.Add(groupId);
            state.SelectedExerciseIds[$"p{(int)Profile}|{groupId}"] = spec.Id;
            state.ActiveSetCountsBySelectionGroupId[groupId] = spec.SetCount;
            state.ActiveExtraSetSelectionGroupIds.Add(groupId);
        }
        service.ActivatePreparedWorkout(state);
        return (service, state, fixture);
    }

    private static WorkoutState Reload(WorkoutState state) =>
        JsonSerializer.Deserialize<WorkoutState>(JsonSerializer.Serialize(state))!;

    private static void CompleteBlock(ExerciseSessionService service, WorkoutState state)
    {
        WorkoutGroup group = service.GetNextGroup(state)!;
        service.BeginRest(state, group, DateTimeOffset.UtcNow.AddSeconds(15).ToUnixTimeMilliseconds());
        if (group.IsFinalSequenceRound) service.RecordOutcome(state, group, keep: true);
        else service.AdvanceSequence(state, group);
        service.ClearPendingRest(state);
    }

    private sealed record CircuitCase(int Minutes, ExerciseSpec[] Exercises, string[] Expected);
    private sealed record HardFloorCase(int Minutes, bool HardFloor, ExerciseSpec[] Exercises,
        int[]? Expected, int[]? ExpectedSelections, int ExpectedBlockCount);

    private static Exercise[] Catalog() => JsonSerializer.Deserialize<Exercise[]>(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Assets", "exercises.json")), Options)!;

    private static Exercise MakeExercise(ExerciseSpec spec) => new()
    {
        Id = spec.Id, Name = $"Fixture {spec.Id}", Video = "fixture.mp4",
        PrimaryCanonicalGroup = spec.Primary, SecondaryCanonicalGroups = [],
        Practice = "Fixture", MotionProfile = "Fixture", Mode = ExerciseMode.Repetition,
        Presentation = ExercisePresentation.Motion, HoldFramePercent = 0,
        SideSequence = ExerciseSideSequence.Continuous,
        SequenceBlocks = (spec.Blocks ?? [spec.Id]).Select((id, index) => new ExerciseSequenceBlock
        {
            ExerciseId = id, MirrorMedia = false,
            SideCue = !spec.PairedSides ? ExerciseSequenceSideCue.None :
                index == 0 ? ExerciseSequenceSideCue.ScreenRight : ExerciseSequenceSideCue.ScreenLeft,
        }).ToArray(),
        MuscularDemand = spec.Demand, WallRequired = spec.Wall, SoleWallContactRequired = spec.SoleWall,
        InsectCompatibility = ExerciseInsectCompatibility.Incompatible,
        UpperBodyClothingRequirement = ExerciseUpperBodyClothingRequirement.Agnostic,
        ShyCompatibility = ExerciseShyCompatibility.Compatible,
        ElevationRequired = spec.Elevation, JumpPlatformRequired = spec.JumpPlatform,
        MirrorRelationship = spec.Mirror ? ExerciseMirrorRelationship.BenefitsGreatly : ExerciseMirrorRelationship.Agnostic,
        MinimumMirrorCoverage = spec.Mirror ? ExerciseMirrorCoverage.FullBody : ExerciseMirrorCoverage.None,
        OnlyFeetTouchGround = !spec.Floor,
        FloorContactPoints = ExerciseFloorContact.Feet | (spec.HandsFreeFloor ? ExerciseFloorContact.Hips :
            spec.Floor ? ExerciseFloorContact.Hands : ExerciseFloorContact.Unreviewed),
        HardFloorCompatibility = spec.Soft ? ExerciseHardFloorCompatibility.Incompatible : ExerciseHardFloorCompatibility.Compatible,
        LocomotionSpace = spec.Locomotion, ShoeAgnostic = true,
        MaxSpaceMeters = spec.Locomotion == LocomotionSpace.Field ? 12 : spec.Locomotion == LocomotionSpace.Room ? 6 : 2,
        Equipment = "None", Silent = true,
    };

    private sealed class SetupCase
    {
        public string Name { get; set; } = "";
        public WorkoutModifiers Modifiers { get; set; }
        public int CurrentId { get; set; }
        public ExerciseSpec[] Exercises { get; set; } = [];
        public int[] Expected { get; set; } = [];
    }
    private sealed class ExerciseSpec
    {
        public int Id { get; set; }
        public int Demand { get; set; } = 1;
        public CanonicalMuscleGroup Primary { get; set; } = CanonicalMuscleGroup.AbdominalWall;
        public int SetCount { get; set; } = 1;
        public bool PairedSides { get; set; }
        public bool Wall { get; set; }
        public bool SoleWall { get; set; }
        public bool Mirror { get; set; }
        public bool Elevation { get; set; }
        public bool JumpPlatform { get; set; }
        public bool Floor { get; set; }
        public bool HandsFreeFloor { get; set; }
        public bool AvailableOnly { get; set; }
        public bool Soft { get; set; }
        public LocomotionSpace Locomotion { get; set; }
        public int[]? Blocks { get; set; }
    }
}
