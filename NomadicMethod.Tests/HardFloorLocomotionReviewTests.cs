using System.Text.Json;
using System.Text.Json.Serialization;
using NomadicMethod.Models;
using NomadicMethod.Services;

namespace NomadicMethod.Tests;

public sealed class HardFloorLocomotionReviewTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };
    private const WorkoutModifiers Profile = WorkoutModifiers.Floor | WorkoutModifiers.HardFloor |
        WorkoutModifiers.RoomLocomotion | WorkoutModifiers.Wall | WorkoutModifiers.SoleWallContact;
    private const string CalfSlot = "r30.calf-deep-posterior-leg-plantar-foot";
    private static readonly DateTimeOffset Now = new(2026, 11, 11, 2, 0, 0, TimeSpan.Zero);
    private static readonly int[] RestrictedIds = [119, 194];
    private static readonly int[] RestoredIds = [414, 415, 416, 999];
    private static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", name);
    private static Exercise[] Catalog() => JsonSerializer.Deserialize<Exercise[]>(File.ReadAllText(Asset("exercises.json")), Options)!;
    private static JsonDocument Review() => JsonDocument.Parse(File.ReadAllText(Asset("hard-floor-locomotion-review.json")));

    [Fact]
    public void OctoberReviewMatchesItsCatalogRevision()
    {
        using JsonDocument review = Review();
        int revision = review.RootElement.GetProperty("catalogRevision").GetInt32();
        IReadOnlyList<Exercise> catalog = WorkoutCatalogPolicy.ForWorkout(Catalog(), revision);
        var byId = catalog.ToDictionary(exercise => exercise.Id);
        JsonElement[] entries = review.RootElement.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Equal(44, entries.Length);
        Assert.Equal(44, entries.Select(entry => WorkoutModifierPolicy.GetSessionMovementId(byId[entry.GetProperty("id").GetInt32()])).Distinct().Count());
        Assert.Equal(11, entries.Count(entry => entry.GetProperty("compatibility").GetString() == "Compatible"));
        foreach (JsonElement entry in entries)
        {
            Exercise exercise = byId[entry.GetProperty("id").GetInt32()];
            bool compatible = entry.GetProperty("compatibility").GetString() == "Compatible";
            Assert.Equal(ExerciseNamePolicy.DisplayName(exercise.Id,
                entry.GetProperty("name").GetString()!), exercise.Name);
            Assert.Equal(Enum.Parse<ExerciseFloorContact>(entry.GetProperty("floorContactPoints").GetString()!), exercise.FloorContactPoints);
            Assert.Equal(compatible ? ExerciseHardFloorCompatibility.Compatible : ExerciseHardFloorCompatibility.Incompatible, exercise.HardFloorCompatibility);
            Assert.Equal(compatible, WorkoutModifierPolicy.IsCompatible(exercise, Profile));
            Assert.True(WorkoutModifierPolicy.IsCompatible(exercise, (Profile & ~WorkoutModifiers.HardFloor) | WorkoutModifiers.UpperBodyClothing));
            if (compatible)
                Assert.Equal(exercise.OnlyFeetTouchGround, WorkoutModifierPolicy.IsCompatible(exercise, Profile & ~WorkoutModifiers.Floor));
        }
    }

    [Fact]
    public void CurrentHardFloorVerdictsMatchTheOwnerReview()
    {
        Exercise[] catalog = Catalog();
        var byId = catalog.ToDictionary(exercise => exercise.Id);
        IReadOnlyList<Exercise> prior = WorkoutCatalogPolicy.ForWorkout(catalog, 108);
        Assert.Equal(RestrictedIds, prior.Where(exercise =>
                byId[exercise.Id].HardFloorCompatibility != exercise.HardFloorCompatibility)
            .Select(exercise => exercise.Id).Order());
        foreach (int id in RestrictedIds)
        {
            Assert.False(WorkoutModifierPolicy.IsCompatible(byId[id], Profile));
            Assert.True(WorkoutModifierPolicy.IsCompatible(byId[id], Profile & ~WorkoutModifiers.HardFloor));
        }
        var previous = WorkoutCatalogPolicy.ForWorkout(catalog, 109).ToDictionary(exercise => exercise.Id);
        Assert.Equal(RestoredIds, previous.Values.Where(exercise =>
                byId[exercise.Id].HardFloorCompatibility != exercise.HardFloorCompatibility)
            .Select(exercise => exercise.Id).Order());
        foreach (int id in RestoredIds)
        {
            Assert.False(WorkoutModifierPolicy.IsCompatible(previous[id], Profile));
            Assert.True(WorkoutModifierPolicy.IsCompatible(byId[id], Profile));
        }
        foreach (int id in new[] { 32, 187, 418, 1050, 1295 })
            Assert.True(WorkoutModifierPolicy.IsCompatible(byId[id], Profile));
        Assert.Equal(17, catalog.Where(exercise => exercise.SequenceBlocks.Length > 0 &&
                exercise.LocomotionSpace == LocomotionSpace.Room && exercise.SequenceBlocks.All(block =>
                    WorkoutModifierPolicy.IsCompatible(byId[block.ExerciseId], Profile)))
            .Select(WorkoutModifierPolicy.GetSessionMovementId).Distinct().Count());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NewWorkoutsRespectTheSurfaceEvenWithASavedTiptoeKeep(bool hardFloor)
    {
        var state = new WorkoutState
        {
            CatalogRevision = 108,
            SelectedExerciseIds = new() { [$"p{(int)Profile}|{CalfSlot}"] = 119 },
            PendingScoreUpdates = new() { [119] = 7 },
            KeptExerciseRootIdsBySelectionGroupId = new() { [CalfSlot] = [119] },
        };
        var service = new ExerciseSessionService(Catalog(), new Random(5), () => Now);
        service.Initialize(state);
        Assert.DoesNotContain(119, state.SelectedExerciseIds.Values);
        Assert.Equal(7, state.PendingScoreUpdates[119]);
        Assert.Equal([119], state.KeptExerciseRootIdsBySelectionGroupId[CalfSlot]);

        WorkoutModifiers modifiers = hardFloor ? Profile : Profile & ~WorkoutModifiers.HardFloor;
        service.StartWorkout(state, 15, modifiers);
        Assert.Equal(15, service.GetActiveGroups(state).Count);
        int[] roots = state.ActiveWorkoutSession!.InitialSelections.Select(selection => selection.RootExerciseId).ToArray();
        if (hardFloor)
            Assert.DoesNotContain(roots, RestrictedIds.Contains);
        else
            Assert.Contains(119, roots);
    }

    [Theory]
    [InlineData("Ready")]
    [InlineData("Movement")]
    [InlineData("Rest")]
    public void SurfaceMetadataUpgradePreservesExistingWorkoutAndFeedback(string phase)
    {
        Exercise[] catalog = Catalog();
        IReadOnlyList<Exercise> previousCatalog = WorkoutCatalogPolicy.ForWorkout(catalog, 108);
        WorkoutGroup group = MassGroupingTaxonomy.GetResolution(30).Groups.Single(group => group.Id == CalfSlot);
        var state = new WorkoutState
        {
            CatalogRevision = 108, ActiveCatalogRevision = 108, ActiveWorkoutMinutes = 30,
            ActiveWorkoutModifiers = Profile, LastWorkoutModifiers = Profile,
            ActiveDurationSelectionGroupIds = [group.Id], ActiveSelectionGroupOrder = [group.Id],
            ActiveSetupOrderVersion = 1,
            SelectedExerciseIds = new() { [$"p{(int)Profile}|{group.Id}"] = 119 },
            PendingScoreUpdates = new() { [119] = 7 }, LastKeptExerciseIds = [119],
            KeptExerciseRootIdsBySelectionGroupId = new() { [group.Id] = [119] },
        };
        var oldService = new ExerciseSessionService(previousCatalog, new Random(5), () => Now);
        oldService.Initialize(state);
        WorkoutGroup next = oldService.GetNextGroup(state)!;
        if (phase == "Movement") oldService.BeginMovement(state, next, 32000, Now.ToUnixTimeMilliseconds() + 32000);
        if (phase == "Rest") oldService.BeginRest(state, next, Now.ToUnixTimeMilliseconds() + 15000);
        state.CatalogRevision = 108;
        WorkoutState saved = JsonSerializer.Deserialize<WorkoutState>(JsonSerializer.Serialize(state, Options), Options)!;
        var restoredService = new ExerciseSessionService(catalog, new Random(8), () => Now);
        restoredService.RestoreAfterReopen(state);
        Assert.Equal(CatalogMigrationRules.CurrentCatalogRevision, state.CatalogRevision);
        Assert.Equal(108, state.ActiveCatalogRevision);
        WorkoutGroup restoredRound = restoredService.GetNextGroup(state)!;
        Assert.Equal(next.Id, restoredRound.Id);
        Assert.Equal(119, restoredService.GetSelectedExercise(state, restoredRound).Id);
        if (phase == "Movement") Assert.True(state.PendingMovementPausedByUser);
        if (phase == "Rest") Assert.True(state.PendingRestPausedByUser);
        Assert.Equal(JsonSerializer.Serialize(saved.SelectedExerciseIds, Options), JsonSerializer.Serialize(state.SelectedExerciseIds, Options));
        Assert.Equal(JsonSerializer.Serialize(saved.ActiveSelectionGroupOrder, Options), JsonSerializer.Serialize(state.ActiveSelectionGroupOrder, Options));
        Assert.Equal(JsonSerializer.Serialize(saved.ActiveSetCountsBySelectionGroupId, Options), JsonSerializer.Serialize(state.ActiveSetCountsBySelectionGroupId, Options));
        Assert.Equal(JsonSerializer.Serialize(saved.PendingScoreUpdates, Options), JsonSerializer.Serialize(state.PendingScoreUpdates, Options));
        Assert.Equal(JsonSerializer.Serialize(saved.KeptExerciseRootIdsBySelectionGroupId, Options), JsonSerializer.Serialize(state.KeptExerciseRootIdsBySelectionGroupId, Options));
        Assert.Equal(JsonSerializer.Serialize(saved.WorkoutHistory, Options), JsonSerializer.Serialize(state.WorkoutHistory, Options));
        Assert.Equal(JsonSerializer.Serialize(saved.ActiveWorkoutSession, Options), JsonSerializer.Serialize(state.ActiveWorkoutSession, Options));
        Assert.Equal(JsonSerializer.Serialize(saved.Outcomes, Options), JsonSerializer.Serialize(state.Outcomes, Options));
        Assert.Equal(saved.PendingMovementGroupId, state.PendingMovementGroupId);
        Assert.Equal(saved.PendingRestGroupId, state.PendingRestGroupId);
        Assert.Equal(JsonSerializer.Serialize(saved.LastMeaningfulWorkUnixMillisecondsByPrimaryMuscle, Options), JsonSerializer.Serialize(state.LastMeaningfulWorkUnixMillisecondsByPrimaryMuscle, Options));
        Assert.Equal(JsonSerializer.Serialize(saved.LastHardWorkUnixMillisecondsByPrimaryMuscle, Options), JsonSerializer.Serialize(state.LastHardWorkUnixMillisecondsByPrimaryMuscle, Options));
    }
}
