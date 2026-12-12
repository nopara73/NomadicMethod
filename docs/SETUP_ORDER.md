# Workout setup order

New Android and web workouts prioritize finishing work at a physical station.
In a shared exercise space, returning to equipment can mean waiting for another
person or changing rooms again. Selection still uses the normal coverage,
Light, recovery, score and Keep rules; setup grouping arranges the resulting
complete selections without splitting sides, directions or allocated sets.

The scheduling policy reads every member of each atomic sequence. Its station
requirements combine wall (including soles), an available useful mirror,
elevation (including jump platforms), room/field locomotion, and a suitable
soft surface when hard-floor compatibility is absent. Floor contact beyond
the feet is a separate posture dimension. Enabled equipment does not by itself
place otherwise unrelated stations together.

Exact equipment requirements define contiguous groups, including equipment-free
work. Wall-only, mirror-only and combined wall/mirror work remain separate groups.
Within each equipment group, stationary work stays separate from one contiguous
locomotion section. Room (short-distance) and Field work each form a contiguous
subgroup inside that section. The largest travel requirement among an atomic
sequence's members determines its subgroup. Every set keeps its full block sequence.
Having Field space available still admits Room and stationary exercises, but
does not mix their actual travel requirements during ordering.
Only compatible surfaces may share a station within the same equipment/travel
group: hard-floor-compatible work may stay on the softer surface.
When several stations fit, prefer the current station, matching posture, fewer
extra requirements, then the earlier demand/anatomy rank. Equipment-free work
must never be absorbed into an equipment group and interleaved with its exercises.

Each equipment group gets one contiguous visit across all of its physical
stations, even when switching equipment would shorten the route. Replanning
finishes the current travel subgroup, then the remaining locomotion section,
then the rest of its equipment group before switching equipment.
Each physical station gets one contiguous visit. Within it, standing and floor
work each get one contiguous run. Up to twelve stations, dynamic programming chooses the
route and each visit's posture orientation; beyond that a deterministic greedy
route bounds preparation time. Changing station costs 1,000 plus 100 per changed
requirement bit; a posture change costs 10. Initial posture is standing, with no
assumed initial equipment station. Remaining work after an edit begins from the
last protected selection's setup. Equal routes use demand 0, 2, 1 and anatomical
order. The algorithm never changes exercise metadata or training claims.

Within each station's standing or floor run, new workouts do one whole set of
each selection before returning to any selection for another set. Later laps skip
selections that have finished their sets. A circuit with one exercise does its
sets consecutively. The end of a set can lead to another exercise after rest.
Feedback still follows the last block of the last set for each selection.

With Hard Floor on, a floor exercise without hand contact can separate two
hands-on-floor selections in the same run. When consecutive hand contacts
would recur in a later lap, the planner can redistribute extra sets. If a
conflict remains, it replaces or drops a whole selection. Another unstarted
selection can retain a dropped target when it already trains that group.
Any time freed by removal or a shorter replacement goes to distinct eligible
movements before repeat sets. The planner checks the resulting circuit for
hand spacing, including later laps. The floor run stays together. Completed
work and protected current sets stay in their saved order.

Persisted selection order takes precedence over routing on reopen.
`ActiveSetupOrderVersion = 2` identifies circuit workouts. Earlier workouts keep
their saved set order. Workouts without either a version or a saved order keep
the demand/anatomy fallback. An explicit edit or shuffle keeps the set order
through the current turn and groups the remaining work by setup. A duration edit
retains completed sets and all sets of the current selection, and replans the
time available after those sets. Session plans record the scheduled start of each
set. Phase-local selection and feedback use the final scheduled block positions.

Floor contacts describe the full demonstration, not exact start/end postures.
The first version therefore groups floor work coarsely; it does not invent
seated/lying/kneeling boundaries. Physical locations are inferred from actual
exercise requirements, not room maps. The app adds no setup control or prompt.

`web/tests/fixtures/setup-order-cases.json` is shared by native and web tests.
It covers station priority over demand, both floor states, compatible surfaces,
wall/mirror/elevation combinations, room/field travel, equipment-free work, linked
members, and replanning from the current station. Platform tests also cover
Ready/movement/rest restoration, pre-logging restoration, frozen order, duration
edits, modifier transitions and complete atomic sequences. Both routing strategies
also verify contiguous equipment groups, locomotion sections and Room/Field
subgroups across surfaces, including replanning from every travel class.
