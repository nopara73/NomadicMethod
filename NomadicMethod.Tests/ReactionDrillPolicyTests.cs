using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using NomadicMethod.Models;
using NomadicMethod.Services;

namespace NomadicMethod.Tests;

public sealed class ReactionDrillPolicyTests
{
    private static ReactionPlan Plan() => new()
    {
        Protocol = "ContextChoice",
        Actions = Enumerable.Range(0, 4).Select(i => new ReactionAction
            { Label = $"Action {i}", DurationSeconds = 1 }).ToArray(),
    };

    private static ReactionPlan StopPlan() => new()
    {
        Protocol = "StopOnly",
        Actions = [new ReactionAction { Label = "Known action", DurationSeconds = 1 }],
    };

    [Theory]
    [InlineData(0.1, false, 1, "Move right")]
    [InlineData(0.8, true, 0, "Move left")]
    public void TargetChoiceSelectsTheSolidDotWhenTheTwoGuidesDisagree(
        double selectedGuide, bool lowerIsSolid, int expectedAction, string expectedCue)
    {
        var draws = new Queue<double>([selectedGuide, 0, 0.8, 0.1]);
        var plan = new ReactionPlan
        {
            Protocol = "TargetChoice",
            Actions = [new ReactionAction { DurationSeconds = 1 }, new ReactionAction { DurationSeconds = 1 }],
        };
        var drill = new ReactionDrill(plan, draws.Dequeue);
        Assert.Equal(-1, drill.CuedTargetIndex);
        Assert.True(drill.Advance(0, 45000));
        Assert.Equal(lowerIsSolid, drill.FollowOutside);
        Assert.Equal(lowerIsSolid ? 1 : 0, drill.CuedTargetIndex);
        Assert.Equal(lowerIsSolid ? "Follow the lower track" : "Follow the upper track", drill.Cue);
        Assert.Equal((1, 1), drill.GetTargetColumns(false));
        Assert.True(drill.Advance(1200, 43800));
        Assert.Equal((2, 0), drill.GetTargetColumns(false));
        Assert.Equal((0, 2), drill.GetTargetColumns(true));
        Assert.Equal(expectedCue, drill.Cue);
        Assert.Equal(expectedAction, drill.ActionIndex);
        Assert.Equal(-1, drill.DemoActionIndex);
        Assert.True(drill.Advance(1850, 43150));
        Assert.Equal(expectedAction, drill.DemoActionIndex);
    }

    [Fact]
    public void SharedContinuousTraceWaitsForTheFilmToLoopBeforeChangingSides()
    {
        using JsonDocument fixture = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Assets", "continuous-reaction-trace.json")));
        double[] draws = fixture.RootElement.GetProperty("random").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        int index = 0;
        var plan = new ReactionPlan
        {
            Protocol = "ContinuousTargetChoice", LoopFirstSide = 1, LoopLeadCue = "Lift the {side} knee first",
        };
        var drill = new ReactionDrill(plan, () => draws[index++]);
        foreach (JsonElement step in fixture.RootElement.GetProperty("steps").EnumerateArray())
        {
            Assert.Equal(step.GetProperty("changed").GetBoolean(), drill.AdvanceLoop(
                step.GetProperty("position").GetInt32(), 3450, step.GetProperty("remaining").GetInt64()));
            Assert.Equal(step.GetProperty("phase").GetString(), drill.Phase);
            Assert.Equal(step.GetProperty("mirror").GetBoolean(), drill.LoopMirrored);
            Assert.Equal(step.GetProperty("track").GetInt32(), drill.CuedTargetIndex);
            Assert.Equal(step.GetProperty("cue").GetString(), drill.Cue);
            Assert.Equal(-1, drill.DemoActionIndex);
        }
        var resumed = new ReactionDrill(plan, () => 0, loopMirrored: true);
        Assert.True(resumed.AdvanceLoop(3320, 3450, 25000));
        Assert.Equal("Complete", resumed.Phase);
        Assert.True(resumed.LoopMirrored);
        Assert.True(resumed.AdvanceLoop(0, 3450, 24700));
        Assert.True(resumed.LoopMirrored);

        var delayed = new ReactionDrill(plan, () => 0);
        delayed.AdvanceLoop(0, 3450, 12000);
        delayed.AdvanceLoop(3300, 3450, 8700);
        Assert.Equal("Complete", delayed.Phase);
        delayed.AdvanceLoop(0, 3450, 8500);
        Assert.False(delayed.LoopMirrored);
        Assert.True(plan.IsAvailable(112));
        Assert.False(plan.IsAvailable(111));
    }

    [Fact]
    public void ContinuousCueLevelsApplyOnlyToCurrentWorkoutSelection()
    {
        using Stream stream = File.OpenRead(Path.Combine(
            AppContext.BaseDirectory, "Assets", "fitness_ratings.json"));
        FitnessRatingCatalog catalog = FitnessProfilePolicy.Load(stream);
        int reaction = Array.IndexOf(FitnessProfilePolicy.Dimensions, "reactionTime");
        foreach (int id in new[] { 248, 341, 507, 647, 831, 954, 960 })
        {
            Assert.Equal(new[] { 1 }, catalog[id][reaction]);
            Assert.False(catalog.HasTrainingClaim(id, reaction));
            Assert.Equal(new[] { 1 }, catalog.ForSelection(111)[id][reaction]);
            Assert.Equal(new[] { 3, 4, 5 }, catalog.ForSelection(112)[id][reaction]);
            Assert.True(catalog.ForSelection(112).HasTrainingClaim(id, reaction));
        }
        foreach (int id in new[] { 1754, 1755 })
        {
            Assert.Equal(new[] { 1, 3, 4, 5 }, catalog.ForSelection(112)[id][reaction]);
            Assert.True(catalog.ForSelection(112).HasTrainingClaim(id, reaction));
            foreach (int revision in new[] { 0, CatalogMigrationRules.CurrentCatalogRevision })
            {
                Assert.Equal(new[] { 1 }, catalog.ForSelection(revision)[id][reaction]);
                Assert.False(catalog.ForSelection(revision).HasTrainingClaim(id, reaction));
            }
        }
    }

    [Fact]
    public void SharedStopOnlyTraceHasPredictableStartsAndNeverRevealsCancelledResponse()
    {
        using JsonDocument fixture = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Assets", "reaction-stop-only-trace.json")));
        double[] values = fixture.RootElement.GetProperty("random").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        int index = 0;
        var drill = new ReactionDrill(StopPlan(), () => values[index++]);
        foreach (JsonElement step in fixture.RootElement.GetProperty("steps").EnumerateArray())
        {
            long now = step.GetProperty("now").GetInt64();
            Assert.Equal(step.GetProperty("changed").GetBoolean(), drill.Advance(now, 45000 - now));
            Assert.Equal(step.GetProperty("phase").GetString(), drill.Phase);
            Assert.Equal(step.GetProperty("number").GetInt32(), drill.Number);
            Assert.Equal(step.GetProperty("deadline").GetInt64(), drill.Deadline);
            Assert.Equal(step.GetProperty("cue").GetString(), drill.Cue);
            Assert.Equal(step.GetProperty("demoActionIndex").GetInt32(), drill.DemoActionIndex);
            Assert.False(drill.Reverse);
        }
    }

    [Fact]
    public void StopOnlyBufferingDelayedCallbacksRestartAndFinalTrialBudgetFailClosed()
    {
        var drill = new ReactionDrill(StopPlan(), () => 0.9);
        Assert.False(drill.Advance(0, 45000, false));
        Assert.Equal("Idle", drill.Phase);
        drill.Advance(0, 45000);
        Assert.False(drill.Advance(5000, 40000, false));
        Assert.Equal(3, drill.Number);
        Assert.True(drill.Advance(5000, 40000));
        Assert.Equal(2, drill.Number);
        Assert.Equal(6000, drill.Deadline);
        Assert.Equal(-1, drill.DemoActionIndex);
        var reopened = new ReactionDrill(StopPlan(), () => 0);
        reopened.Advance(5000, 40000);
        Assert.Equal(3, reopened.Number);
        Assert.Equal(6000, reopened.Deadline);
        var shortTrial = new ReactionDrill(StopPlan(), () => 0);
        shortTrial.Advance(0, 5649);
        Assert.Equal("Complete", shortTrial.Phase);
        Assert.Equal(-1, shortTrial.DemoActionIndex);
        var delayed = new ReactionDrill(StopPlan(), () => 0.9);
        delayed.Advance(0, 45000); delayed.Advance(1000, 44000); delayed.Advance(2000, 43000);
        delayed.Advance(3000, 2199);
        Assert.Equal("Complete", delayed.Phase);
        Assert.Equal(-1, delayed.DemoActionIndex);
    }

    [Fact]
    public void SharedTracePreservesContextDecisionWindowAndDelayedFeedback()
    {
        using JsonDocument fixture = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Assets", "reaction-drill-trace.json")));
        double[] values = fixture.RootElement.GetProperty("random").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        int index = 0;
        var drill = new ReactionDrill(Plan(), () => values[index++]);
        foreach (JsonElement step in fixture.RootElement.GetProperty("steps").EnumerateArray())
        {
            long now = step.GetProperty("now").GetInt64();
            drill.Advance(now, 45000 - now);
            Assert.Equal(step.GetProperty("phase").GetString(), drill.Phase);
            Assert.Equal(step.GetProperty("reverse").GetBoolean(), drill.Reverse);
            Assert.Equal(step.GetProperty("number").GetInt32(), drill.Number);
            Assert.Equal(step.GetProperty("actionIndex").GetInt32(), drill.ActionIndex);
            Assert.Equal(step.GetProperty("deadline").GetInt64(), drill.Deadline);
            Assert.Equal(drill.Phase == "Feedback" ? drill.ActionIndex : -1, drill.DemoActionIndex);
        }
    }
    [Fact]
    public void BufferingAndPauseNeverSkipToAnAnswerOrCreditTime()
    {
        var drill = new ReactionDrill(Plan(), () => 0);
        Assert.False(drill.Advance(0, 45000, false));
        Assert.Equal("Idle", drill.Phase);
        drill.Advance(0, 45000);
        Assert.False(drill.Advance(5000, 40000, false));
        Assert.Equal("Ready", drill.Phase);
        var resumed = new ReactionDrill(Plan(), () => 0);
        resumed.Advance(5000, 40000);
        Assert.Equal("Ready", resumed.Phase);
        Assert.Equal(6200, resumed.Deadline);
        Assert.Equal(0, resumed.Number);
    }
    [Fact]
    public void NearEndRequiresTimeForACompleteDecisionActionAndReset()
    {
        var drill = new ReactionDrill(Plan(), () => 0);
        drill.Advance(0, 4049);
        Assert.Equal("Complete", drill.Phase);
        var delayed = new ReactionDrill(Plan(), () => 0);
        delayed.Advance(0, 45000);
        delayed.Advance(1200, 2500);
        Assert.Equal("Complete", delayed.Phase);
        Assert.Equal(-1, delayed.DemoActionIndex);
    }
    [Theory]
    [InlineData(0.25, false, 0)]
    [InlineData(0.75, true, 1)]
    public void DirectionalCueSelectsOneSideUnderTheAnnouncedRule(double context, bool followOutside, int side)
    {
        double[] random = [context, 0, 0.25, 0.75];
        int draw = 0;
        var plan = new ReactionPlan
        {
            Protocol = "DirectionalContext",
            Actions = [new ReactionAction { Label = "Left", DurationSeconds = 1 },
                new ReactionAction { Label = "Right", DurationSeconds = 1 }],
        };
        var drill = new ReactionDrill(plan, () => random[draw++]);
        Assert.False(drill.Advance(0, 45000, mediaReady: false));
        Assert.Equal(0, draw);
        Assert.True(drill.Advance(0, 45000));
        Assert.Equal(followOutside, drill.FollowOutside);
        Assert.True(drill.Advance(1200, 43800));
        Assert.Equal("→ ← →", drill.Cue);
        Assert.Equal("← → ←", drill.GetCue(mirror: true));
        Assert.Equal(side, drill.ActionIndex);
        Assert.Equal(-1, drill.DemoActionIndex);
        Assert.True(drill.Advance(1850, 43150));
        Assert.Equal(side, drill.DemoActionIndex);
    }

    [Fact]
    public void RepeatedDrawsStillPlayBothExactResponseDirectionsInOneBlock()
    {
        var plan = new ReactionPlan
        {
            Protocol = "TargetChoice",
            Actions = [new ReactionAction { Label = "Left squat", DurationSeconds = 2.45 },
                new ReactionAction { Label = "Right squat", DurationSeconds = 2.45, Mirror = true }],
        };
        var drill = new ReactionDrill(plan, () => 0);
        var responses = new List<int>();
        drill.Advance(0, 45000);
        for (int step = 0; step < 9; step++)
        {
            long now = drill.Deadline;
            drill.Advance(now, 45000 - now);
            if (drill.Phase != "Prompt") continue;
            Assert.Equal(drill.ActionIndex * 2, drill.GetTargetColumns(mirror: false).FirstColumn);
            responses.Add(drill.ActionIndex);
        }
        Assert.Equal(new[] { 0, 0, 1 }, responses);
    }

    [Fact]
    public void MirroringDoesNotFlipTheTrunkBendDirection()
    {
        double[] draws = [0.8, 0, 0.8, 0.2];
        int draw = 0;
        var drill = new ReactionDrill(new ReactionPlan
        {
            Protocol = "TargetChoice",
            VerticalTarget = true,
            Actions = [new ReactionAction { Label = "Bend forward first", DurationSeconds = 6.2 },
                new ReactionAction { Label = "Bend backward first", DurationSeconds = 6.15 }],
        }, () => draws[draw++]);

        drill.Advance(0, 45000);
        drill.Advance(1200, 43800);
        Assert.Equal((2, 0), drill.GetTargetColumns(mirror: false));
        Assert.Equal((2, 0), drill.GetTargetColumns(mirror: true));
        Assert.Equal("Bend forward first", drill.GetCue(mirror: true));
        Assert.Equal(-1, drill.DemoActionIndex);
        drill.Advance(1850, 43150);
        Assert.Equal(0, drill.DemoActionIndex);
    }

    [Fact]
    public void SavedResponseWorkoutsKeepTheirRevisionAndNewWorkoutsExcludeChoiceVariants()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() } };
        Exercise[] catalog = JsonSerializer.Deserialize<Exercise[]>(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Assets", "exercises.json")), options)!;
        using Stream stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Assets", "reaction_drills.json"));
        IReadOnlyDictionary<int, ReactionPlan> plans = ReactionDrill.Load(stream, catalog);
        var directional = WorkoutCatalogPolicy.DirectionalReactionExerciseIds;
        var legacy = WorkoutCatalogPolicy.LegacyReactionChoiceExerciseIds;
        Assert.Equal(25 + directional.Count + 5 + 7, plans.Count);
        Assert.Equal(new[] { 248, 341, 507, 647, 831, 954, 960 }, plans.Values.Where(p => p.IsContinuous)
            .Select(p => p.ExerciseId).Order().ToArray());
        Assert.Equal(new[] { 1754, 1755, 1756, 1757, 1758 }, plans.Values.Where(p => p.Protocol == "TargetChoice")
            .Select(p => p.ExerciseId).Order().ToArray());
        Assert.True(plans[1757].VerticalTarget);
        foreach (int id in new[] { 1754, 1755 })
        {
            Assert.Equal(0, catalog.Single(e => e.Id == id).ReactionCueLevel);
            Assert.True(plans[id].IsAvailable(112));
            Assert.False(plans[id].IsAvailable(0));
            Assert.False(plans[id].IsAvailable(111));
            Assert.False(plans[id].IsAvailable(CatalogMigrationRules.CurrentCatalogRevision));
        }
        foreach (int id in new[] { 1756, 1757, 1758 })
            Assert.True(plans[id].IsAvailable(CatalogMigrationRules.CurrentCatalogRevision));
        Assert.True(directional.SetEquals(plans.Values.Where(p => p.IsDirectional).Select(p => p.ExerciseId)));
        Assert.True(legacy.SetEquals(plans.Values
            .Where(p => p.Protocol is "TwoChoice" or "FourChoice" or "ContextChoice")
            .Select(p => p.ExerciseId)));

        var oldIds = WorkoutCatalogPolicy.ForWorkout(catalog, 110).Select(e => e.Id).ToHashSet();
        var newIds = WorkoutCatalogPolicy.ForWorkout(catalog, CatalogMigrationRules.CurrentCatalogRevision)
            .Select(e => e.Id).ToHashSet();
        var arrowCueIds = WorkoutCatalogPolicy.ForWorkout(catalog, 111).Select(e => e.Id).ToHashSet();
        var setupIds = WorkoutCatalogPolicy.ForWorkout(catalog, 0).Select(e => e.Id).ToHashSet();
        Assert.True(legacy.IsSubsetOf(oldIds));
        Assert.False(directional.Overlaps(oldIds));
        Assert.True(directional.IsSubsetOf(arrowCueIds));
        Assert.False(legacy.Overlaps(arrowCueIds));
        Assert.False(WorkoutCatalogPolicy.ArchivedReactionExerciseIds.Overlaps(newIds));
        Assert.False(WorkoutCatalogPolicy.ArchivedReactionExerciseIds.Overlaps(setupIds));
        var admissions = WorkoutCatalogPolicy.Revision112ExerciseIds;
        Assert.True(admissions.IsSubsetOf(newIds));
        Assert.True(admissions.IsSubsetOf(setupIds));
        Assert.False(admissions.Overlaps(oldIds));
        Assert.False(admissions.Overlaps(arrowCueIds));
        Assert.All(catalog.Where(exercise => exercise.Id is 1752 or 1753),
            exercise => Assert.Equal(0, exercise.ReactionCueLevel));
        Assert.All(plans.Values.Where(p => p.IsDirectional), plan =>
        {
            Assert.Equal(2, plan.Actions.Length);
            Assert.Equal(plan.Actions[0].SourceId, plan.Actions[1].SourceId);
            Assert.Equal(plan.Actions[0].Video, plan.Actions[1].Video);
            Assert.NotEqual(plan.Actions[0].Mirror, plan.Actions[1].Mirror);
        });
    }
    [Fact]
    public void MissingPlansAndResponseMuscleMismatchesFailClosed()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() } };
        Exercise[] catalog = JsonSerializer.Deserialize<Exercise[]>(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Assets", "exercises.json")), options)!;
        using var empty = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            "{\"version\":1,\"families\":[],\"plans\":[]}"));
        Assert.Contains("Missing reaction plan", Assert.Throws<InvalidDataException>(() => ReactionDrill.Load(empty, catalog)).Message);
        JsonNode document = JsonNode.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Assets", "reaction_drills.json")))!;
        document["families"]![0]!["actions"]![0]!["sourceId"] = 151;
        using var mismatch = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(document.ToJsonString()));
        Assert.Contains("Invalid reaction training claim", Assert.Throws<InvalidDataException>(() => ReactionDrill.Load(mismatch, catalog)).Message);
        IReadOnlyList<Exercise> old = WorkoutCatalogPolicy.ForWorkout(catalog, 87);
        Assert.Equal(864, old.Count);
        Assert.DoesNotContain(old, item => WorkoutCatalogPolicy.FitnessCoverageExerciseIds.Contains(item.Id));
        Assert.Equal(895, WorkoutCatalogPolicy.ForWorkout(catalog, 88).Count);
        Assert.Equal(901, WorkoutCatalogPolicy.ForWorkout(catalog, 89).Count);
        Assert.Equal(917, WorkoutCatalogPolicy.ForWorkout(catalog, 90).Count);
    }
}
