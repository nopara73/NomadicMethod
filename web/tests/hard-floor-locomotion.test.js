import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import test from 'node:test';
import { WorkoutSession, createDefaultState, WORKOUT_MODIFIERS as M,
  RESOLUTIONS, CURRENT_CATALOG_REVISION, getSessionMovementId, getWorkoutCatalog,
  isCompatibleWithWorkoutModifiers } from '../workout.js';

const read = file => JSON.parse(readFileSync(new URL(file, import.meta.url), 'utf8'));
const review = read('../../docs/catalog-audit/hard-floor-locomotion-review-2026-10-31.json');
const catalog = read('../../NomadicMethod/Assets/exercises.json');
const byId = new Map(catalog.map(exercise => [exercise.id, exercise]));
const reviewedCatalog = new Map(getWorkoutCatalog(catalog, review.catalogRevision).map(exercise => [exercise.id, exercise]));
const restrictedIds = [119, 194];
const restoredIds = [414, 415, 416, 999];
const calfSlot = 'r30.calf-deep-posterior-leg-plantar-foot';
const profile = M.Floor | M.HardFloor | M.RoomLocomotion | M.Wall | M.SoleWallContact;

test('the locomotion review covers the exact 44 original exclusions once', () => {
  assert.equal(review.entries.length, 44);
  assert.equal(new Set(review.entries.map(entry => getSessionMovementId(byId.get(entry.id)))).size, 44);
  assert.equal(review.entries.filter(entry => entry.compatibility === 'Compatible').length, 11);
  assert.equal(review.entries.filter(entry => entry.compatibility === 'Incompatible').length, 33);
});

for (const entry of review.entries) {
  test(`reviewed Hard Floor locomotion: ${entry.id} ${entry.name}`, () => {
    const exercise = reviewedCatalog.get(entry.id);
    assert.equal(exercise.name, exerciseDisplayName(exercise.id, entry.name));
    assert.equal(exercise.floorContactPoints, entry.floorContactPoints);
    assert.equal(exercise.hardFloorCompatibility, entry.compatibility);
    assert.equal(isCompatibleWithWorkoutModifiers(exercise, profile), entry.compatibility === 'Compatible');
    assert.equal(isCompatibleWithWorkoutModifiers(exercise,
      (profile & ~M.HardFloor) | M.UpperBodyClothing), true);
    if (entry.compatibility === 'Compatible')
      assert.equal(isCompatibleWithWorkoutModifiers(exercise, profile & ~M.Floor), exercise.onlyFeetTouchGround);
    const footage = readFileSync(new URL(`../../NomadicMethod/Assets/${entry.video}`, import.meta.url));
    assert.equal(createHash('sha256').update(footage).digest('hex'), entry.videoSha256,
      'A changed packaged demonstration requires a fresh surface review');
  });
}

test('Hard Floor permits the reviewed fixed-thumb drills and Deep-Squat Walk', () => {
  const prior = getWorkoutCatalog(catalog, 108);
  assert.deepEqual(prior.filter(exercise =>
    byId.get(exercise.id).hardFloorCompatibility !== exercise.hardFloorCompatibility)
    .map(exercise => exercise.id).sort((a, b) => a - b), restrictedIds);
  for (const id of restrictedIds) {
    assert.equal(isCompatibleWithWorkoutModifiers(byId.get(id), profile), false, String(id));
    assert.equal(isCompatibleWithWorkoutModifiers(byId.get(id), profile & ~M.HardFloor), true, String(id));
  }
  const previous = new Map(getWorkoutCatalog(catalog, 109).map(exercise => [exercise.id, exercise]));
  assert.deepEqual([...previous.values()].filter(exercise =>
    byId.get(exercise.id).hardFloorCompatibility !== exercise.hardFloorCompatibility)
    .map(exercise => exercise.id).sort((a, b) => a - b), restoredIds);
  for (const id of restoredIds) {
    assert.equal(isCompatibleWithWorkoutModifiers(previous.get(id), profile), false, String(id));
    assert.equal(isCompatibleWithWorkoutModifiers(byId.get(id), profile), true, String(id));
  }
  for (const id of [32, 187, 418, 1050, 1295])
    assert.equal(isCompatibleWithWorkoutModifiers(byId.get(id), profile), true, String(id));
  const roots = catalog.filter(exercise => exercise.sequenceBlocks.length &&
    exercise.locomotionSpace === 'Room' && exercise.sequenceBlocks.every(block =>
      isCompatibleWithWorkoutModifiers(byId.get(block.exerciseId), profile)));
  assert.ok(roots.some(exercise => exercise.id === 1758));
  assert.equal(new Set(roots.map(getSessionMovementId)).size, 17);
});

for (const hardFloor of [true, false]) {
  test('new workouts apply the surface filter with a saved Keep, Hard Floor ' + hardFloor, () => {
    const state = createDefaultState();
    Object.assign(state, {
      catalogRevision: 108,
      selectedExerciseIds: {['p' + profile + '|' + calfSlot]: 119},
      scores: {119: 7},
      keptExerciseRootIdsBySelectionGroupId: {[calfSlot]: [119]},
    });
    const session = new WorkoutSession(catalog, state, () => 0.5);
    session.initialize();
    assert.ok(!Object.values(session.state.selectedExerciseIds).includes(119));
    assert.equal(session.state.scores[119], 7);
    assert.deepEqual(session.state.keptExerciseRootIdsBySelectionGroupId[calfSlot], [119]);
    session.startWorkout(15, hardFloor ? profile : profile & ~M.HardFloor);
    assert.equal(session.getActiveGroups().length, 15);
    const roots = session.state.activeWorkoutSession.initialSelections.map(selection => selection.rootExerciseId);
    if (hardFloor) assert.ok(roots.every(id => !restrictedIds.includes(id)));
    else assert.ok(roots.includes(119));
  });
}

for (const phase of ['Ready', 'Movement', 'Rest']) {
  test('surface metadata upgrade preserves the old ' + phase + ' workout and feedback', () => {
    const previous = getWorkoutCatalog(catalog, 108);
    const group = RESOLUTIONS.get(30).groups.find(group => group.id === calfSlot);
    const state = createDefaultState();
    Object.assign(state, {catalogRevision:108, activeCatalogRevision:108, activeWorkoutMinutes:30,
      activeWorkoutModifiers:profile, lastWorkoutModifiers:profile,
      activeDurationSelectionGroupIds:[group.id], activeSelectionGroupOrder:[group.id],
      activeSetupOrderVersion:1, selectedExerciseIds:{[`p${profile}|${group.id}`]:119},
      scores:{119:7}, keptExerciseRootIdsBySelectionGroupId:{[group.id]:[119]}, lastKeptExerciseIds:[119]});
    const now = Date.parse('2026-11-11T02:00:00Z');
    const old = new WorkoutSession(previous, state, () => 0.5, () => now);
    old.initialize();
    const next = old.getNextGroup();
    if (phase === 'Movement') old.beginMovement(next, 32000, now + 32000);
    if (phase === 'Rest') old.beginRest(next, now + 15000);
    old.state.catalogRevision = 108;
    const saved = structuredClone(old.state);
    const restored = new WorkoutSession(catalog, structuredClone(saved), () => 0.9, () => now);
    restored.restoreAfterReopen();
    assert.equal(restored.state.catalogRevision, CURRENT_CATALOG_REVISION);
    assert.equal(restored.state.activeCatalogRevision, 108);
    assert.equal(restored.getNextGroup().id, next.id);
    assert.equal(restored.getSelectedExercise(restored.getNextGroup()).id, 119);
    if (phase === 'Movement') assert.equal(restored.state.pendingMovementPausedByUser, true);
    if (phase === 'Rest') assert.equal(restored.state.pendingRestPausedByUser, true);
    for (const key of ['selectedExerciseIds','activeSelectionGroupOrder','activeSetCountsBySelectionGroupId',
      'scores','keptExerciseRootIdsBySelectionGroupId','exerciseScoreAdjustmentsByPhase',
      'workoutHistory','activeWorkoutSession','outcomes','lastMeaningfulWorkUnixMillisecondsByPrimaryMuscle',
      'lastHardWorkUnixMillisecondsByPrimaryMuscle','pendingMovementGroupId','pendingRestGroupId'])
      assert.deepEqual(restored.state[key], saved[key], key);
  });
}
import { exerciseDisplayName } from "../exercise-names.js";
