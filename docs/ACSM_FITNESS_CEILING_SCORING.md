# Provisional exercise training levels

Version 5, 31 October 2026. Every exercise has **a nonempty explicit 1–5 rating
on all ten characteristics**. Level 1 is the minimum assessed demand, including
minimal demand. Reviewed training-characteristic flags separately identify actual
training claims; a minimum rating does not invent a training stimulus or grant
an eligibility exemption. A single maximum is insufficient for scalable work:
an isometric palm press can use gentle or very strong opposing force without
changing the exercise. Its strength and local-endurance sets are `[1,2,3,4,5]`.
This corrects the earlier inference that unmeasured resistance meant low resistance.

The ten characteristics remain cardiorespiratory endurance, muscular strength,
muscular endurance, flexibility, agility, balance, coordination, power, reaction
time and speed. Body composition and gait-speed biomarkers are not exercise
scoring dimensions. ACSM supplies the component framework; the five NM ability
tiers use the familiar Dreyfus names. **Neither source validates these exercise
assignments or supplies physiological cutoffs for the NM numbers.**

## Single-movement reaction drills

Revision 111 replaces the numbered movement menus in new workouts with one
demonstrated exercise per block. Each arrow drill uses one reviewed human
movement, shown in opposing orientations from the same source. The source
and its cue version share a session movement identity. Saved earlier
workouts retain the original response media and instructions.

The directional task uses unpredictable onset for initiation (1), left/right
choice (3), conflicting arrows for interference (4), and a pre-cued
middle/outer rule that can change between trials (5). Each trial reveals its
demonstration after the decision window. The training grades describe the
implemented task. The app records usual workout feedback and does not
measure latency or accuracy. The task design draws on the
[flanker experiment](https://doi.org/10.3758/BF03203267) and
[task switching experiment](https://doi.org/10.1037/0096-3445.124.2.207).

## Exercise replacements in revisions 112 and 113

New workouts use seven distinct exercises. Pilates Roll-Over and Seated
Double-Leg Circles use ordinary demonstrations. The seated circles play
two adjacent 45-second blocks with separately filmed directions.

Since revision 113, Skater Squats and Kneeling Leg Sweeps each use two
consecutive 45-second blocks, one per leg. Both count toward the sided
block limit. Only unfinished revision 112 workouts retain their original
one-block target trials and reaction-time selection ratings.

Standing Trunk Circles, Standing Trunk Bends and Lateral Squat Wave
still use target trials. Before each trial a
filled dot marks the track to watch. The active track can change between
trials. When the dot turns green, it gives the direction for that repetition.
The other dot may move in a different direction. After the response window
the app plays the matching clip at the original movement speed. The app keeps the sequence
from spending the whole block on one side and records normal workout
feedback without measuring accuracy or reaction time.

Revision 111 workouts can finish using their saved directional exercises.
Earlier revisions retain their original reaction media and timing.

Seven existing alternating movements also support cues during uninterrupted
playback. A solid dot identifies the track to follow. When it turns green
it chooses the first side of the next complete pair. The demonstration
switches sides at its loop boundary. Levels 3–5 describe direction choice,
competing directions, and changing track context. These levels apply to
selection for workouts that show the cues. Prior Keeps still use the
movement's original assessment.

## Interpret a set

Numbers 1–5 mean novice, advanced beginner, competent, proficient and expert
capacity **in the directly trained action**. These are fixed, provisional ability
categories, without age/sex percentiles. They are not entry requirements, current
user abilities, workout preference scores, or guarantees of adaptation.

- Every characteristic requires a nonempty set of integers from 1 through 5.
  Empty sets, null, zero and missing ratings are invalid.
- `[1]`: the minimum assessed demand. An explicit boolean training-characteristic
  verdict states whether the movement actually makes a reviewed training claim
  on that axis; a static hold may have minimum speed demand without training speed.
- `[1,2,3,4,5]`: the actual exercise can be scaled to meaningfully train all five.
- `[3,4]`: two explicitly assessed useful levels; lower levels are not inferred.
- `[1,3,4,5]`: a legitimate noncontiguous set. The context-choice reaction task
  trains initiation and response selection, but contains no stop/no-go requirement
  establishing inhibition level 2.

The maximum can be derived for display. It must never be used to reconstruct the
set or count unlisted lower levels. Omitting a level means its training claim is
not established in this assessment, rather than proof of a biological impossibility.

## Training conditions

Every exercise block remains **45 seconds**. Clean repetitions, shorter holds,
controlled force buildup, and deliberate recovery can share that opportunity.
Repeated appearances across workouts are permitted. A side/direction sequence
still consists of separate complete 45-second blocks.

Keep the actual movement, range, support, resistance mechanism and equipment.
Appropriate effort and execution pace may vary; a teaching demonstration is not
a maximum-effort prescription. No hidden weights, harder leverage, closed eyes,
unstable surfaces, new movements or unshown assistance are inferred. Physical
prerequisites still matter even when an exercise supports several levels.

| Mechanism | Meaningful scaling | Limit on the claim |
| --- | --- | --- |
| Opposing palms, contralateral resistance, or pushing against a fixed wall | Voluntary opposing force; brief high-effort contractions with recovery for strength, or lower sustained/repeated force for endurance | Not 45 seconds of uninterrupted maximal force. Force is not measured. Specialist capability in a different exercise is not guaranteed. |
| Fixed bodyweight loading | Appropriate clean repetition/hold dose within the existing movement | A pistol squat is assessed at strength `[3,4]`; it does not automatically supply novice loading or become a weighted pistol. |
| Conditioning movements | Appropriate cadence and repeated weekly exposure | One breathless 45-second appearance does not establish aerobic adaptation. Breathing drills alone do not earn aerobic training claims. |
| Power and speed | Fresh high-intent efforts with deliberate recovery | Continuous fatigued maximal output is not required; technical range and movement identity remain intact. |
| Flexibility and balance | Practice the actual demonstrated range/support task using tolerable, clean attempts | Ordinary stretches do not silently become full splits; ordinary stance does not silently become inverted or eyes-closed balance. Transfer is task-specific. |
| Coordination | Acquisition through fluent, precise execution of the actual pattern | Tutting and arm waves can support specialist coordination without requiring an aerial skill. No transfer to unrelated patterns is assumed. |
| Reaction | An implemented unpredictable cue and its real response task | Cue density does not establish faster latency. The app does not measure response accuracy or reaction time. |

Nine existing identities receive strength/endurance `[1,2,3,4,5]`: 241, 519,
560, 614, 745, 149, 585, 586 and 587. IDs 269, 1001, 1105 and 1106 receive
`[1,2,3,4]` because the resisting limb, bracing or position may limit the task.
The four self-resisted neck exercises retain `[1,2,3]`; their current protocol
does not establish a specialist maximal-loading prescription.

Internally generated and isometric loading can produce training adaptations,
but the studies do **not** validate the NM level assignments. See the primary
[no-external-load experiment](https://pubmed.ncbi.nlm.nih.gov/27329807/) and
[isometric training experiment](https://doi.org/10.1152/japplphysiol.00091.2016).
The [balance-transfer experiment](https://pubmed.ncbi.nlm.nih.gov/26298214/)
also cautions against treating task improvement as universal balance improvement.

## Coverage and admissions

Require **at least five distinct approved session movements that can train each
characteristic-level combination**. One exercise may count at several supported
levels and for several characteristics. Deduplicate `SessionMovementId`
independently in every cell. Sides, directions, sets, aliases and renamed
duplicates never multiply identity. This is a global catalog rule, not an
additional quota for every modifier combination.

Reassessing the original 853 records reduced the deficits from 21 cells / 92
placements to 7 cells / 33 placements before any admissions. Existing adjustable
resistance removed the need to source specialist strength/endurance exercises.
The selected release adds 16 actual movement records and 15 choice protocols,
rather than the earlier pending 48-record package. Five of the movements also
provide advanced balance, and three supply the remaining specialist-coordination
claims. Revision 88 contains 884 records; revision 89 adds the six reviewed tasks
described below, bringing the catalog to 890 records. Revision 90 adds eleven
verified physical movements and five anticipated-stop protocols, for 906 records.

The existing 30 stop/go records retain their original playback and supply
reaction levels `[1,2]`. The new five physical response families each provide
two-choice `[1,3]`, four-choice `[1,3,4]`, and context-choice `[1,3,4,5]` protocols.
Revision 89 adds one explicit arm-raise Initiation protocol for a precise tier-1
reaction contribution. All protocol variants of a physical
response family share one session identity, including the original physical
source where applicable. Lower-level coverage does not manufacture a new response task.

New protocols use the canonical Android `reaction_drills.json` asset and exact
human response clips. Every response and preview is prepared before cueing; the
context is displayed before the unpredictable target, and feedback follows the
decision window. A paused or interrupted trial restarts from Ready. No new cue
is issued unless its complete response and reset fit in the remaining block.
Existing unfinished workouts retain their prior catalog and selections.

## Precise profile contributors, revision 89

The training-set quota and the spiderweb use different evidence. A set such as
`[4,5]` legitimately counts in both training cells, but cannot supply a precise
profile value. The new admissions retain all previous ranges and ratings:

- One-arm push-ups: fixed unilateral floor press, strength `[4]`.
- Floor tuck planche: unsupported straight-arm tucked hold, strength and balance `[3]`.
- Crow: bent-arm hold with knees supported on the upper arms, balance `[3]`.
- Full floor planche: fixed straight-joined-leg horizontal lever, strength `[5]`.
- Bent-arm press to handstand: the demonstrated bent-arm entry, not a straight-arm
  press; strength, balance and coordination `[4]`.
- Arm raise reactions · single cue: unpredictable initiation `[1]`, with no
  response-choice, inhibition, measured-latency or conditioning claim.

The narrower task descriptions establish the provisional NM categories; no
source supplies validated physiological cutoffs. All dose-dependent endurance
claims retain ranges. Clean attempts or short holds with recovery fit inside the
same 45-second opportunity. Expert strength does not require a 45-second full
planche. Sources and exact media hashes are recorded in
[`profile-admissions-2026-10-22.json`](catalog-audit/profile-admissions-2026-10-22.json).
The generated gap report now includes a separate diagnostic table computed by
the actual profile policy, so broad training coverage cannot conceal empty
spiderweb tiers. It creates no quota to justify artificially precise ratings.

## Precise skill additions, revision 90

The eleven new physical records use fixed demonstrated mechanics and quality
practice inside the same 45-second opportunity. Their complete assessments are
in [the admission audit](catalog-audit/precise-admissions-2026-10-23.json).
Every newly reviewed training cell is a singleton; none of the 890 previous records or
assessments is narrowed or overwritten. Short attempts, holds and fresh explosive
efforts are not a sustained-to-fatigue prescription, so no dose-dependent
endurance tier is guessed for these additions.

Cartwheels, one-arm cartwheels and no-hand side aerials supply distinct fixed
coordination patterns. Firefly and eight-angle use their actual leg and arm
supports; a forearm stand keeps the head clear. The full 90-degree push-up uses
flat palms and a complete horizontal-lever press. Full pigeon and feet-to-head
handstand scorpion supply demonstrated advanced ranges, while the Aztec push-up
includes the real straight-leg airborne toe touch. Superman push-ups use a
different full-body flight pattern. Source titles alone were insufficient:
cropped feet, hidden handles, a different tucked balance and individual-toe grip
all caused source rejection. Exact excerpts and held frames were inspected in
[actual workout phases](catalog-audit/evidence/2026-10-23/precise-admissions/gallery.html).

Five `StopOnly` plans reuse the five existing response families. A predictable
three-second countdown prepares one known movement; an unpredictable STOP
before its scheduled start requires cancellation. Starts are not unpredictable,
and no choice is required. This supports inhibition `[2]` only. The
[OSARI primary paper](https://pmc.ncbi.nlm.nih.gov/articles/PMC9170665/) distinguishes
anticipated-response inhibition from the choice-reaction stop-signal task. It
does not validate this whole-body implementation or any NM numeric grade.

Each trial draws cancellation with probability 0.25 and a hidden 200–800 ms
delay into the final countdown beat. No new trial starts unless the complete
countdown, response/cancellation and reset can fit. Delayed callbacks advance
one visible beat; paused trials restart the countdown. Cancelled trials never
show response feedback. The app collects no response accuracy or latency.
Existing response clips, plans and physical family identities are unchanged;
unilateral responses retain two complete mirrored blocks. An append-only asset
dependency update preserves the original reviews of the 16 older protocols.

Precise reaction now reaches 2, coordination and flexibility can reach 5, and
expert power has a precise contributor. The remaining diagnostic gaps are
documented in [the profile contract](FITNESS_PROFILE.md). A training-set quota
still does not establish a precise profile value or justify an inflated rating.

## Data and checks

- [`ExerciseFitnessCeilingScores.json`](../tools/ExerciseFitnessCeilingScores.json):
  explicit level sets, rationale, training conditions and assigned stable IDs.
- [CSV export](catalog-audit/acsm-fitness-ceiling-scores.csv): supported numeric
  levels separated by semicolons, with no empty characteristic cells. A separate
  training-characteristics column records reviewed claims. Includes scope
  through the primary muscle, rationale and training conditions.
- [Coverage JSON](catalog-audit/acsm-fitness-ceiling-coverage.json) and
  [readable report](catalog-audit/acsm-fitness-ceiling-gaps.md): supported-level
  membership, deduplicated identities and every remaining deficit.
- [Coverage policy](../tools/ExerciseFitnessCeilingCoveragePolicy.json): minimum
  five, explicit supported-level matching and session-movement identity.
- [Media and admission audit](catalog-audit/acsm-fitness-ceiling-candidates.json):
  source provenance, review results and deferred candidates.

Historical filenames retain “ceiling” for continuity. Version 5 uses
`representation: "complete-level-sets"`; runtime schema 2 carries complete ratings
and explicit training-characteristic booleans. Only reviewed training claims
count toward training coverage and fitness evidence. Incidental minimum ratings
cannot qualify advanced work; minimum-only movements must match every known
user characteristic. Nothing infers higher ratings from names,
muscular demand, or a coverage quota. The normalized-LF catalog hash requires
deliberate reassessment after catalog changes. Fitness ratings do not alter
preference scores, Keeps, muscle-recovery timestamps or Light ranking.

```powershell
node tools/generate-exercise-fitness-ceiling-scores.mjs
node tools/generate-exercise-fitness-ceiling-scores.mjs --check
node tools/generate-reaction-drill-media.mjs --check
node --test web/tests/fitness-ceiling-scores.test.js web/tests/reaction-drills.test.js
```

Generation and `--check` reject any coverage deficit. `--report-only` can write
an honest failing sourcing report, but cannot be combined with `--check`.
Validation also rejects absent/duplicate IDs, missing dimensions or conditions,
empty/null/zero ratings, missing training verdicts, invalid/unsorted/repeated levels, unsupported reaction tasks, power/speed claims
for still holds, changed response assets, and stale exports.

Framework references: [ACSM roundtable](https://doi.org/10.1249/MSS.0000000000003997),
[Dreyfus](https://www.bumc.bu.edu/facdev-medicine/files/2012/03/Dreyfus-skill-level.pdf),
[NSCA speed-session design](https://www.nsca.com/education/articles/kinetic-select/designing-speed-training-sessions/).
