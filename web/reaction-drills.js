// Protocol identity is the exercise ID. Existing definitions are immutable so
// restoring an unfinished workout never changes its response task.
export const REACTION_PROMPT_MS = 650;
export const REACTION_RESET_MS = 1200;
export const REACTION_WAIT_MIN_MS = 1200;
export const REACTION_WAIT_MAX_MS = 2800;
export const REACTION_COUNTDOWN_STEP_MS = 1000;
export const REACTION_STOP_DELAY_MIN_MS = 200;
export const REACTION_STOP_DELAY_MAX_MS = 800;
export const REACTION_STOP_PROBABILITY = 0.25;
// These target drills remain playable only in revision 112 workouts.
export const REVISION_112_LEG_TARGET_IDS = Object.freeze([1754, 1755]);

export const isDirectionalReaction = plan => plan.protocol === 'DirectionalContext';
export const isTargetChoice = plan => plan.protocol === 'TargetChoice';
export const isContinuousTargetChoice = plan => plan.protocol === 'ContinuousTargetChoice';
export const hasTargetChoice = plan => isTargetChoice(plan) || isContinuousTargetChoice(plan);
export const usesSameMovement = plan => isDirectionalReaction(plan) || hasTargetChoice(plan);

const areMirroredActions = (first, second) => first.video === second.video &&
  first.preview === second.preview && first.durationSeconds === second.durationSeconds && first.mirror !== second.mirror;

export function resolveReactionDrills(document, catalog) {
  if (document?.version !== 1 || !Array.isArray(document.families) ||
      !Array.isArray(document.plans) ||
      (document.continuousPlans != null && !Array.isArray(document.continuousPlans))) {
    throw new Error("Invalid reaction drill asset.");
  }
  const result = new Map();
  const families = new Map(document.families.map(family => [family.id, family]));
  if (families.size !== document.families.length || document.families.some(family =>
    typeof family.id !== 'string' || !family.id || !Array.isArray(family.actions) || ![2, 4].includes(family.actions.length))) {
    throw new Error("Invalid reaction families.");
  }
  for (const plan of document.plans) {
    const family = families.get(plan.familyId);
    const exercise = catalog.find(item => item.id === plan.exerciseId);
    const directional = isDirectionalReaction(plan);
    const legacyLegTarget = REVISION_112_LEG_TARGET_IDS.includes(plan.exerciseId);
    const count = { Initiation: 1, StopOnly: 1, TwoChoice: 2, FourChoice: 4, ContextChoice: 4, DirectionalContext: 2, TargetChoice: 2 }[plan.protocol];
    if (!Number.isInteger(plan.exerciseId) || result.has(plan.exerciseId) || !count ||
        (plan.verticalTarget !== undefined && (typeof plan.verticalTarget !== "boolean" || (plan.verticalTarget && !isTargetChoice(plan)))) ||
        (isTargetChoice(plan) && (typeof plan.instruction !== "string" || !plan.instruction.trim())) ||
        family?.actions.length !== (usesSameMovement(plan) ? 2 : 4) || !exercise ||
        (legacyLegTarget
          ? !isTargetChoice(plan) || !['ScreenLeftThenRight', 'ScreenRightThenLeft'].includes(exercise.sideSequence) || exercise.reactionCueLevel !== 0
          : exercise.practice !== 'Reaction training' || !(exercise.reactionCueLevel > 0))) throw new Error("Invalid reaction plan.");
    const actions = family.actions.slice(0, count).map(action => {
      const source = catalog.find(item => item.id === action.sourceId);
      if (!source || !action.label || !/^reaction_previews\/[a-z0-9_-]+\.png$/.test(action.preview) ||
          !/^reaction_videos\/[a-z0-9_-]+\.mp4$/.test(action.video) || action.startSeconds !== 0 ||
          !Number.isFinite(action.durationSeconds) || action.durationSeconds <= 0 ||
          action.durationSeconds > 10 || typeof action.mirror !== "boolean") {
        throw new Error("Invalid reaction action.");
      }
      return Object.freeze({ ...action });
    });
    if (directional) {
      const [left, right] = actions;
      const source = catalog.find(item => item.id === left.sourceId);
      if (right.sourceId !== source.id || !areMirroredActions(left, right) ||
          exercise.sessionMovementId !== (source.sessionMovementId > 0 ? source.sessionMovementId : source.id)) {
        throw new Error('A directional reaction needs both sides of one movement.');
      }
    }
    if (isTargetChoice(plan)) {
      const [first, second] = actions;
      const separateClips = !first.mirror && !second.mirror && first.video !== second.video && first.preview !== second.preview;
      const mirroredClip = !plan.verticalTarget && areMirroredActions(first, second);
      if (first.sourceId !== exercise.id || second.sourceId !== exercise.id || (!separateClips && !mirroredClip)) {
        throw new Error('A target exercise needs two exact directions of the same movement.');
      }
    }
    const claims = [exercise.primaryCanonicalGroup, ...exercise.secondaryCanonicalGroups];
    if (actions.some(action => {
      const source = catalog.find(item => item.id === action.sourceId);
      const trained = [source.primaryCanonicalGroup, ...source.secondaryCanonicalGroups];
      return claims.some(group => !trained.includes(group));
    })) throw new Error('Invalid reaction training claim: every response must train each claimed muscle.');
    result.set(plan.exerciseId, Object.freeze({ ...plan, actions: Object.freeze(actions) }));
  }
  for (const definition of document.continuousPlans ?? []) {
    const exercise = catalog.find(item => item.id === definition.exerciseId);
    const block = exercise?.sequenceBlocks?.[0];
    if (!exercise || exercise.mode !== 'Repetition' || exercise.presentation !== 'Motion' ||
        exercise.sideSequence !== 'Alternating' || exercise.sequenceBlocks?.length !== 1 ||
        block.exerciseId !== exercise.id || block.mirrorMedia ||
        (block.sideCue ?? 'None') !== 'None' || (block.directionCue ?? 'None') !== 'None' ||
        (block.mediaSegment ?? 'Full') !== 'Full' ||
        !['Left', 'Right'].includes(definition.firstSide) ||
        typeof definition.leadCue !== 'string' || definition.leadCue.split('{side}').length !== 2 ||
        !Number.isFinite(definition.durationSeconds) || definition.durationSeconds <= 0.7 ||
        definition.durationSeconds > 10 || !/^[0-9a-f]{64}$/.test(definition.videoSha256) ||
        result.has(exercise.id)) {
      throw new Error('A continuous cue needs one reviewed alternating movement.');
    }
    result.set(exercise.id, Object.freeze({
      exerciseId: exercise.id,
      protocol: 'ContinuousTargetChoice',
      loopFirstSide: definition.firstSide === 'Left' ? 0 : 1,
      loopLeadCue: definition.leadCue,
      actions: Object.freeze([Object.freeze({
        sourceId: exercise.id,
        label: exercise.name,
        video: exercise.video,
        videoSha256: definition.videoSha256,
        durationSeconds: definition.durationSeconds,
        mirror: false,
      })]),
    }));
  }
  if (catalog.some(item => (item.practice === 'Reaction training' ||
      REVISION_112_LEG_TARGET_IDS.includes(item.id)) && !result.has(item.id))) {
    throw new Error('Missing reaction plan.');
  }
  return result;
}

function unit(random) {
  const value = random();
  if (!Number.isFinite(value) || value < 0 || value >= 1) throw new Error("Invalid random value.");
  return value;
}

export class ReactionDrill {
  constructor(plan, random = Math.random, loopMirrored = false) {
    this.plan = plan;
    this.random = random;
    this.phase = "Idle";
    this.reverse = false;
    this.followOutside = false;
    this.outsideDirection = 0;
    this.number = 0;
    this.actionIndex = -1;
    this.previousTarget = -1;
    this.repeatedTargets = 0;
    this.deadline = 0;
    this.lastLoopPosition = -1;
    this.loopCueLead = 0;
    this.loopMirrored = loopMirrored;
  }

  beginReady(now, remaining) {
    this.number = 0;
    this.actionIndex = -1;
    this.reverse = this.plan.protocol === "ContextChoice" && unit(this.random) >= 0.5;
    this.followOutside = usesSameMovement(this.plan) && unit(this.random) >= 0.5;
    const wait = REACTION_WAIT_MIN_MS + Math.floor(unit(this.random) *
      (REACTION_WAIT_MAX_MS - REACTION_WAIT_MIN_MS + 1));
    const longest = Math.max(...this.plan.actions.map(action => action.durationSeconds * 1000));
    this.phase = remaining >= wait + REACTION_PROMPT_MS + longest + REACTION_RESET_MS
      ? "Ready" : "Complete";
    this.deadline = now + wait;
  }

  advance(now, remaining, mediaReady = true) {
    if (!mediaReady || isContinuousTargetChoice(this.plan)) return false;
    if (this.plan.protocol === 'StopOnly') return this.advanceStopOnly(now, remaining);
    const previous = this.phase;
    if (this.phase === "Idle") this.beginReady(now, remaining);
    else if (this.phase !== "Complete" && now >= this.deadline) {
      if (this.phase === "Ready") {
        const longest = Math.max(...this.plan.actions.map(action => action.durationSeconds * 1000));
        if (remaining < REACTION_PROMPT_MS + longest + REACTION_RESET_MS) {
          this.phase = "Complete";
        } else {
          this.number = Math.floor(unit(this.random) * this.plan.actions.length) + 1;
          if (usesSameMovement(this.plan)) {
            this.outsideDirection = Math.floor(unit(this.random) * 2);
            this.actionIndex = this.followOutside ? this.outsideDirection : this.number - 1;
            if (isTargetChoice(this.plan)) this.limitRepeatedTarget();
          } else {
            this.actionIndex = this.reverse ? this.plan.actions.length - this.number : this.number - 1;
          }
          this.phase = "Prompt";
          this.deadline = now + REACTION_PROMPT_MS;
        }
      } else if (this.phase === "Prompt") {
        // No catch-up loop: a delayed callback must not skip the decision window.
        const duration = Math.round(this.plan.actions[this.actionIndex].durationSeconds * 1000);
        if (remaining < duration + REACTION_RESET_MS) this.phase = "Complete";
        else { this.phase = "Feedback"; this.deadline = now + duration; }
      } else if (this.phase === "Feedback") {
        this.phase = "Reset";
        this.deadline = now + REACTION_RESET_MS;
      } else if (this.phase === "Reset") this.beginReady(now, remaining);
    }
    return previous !== this.phase;
  }

  // The filmed pair keeps playing while the cue chooses its next leading side.
  // Only a real media wrap can switch the demonstration.
  advanceLoop(position, duration, remaining) {
    if (!isContinuousTargetChoice(this.plan) || duration <= 700 || position < 0 || position >= duration) return false;
    const wrapped = this.lastLoopPosition >= 0 && this.lastLoopPosition - position > duration / 2;
    const beginsLoop = this.lastLoopPosition < 0 || wrapped;
    this.lastLoopPosition = position;
    const untilWrap = duration - position;
    if (beginsLoop) {
      if (wrapped && this.phase === 'Prompt') this.loopMirrored = this.actionIndex !== this.plan.loopFirstSide;
      this.loopCueLead = 450 + Math.floor(unit(this.random) * 251);
      this.phase = untilWrap > this.loopCueLead && remaining >= untilWrap + duration ? 'Ready' : 'Complete';
      if (this.phase === 'Ready') this.followOutside = unit(this.random) >= 0.5;
      return true;
    }
    if (this.phase !== 'Ready' || untilWrap > this.loopCueLead) return false;
    if (untilWrap < 350 || remaining < untilWrap + duration) {
      this.phase = 'Complete';
      return true;
    }
    this.number = Math.floor(unit(this.random) * 2) + 1;
    this.outsideDirection = Math.floor(unit(this.random) * 2);
    this.actionIndex = this.followOutside ? this.outsideDirection : this.number - 1;
    this.limitRepeatedTarget();
    this.phase = 'Prompt';
    return true;
  }

  limitRepeatedTarget() {
    // A full block offers both directions even when the same side is drawn repeatedly.
    if (this.repeatedTargets === 2 && this.actionIndex === this.previousTarget) {
      this.actionIndex = 1 - this.actionIndex;
      if (this.followOutside) this.outsideDirection = this.actionIndex;
      else this.number = this.actionIndex + 1;
    }
    this.repeatedTargets = this.actionIndex === this.previousTarget ? this.repeatedTargets + 1 : 1;
    this.previousTarget = this.actionIndex;
  }

  advanceStopOnly(now, remaining) {
    const previous = this.phase, previousNumber = this.number;
    const duration = Math.round(this.plan.actions[0].durationSeconds * 1000);
    if ((this.phase === 'Idle' || this.phase === 'Reset') &&
        (this.phase === 'Idle' || now >= this.deadline)) {
      // Predictable starts; only cancellation is unpredictable. No performance
      // measurements, feedback votes or assessment data are recorded.
      const lead = 3 * REACTION_COUNTDOWN_STEP_MS + Math.max(0,
        REACTION_PROMPT_MS - (REACTION_COUNTDOWN_STEP_MS - REACTION_STOP_DELAY_MAX_MS));
      if (remaining < lead + duration + REACTION_RESET_MS) {
        this.phase = 'Complete'; this.number = 0; this.actionIndex = -1;
      } else {
        this.stopPlanned = unit(this.random) < REACTION_STOP_PROBABILITY;
        this.stopDelay = REACTION_STOP_DELAY_MIN_MS + Math.floor(unit(this.random) *
          (REACTION_STOP_DELAY_MAX_MS - REACTION_STOP_DELAY_MIN_MS + 1));
        this.phase = 'Countdown'; this.number = 3; this.actionIndex = 0;
        this.deadline = now + REACTION_COUNTDOWN_STEP_MS;
      }
    } else if (this.phase !== 'Complete' && now >= this.deadline) {
      if (this.phase === 'Countdown' && this.number > 1) {
        this.number--;
        this.deadline = now + (this.number === 1 && this.stopPlanned ? this.stopDelay : REACTION_COUNTDOWN_STEP_MS);
      } else if (this.phase === 'Countdown') {
        const hold = this.stopPlanned
          ? Math.max(REACTION_PROMPT_MS, REACTION_COUNTDOWN_STEP_MS - this.stopDelay) + duration : duration;
        if (remaining < hold + REACTION_RESET_MS) this.phase = 'Complete';
        else {
          this.number = 0; this.phase = this.stopPlanned ? 'Stop' : 'Feedback'; this.deadline = now + hold;
        }
      } else if (this.phase === 'Stop' || this.phase === 'Feedback') {
        this.phase = 'Reset'; this.deadline = now + REACTION_RESET_MS;
      }
    }
    return previous !== this.phase || previousNumber !== this.number;
  }

  get demoActionIndex() { return this.phase === "Feedback" ? this.actionIndex : -1; }
  get cuedTargetIndex() {
    return hasTargetChoice(this.plan) && (this.phase === "Ready" || this.phase === "Prompt")
      ? Number(this.followOutside) : -1;
  }
  get cue() { return this.getCue(); }

  getTargetColumns(mirror = false) {
    if (this.phase !== "Prompt") return [1, 1];
    const column = direction => (mirror && !this.plan.verticalTarget ? 1 - direction : direction) * 2;
    return [column(this.number - 1), column(this.outsideDirection)];
  }

  getCue(mirror = false) {
    if (this.phase === "Ready" && hasTargetChoice(this.plan)) {
      const track = this.plan.verticalTarget
        ? (this.followOutside ? "right" : "left")
        : (this.followOutside ? "lower" : "upper");
      return "Follow the " + track + " track";
    }
    if (this.phase === "Prompt" && isContinuousTargetChoice(this.plan)) {
      return this.plan.loopLeadCue.replace("{side}", (this.actionIndex === 1) !== mirror ? "right" : "left");
    }
    if (this.phase === "Prompt" && isTargetChoice(this.plan)) {
      if (this.plan.verticalTarget) return this.plan.actions[this.actionIndex].label;
      return (this.actionIndex === 1) !== mirror ? "Move right" : "Move left";
    }
    if (this.phase === 'Prompt' && isDirectionalReaction(this.plan)) {
      const arrow = direction => (direction === 1) !== mirror ? '→' : '←';
      const outside = arrow(this.outsideDirection);
      return `${outside} ${arrow(this.number - 1)} ${outside}`;
    }
    if (this.phase === 'Prompt' || this.phase === 'Countdown') return String(this.number);
    if (this.phase === 'Stop') return 'STOP';
    if (this.phase === 'Feedback') return this.plan.actions[this.actionIndex].label;
    return this.phase === 'Reset' ? 'Reset' : 'Ready';
  }
}
