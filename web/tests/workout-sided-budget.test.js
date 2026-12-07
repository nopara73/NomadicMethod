import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import { createDefaultState, getResolution, getSidedBlockCount, WorkoutSession, WORKOUT_MODIFIERS as M } from "../workout.js";

const cases = JSON.parse(await readFile(new URL("fixtures/sided-budget-cases.json", import.meta.url), "utf8"));

function makeExercise(id, [primaryCanonicalGroup, ...secondaryCanonicalGroups], blocks = 1, score = 0) {
  return {
    id, name: "Exercise " + id, video: "exercise_" + id + ".mp4", practice: "Test", motionProfile: "Test",
    primaryCanonicalGroup, secondaryCanonicalGroups, score, muscularDemand: blocks > 1 ? 0 : 1,
    mode: "Repetition", presentation: "Motion", holdFramePercent: 0,
    sideSequence: blocks > 1 ? "ScreenLeftThenRight" : "Continuous", directionSequence: "None",
    sequenceBlocks: Array.from({ length: blocks }, (_, index) => ({
      exerciseId: id, mirrorMedia: blocks > 1 && index === 1,
      sideCue: blocks > 1 ? (["ScreenLeft", "ScreenRight"][index] ?? "None") : "None",
      directionCue: "None", mediaSegment: "Full",
    })),
    onlyFeetTouchGround: true, floorContactPoints: "Feet", shoeAgnostic: true, maxSpaceMeters: 2,
    equipment: "None", silent: true, mirrorRelationship: "Agnostic", minimumMirrorCoverage: "None",
    hardFloorCompatibility: "Compatible", upperBodyClothingRequirement: "Agnostic", shyCompatibility: "Compatible",
  };
}

function start({ minutes, pairLengths }) {
  const { groups } = getResolution(minutes);
  const sharedCount = 1 + pairLengths.reduce((sum, length) => sum + length - 1, 0);
  const catalog = groups.map((group, index) => makeExercise(9000 + index, group.canonicalGroups));
  catalog.push(makeExercise(9100, groups.slice(0, sharedCount).flatMap(group => group.canonicalGroups)));
  for (const [index, blocks] of pairLengths.entries())
    catalog.push(makeExercise(9200 + index, groups[sharedCount + index].canonicalGroups, blocks, 100 - index));
  const session = new WorkoutSession(catalog, createDefaultState(), () => 0.5);
  session.startWorkout(minutes, M.None);
  return { session, catalog };
}

function countSidedBlocks(session) {
  return session.getSelectedSequencePlacements().reduce((sum, placement) => sum + getSidedBlockCount(placement.root) *
    session.state.activeSetCountsBySelectionGroupId[placement.anchor.id], 0);
}

for (const item of cases) test("full coverage and side budget at " + item.minutes + " minutes", () => {
  const { session } = start(item);
  const rounds = session.getActiveGroups();
  assert.equal(rounds.length, item.minutes);
  assert.equal(countSidedBlocks(session), item.expectedBlocks);
  for (const [index, round] of rounds.entries()) {
    if (round.sequenceBlockIndex === 0) {
      const set = rounds.slice(index, index + round.sequenceBlockCount);
      assert.equal(set.length, round.sequenceBlockCount);
      assert.ok(set.every((block, blockIndex) => block.selectionGroupId === round.selectionGroupId &&
        block.setNumber === round.setNumber && block.sequenceBlockIndex === blockIndex));
    }
  }
  const covered = new Set(session.state.activeWorkoutSession.initialSelections.flatMap(selection => selection.coveredWorkoutGroupIds));
  assert.ok(getResolution(item.minutes).groups.every(group => covered.has(group.id)));
});

test("shortening can keep a started pair above the new cap", () => {
  const { session, catalog } = start(cases.find(item => item.minutes === 7));
  const first = session.getNextGroup();
  assert.notEqual(first.sequenceSideCue, "None");
  session.beginRest(first, Date.now() + 15000);
  session.advanceSequence(first);
  session.clearPendingRest();
  const current = session.getNextGroup();

  session.resizeActiveWorkout(5);
  assert.equal(session.getActiveGroups().length, 5);
  assert.equal(countSidedBlocks(session), 2);
  assert.equal(session.getNextGroup().id, current.id);
  assert.equal(session.state.activeWorkoutSession.blocks.length, 1);

  const restored = new WorkoutSession(catalog, structuredClone(session.state), () => 0.9);
  restored.restoreAfterReopen();
  assert.deepEqual(restored.getActiveGroups(), session.getActiveGroups());
  assert.equal(countSidedBlocks(restored), 2);
});

test("an all-sided catalog cannot fill a workout under the limit", () => {
  const catalog = getResolution(7).groups.map((group, index) => makeExercise(9000 + index, group.canonicalGroups, 2));
  const session = new WorkoutSession(catalog, createDefaultState(), () => 0.5);
  assert.throws(() => session.startWorkout(7, M.None), /sided exercise limit/);
  assert.equal(session.state.activeWorkoutSession, null);
});

test("Light repeats spend the same sided budget", () => {
  const { groups } = getResolution(7);
  const catalog = groups.map((group, index) => makeExercise(9000 + index,
    group.canonicalGroups, index === groups.length - 1 ? 2 : 1));
  const session = new WorkoutSession(catalog, createDefaultState(), () => 0.5);
  session.state.activeWorkoutMinutes = 15;
  session.state.activeWorkoutModifiers = M.Light;
  session.state.activeCoverageAccountingVersion = 3;
  const placements = groups.map((anchor, index) => ({ root: catalog[index], anchor, coveredGroups: [anchor] }));
  const allocation = session.chooseLongWorkoutAllocation(new Set(), placements);
  assert.equal(allocation.unfilledBlocks, 0);
  assert.equal(allocation.setCountsBySelectionGroupId.get(groups.at(-1).id), 2);
});
