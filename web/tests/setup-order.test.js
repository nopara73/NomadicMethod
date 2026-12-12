import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import {
  orderPlacementsBySetup, orderSelectedSequencePlacementsForSchedule, getSequenceSetup,
  WorkoutSession, createDefaultState, parseStoredState, WORKOUT_MODIFIERS, CURRENT_CATALOG_REVISION,
  getResolution, getSelectionKey, getWorkoutDisplayProgress,
} from "../workout.js";

const cases = JSON.parse(readFileSync(new URL("./fixtures/setup-order-cases.json", import.meta.url)));
const catalog = JSON.parse(readFileSync(new URL("../../NomadicMethod/Assets/exercises.json", import.meta.url)));
function makeExercise(spec) {
  return { ...catalog[0], id: spec.id, muscularDemand: spec.demand ?? 1,
    wallRequired: spec.wall ?? false, soleWallContactRequired: spec.soleWall ?? false,
    elevationRequired: spec.elevation ?? false, jumpPlatformRequired: spec.jumpPlatform ?? false,
    mirrorRelationship: spec.mirror ? "BenefitsGreatly" : "Agnostic",
    minimumMirrorCoverage: spec.mirror ? "FullBody" : "None",
    onlyFeetTouchGround: !spec.floor,
    floorContactPoints: spec.handsFreeFloor ? "Feet, Hips" : spec.floor ? "Feet, Hands" : "Feet",
    hardFloorCompatibility: spec.soft ? "Incompatible" : "Compatible",
    locomotionSpace: spec.locomotion ?? "None",
    maxSpaceMeters: spec.locomotion === "Field" ? 12 : spec.locomotion === "Room" ? 6 : 2,
    primaryCanonicalGroup: spec.primary ?? "AbdominalWall", secondaryCanonicalGroups: [],
    sequenceBlocks: (spec.blocks ?? [spec.id]).map((exerciseId, index) => ({
      exerciseId, sideCue: !spec.pairedSides ? "None" : index === 0 ? "ScreenRight" : "ScreenLeft",
    })) };
}
for (const entry of cases) {
  test(entry.name, () => {
    const exercises = entry.exercises.map(makeExercise);
    const byId = new Map(exercises.map(e => [e.id, e]));
    const placements = exercises.filter(e => e.sequenceBlocks.length && e.id !== entry.currentId)
      .map(root => ({ root, anchor: { id: String(root.id), order: root.id } }));
    const before = JSON.stringify(placements);
    const ordered = orderPlacementsBySetup(placements, byId, entry.modifiers ?? 0,
      byId.get(entry.currentId));
    assert.deepEqual(ordered.map(p => p.root.id), entry.expected);
    assert.equal(JSON.stringify(placements), before);
    assert.deepEqual(new Set(ordered), new Set(placements));
    // A saved order is authoritative even if it has more station transitions.
    const frozen = [...placements].reverse().map(p => p.anchor.id);
    assert.deepEqual(orderSelectedSequencePlacementsForSchedule(placements, byId, frozen,
      entry.modifiers ?? 0).map(p => p.anchor.id), frozen);
  });
}

for (const equipmentCount of [2, 8]) {
  for (const currentSpace of [-1, 0, 1, 2]) {
    test(`${equipmentCount} equipment and locomotion groups stay contiguous across surfaces (current: ${currentSpace})`, () => {
      // Six stations use exact routing; twenty-four exercise the bounded fallback.
      const exercises = Array.from({ length: equipmentCount * 6 }, (_, i) => makeExercise({
        id: i + 1, wall: Boolean(Math.floor(i / 6) & 1), mirror: Boolean(Math.floor(i / 6) & 2),
        elevation: Boolean(Math.floor(i / 6) & 4), demand: i % 2,
        floor: Boolean(i % 2), soft: Boolean(i % 2),
        locomotion: ["None", "Room", "Field"][Math.floor(i / 2) % 3],
      }));
      const byId = new Map(exercises.map(e => [e.id, e]));
      const placements = exercises.map(root => ({ root, anchor: { id: String(root.id), order: root.id } }));
      const ordered = orderPlacementsBySetup(placements, byId, profile | WORKOUT_MODIFIERS.FieldLocomotion,
        currentSpace >= 0 ? exercises[currentSpace * 2] : null);
      const equipment = ordered.map(p => Math.floor((p.root.id - 1) / 6));
      const visits = equipment.filter((value, i) => i === 0 || value !== equipment[i - 1]);
      assert.equal(visits.length, equipmentCount);
      assert.equal(new Set(visits).size, equipmentCount);
      for (const group of new Set(equipment)) {
        const spaces = ordered.filter((_, i) => equipment[i] === group)
          .map(p => Math.floor((p.root.id - 1) / 2) % 3);
        const spaceVisits = spaces.filter((value, i) => i === 0 || value !== spaces[i - 1]);
        assert.equal(spaceVisits.length, 3);
        assert.equal(new Set(spaceVisits).size, 3);
        assert.equal(spaces.filter((value, i) => value !== 0 && (i === 0 || spaces[i - 1] === 0)).length, 1);
      }
      assert.deepEqual(new Set(ordered), new Set(placements));
      if (currentSpace >= 0) {
        assert.equal(visits[0], 0);
        assert.equal(Math.floor((ordered[0].root.id - 1) / 2) % 3, currentSpace);
      }
    });
  }
}

const profile = WORKOUT_MODIFIERS.Wall | WORKOUT_MODIFIERS.Mirror |
  WORKOUT_MODIFIERS.TallMirror | WORKOUT_MODIFIERS.Floor | WORKOUT_MODIFIERS.UpperBodyClothing |
  WORKOUT_MODIFIERS.Elevation | WORKOUT_MODIFIERS.RoomLocomotion;
for (const equipment of [false, true]) {
  for (const minutes of [15, 45, 90]) {
    test(`actual ${minutes}-minute prepared workout keeps equipment and travel groups together (equipment: ${equipment})`, () => {
      const modifiers = WORKOUT_MODIFIERS.RoomLocomotion | WORKOUT_MODIFIERS.FieldLocomotion |
        (equipment ? profile | WORKOUT_MODIFIERS.SoleWallContact : 0);
      const session = new WorkoutSession(catalog, createDefaultState(), () => 0);
      session.initialize();
      session.startWorkout(minutes, modifiers);
      const byId = new Map(catalog.map(e => [e.id, e]));
      const setups = session.state.activeWorkoutSession.initialSelections
        .map(s => getSequenceSetup(byId.get(s.rootExerciseId), byId, modifiers));
      const equipmentGroups = setups.map(s => s.station & 7);
      const equipmentVisits = equipmentGroups.filter((value, i) => i === 0 || value !== equipmentGroups[i - 1]);
      assert.equal(equipmentVisits.length, new Set(equipmentVisits).size);
      for (const group of new Set(equipmentGroups)) {
        const travel = setups.filter(s => (s.station & 7) === group).map(s => s.station & 24);
        const visits = travel.filter((value, i) => i === 0 || value !== travel[i - 1]);
        assert.equal(visits.length, new Set(visits).size);
        assert.ok(travel.filter((value, i) => value !== 0 && (i === 0 || travel[i - 1] === 0)).length <= 1);
      }
      assert.equal(session.getActiveGroups().length, minutes);
    });
  }
}
for (const checkpoint of ["ready", "movement", "rest"]) {
  test(`setup order and progress survive cold reopen at ${checkpoint}`, () => {
    const state = createDefaultState();
    const session = new WorkoutSession(catalog, state, () => 0);
    session.initialize();
    session.startWorkout(15, profile);
    const current = session.getNextGroup();
    if (checkpoint === "movement") session.beginMovement(current, 20_000, Date.now() + 20_000);
    if (checkpoint === "rest") session.beginRest(current, Date.now() + 15_000);
    const before = session.getActiveGroups();
    const log = JSON.stringify(session.state.activeWorkoutSession);
    const restored = parseStoredState(JSON.stringify(session.state));
    const replay = new WorkoutSession(catalog, restored, () => 0);
    replay.restoreAfterReopen();
    assert.deepEqual(replay.getActiveGroups(), before);
    assert.equal(JSON.stringify(replay.state.activeWorkoutSession), log);
    assert.equal(replay.state.activeSetupOrderVersion, 2);
  });
}

test("a pre-logging Ready workout retains its old demand order", () => {
  const state = createDefaultState();
  const session = new WorkoutSession(catalog, state, () => 0);
  session.initialize();
  session.startWorkout(15, profile);
  session.state.activeSetupOrderVersion = 0;
  session.state.activeWorkoutSession = null;
  const before = session.getActiveGroups();
  const restored = parseStoredState(JSON.stringify(session.state));
  const replay = new WorkoutSession(catalog, restored, () => 0);
  replay.restoreAfterReopen();
  assert.deepEqual(replay.getActiveGroups(), before);
});

const circuitFixture = JSON.parse(readFileSync(new URL("./fixtures/circuit-schedule.json", import.meta.url)));
const circuitCatalog = [...catalog, ...circuitFixture.exercises.map(makeExercise)];

test("Hard Floor refills seven minutes without repeating incline push-ups", () => {
  const fixture = JSON.parse(readFileSync(new URL("./fixtures/hard-floor-variety.json", import.meta.url)));
  const exercises = catalog.filter(e => fixture.exerciseIds.includes(e.id));
  const state = createDefaultState();
  state.exerciseScoreAdjustmentsByPhase.Warmup = fixture.warmupScores;
  const session = new WorkoutSession(exercises, state, () => 0.42);
  session.startWorkout(fixture.minutes, fixture.modifiers);

  // Keep both calf-raise sides. Bodyweight Squats cover the hip slot vacated
  // by Reverse Tabletop. High Plank would recreate the hand conflict.
  const rounds = session.getActiveGroups();
  assert.deepEqual(rounds.map(r => session.getSelectedExercise(r).id).sort((a, b) => a - b), fixture.expectedBlocks);
  const selections = session.state.activeWorkoutSession.initialSelections;
  assert.ok(selections.every(s => s.setCount === 1));
  const covered = new Set(selections.flatMap(s => s.coveredWorkoutGroupIds));
  assert.ok(getResolution(fixture.minutes).groups.every(g => covered.has(g.id)));
  const saved = new WorkoutSession(exercises, parseStoredState(JSON.stringify(session.state)), () => 0.9);
  saved.restoreAfterReopen();
  assert.deepEqual(saved.getActiveGroups(), rounds);
});

const hardFloorCases = JSON.parse(readFileSync(new URL("./fixtures/hard-floor-schedule.json", import.meta.url)));
function hardFloorWorkout(fixture) {
  const state = createDefaultState();
  const modifiers = profile | (fixture.hardFloor ? WORKOUT_MODIFIERS.HardFloor : 0);
  Object.assign(state, {
    activeWorkoutMinutes: fixture.minutes,
    activeWorkoutModifiers: modifiers,
    catalogRevision: CURRENT_CATALOG_REVISION,
    activeCatalogRevision: CURRENT_CATALOG_REVISION,
    activeCoverageAccountingVersion: 2,
    activeSetupOrderVersion: 2,
    activeDurationSelectionGroupIds: [],
  });
  for (const spec of fixture.exercises.filter(spec => !spec.availableOnly)) {
    const group = getResolution(30).groups.find(item => item.canonicalGroups.includes(spec.primary));
    state.activeDurationSelectionGroupIds.push(group.id);
    state.selectedExerciseIds["p" + modifiers + "|" + group.id] = spec.id;
    state.activeSetCountsBySelectionGroupId[group.id] = spec.setCount ?? 1;
    if (spec.setCount > 1) state.activeExtraSetSelectionGroupIds.push(group.id);
  }
  const exercises = fixture.exercises.map(makeExercise);
  const session = new WorkoutSession(exercises, state, () => 0);
  session.activatePreparedWorkout();
  return { session, exercises };
}

for (const fixture of hardFloorCases) {
  test(fixture.name, () => {
    const { session, exercises } = hardFloorWorkout(fixture);
    const rounds = session.getActiveGroups();
    const ids = rounds.map(round => session.getSelectedExercise(round).id);
    if (fixture.expected) assert.deepEqual(ids, fixture.expected);
    else {
      assert.deepEqual([...new Set(ids)].sort((a, b) => a - b), fixture.expectedSelections);
      assert.equal(ids.length, fixture.expectedBlockCount);
    }
    for (const round of rounds.filter(item => item.sequenceBlockIndex === 0)) {
      const set = rounds.slice(round.order - 1, round.order - 1 + round.sequenceBlockCount);
      assert.deepEqual(set.map(item => item.sequenceBlockIndex),
        Array.from({ length: round.sequenceBlockCount }, (_, index) => index));
      assert.ok(set.every(item => getSelectionKey(item) === getSelectionKey(round) &&
        item.setNumber === round.setNumber));
    }

    const reopened = new WorkoutSession(exercises, parseStoredState(JSON.stringify(session.state)), () => 0);
    reopened.restoreAfterReopen();
    assert.deepEqual(reopened.getActiveGroups(), rounds);
    if (rounds.length < fixture.minutes) {
      while (!reopened.state.workoutCompleted) completeBlock(reopened);
      assert.equal(reopened.state.workoutHistory.at(-1).workoutMinutes, rounds.length);
    }
  });
}

for (const [availableExtra, inRest] of [[false, false], [true, false], [true, true]])
test(`Enabling Hard Floor preserves performed work (extra available: ${availableExtra}, in rest: ${inRest})`, () => {
  const fixture = structuredClone(hardFloorCases.find(fixture => !fixture.hardFloor));
  if (availableExtra) fixture.exercises.push({ id: 2107, primary: "HipFlexors", availableOnly: true });
  const { session, exercises } = hardFloorWorkout(fixture);
  completeBlock(session);
  completeBlock(session);
  if (inRest) session.beginRest(session.getNextGroup(), Date.now() + 15000);
  const performed = session.getActiveGroups().slice(0, 2);
  const blocks = structuredClone(session.state.activeWorkoutSession.blocks);

  session.reconfigureActiveWorkout(session.state.activeWorkoutModifiers | WORKOUT_MODIFIERS.HardFloor,
    session.getNextGroup().id);

  const replanned = session.getActiveGroups();
  assert.deepEqual(replanned.slice(0, 2), performed);
  assert.deepEqual(session.state.activeWorkoutSession.blocks, blocks);
  const remaining = replanned.slice(2).map(round => session.getSelectedExercise(round).id);
  if (availableExtra) assert.deepEqual(remaining.sort((a, b) => a - b), [2102, 2102, 2107]);
  else assert.equal(new Set(remaining).size, 1);
  const saved = new WorkoutSession(exercises, parseStoredState(JSON.stringify(session.state)), () => 0.9);
  saved.restoreAfterReopen();
  assert.deepEqual(saved.getActiveGroups(), replanned);
});

test("Shuffle cannot introduce consecutive hands-on-floor selections", () => {
  const { session } = hardFloorWorkout(hardFloorCases.find(fixture => fixture.expectedSelections?.includes(2105)));
  let current = session.getNextGroup();
  while (session.getSelectedExercise(current).id !== 2105) {
    completeBlock(session);
    current = session.getNextGroup();
    assert.ok(current);
  }
  assert.equal(session.canShuffleNextExercise(current), false);
});

function circuitWorkout(setupOrderVersion = 2) {
  const state = createDefaultState();
  Object.assign(state, {
    activeWorkoutMinutes: circuitFixture.minutes,
    activeWorkoutModifiers: profile,
    catalogRevision: CURRENT_CATALOG_REVISION,
    activeCatalogRevision: CURRENT_CATALOG_REVISION,
    activeCoverageAccountingVersion: 2,
    activeSetupOrderVersion: setupOrderVersion,
    activeDurationSelectionGroupIds: [],
  });
  for (const spec of circuitFixture.exercises) {
    const group = getResolution(30).groups.find(item => item.canonicalGroups.includes(spec.primary));
    state.activeDurationSelectionGroupIds.push(group.id);
    state.activeSelectionGroupOrder.push(group.id);
    state.selectedExerciseIds["p" + profile + "|" + group.id] = spec.id;
    state.activeSetCountsBySelectionGroupId[group.id] = spec.setCount;
    state.activeExtraSetSelectionGroupIds.push(group.id);
  }
  const session = new WorkoutSession(circuitCatalog, state, () => 0);
  session.activatePreparedWorkout();
  return session;
}

function completeBlock(session) {
  const group = session.getNextGroup();
  session.beginRest(group, Date.now() + 15_000);
  if (session.isIntermediateSequenceBlock(group)) session.advanceSequence(group);
  else session.recordOutcome(group, true);
  session.clearPendingRest();
}

function reopenCircuit(session) {
  const restored = new WorkoutSession(circuitCatalog, parseStoredState(JSON.stringify(session.state)), () => 0);
  restored.restoreAfterReopen();
  return restored;
}

for (const version of [1, 2]) {
  test("whole-set order and intermediate rest survive reopen with setup version " + version, () => {
    let session = circuitWorkout(version);
    const rounds = session.getActiveGroups();
    const expected = version === 1 ? circuitFixture.exercises.flatMap(spec =>
      circuitFixture.expected.filter(block => block.startsWith(spec.id + "/"))) : circuitFixture.expected;
    assert.deepEqual(rounds.map(round => [
      session.getSelectedExercise(round).id, round.setNumber, round.sequenceBlockIndex + 1,
    ].join("/")), expected);
    assert.deepEqual(rounds.map(round => round.order), Array.from({ length: 15 }, (_, index) => index + 1));
    assert.equal(rounds[2].sequenceSideCue, "ScreenRight");
    assert.equal(rounds[3].sequenceSideCue, "ScreenLeft");

    for (let i = 0; i < 3; i++) completeBlock(session);
    const current = session.getNextGroup();
    session.beginRest(current, Date.now() + 15_000);
    assert.equal(session.keepPendingRest(), false);
    const next = session.getNextSequenceBlock(current);
    assert.equal(session.getSelectedExercise(next).id, version === 2 ? 2003 : 2002);
    assert.equal(session.isSequenceContinuationBlock(next), version === 1);
    if (version === 2) {
      assert.deepEqual(getWorkoutDisplayProgress(rounds, next), { position: 3, total: 8 });
      assert.deepEqual(session.state.activeWorkoutSession.initialSelections.find(selection =>
        selection.rootExerciseId === 2002).setStartBlockOrders, [3, 6, 9]);
    }

    session = reopenCircuit(session);
    assert.deepEqual(session.getActiveGroups(), rounds);
    assert.equal(session.getPendingRestGroup().id, current.id);
    assert.equal(session.getNextSequenceBlock(current).id, next.id);
    session.advanceSequence(current);
    session.clearPendingRest();
    while (!session.state.workoutCompleted) completeBlock(session);
    assert.equal(session.state.workoutHistory.at(-1).blocks.length, circuitFixture.minutes);
    assert.equal(session.state.workoutHistory.at(-1).decisions.length, circuitFixture.exercises.length);
  });
}

test("shortening a circuit keeps completed sets and all sets of the paused exercise", () => {
  let session = circuitWorkout();
  for (let i = 0; i < 4; i++) completeBlock(session);
  const current = session.getNextGroup();
  const before = session.getActiveGroups();
  session.beginMovement(current, 25_000, Date.now() + 25_000);
  session.pauseMovement(current, 25_000, true);
  const blocks = structuredClone(session.state.activeWorkoutSession.blocks);

  assert.equal(session.getMinimumActiveWorkoutMinutes(), 7);
  session.resizeActiveWorkout(10);
  const after = session.getActiveGroups();
  assert.equal(after.length, 10);
  assert.deepEqual(after.slice(0, 5).map(round => round.id), before.slice(0, 5).map(round => round.id));
  const currentSets = rounds => rounds.filter(round => getSelectionKey(round) === getSelectionKey(current));
  assert.deepEqual(currentSets(after).map(round => round.id), currentSets(before).map(round => round.id));
  assert.deepEqual(session.state.activeWorkoutSession.blocks, blocks);
  assert.equal(session.state.activeWorkoutSession.durationChanges.length, 1);
  const edit = session.state.activeWorkoutSession.durationChanges[0];
  assert.deepEqual(edit.plannedSelections.find(selection => selection.selectionGroupId === getSelectionKey(current))
    .setStartBlockOrders, currentSets(after).map(round => round.order));

  session = reopenCircuit(session);
  assert.deepEqual(session.getActiveGroups(), after);
  assert.equal(session.getNextGroup().id, current.id);
  assert.equal(session.state.pendingMovementMillisecondsRemaining, 25_000);
});

test("turning off Floor keeps completed circuit work and regroups future sets", () => {
  let session = circuitWorkout();
  for (let i = 0; i < 4; i++) completeBlock(session);
  const current = session.getNextGroup();
  const before = session.getActiveGroups();
  const blocks = structuredClone(session.state.activeWorkoutSession.blocks);
  session.reconfigureActiveWorkout(profile & ~WORKOUT_MODIFIERS.Floor, current.id);
  const after = session.getActiveGroups();

  assert.equal(after.length, 15);
  assert.deepEqual(after.slice(0, 4).map(round => round.id), before.slice(0, 4).map(round => round.id));
  assert.deepEqual(session.state.activeWorkoutSession.blocks, blocks);
  assert.ok(after.slice(4).every(round => session.getSelectedExercise(round).onlyFeetTouchGround));
  session = reopenCircuit(session);
  assert.deepEqual(session.getActiveGroups(), after);
  assert.deepEqual(session.state.activeWorkoutSession.blocks, blocks);
});
