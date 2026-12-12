using System.Text.Json;
using System.Text.Json.Serialization;
using NomadicMethod.Models;

namespace NomadicMethod.Services;

public sealed record ReactionAction
{
    public string Label { get; init; } = "";
    public int SourceId { get; init; }
    public double StartSeconds { get; init; }
    public double DurationSeconds { get; init; }
    public bool Mirror { get; init; }
    public string Preview { get; init; } = "";
    public string Video { get; init; } = "";
}
public sealed record ReactionFamily
{
    public string Id { get; init; } = "";
    public ReactionAction[] Actions { get; init; } = [];
}
public sealed record ReactionPlan
{
    public int ExerciseId { get; init; }
    public string FamilyId { get; init; } = "";
    public string Protocol { get; init; } = "";
    public bool VerticalTarget { get; init; }
    public string Instruction { get; init; } = "";
    [JsonIgnore] public bool IsDirectional => Protocol == "DirectionalContext";
    [JsonIgnore] public bool IsContinuous => Protocol == "ContinuousTargetChoice";
    [JsonIgnore] public bool HasTargetChoice => IsContinuous || Protocol == "TargetChoice";
    [JsonIgnore] public bool UsesSameMovement => IsDirectional || HasTargetChoice;
    [JsonIgnore] public int LoopFirstSide { get; init; }
    [JsonIgnore] public string LoopLeadCue { get; init; } = "";

    public bool IsAvailable(int catalogRevision) =>
        WorkoutCatalogPolicy.Revision112LegTargetIds.Contains(ExerciseId)
            ? catalogRevision == WorkoutCatalogPolicy.StandaloneExerciseAdmissionRevision
            : !IsContinuous || catalogRevision == 0 ||
                catalogRevision >= WorkoutCatalogPolicy.StandaloneExerciseAdmissionRevision;
    [JsonIgnore] public ReactionAction[] Actions { get; init; } = [];
}
public sealed record ContinuousReactionDefinition
{
    public int ExerciseId { get; init; }
    public string FirstSide { get; init; } = "";
    public string LeadCue { get; init; } = "";
    public double DurationSeconds { get; init; }
    public string VideoSha256 { get; init; } = "";
}
public sealed record ReactionDrillDocument
{
    public int Version { get; init; }
    public ReactionFamily[] Families { get; init; } = [];
    public ReactionPlan[] Plans { get; init; } = [];
    public ContinuousReactionDefinition[]? ContinuousPlans { get; init; }
}
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ReactionDrillDocument))]
public partial class ReactionDrillJsonContext : JsonSerializerContext { }

public sealed class ReactionDrill
{
    public const int PromptMilliseconds = 650;
    public const int ResetMilliseconds = 1200;
    public const int WaitMinimumMilliseconds = 1200;
    public const int WaitMaximumMilliseconds = 2800;
    public const int CountdownStepMilliseconds = 1000;
    public const int StopDelayMinimumMilliseconds = 200;
    public const int StopDelayMaximumMilliseconds = 800;
    public const double StopProbability = 0.25;
    public ReactionPlan Plan { get; }
    private readonly Func<double> _random;
    public string Phase { get; private set; } = "Idle";
    public bool Reverse { get; private set; }
    public bool FollowOutside { get; private set; }
    private int _outsideDirection;
    private int _previousTarget = -1;
    private int _repeatedTargets;
    public int Number { get; private set; }
    public int ActionIndex { get; private set; } = -1;
    public long Deadline { get; private set; }
    private bool _stopPlanned;
    private int _stopDelay;
    private int _lastLoopPosition = -1;
    private int _loopCueLead;
    public bool LoopMirrored { get; private set; }
    public int DemoActionIndex => Phase == "Feedback" ? ActionIndex : -1;
    public int CuedTargetIndex => Plan.HasTargetChoice && (Phase is "Ready" or "Prompt")
        ? (FollowOutside ? 1 : 0) : -1;
    public string Cue => GetCue();

    public string GetCue(bool mirror = false) => Phase switch
    {
        "Prompt" when Plan.IsDirectional => DirectionalCue(mirror),
        "Ready" when Plan.HasTargetChoice => Plan.VerticalTarget
            ? (FollowOutside ? "Follow the right track" : "Follow the left track")
            : (FollowOutside ? "Follow the lower track" : "Follow the upper track"),
        "Prompt" when Plan.IsContinuous => Plan.LoopLeadCue.Replace("{side}",
            (ActionIndex == 1) ^ mirror ? "right" : "left", StringComparison.Ordinal),
        "Prompt" when Plan.Protocol == "TargetChoice" => Plan.VerticalTarget
            ? Plan.Actions[ActionIndex].Label : (ActionIndex == 1) ^ mirror ? "Move right" : "Move left",
        "Prompt" => Number.ToString(),
        "Countdown" => Number.ToString(),
        "Stop" => "STOP",
        "Feedback" => Plan.Actions[ActionIndex].Label,
        "Reset" => "Reset",
        _ => "Ready",
    };
    private string DirectionalCue(bool mirror)
    {
        string Arrow(int direction) => ((direction == 1) ^ mirror) ? "→" : "←";
        string outside = Arrow(_outsideDirection);
        return $"{outside} {Arrow(Number - 1)} {outside}";
    }

    public (int FirstColumn, int SecondColumn) GetTargetColumns(bool mirror)
    {
        if (Phase != "Prompt") return (1, 1);
        int Column(int direction) => (direction ^ (mirror && !Plan.VerticalTarget ? 1 : 0)) * 2;
        return (Column(Number - 1), Column(_outsideDirection));
    }

    public ReactionDrill(ReactionPlan plan, Func<double>? random = null, bool loopMirrored = false)
    {
        Plan = plan;
        _random = random ?? Random.Shared.NextDouble;
        LoopMirrored = loopMirrored;
    }
    private double Unit()
    {
        double value = _random();
        if (!double.IsFinite(value) || value is < 0 or >= 1)
            throw new ArgumentOutOfRangeException(nameof(value));
        return value;
    }
    private void BeginReady(long now, long remaining)
    {
        Number = 0;
        ActionIndex = -1;
        Reverse = Plan.Protocol == "ContextChoice" && Unit() >= 0.5;
        FollowOutside = Plan.UsesSameMovement && Unit() >= 0.5;
        int wait = WaitMinimumMilliseconds + (int)Math.Floor(Unit() *
            (WaitMaximumMilliseconds - WaitMinimumMilliseconds + 1));
        double longest = Plan.Actions.Max(action => action.DurationSeconds * 1000);
        Phase = remaining >= wait + PromptMilliseconds + longest + ResetMilliseconds
            ? "Ready" : "Complete";
        Deadline = now + wait;
    }
    public bool Advance(long now, long remaining, bool mediaReady = true)
    {
        if (!mediaReady || Plan.IsContinuous) return false;
        if (Plan.Protocol == "StopOnly") return AdvanceStopOnly(now, remaining);
        string previous = Phase;
        if (Phase == "Idle") BeginReady(now, remaining);
        else if (Phase != "Complete" && now >= Deadline)
        {
            if (Phase == "Ready")
            {
                double longest = Plan.Actions.Max(action => action.DurationSeconds * 1000);
                if (remaining < PromptMilliseconds + longest + ResetMilliseconds) Phase = "Complete";
                else
                {
                    Number = (int)Math.Floor(Unit() * Plan.Actions.Length) + 1;
                    if (Plan.UsesSameMovement)
                    {
                        _outsideDirection = (int)Math.Floor(Unit() * 2);
                        ActionIndex = FollowOutside ? _outsideDirection : Number - 1;
                        if (Plan.Protocol == "TargetChoice") LimitRepeatedTarget();
                    }
                    else ActionIndex = Reverse ? Plan.Actions.Length - Number : Number - 1;
                    Phase = "Prompt";
                    Deadline = now + PromptMilliseconds;
                }
            }
            else if (Phase == "Prompt")
            {
                long duration = (long)Math.Round(Plan.Actions[ActionIndex].DurationSeconds * 1000);
                if (remaining < duration + ResetMilliseconds) Phase = "Complete";
                else { Phase = "Feedback"; Deadline = now + duration; }
            }
            else if (Phase == "Feedback") { Phase = "Reset"; Deadline = now + ResetMilliseconds; }
            else if (Phase == "Reset") BeginReady(now, remaining);
        }
        return previous != Phase;
    }

    // The filmed pair keeps playing while a cue chooses the leading side of
    // the next complete pair. Only an actual media wrap can change its side.
    public bool AdvanceLoop(int position, int duration, long remaining)
    {
        if (!Plan.IsContinuous || duration <= 700 || position < 0 || position >= duration) return false;
        bool wrapped = _lastLoopPosition >= 0 && _lastLoopPosition - position > duration / 2;
        bool beginsLoop = _lastLoopPosition < 0 || wrapped;
        _lastLoopPosition = position;
        int untilWrap = duration - position;
        if (beginsLoop)
        {
            if (wrapped && Phase == "Prompt")
                LoopMirrored = ActionIndex != Plan.LoopFirstSide;
            _loopCueLead = 450 + (int)Math.Floor(Unit() * 251);
            Phase = untilWrap > _loopCueLead && remaining >= untilWrap + duration ? "Ready" : "Complete";
            if (Phase == "Ready") FollowOutside = Unit() >= 0.5;
            return true;
        }
        if (Phase != "Ready" || untilWrap > _loopCueLead) return false;
        // A delayed frame must not turn a cue with too little lead into a switch.
        if (untilWrap < 350 || remaining < untilWrap + duration)
        {
            Phase = "Complete";
            return true;
        }
        Number = (int)Math.Floor(Unit() * 2) + 1;
        _outsideDirection = (int)Math.Floor(Unit() * 2);
        ActionIndex = FollowOutside ? _outsideDirection : Number - 1;
        LimitRepeatedTarget();
        Phase = "Prompt";
        return true;
    }

    private void LimitRepeatedTarget()
    {
        // A full block offers both directions even when the same side is drawn repeatedly.
        if (_repeatedTargets == 2 && ActionIndex == _previousTarget)
        {
            ActionIndex = 1 - ActionIndex;
            if (FollowOutside) _outsideDirection = ActionIndex;
            else Number = ActionIndex + 1;
        }
        _repeatedTargets = ActionIndex == _previousTarget ? _repeatedTargets + 1 : 1;
        _previousTarget = ActionIndex;
    }

    private bool AdvanceStopOnly(long now, long remaining)
    {
        string previous = Phase;
        int previousNumber = Number;
        long duration = (long)Math.Round(Plan.Actions[0].DurationSeconds * 1000);
        if ((Phase is "Idle" or "Reset") && (Phase == "Idle" || now >= Deadline))
        {
            // Starts are always predictable: three whole countdown beats. Only
            // cancellation is unpredictable; this does not claim initiation or
            // measure a user's accuracy, response latency or ability.
            long lead = 3 * CountdownStepMilliseconds + Math.Max(0,
                PromptMilliseconds - (CountdownStepMilliseconds - StopDelayMaximumMilliseconds));
            if (remaining < lead + duration + ResetMilliseconds)
            {
                Phase = "Complete";
                Number = 0;
                ActionIndex = -1;
            }
            else
            {
                _stopPlanned = Unit() < StopProbability;
                _stopDelay = StopDelayMinimumMilliseconds + (int)Math.Floor(Unit() *
                    (StopDelayMaximumMilliseconds - StopDelayMinimumMilliseconds + 1));
                Phase = "Countdown";
                Number = 3;
                ActionIndex = 0;
                Deadline = now + CountdownStepMilliseconds;
            }
        }
        else if (Phase != "Complete" && now >= Deadline)
        {
            if (Phase == "Countdown" && Number > 1)
            {
                Number--;
                Deadline = now + (Number == 1 && _stopPlanned ? _stopDelay : CountdownStepMilliseconds);
            }
            else if (Phase == "Countdown")
            {
                long hold = _stopPlanned
                    ? Math.Max(PromptMilliseconds, CountdownStepMilliseconds - _stopDelay) + duration
                    : duration;
                if (remaining < hold + ResetMilliseconds) Phase = "Complete";
                else
                {
                    Number = 0;
                    Phase = _stopPlanned ? "Stop" : "Feedback";
                    Deadline = now + hold;
                }
            }
            else if (Phase is "Stop" or "Feedback")
            {
                Phase = "Reset";
                Deadline = now + ResetMilliseconds;
            }
        }
        // A delayed callback advances one beat, never skips a visible beat or
        // turns a cancelled response into a late demonstration.
        return previous != Phase || previousNumber != Number;
    }

    public static IReadOnlyDictionary<int, ReactionPlan> Load(Stream stream, IReadOnlyList<Exercise> catalog)
    {
        ReactionDrillDocument document = JsonSerializer.Deserialize(stream,
            ReactionDrillJsonContext.Default.ReactionDrillDocument)
            ?? throw new InvalidDataException("Invalid reaction drill asset.");
        if (document.Version != 1 || document.Families is null || document.Plans is null ||
            document.Families.Any(family => string.IsNullOrWhiteSpace(family.Id)) ||
            document.Families.Select(family => family.Id).Distinct().Count() != document.Families.Length)
            throw new InvalidDataException("Invalid reaction drill version or families.");
        var result = new Dictionary<int, ReactionPlan>();
        foreach (ReactionPlan plan in document.Plans)
        {
            ReactionFamily? family = document.Families.SingleOrDefault(item => item.Id == plan.FamilyId);
            Exercise? exercise = catalog.SingleOrDefault(item => item.Id == plan.ExerciseId);
            int count = plan.Protocol switch { "Initiation" or "StopOnly" => 1, "TwoChoice" => 2,
                "FourChoice" or "ContextChoice" => 4, "DirectionalContext" or "TargetChoice" => 2, _ => 0 };
            int familySize = plan.UsesSameMovement ? 2 : 4;
            bool legacyLegTarget = WorkoutCatalogPolicy.Revision112LegTargetIds.Contains(plan.ExerciseId);
            if (count == 0 || family?.Actions.Length != familySize || result.ContainsKey(plan.ExerciseId) ||
                (plan.VerticalTarget && plan.Protocol != "TargetChoice") ||
                (plan.Protocol == "TargetChoice" && string.IsNullOrWhiteSpace(plan.Instruction)) ||
                exercise is null || (legacyLegTarget
                    ? plan.Protocol != "TargetChoice" || exercise.ReactionCueLevel != 0 ||
                        exercise.SideSequence is not (ExerciseSideSequence.ScreenLeftThenRight or ExerciseSideSequence.ScreenRightThenLeft)
                    : exercise.Practice != "Reaction training" || exercise.ReactionCueLevel <= 0))
                throw new InvalidDataException("Invalid reaction plan.");
            ReactionAction[] actions = family.Actions.Take(count).ToArray();
            foreach (ReactionAction action in actions)
                if (!catalog.Any(item => item.Id == action.SourceId) ||
                    string.IsNullOrWhiteSpace(action.Label) || !Asset(action.Preview, "reaction_previews/", ".png") ||
                    !Asset(action.Video, "reaction_videos/", ".mp4") || action.StartSeconds != 0 ||
                    !double.IsFinite(action.DurationSeconds) || action.DurationSeconds is <= 0 or > 10)
                    throw new InvalidDataException("Invalid reaction action.");
            if (plan.IsDirectional)
            {
                Exercise source = catalog.Single(item => item.Id == actions[0].SourceId);
                if (actions[1].SourceId != source.Id ||
                    !AreMirroredActions(actions[0], actions[1]) ||
                    exercise.SessionMovementId != (source.SessionMovementId > 0 ? source.SessionMovementId : source.Id))
                    throw new InvalidDataException("A directional reaction needs both sides of one movement.");
            }
            if (plan.Protocol == "TargetChoice")
            {
                ReactionAction first = actions[0], second = actions[1];
                bool separateClips = !first.Mirror && !second.Mirror &&
                    first.Video != second.Video && first.Preview != second.Preview;
                bool mirroredClip = !plan.VerticalTarget && AreMirroredActions(first, second);
                if (first.SourceId != exercise.Id || second.SourceId != exercise.Id ||
                    (!separateClips && !mirroredClip))
                    throw new InvalidDataException("A target exercise needs two exact directions of the same movement.");
            }

            CanonicalMuscleGroup[] claims = [exercise.PrimaryCanonicalGroup, .. exercise.SecondaryCanonicalGroups];
            if (actions.Any(action => claims.Any(group => !catalog.Single(item => item.Id == action.SourceId).Trains(group))))
                throw new InvalidDataException("Invalid reaction training claim: every response must train each claimed muscle.");
            result.Add(plan.ExerciseId, plan with { Actions = actions });
        }
        foreach (ContinuousReactionDefinition definition in document.ContinuousPlans ?? [])
        {
            Exercise? exercise = catalog.SingleOrDefault(item => item.Id == definition.ExerciseId);
            if (exercise is null || exercise.Mode != ExerciseMode.Repetition ||
                exercise.Presentation != ExercisePresentation.Motion ||
                exercise.SideSequence != ExerciseSideSequence.Alternating ||
                exercise.SequenceBlocks.Length != 1 ||
                exercise.SequenceBlocks[0].ExerciseId != exercise.Id ||
                exercise.SequenceBlocks[0].SideCue != ExerciseSequenceSideCue.None ||
                exercise.SequenceBlocks[0].DirectionCue != ExerciseSequenceDirectionCue.None ||
                exercise.SequenceBlocks[0].MediaSegment != ExerciseSequenceMediaSegment.Full ||
                exercise.SequenceBlocks[0].MirrorMedia ||
                definition.FirstSide is not ("Left" or "Right") ||
                string.IsNullOrWhiteSpace(definition.LeadCue) ||
                definition.LeadCue.Split("{side}", StringSplitOptions.None).Length != 2 ||
                !double.IsFinite(definition.DurationSeconds) || definition.DurationSeconds is <= 0.7 or > 10 ||
                !IsSha256(definition.VideoSha256) || result.ContainsKey(definition.ExerciseId))
                throw new InvalidDataException("A continuous cue needs one reviewed alternating movement.");
            result.Add(exercise.Id, new ReactionPlan
            {
                ExerciseId = exercise.Id,
                Protocol = "ContinuousTargetChoice",
                LoopFirstSide = definition.FirstSide == "Left" ? 0 : 1,
                LoopLeadCue = definition.LeadCue,
                Actions = [new ReactionAction
                {
                    SourceId = exercise.Id,
                    Label = exercise.Name,
                    Video = exercise.Video,
                    DurationSeconds = definition.DurationSeconds,
                }],
            });
        }
        if (catalog.Any(item => (item.Practice == "Reaction training" ||
            WorkoutCatalogPolicy.Revision112LegTargetIds.Contains(item.Id)) && !result.ContainsKey(item.Id)))
            throw new InvalidDataException("Missing reaction plan.");
        return result;
    }

    private static bool IsSha256(string value) =>
        value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool AreMirroredActions(ReactionAction first, ReactionAction second) =>
        first.Video == second.Video && first.Preview == second.Preview &&
        first.DurationSeconds == second.DurationSeconds && first.Mirror != second.Mirror;

    private static bool Asset(string value, string prefix, string suffix) =>
        !string.IsNullOrEmpty(value) && value.StartsWith(prefix, StringComparison.Ordinal) &&
        value.EndsWith(suffix, StringComparison.Ordinal) &&
        !value.Contains("..", StringComparison.Ordinal) &&
        !value[prefix.Length..].Contains('/') && !value.Contains('\\');
}
