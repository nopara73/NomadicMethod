using System.Text.Json;
using NomadicMethod.Models;

namespace NomadicMethod.Services;

public sealed record FitnessContribution(int MovementId, int ExerciseId, string Name, int Level);
public sealed record FavouriteFitnessProfileAxis(double Mean, IReadOnlyList<FitnessContribution> Contributions);
public sealed record FitnessEvidence(int MovementId, int ExerciseId, string Name, int[] RatedLevels,
    ExerciseOutcome Feedback, int[] SupportedLevels);
public sealed record FitnessProfileAxis(double Mean, IReadOnlyList<FitnessEvidence> Contributions,
    int[]? BestLevels = null);

// Complete demand ratings and reviewed training claims are separate contracts.
public sealed class FitnessRatingCatalog : System.Collections.ObjectModel.ReadOnlyDictionary<int, int[][]>
{
    private readonly IReadOnlyDictionary<int, bool[]> _trainingCharacteristics;
    private readonly FitnessRatingCatalog? _withContinuousChoices;
    private readonly FitnessRatingCatalog? _revision112;

    internal FitnessRatingCatalog(Dictionary<int, int[][]> ratings, Dictionary<int, bool[]> trainingCharacteristics,
        FitnessRatingCatalog? withContinuousChoices = null, FitnessRatingCatalog? revision112 = null) : base(ratings)
    {
        _trainingCharacteristics = trainingCharacteristics;
        _withContinuousChoices = withContinuousChoices;
        _revision112 = revision112;
    }

    internal FitnessRatingCatalog ForSelection(int catalogRevision) => catalogRevision switch
    {
        WorkoutCatalogPolicy.StandaloneExerciseAdmissionRevision => _revision112 ?? _withContinuousChoices ?? this,
        0 or > WorkoutCatalogPolicy.StandaloneExerciseAdmissionRevision => _withContinuousChoices ?? this,
        _ => this,
    };

    public IReadOnlyList<bool>? GetTrainingCharacteristics(int exerciseId) =>
        _trainingCharacteristics.GetValueOrDefault(exerciseId);

    public bool HasTrainingClaim(int exerciseId, int dimension) =>
        _trainingCharacteristics.TryGetValue(exerciseId, out bool[]? claims) &&
        dimension >= 0 && dimension < claims.Length && claims[dimension];
}

/// <summary>Equal-weight challenge estimates from each movement's latest difficulty response.</summary>
public static class FitnessProfilePolicy
{
    public const int EvidenceVersion = 4;
    public const int MaximumLevel = 5;
    public const int WebBoundaryLevel = 4;

    // Legacy tier displays may round. Selection uses the complete best-fit set.
    public static int RoundLevel(double level) => !double.IsFinite(level) || level <= 0
        ? 0 : (int)Math.Clamp(Math.Floor(level + 0.5), 1, MaximumLevel);

    public static string FormatMean(double mean)
    {
        // Keep the displayed mean on the same side of a rounding boundary as the exact mean.
        double shown = Math.Floor(mean * 100 + 1e-9) / 100;
        return shown.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
            (Math.Abs(mean - shown) > 1e-9 ? "…" : "");
    }

    // Reserve the full expert extent; the drawn web stops one level inside it.
    public static double ChartRadiusFraction(double level) => level / MaximumLevel;

    public static readonly string[] Dimensions =
    [
        "cardiorespiratoryEndurance", "muscularStrength", "muscularEndurance",
        "flexibility", "agility", "balance", "coordination", "power", "reactionTime", "speed",
    ];

    public static readonly string[][] Labels =
    [
        ["cardio"], ["strength"], ["muscle", "endurance"], ["flexibility"],
        ["agility"], ["balance"], ["coordination"], ["power"], ["reaction"], ["speed"],
    ];

    public static FitnessRatingCatalog Load(Stream source)
    {
        using JsonDocument document = JsonDocument.Parse(source);
        JsonElement root = document.RootElement;
        if (root.GetProperty("schemaVersion").GetInt32() != 2 ||
            !root.GetProperty("dimensions").EnumerateArray()
                .Select(value => value.GetString()).SequenceEqual(Dimensions))
            throw new InvalidDataException("Invalid fitness rating schema.");

        var ratings = new Dictionary<int, int[][]>();
        var trainingCharacteristics = new Dictionary<int, bool[]>();
        JsonElement claimsByExercise = root.GetProperty("trainingCharacteristics");
        foreach (JsonProperty property in root.GetProperty("ratings").EnumerateObject())
        {
            int[][] levels = property.Value.EnumerateArray()
                .Select(ReadLevelSet).ToArray();
            if (!int.TryParse(property.Name, out int id) || id <= 0 ||
                levels.Length != Dimensions.Length || levels.Any(set =>
                    set.Length == 0 || set.Any(value => value is < 1 or > 5) ||
                    !set.SequenceEqual(set.Distinct().Order())) ||
                !claimsByExercise.TryGetProperty(property.Name, out JsonElement claimValues))
                throw new InvalidDataException("Every exercise requires ten nonempty fitness ratings from 1 through 5 and reviewed training claims.");
            JsonElement[] claimElements = claimValues.EnumerateArray().ToArray();
            if (claimElements.Length != Dimensions.Length || claimElements.Any(value =>
                    value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
                throw new InvalidDataException("Invalid exercise training characteristics.");
            bool[] claims = claimElements.Select(value => value.GetBoolean()).ToArray();
            if (levels.Where((set, dimension) => !claims[dimension]).Any(set => !set.SequenceEqual(new[] { 1 })))
                throw new InvalidDataException("A characteristic without a training claim must have the explicit minimum level 1.");
            ratings.Add(id, levels);
            trainingCharacteristics.Add(id, claims);
        }
        if (claimsByExercise.EnumerateObject().Count() != ratings.Count)
            throw new InvalidDataException("Training characteristics must match the rated exercises.");
        if (!root.TryGetProperty("continuousReactionLevels", out JsonElement continuousLevels))
            return new FitnessRatingCatalog(ratings, trainingCharacteristics);

        if (continuousLevels.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Invalid continuous reaction ratings.");
        int reactionIndex = Array.IndexOf(Dimensions, "reactionTime");
        var selectionRatings = new Dictionary<int, int[][]>(ratings);
        var selectionClaims = new Dictionary<int, bool[]>(trainingCharacteristics);
        foreach (JsonProperty property in continuousLevels.EnumerateObject())
        {
            int[] levels = ReadLevelSet(property.Value);
            if (!int.TryParse(property.Name, out int id) ||
                !ratings.TryGetValue(id, out int[][]? baseLevels) ||
                !trainingCharacteristics.TryGetValue(id, out bool[]? baseClaims) ||
                baseClaims[reactionIndex] || levels.Length == 0 ||
                levels.Any(level => level is < 3 or > 5) ||
                !levels.SequenceEqual(levels.Distinct().Order()))
                throw new InvalidDataException("A continuous reaction claim needs reviewed choice levels on an existing movement.");
            int[][] augmentedLevels = [.. baseLevels];
            bool[] augmentedClaims = [.. baseClaims];
            augmentedLevels[reactionIndex] = levels;
            augmentedClaims[reactionIndex] = true;
            selectionRatings[id] = augmentedLevels;
            selectionClaims[id] = augmentedClaims;
        }
        // A duration edit or shuffle in a saved revision 112 workout still
        // selects against the original random-target drills.
        var legacyRatings = new Dictionary<int, int[][]>(selectionRatings);
        var legacyClaims = new Dictionary<int, bool[]>(selectionClaims);
        foreach (int id in WorkoutCatalogPolicy.Revision112LegTargetIds)
        {
            if (!selectionRatings.TryGetValue(id, out var levels)) continue;
            legacyRatings[id] = [.. levels];
            legacyRatings[id][reactionIndex] = [1, 3, 4, 5];
            legacyClaims[id] = [.. selectionClaims[id]];
            legacyClaims[id][reactionIndex] = true;
        }
        return new FitnessRatingCatalog(ratings, trainingCharacteristics,
            new FitnessRatingCatalog(selectionRatings, selectionClaims),
            new FitnessRatingCatalog(legacyRatings, legacyClaims));
    }

    private static int[] ReadLevelSet(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("An exercise rating must be a nonempty level set from 1 through 5.");
        return value.EnumerateArray().Select(level =>
            level.ValueKind == JsonValueKind.Number && level.TryGetInt32(out int number)
                ? number : throw new InvalidDataException("Exercise rating levels must be integers from 1 through 5.")).ToArray();
    }

    public static bool HasTrainingClaim(IReadOnlyDictionary<int, int[][]> ratings, int exerciseId, int dimension) =>
        ratings is FitnessRatingCatalog catalog ? catalog.HasTrainingClaim(exerciseId, dimension) :
        ratings.TryGetValue(exerciseId, out int[][]? levels) && dimension >= 0 &&
        dimension < levels.Length && levels[dimension].Length > 0;

    public static IReadOnlyList<bool>? GetTrainingCharacteristics(IReadOnlyDictionary<int, int[][]> ratings, int exerciseId) =>
        (ratings as FitnessRatingCatalog)?.GetTrainingCharacteristics(exerciseId);

    private static int StrongestTrainingLevel(IReadOnlyDictionary<int, int[][]> ratings, int exerciseId, int[][] levels) =>
        levels.Where((_, dimension) => HasTrainingClaim(ratings, exerciseId, dimension))
            .SelectMany(set => set).DefaultIfEmpty(0).Max();

    public static double[] Calculate(
        IReadOnlyList<Exercise> exercises,
        WorkoutState state,
        IReadOnlyDictionary<int, int[][]> ratings)
        => Inspect(exercises, state, ratings).Select(axis => axis.Mean).ToArray();

    // Select the latest informative response BEFORE checking its ratings. Meh,
    // timeouts and pending gestures neither contribute nor erase earlier evidence.
    public static FitnessProfileAxis[] Inspect(
        IReadOnlyList<Exercise> exercises,
        WorkoutState state,
        IReadOnlyDictionary<int, int[][]> ratings)
    {
        var latest = LatestMovementDecisions(exercises, state);

        var contributions = Dimensions.Select(_ => new List<FitnessEvidence>()).ToArray();
        foreach (var (movementId, (exercise, decision)) in latest.OrderBy(entry => entry.Key))
        {
            if (!ratings.TryGetValue(exercise.Id, out int[][]? levels)) continue;
            int strongest = StrongestTrainingLevel(ratings, exercise.Id, levels);
            for (int dimension = 0; dimension < Dimensions.Length; dimension++)
            {
                int[] set = levels[dimension];
                // Too easy describes the whole exercise; love and too hard only
                // identify its strongest demands as appropriate or excessive.
                if (!HasTrainingClaim(ratings, exercise.Id, dimension) || set.Length == 0 ||
                    decision.Outcome != ExerciseOutcome.TooEasy && set[^1] != strongest) continue;
                contributions[dimension].Add(new(movementId, exercise.Id, exercise.Name,
                    [.. set], decision.Outcome, SupportedLevels(set, decision.Outcome)));
            }
        }
        return contributions.Select(Fit).ToArray();
    }

    public static IReadOnlyDictionary<int, (Exercise Exercise, WorkoutDecisionLog Decision)> LatestMovementDecisions(
        IReadOnlyList<Exercise> exercises, WorkoutState state)
    {
        var byId = exercises.ToDictionary(exercise => exercise.Id);
        var latest = new Dictionary<int, (Exercise Exercise, WorkoutDecisionLog Decision)>();
        IEnumerable<WorkoutSessionLog> sessions = state.WorkoutHistory;
        if (state.ActiveWorkoutSession is { } active) sessions = sessions.Append(active);
        // Stable ordering makes the last recorded decision win a timestamp tie;
        // session identity orders ties across history, with active evidence last.
        foreach (WorkoutDecisionLog decision in sessions.OrderBy(session => session.SessionId)
                     .SelectMany(session => session.Decisions)
                     .OrderBy(decision => decision.DecidedAtUnixMilliseconds))
        {
            if (decision.Outcome is not (ExerciseOutcome.Tick or ExerciseOutcome.TooEasy or ExerciseOutcome.TooHard) ||
                !byId.TryGetValue(decision.RootExerciseId, out Exercise? exercise)) continue;
            int movementId = exercise.SessionMovementId > 0 ? exercise.SessionMovementId : exercise.Id;
            latest[movementId] = (exercise, decision);
        }

        return latest;
    }

    private static int[] SupportedLevels(int[] rated, ExerciseOutcome outcome) => outcome switch
    {
        ExerciseOutcome.Tick => [.. rated],
        ExerciseOutcome.TooEasy => Enumerable.Range(Math.Min(MaximumLevel, rated[^1] + 1),
            MaximumLevel - Math.Min(MaximumLevel, rated[^1] + 1) + 1).ToArray(),
        ExerciseOutcome.TooHard => Enumerable.Range(1, Math.Max(1, rated[0] - 1)).ToArray(),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };

    private static FitnessProfileAxis Fit(List<FitnessEvidence> evidence)
    {
        if (evidence.Count == 0) return new(0, [], []);
        // Keep the five discrete selection levels stable. The chart separately
        // fits between them so a small amount of new feedback remains visible.
        int[] penalties = Enumerable.Range(1, MaximumLevel).Select(candidate => evidence.Sum(entry =>
            entry.SupportedLevels.Min(level => (candidate - level) * (candidate - level)))).ToArray();
        int minimum = penalties.Min();
        int[] best = Enumerable.Range(1, MaximumLevel).Where(level => penalties[level - 1] == minimum).ToArray();
        return new(best.Length == MaximumLevel ? 0 : FitMean(evidence), evidence.ToArray(), best);
    }

    private static double FitMean(List<FitnessEvidence> evidence)
    {
        // A response supporting every level cannot pull an estimate toward an
        // integer. Every informative movement still has one equal vote.
        FitnessEvidence[] informative = evidence.Where(entry => entry.SupportedLevels.Length < MaximumLevel).ToArray();
        double[] boundaries = informative.SelectMany(entry => entry.SupportedLevels.Zip(
                entry.SupportedLevels.Skip(1), (left, right) => (left + right) / 2d))
            .Append(1d).Append(MaximumLevel).Distinct().Order().ToArray();
        var candidates = new List<double>();
        for (int index = 1; index < boundaries.Length; index++)
        {
            double left = boundaries[index - 1], right = boundaries[index];
            double midpoint = (left + right) / 2;
            // Between nearest-level boundaries the loss is a single quadratic.
            // Search every piece, including gaps in noncontiguous rating sets.
            double mean = informative.Average(entry => entry.SupportedLevels.MinBy(level => Math.Abs(midpoint - level)));
            candidates.Add(Math.Clamp(mean, left, right));
        }
        double Loss(double candidate) => informative.Sum(entry =>
            entry.SupportedLevels.Min(level => (candidate - level) * (candidate - level)));
        double minimum = candidates.Min(Loss);
        return candidates.Distinct().Where(candidate => Math.Abs(Loss(candidate) - minimum) < 1e-9).Average();
    }

    public static string FormatLevels(IReadOnlyList<int> levels)
    {
        var parts = new List<string>();
        for (int i = 0; i < levels.Count; i++)
        {
            int start = levels[i], end = start;
            while (i + 1 < levels.Count && levels[i + 1] == end + 1) end = levels[++i];
            parts.Add(start == end ? start.ToString() : $"{start}–{end}");
        }
        return string.Join(", ", parts);
    }

    // Retained for legacy preference-based fixtures and historical interpretation.
    public static double[] CalculateFavourites(
        IReadOnlyList<Exercise> exercises,
        WorkoutState state,
        IReadOnlyDictionary<int, int[][]> ratings)
        => InspectFavourites(exercises, state, ratings).Select(axis => axis.Mean).ToArray();

    public static FavouriteFitnessProfileAxis[] InspectFavourites(
        IReadOnlyList<Exercise> exercises,
        WorkoutState state,
        IReadOnlyDictionary<int, int[][]> ratings)
    {
        // Current saved preferences only. No history, vote counts, age or workout filtering.
        var kept = state.KeptExerciseRootIdsBySelectionGroupId.Count > 0
            ? state.KeptExerciseRootIdsBySelectionGroupId.Values.SelectMany(ids => ids).ToHashSet()
            : state.LastKeptExerciseIds.ToHashSet();
        var movements = new Dictionary<int, FitnessContribution?[]>();
        foreach (Exercise exercise in exercises.Where(exercise => kept.Contains(exercise.Id)))
        {
            if (!ratings.TryGetValue(exercise.Id, out int[][]? levels))
                continue;
            int strongest = StrongestTrainingLevel(ratings, exercise.Id, levels);
            int movementId = exercise.SessionMovementId > 0 ? exercise.SessionMovementId : exercise.Id;
            if (!movements.TryGetValue(movementId, out FitnessContribution?[]? values))
                movements[movementId] = values = new FitnessContribution?[Dimensions.Length];
            for (int dimension = 0; dimension < Dimensions.Length; dimension++)
            {
                int[] set = levels[dimension];
                // An ambiguous strongest range never promotes a lower secondary rating.
                // Equal saved variants use the lowest id, independent of input order.
                FitnessContribution? prior = values[dimension];
                if (HasTrainingClaim(ratings, exercise.Id, dimension) &&
                    set.Length == 1 && set[0] == strongest && (prior is null ||
                    set[0] > prior.Level || (set[0] == prior.Level && exercise.Id < prior.ExerciseId)))
                    values[dimension] = new(movementId, exercise.Id, exercise.Name, set[0]);
            }
        }

        return Enumerable.Range(0, Dimensions.Length).Select(dimension =>
        {
            FitnessContribution[] values = movements.Values.Select(value => value[dimension])
                .OfType<FitnessContribution>().OrderBy(value => value.MovementId).ToArray();
            return new FavouriteFitnessProfileAxis(values.Length == 0 ? 0d : values.Average(value => value.Level), values);
        }).ToArray();
    }
}
