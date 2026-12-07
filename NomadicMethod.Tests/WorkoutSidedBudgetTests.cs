using System.Text.Json;
using NomadicMethod.Models;
using NomadicMethod.Services;

namespace NomadicMethod.Tests;

public sealed class WorkoutSidedBudgetTests
{
    private sealed record Case(int Minutes, int[] PairLengths, int ExpectedBlocks);

    private static Case[] ReadCases() => JsonSerializer.Deserialize<Case[]>(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Assets", "sided-budget-cases.json")), new JsonSerializerOptions
        { PropertyNameCaseInsensitive = true })!;

    public static IEnumerable<object[]> Durations() => ReadCases().Select(item => new object[] { item.Minutes });

    [Theory]
    [MemberData(nameof(Durations))]
    public void PreferredPairsFitWithinCompleteAnatomicalCoverageAndTheSessionLimit(int minutes)
    {
        Case item = ReadCases().Single(item => item.Minutes == minutes);
        var (service, state, _) = Start(item);
        WorkoutGroup[] rounds = service.GetActiveGroups(state).ToArray();
        Assert.Equal(minutes, rounds.Length);
        Assert.Equal(item.ExpectedBlocks, CountSidedBlocks(service, state));
        foreach (var set in rounds.GroupBy(round => (round.SelectionKey, round.SetNumber)))
        {
            WorkoutGroup[] blocks = set.ToArray();
            Assert.Equal(blocks.First().SequenceBlockCount, blocks.Length);
            Assert.Equal(Enumerable.Range(blocks.First().Order, blocks.Length), blocks.Select(block => block.Order));
        }
        Assert.Empty(MassGroupingTaxonomy.GetResolution(minutes).Groups.Select(group => group.Id)
            .Except(state.ActiveWorkoutSession!.InitialSelections.SelectMany(selection => selection.CoveredWorkoutGroupIds)));
    }

    [Fact]
    public void ShorteningCanKeepAStartedPairAboveTheNewCap()
    {
        Case item = ReadCases().Single(item => item.Minutes == 7);
        var (service, state, catalog) = Start(item);
        WorkoutGroup first = service.GetNextGroup(state)!;
        Assert.NotEqual(ExerciseSequenceSideCue.None, first.SequenceSideCue);
        service.BeginRest(state, first, DateTimeOffset.UnixEpoch.AddSeconds(15).ToUnixTimeMilliseconds());
        service.AdvanceSequence(state, first);
        service.ClearPendingRest(state);
        WorkoutGroup current = service.GetNextGroup(state)!;

        service.ResizeActiveWorkout(state, 5);
        Assert.Equal(5, service.GetActiveGroups(state).Count);
        Assert.Equal(2, CountSidedBlocks(service, state));
        Assert.Equal(current.Id, service.GetNextGroup(state)!.Id);
        Assert.Single(state.ActiveWorkoutSession!.Blocks);

        WorkoutState saved = JsonSerializer.Deserialize<WorkoutState>(JsonSerializer.Serialize(state))!;
        var restored = new ExerciseSessionService(catalog, new Random(123));
        restored.RestoreAfterReopen(saved);
        Assert.Equal(service.GetActiveGroups(state), restored.GetActiveGroups(saved));
        Assert.Equal(2, CountSidedBlocks(restored, saved));
    }

    [Fact]
    public void AllSidedCatalogCannotFillAWorkoutUnderTheLimit()
    {
        Exercise[] catalog = MassGroupingTaxonomy.GetResolution(7).Groups
            .Select((group, index) => MakeExercise(9000 + index, group.CanonicalGroups, 2)).ToArray();
        var service = ExerciseSessionService.CreateForApplication(catalog);
        var state = new WorkoutState();
        var error = Assert.Throws<InvalidOperationException>(() => service.StartWorkout(state, 7, WorkoutModifiers.None));
        Assert.Contains("sided exercise limit", error.Message);
        Assert.Equal(0, state.ActiveWorkoutMinutes);
        Assert.Null(state.ActiveWorkoutSession);
    }

    [Fact]
    public void LightRepeatsSpendTheSameSidedBudget()
    {
        WorkoutGroup[] groups = MassGroupingTaxonomy.GetResolution(7).Groups.ToArray();
        Exercise[] catalog = groups.Select((group, index) => MakeExercise(9000 + index,
            group.CanonicalGroups, blocks: index == groups.Length - 1 ? 2 : 1)).ToArray();
        var service = new ExerciseSessionService(catalog, new Random(1));
        var state = new WorkoutState
        {
            ActiveCoverageAccountingVersion = 3,
            ActiveWorkoutMinutes = 15,
            ActiveWorkoutModifiers = WorkoutModifiers.Light,
            ActiveDurationSelectionGroupIds = groups.Select(group => group.Id).ToList(),
        };
        foreach (var (group, exercise) in groups.Zip(catalog))
            state.SelectedExerciseIds[$"p{(int)WorkoutModifiers.Light}|{group.Id}"] = exercise.Id;
        Assert.Equal(15, service.GetActiveGroups(state).Count);
        Assert.Equal(4, CountSidedBlocks(service, state));
    }

    private static int CountSidedBlocks(ExerciseSessionService service, WorkoutState state) =>
        service.GetActiveGroups(state).GroupBy(round => round.SelectionKey)
            .Sum(rounds => WorkoutSequencePolicy.GetSidedBlockCount(service.GetSelectedExercise(state, rounds.First())) *
                rounds.First().SetCount);

    private static (ExerciseSessionService Service, WorkoutState State, Exercise[] Catalog) Start(Case item)
    {
        WorkoutGroup[] groups = MassGroupingTaxonomy.GetResolution(item.Minutes).Groups.ToArray();
        int sharedCount = 1 + item.PairLengths.Sum(length => length - 1);
        var catalog = groups.Select((group, index) => MakeExercise(9000 + index, group.CanonicalGroups)).ToList();
        catalog.Add(MakeExercise(9100, groups.Take(sharedCount).SelectMany(group => group.CanonicalGroups)));
        for (int index = 0; index < item.PairLengths.Length; index++)
            catalog.Add(MakeExercise(9200 + index, groups[sharedCount + index].CanonicalGroups,
                item.PairLengths[index], 100 - index));
        var service = new ExerciseSessionService(catalog, new Random(1));
        var state = new WorkoutState();
        service.StartWorkout(state, item.Minutes, WorkoutModifiers.None);
        return (service, state, catalog.ToArray());
    }

    private static Exercise MakeExercise(int id, IEnumerable<CanonicalMuscleGroup> muscles, int blocks = 1, int score = 0)
    {
        CanonicalMuscleGroup[] coverage = muscles.ToArray();
        return new Exercise
        {
            Id = id, Name = $"Exercise {id}", Video = $"exercise_{id}.mp4",
            Practice = "Test", MotionProfile = "Test", Mode = ExerciseMode.Repetition, Score = score,
            Presentation = ExercisePresentation.Motion, HoldFramePercent = 0,
            PrimaryCanonicalGroup = coverage[0], SecondaryCanonicalGroups = coverage[1..],
            MuscularDemand = blocks > 1 ? 0 : 1,
            SideSequence = blocks > 1 ? ExerciseSideSequence.ScreenLeftThenRight : ExerciseSideSequence.Continuous,
            SequenceBlocks = Enumerable.Range(0, blocks).Select(index => new ExerciseSequenceBlock
            {
                ExerciseId = id, MirrorMedia = blocks > 1 && index == 1,
                SideCue = blocks == 1 ? ExerciseSequenceSideCue.None : index switch
                {
                    0 => ExerciseSequenceSideCue.ScreenLeft,
                    1 => ExerciseSequenceSideCue.ScreenRight,
                    _ => ExerciseSequenceSideCue.None,
                },
            }).ToArray(),
            OnlyFeetTouchGround = true, ShoeAgnostic = true, MaxSpaceMeters = 2, Equipment = "None", Silent = true,
            HardFloorCompatibility = ExerciseHardFloorCompatibility.Compatible,
            MirrorRelationship = ExerciseMirrorRelationship.Agnostic,
            UpperBodyClothingRequirement = ExerciseUpperBodyClothingRequirement.Agnostic,
            ShyCompatibility = ExerciseShyCompatibility.Compatible,
        };
    }
}
