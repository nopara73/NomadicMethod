import { readFileSync, writeFileSync, mkdirSync, existsSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { resolveReactionDrills } from '../web/reaction-drills.js';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const assets = path.join(root, 'NomadicMethod/Assets');
const definitionPath = path.join(assets, 'reaction_drills.json');
const document = JSON.parse(readFileSync(definitionPath, 'utf8'));
const catalog = JSON.parse(readFileSync(path.join(assets, 'exercises.json'), 'utf8'));
resolveReactionDrills(document, catalog);
const sha = bytes => createHash('sha256').update(bytes).digest('hex');
const check = process.argv.includes('--check');
const additionsOnly = process.argv.includes('--additions-only');
for (const plan of document.continuousPlans ?? []) {
  const source = catalog.find(exercise => exercise.id === plan.exerciseId);
  const video = path.join(assets, source.video);
  if (sha(readFileSync(video)) !== plan.videoSha256)
    throw new Error(`Re-review the opening side and loop of exercise ${plan.exerciseId} after its video changes.`);
  const duration = Number(execFileSync('ffprobe',
    ['-v', 'error', '-show_entries', 'format=duration', '-of', 'csv=p=0', video], { encoding: 'utf8' }).trim());
  if (!Number.isFinite(duration) || Math.abs(duration - plan.durationSeconds) > 0.05)
    throw new Error(`The reviewed loop duration for exercise ${plan.exerciseId} no longer matches its video.`);
}
const legacyContextFamilies = ['squat', 'hinge', 'heel', 'trunk'];
const directionalFamilies = ['torso-twist', 'knee-lift', 'arm-raise', 'heel-raise', 'lateral-leg-lift', 'single-leg-hinge', 'b-stance-squat'];
const targetFamilies = [
  ['kneeling-leg-sweeps', 1754], ['skater-squats', 1755], ['standing-trunk-circles', 1756],
  ['standing-trunk-bends', 1757, true], ['lateral-squat-wave', 1758],
];
for (const family of document.families) {
  for (const action of family.actions) {
    const source = catalog.find(exercise => exercise.id === action.sourceId);
    const input = path.join(assets, source.video);
    if (sha(readFileSync(input)) !== action.sourceVideoSha256) {
      throw new Error(`Re-review changed reaction source ${action.sourceId}.`);
    }
    if (!Number.isFinite(action.sourceStartSeconds) || action.sourceStartSeconds < 0 ||
        !Number.isFinite(action.previewSeconds) || action.previewSeconds < 0 ||
        action.previewSeconds >= action.durationSeconds) throw new Error('Invalid reviewed reaction segment.');
    const output = path.join(assets, action.video);
    const preview = path.join(assets, action.preview);
    if (check || (additionsOnly && action.videoSha256 && action.previewSha256)) {
      for (const [file, expected] of [[output, action.videoSha256], [preview, action.previewSha256]]) {
        if (!expected || !existsSync(file) || sha(readFileSync(file)) !== expected) {
          throw new Error(`Reaction asset changed or missing: ${file}`);
        }
      }
    } else {
      mkdirSync(path.dirname(output), { recursive: true });
      mkdirSync(path.dirname(preview), { recursive: true });
      execFileSync('ffmpeg', ['-y', '-v', 'error', '-threads', '1', '-ss', String(action.sourceStartSeconds),
        '-i', input, '-t', String(action.durationSeconds), '-an', '-vf', 'fps=20',
        '-c:v', 'libx264', '-preset', 'medium', '-crf', '18', '-pix_fmt', 'yuv420p',
        '-map_metadata', '-1', '-movflags', '+faststart', output]);
      execFileSync('ffmpeg', ['-y', '-v', 'error', '-ss', String(action.previewSeconds),
        '-i', output, '-frames:v', '1', '-update', '1', preview]);
      action.durationSeconds = Number(execFileSync('ffprobe', ['-v', 'error', '-show_entries',
        'format=duration', '-of', 'default=nw=1:nk=1', output], { encoding: 'utf8' }).trim());
      action.videoSha256 = sha(readFileSync(output));
      action.previewSha256 = sha(readFileSync(preview));
    }
    const sourceDuration = Number(execFileSync('ffprobe', ['-v', 'error', '-show_entries',
      'format=duration', '-of', 'default=nw=1:nk=1', input], { encoding: 'utf8' }).trim());
    if (action.sourceStartSeconds + action.durationSeconds > sourceDuration + 0.05) {
      throw new Error('Reviewed reaction segment exceeds its exact source.');
    }
  }
}
const targetInstructions = new Map([
  [
    1754,
    "Sweep with the leg on the solid dot’s side"
  ],
  [
    1755,
    "Squat on the leg on the solid dot’s side"
  ],
  [
    1756,
    "Start the circle toward the solid dot"
  ],
  [
    1757,
    "Low dot folds forward. High dot bends back"
  ],
  [
    1758,
    "Step toward the solid dot"
  ]
]);
const expectedPlans = [
  ...['punch', 'knee', 'arm', 'kick', 'crouch'].flatMap((familyId, index) =>
    ['TwoChoice', 'FourChoice', 'ContextChoice'].map((protocol, offset) =>
      ({ exerciseId: 1602 + index * 10 + offset, familyId, protocol }))),
  { exerciseId: 1621, familyId: 'arm', protocol: 'Initiation' },
  ...['punch', 'knee', 'arm', 'kick', 'crouch'].map((familyId, index) =>
    ({ exerciseId: 1605 + index * 10, familyId, protocol: 'StopOnly' })),
  ...legacyContextFamilies.map((familyId, index) =>
    ({ exerciseId: 1741 + index, familyId, protocol: 'ContextChoice' })),
  ...directionalFamilies.map((familyId, index) =>
    ({ exerciseId: 1745 + index, familyId, protocol: 'DirectionalContext' })),
  ...targetFamilies.map(([familyId, exerciseId, verticalTarget]) => ({
    exerciseId, familyId, protocol: 'TargetChoice', ...(verticalTarget && { verticalTarget }),
    instruction: targetInstructions.get(exerciseId),
  })),
].sort((a, b) => a.exerciseId - b.exerciseId);
if (document.families.length !== 9 + directionalFamilies.length + targetFamilies.length ||
    JSON.stringify(document.plans) !== JSON.stringify(expectedPlans))
  throw new Error('Reaction plans differ from the reviewed reaction protocols.');
if (!check) writeFileSync(definitionPath, `${JSON.stringify(document, null, 2)}\n`);
const clips = new Set(document.families.flatMap(family => family.actions.map(action => action.video)));
console.log(`Reaction media ${check ? 'verified' : 'generated'}: ${document.families.length} families, ${document.plans.length} plans, ${clips.size} exact clips.`);
