using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NomadicMethod.Models;
using NomadicMethod.Services;

namespace NomadicMethod.Tests;

public sealed class ContextResponseTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };
    private static string Asset(string name) => Path.Combine(AppContext.BaseDirectory,"Assets",name);
    private static Exercise[] Catalog() => JsonSerializer.Deserialize<Exercise[]>(File.ReadAllText(Asset("exercises.json")),Options)!;
    private static FitnessRatingCatalog Ratings()
    {
        using Stream stream=File.OpenRead(Asset("fitness_ratings.json"));
        return FitnessProfilePolicy.Load(stream);
    }

    [Fact]
    public void PriorRatingsAndWholeReactionDefinitionsRemainUnchanged()
    {
        using var cases=JsonDocument.Parse(File.ReadAllText(Asset("context-response-cases.json")));
        var ratings=Ratings();
        var rows=ratings.Where(entry=>entry.Key<1741).OrderBy(entry=>entry.Key)
            .Select(entry=>new object[]{entry.Key,entry.Value,ratings.GetTrainingCharacteristics(entry.Key)!}).ToArray();
        Assert.Equal(cases.RootElement.GetProperty("previousRecordCount").GetInt32(),rows.Length);
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(rows)))).ToLowerInvariant();
        Assert.Equal(cases.RootElement.GetProperty("previousRatingsAndClaimsSha256").GetString(),hash);
        JsonNode frozen=JsonNode.Parse(File.ReadAllText(Asset("reaction-protocols-through106.json")))!;
        JsonNode current=JsonNode.Parse(File.ReadAllText(Asset("reaction_drills.json")))!;
        var names=frozen["families"]!.AsArray().Select(f=>f!["id"]!.GetValue<string>()).ToHashSet();
        var ids=frozen["plans"]!.AsArray().Select(p=>p!["exerciseId"]!.GetValue<int>()).ToHashSet();
        var previous=new JsonObject
        {
            ["version"]=current["version"]!.DeepClone(),
            ["families"]=new JsonArray(current["families"]!.AsArray().Where(f=>names.Contains(f!["id"]!.GetValue<string>())).Select(f=>f!.DeepClone()).ToArray()),
            ["plans"]=new JsonArray(current["plans"]!.AsArray().Where(p=>ids.Contains(p!["exerciseId"]!.GetValue<int>())).Select(p=>p!.DeepClone()).ToArray()),
        };
        Assert.True(JsonNode.DeepEquals(frozen,previous));
    }

    private static WorkoutState FullyAssessed(Exercise[] catalog, FitnessRatingCatalog ratings, int level)
    {
        var feedback = new List<(int ExerciseId, ExerciseOutcome Outcome)>();
        if (level == 4)
        {
            // Mixed feedback can settle on level four across the rated ranges.
            feedback.AddRange([
                (458, ExerciseOutcome.Tick), (1044, ExerciseOutcome.Tick),
                (1049, ExerciseOutcome.TooEasy), (1052, ExerciseOutcome.TooHard),
                (1534, ExerciseOutcome.TooEasy), (1603, ExerciseOutcome.Tick),
                (1612, ExerciseOutcome.TooEasy), (1705, ExerciseOutcome.Tick),
                (1713, ExerciseOutcome.Tick),
            ]);
        }
        else
        {
            Assert.Equal(5, level);
            var used = new HashSet<int>();
            for (int axis = 0; axis < FitnessProfilePolicy.Dimensions.Length; axis++)
            {
                Exercise seed = catalog.First(exercise =>
                    !used.Contains(WorkoutModifierPolicy.GetSessionMovementId(exercise)) &&
                    ratings.HasTrainingClaim(exercise.Id, axis) &&
                    (ratings[exercise.Id][axis][^1] == 4 || ratings[exercise.Id][axis].SequenceEqual(new[] { 5 })));
                used.Add(WorkoutModifierPolicy.GetSessionMovementId(seed));
                feedback.Add((seed.Id, ratings[seed.Id][axis][^1] == 4 ? ExerciseOutcome.TooEasy : ExerciseOutcome.Tick));
            }
        }

        var state = new WorkoutState
        {
            CatalogRevision = 107,
            WorkoutHistory = [new()
            {
                SessionId = 1,
                Status = WorkoutSessionStatus.Interrupted,
                StartedAtUnixMilliseconds = 1,
                EndedAtUnixMilliseconds = feedback.Count + 2,
                WorkoutMinutes = 3,
                StartedBeforeLogging = true,
                Decisions = feedback.Select((decision, index) => new WorkoutDecisionLog
                {
                    RootExerciseId = decision.ExerciseId,
                    Outcome = decision.Outcome,
                    DecidedAtUnixMilliseconds = index + 2,
                }).ToList(),
            }],
        };
        Assert.All(FitnessSelectionPolicy.Zones(FitnessProfilePolicy.Inspect(catalog, state, ratings)),
            zone => Assert.Equal(new[] { level }, zone));
        return state;
    }

    [Fact]
    public void EveryClosedProfileHasFiveFeasibleChoicesAtEverySetupDuration()
    {
        using var cases=JsonDocument.Parse(File.ReadAllText(Asset("context-response-cases.json")));
        Exercise[] catalog=Catalog();var ratings=Ratings();var byId=catalog.ToDictionary(e=>e.Id);
        var known=new[]{3,5,7,10,15,20,30}.SelectMany(m=>MassGroupingTaxonomy.GetResolution(m).Groups).ToDictionary(g=>g.Id);
        using var historical=JsonDocument.Parse(File.ReadAllText(Asset("context-response-coverage-2026-10-31.json")));
        var profiles=cases.RootElement.GetProperty("closedProfiles").EnumerateArray()
            .Select(profile=>(Profile:profile,Durations:cases.RootElement.GetProperty("durations")));
        profiles=profiles.Concat(historical.RootElement.GetProperty("remainingProfiles").EnumerateArray()
            .Select(profile=>(Profile:profile,Durations:profile.GetProperty("durations"))));
        foreach(var (profile,durations) in profiles)
        foreach(var duration in durations.EnumerateArray())
        {
            int level=profile.GetProperty("level").GetInt32();
            var state=FullyAssessed(catalog,ratings,level);
            var service=ExerciseSessionService.CreateForApplication(catalog,new Random(42),()=>DateTimeOffset.FromUnixTimeMilliseconds(1000000),fitnessRatings:ratings);
            int minutes=duration.GetInt32();var modifiers=(WorkoutModifiers)profile.GetProperty("modifiers").GetInt32();
            service.StartWorkout(state,minutes,modifiers);
            Assert.Equal(minutes,service.GetActiveGroups(state).Count);
            var zones=FitnessSelectionPolicy.Zones(FitnessProfilePolicy.Inspect(catalog,state,ratings));
            var selectionRatings=ratings.ForSelection(state.ActiveCatalogRevision);
            foreach(WorkoutGroup group in service.GetActiveGroups(state))
            {
                var members=WorkoutSequencePolicy.GetMembers(service.GetSelectedExercise(state,group),byId);
                Assert.True(FitnessSelectionPolicy.IsSequenceEligible(members.Select(e=>selectionRatings[e.Id]),zones,
                    members.Select(e=>selectionRatings.GetTrainingCharacteristics(e.Id))),
                    $"Level {level}, {modifiers}, {minutes} minutes: slot {group.Id} selected {string.Join(", ", members.Select(e=>e.Id))}.");
            }
            WorkoutGroup[] actual=state.ActiveDurationSelectionGroupIds is { } ids
                ? ids.Select(id=>known[id]).ToArray():MassGroupingTaxonomy.GetResolution(minutes).Groups.ToArray();
            service.EnsureSelectableWorkoutVariety(state,minutes,modifiers,actual);
        }
    }

    [Fact]
    public void Revision106PausedWorkRetainsItsPoolSelectionsAndCheckpoint()
    {
        Exercise[] catalog=Catalog();var ratings=Ratings();
        var state=new WorkoutState{CatalogRevision=107};
        var original=new ExerciseSessionService(WorkoutCatalogPolicy.ForWorkout(catalog,106),new Random(42),fitnessRatings:ratings);
        original.StartWorkout(state,3,WorkoutModifiers.None);
        state.CatalogRevision=106;state.ActiveCatalogRevision=106;
        original.PauseMovement(state,original.GetNextGroup(state)!,27000,pausedByUser:true);
        var selected=state.SelectedExerciseIds.OrderBy(e=>e.Key).ToArray();
        string log=JsonSerializer.Serialize(state.ActiveWorkoutSession);
        state=JsonSerializer.Deserialize<WorkoutState>(JsonSerializer.Serialize(state))!;
        var restored=ExerciseSessionService.CreateForApplication(catalog,new Random(99),fitnessRatings:ratings);
        restored.RestoreAfterReopen(state);
        Assert.Equal(selected,state.SelectedExerciseIds.OrderBy(e=>e.Key).ToArray());
        Assert.Equal(log,JsonSerializer.Serialize(state.ActiveWorkoutSession));
        Assert.Equal(27000,state.PendingMovementMillisecondsRemaining);
        Assert.Equal(930,WorkoutCatalogPolicy.ForWorkout(catalog,106).Count);
        Assert.DoesNotContain(WorkoutCatalogPolicy.ForWorkout(catalog,106),e=>e.Id>=1741);
    }
}
