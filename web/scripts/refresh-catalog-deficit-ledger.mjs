import { createHash } from "node:crypto";
import { readFile, rename, rm, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

import {
  ACCEPTED_COVERAGE_EXCEPTIONS,
  ACCEPTED_MATERIALITY_EXCEPTIONS,
  isAcceptedMaterialityDeficiency,
  BROAD_COVERAGE_RESOLUTION_MINUTES,
  CURRENT_CATALOG_REVISION,
  getWorkoutCatalog,
  SHORT_WORKOUT_COVERAGE_MAXIMUM_MINUTES,
  MINIMUM_EXERCISES_PER_SHORT_MODIFIER_PAIR_STATE_PER_GROUP,
  MINIMUM_EXERCISES_PER_LEGACY_MODIFIER_PAIR_STATE_PER_GROUP,
  MINIMUM_EXERCISES_PER_MUSCULAR_DEMAND_CATEGORY_PER_GROUP,
  MINIMUM_SESSION_MOVEMENTS_PER_ANATOMICAL_GROUP,
  getAnatomicalGroupVarietyInventory,
  findHardFloorCategoryCoverageDeficiencies,
  findMuscularDemandCoverageDeficiencies,
  findWorkoutModifierMaterialityDeficiencies,
  findWorkoutModifierPairCoverageDeficiencies,
  findWorkoutProfileLineupDeficiencies,
  findCompleteWorkoutProfileLineupDeficiencies,
} from "../workout.js";

const scriptDirectory = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(scriptDirectory, "..");
const repositoryRoot = path.resolve(webRoot, "..");
const catalogPath = path.join(
  repositoryRoot,
  "NomadicMethod",
  "Assets",
  "exercises.json",
);
const outputPath = path.join(
  repositoryRoot,
  "docs",
  "catalog-audit",
  "modifier_coverage_deficits_current.json",
);

const catalogSource = await readFile(catalogPath, "utf8");
const catalog = JSON.parse(catalogSource);
const selectableCatalog = getWorkoutCatalog(catalog, CURRENT_CATALOG_REVISION);
const anatomicalGroupInventory = getAnatomicalGroupVarietyInventory(selectableCatalog);
const anatomicalGroupVariety = anatomicalGroupInventory.filter(row => row.matchingExerciseCount < row.requiredExerciseCount);
const pairwise = findWorkoutModifierPairCoverageDeficiencies(selectableCatalog);
const hardFloorCategory =
  findHardFloorCategoryCoverageDeficiencies(selectableCatalog);
const muscularDemand = findMuscularDemandCoverageDeficiencies(selectableCatalog);
const materiality = findWorkoutModifierMaterialityDeficiencies(selectableCatalog);
const distinctLineup = findWorkoutProfileLineupDeficiencies(selectableCatalog);
const completeLineup = findCompleteWorkoutProfileLineupDeficiencies(selectableCatalog);

const report = {
  catalogRevision: CURRENT_CATALOG_REVISION,
  catalogRecordCount: catalog.length,
  catalogSha256: createHash("sha256")
    .update(catalogSource.replaceAll("\r\n", "\n"))
    .digest("hex"),
  policy: {
    anatomicalGroupMinimum: MINIMUM_SESSION_MOVEMENTS_PER_ANATOMICAL_GROUP,
    treatment: "Availability, complete atomic lineups and modifier materiality must have zero deficits outside the exact owner-accepted exceptions. Affected coverage slots are omitted and the selected workout duration is preserved. Repeated complete movements are allowed. Distinct-lineup and demand-category arrays are diagnostics, not release gates.",
    acceptedCoverageExceptions: ACCEPTED_COVERAGE_EXCEPTIONS,
    acceptedMaterialityExceptions: ACCEPTED_MATERIALITY_EXCEPTIONS,
    diagnosticOnly: ["muscularDemand", "distinctLineup"],
    broadCoverageResolutionMinutes: BROAD_COVERAGE_RESOLUTION_MINUTES,
    shortWorkoutCoverageMaximumMinutes: SHORT_WORKOUT_COVERAGE_MAXIMUM_MINUTES,
    shortWorkoutModifierPairMinimumPerStatePerGroup:
      MINIMUM_EXERCISES_PER_SHORT_MODIFIER_PAIR_STATE_PER_GROUP,
    legacyWorkoutModifierPairMinimumPerStatePerGroup:
      MINIMUM_EXERCISES_PER_LEGACY_MODIFIER_PAIR_STATE_PER_GROUP,
    muscularDemandMinimumPerCategoryPerGroup:
      MINIMUM_EXERCISES_PER_MUSCULAR_DEMAND_CATEGORY_PER_GROUP,
  },
  summary: {
    anatomicalGroupVarietyDeficiencyCount: anatomicalGroupVariety.length,
    pairwiseDeficiencyCount: pairwise.length,
    pairwiseAffectedGroupCount: affectedGroupCount(pairwise),
    hardFloorCategoryDeficiencyCount: hardFloorCategory.length,
    hardFloorCategoryAffectedGroupCount:
      affectedGroupCount(hardFloorCategory),
    muscularDemandDeficiencyCount: muscularDemand.length,
    muscularDemandAffectedGroupCount: affectedGroupCount(muscularDemand),
    demandZeroDeficiencyCount: muscularDemand.filter((item) =>
      item.muscularDemand === 0).length,
    demandZeroAffectedGroupCount: affectedGroupCount(
      muscularDemand.filter((item) => item.muscularDemand === 0),
    ),
    demandTwoDeficiencyCount: muscularDemand.filter((item) =>
      item.muscularDemand === 2).length,
    demandTwoAffectedGroupCount: affectedGroupCount(
      muscularDemand.filter((item) => item.muscularDemand === 2),
    ),
    materialityDeficiencyCount: materiality.length,
    unacceptedMaterialityDeficiencyCount: materiality.filter((deficiency) =>
      !isAcceptedMaterialityDeficiency(deficiency)).length,
    distinctLineupDeficiencyCount: distinctLineup.length,
    completeLineupDeficiencyCount: completeLineup.length,
  },
  anatomicalGroupInventory,
  anatomicalGroupVariety,
  pairwise,
  hardFloorCategory,
  muscularDemand,
  materiality,
  distinctLineup,
  completeLineup,
};

// Publish a complete ledger even while an editor or preview is reading it.
// In-place writes can fail on Windows or expose a partially written report.
const temporaryPath = `${outputPath}.${process.pid}.tmp`;
try {
  await writeFile(temporaryPath, `${JSON.stringify(report, null, 2)}\n`,
    { encoding: "utf8", flag: "wx" });
  await rename(temporaryPath, outputPath);
} finally {
  await rm(temporaryPath, { force: true });
}
console.log(`Catalog deficit ledger: ${outputPath}`);

function affectedGroupCount(deficiencies) {
  return new Set(deficiencies.map((deficiency) => deficiency.groupId)).size;
}
