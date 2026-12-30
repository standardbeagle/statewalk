/**
 * Plays a plan against a spec's bindings, in the process the component lives in. It sends each step, reads every
 * instance in one go and compares that with the plan. It holds no rules of the model: what follows from a step was worked
 * out by statewalk when it wrote the plan. Nothing here needs Node or Vitest (test/portable.test.ts).
 */
import { HookSession, type HookDriverSpec, type ProtocolReply } from '../driver.ts';
import type { Host } from '../host.ts';
import type { NotChecked, Plan, PlannedStep } from './plan.ts';
import { readValue, show } from './values.ts';

export interface PlayFailure {
  /** As in statewalk's own report: state-mismatch, data-mismatch, refused-allowed, waited or driver-fault. */
  kind: string;
  message: string;
  /** The step it happened at, null for the reset. */
  at: string | null;
  mismatches: Array<{ instance: string; expected: string; observed: string }>;
  /** Every step since the mount was fresh, the failing one last. */
  path: string[];
  /** It happened after other scenarios on the same mount, and not when the scenario was played alone. */
  onlyInWalk: boolean;
}

export interface PlayedScenario {
  name: string;
  feature: string;
  outcome: 'pass' | 'fail' | 'error' | 'not_checked';
  failure: PlayFailure | null;
  /** Why the outcome is not_checked. */
  why?: string;
  /** It went on from the scenario before it, on one mount. */
  joined: boolean;
}

export interface PlayedPlan {
  ok: boolean;
  scenarios: PlayedScenario[];
  /** Everything nobody checked: what the plan leaves out, and what the binding did not do or show. */
  notChecked: NotChecked[];
  /** How often the component was mounted fresh. */
  walks: number;
}

export interface PlayerOptions {
  /** Go on from the scenario before, where the plan has a way (default). False: every scenario on a mount of its own. */
  walks?: boolean;
}

const NOT_SHOWN = 'the binding never shows it';

/** Ends a scenario before its last step. */
class Stopped extends Error {
  constructor(
    readonly outcome: 'fail' | 'error' | 'not_checked',
    readonly kind: string,
    message: string,
    readonly mismatches: PlayFailure['mismatches'] = [],
  ) {
    super(message);
  }
}

export class PlanPlayer {
  private readonly session: HookSession;
  private readonly walks: boolean;
  /** The scenario whose end the component is at now; undefined when nothing can go on from here. */
  private endOf: number | undefined;
  /** The steps since the last reset. */
  private sent: string[] = [];
  private resets = 0;
  private readonly everShown = new Set<string>();
  private readonly found = new Map<string, NotChecked & { scenarios: string[] }>();

  constructor(
    spec: HookDriverSpec,
    readonly plan: Plan,
    host: Host,
    options: PlayerOptions = {},
  ) {
    if (plan.schema !== 'statewalk.plan/1') throw new Error(`not a plan this player reads: ${plan.schema}`);
    this.session = new HookSession(spec, host);
    this.walks = options.walks !== false;
  }

  /**
   * Plays one scenario: on from the one before it when that was the last one played and it passed, and from a fresh mount
   * otherwise. What goes wrong on a shared mount is played again alone, and that is the verdict, unless only the walk shows it.
   */
  async play(index: number): Promise<PlayedScenario> {
    const { steps, join } = this.plan.scenarios[index];
    const joined = this.walks && join !== undefined && this.endOf === index - 1;
    this.endOf = undefined;
    if (!joined) return this.ended(index, joined, await this.run(steps, index, true));
    const inWalk = await this.run([...join.way, ...steps.slice(join.at)], index);
    if (!inWalk) return this.ended(index, joined);
    const walked = this.failureOf(inWalk, true);
    const alone = await this.run(steps, index, true);
    if (alone || inWalk.outcome === 'not_checked') return this.ended(index, joined, alone);
    const { name, feature } = this.plan.scenarios[index];
    return { name, feature, outcome: inWalk.outcome, failure: walked, joined };
  }

  private ended(index: number, joined: boolean, stopped?: Stopped): PlayedScenario {
    const { name, feature } = this.plan.scenarios[index];
    if (!stopped) {
      this.endOf = index;
      return { name, feature, outcome: 'pass', failure: null, joined };
    }
    if (stopped.outcome !== 'not_checked') return { name, feature, outcome: stopped.outcome, failure: this.failureOf(stopped, false), joined };
    this.note(stopped.kind, stopped.message, name);
    return { name, feature, outcome: 'not_checked', failure: null, why: `${stopped.kind}: ${stopped.message}`, joined };
  }

  /** Plays every scenario in the plan's order. */
  async playAll(): Promise<PlayedPlan> {
    const scenarios: PlayedScenario[] = [];
    const before = this.resets;
    for (let i = 0; i < this.plan.scenarios.length; i++) scenarios.push(await this.play(i));
    await this.close();
    return { ok: scenarios.every((s) => s.outcome === 'pass' || s.outcome === 'not_checked'), scenarios, notChecked: [...this.plan.notChecked, ...this.unseen()], walks: this.resets - before };
  }

  /** What the binding could not do or did not show in the scenarios played so far. */
  unseen(): NotChecked[] {
    return [...this.found.values()].map((n) => (n.why === NOT_SHOWN && this.everShown.has(n.what) ? { ...n, why: 'at some steps the binding does not show it' } : n));
  }

  /** Unmounts the component and puts everything back. */
  async close(): Promise<void> {
    this.endOf = undefined;
    await this.session.close();
  }

  private note(what: string, why: string, scenario: string): void {
    const known = this.found.get(what) ?? { what, why, scenarios: [] };
    if (known.scenarios.at(-1) !== scenario) known.scenarios.push(scenario);
    this.found.set(what, known);
  }

  private failureOf(s: Stopped, onlyInWalk: boolean): PlayFailure {
    return { kind: s.kind, message: s.message, at: this.sent.at(-1) ?? null, mismatches: s.mismatches, path: [...this.sent], onlyInWalk };
  }

  /** Plays steps, from a reset when asked. Undefined when all went as planned. */
  private async run(steps: PlannedStep[], index: number, reset = false): Promise<Stopped | undefined> {
    const scenario = this.plan.scenarios[index].name;
    try {
      if (reset) {
        this.sent = [];
        this.resets++;
        const reply = await this.session.handle({ op: 'reset', fixture: this.plan.fixture ?? undefined });
        if (reply.result !== 'ok') throw new Stopped('error', 'driver-fault', `reset: ${reply.message ?? reply.result}`);
        this.compare(this.plan.start, 'after reset', scenario);
      }
      for (const step of steps) {
        const { text, request } = this.plan.requests[step.do];
        this.sent.push(text);
        this.judge(await this.session.handle(request), text, request.op === 'advance');
        this.compare(step.see, `after ${text}`, scenario);
      }
      return undefined;
    } catch (e) {
      if (e instanceof Stopped) return e;
      throw e;
    }
  }

  private judge(reply: ProtocolReply, step: string, timePasses: boolean): void {
    const said = `${reply.code ?? ''}${reply.message ? `: ${reply.message}` : ''}`;
    switch (reply.result) {
      case 'done':
        return;
      case 'refused':
        if (timePasses) throw new Stopped('error', 'driver-fault', `${step}: the binding answered refused to time passing (${said})`);
        throw new Stopped('fail', 'refused-allowed', `the component refused ${step} (${said}), which the model allows`);
      case 'unsupported':
        throw new Stopped('not_checked', step, `the binding cannot perform it${reply.message ? `: ${reply.message}` : ''}`);
      default:
        throw new Stopped('error', 'driver-fault', `${step}: ${reply.message ?? reply.result}`);
    }
  }

  /** Reads every instance at once and compares all of them before it says anything. */
  private compare(look: number, when: string, scenario: string): void {
    const { instances, machines, looks } = this.plan;
    // As JSON, which is what statewalk itself would have been sent: a NaN or an undefined is a field left out.
    const seen = JSON.parse(JSON.stringify(this.session.look(instances))) as ProtocolReply[];
    const states: PlayFailure['mismatches'] = [];
    const data: PlayFailure['mismatches'] = [];
    instances.forEach(({ machine, instance }, i) => {
      const [reply, expected, { view, fields: types }] = [seen[i], looks[look][i], machines[machine]];
      const shown = (reply.fields ?? {}) as Record<string, unknown>;
      if (reply.result !== 'ok' || (reply.state == null && !view)) throw new Stopped('error', 'driver-fault', `observe ${instance}: ${reply.message ?? 'no state'}`);
      if (reply.state == null) this.note(`the state of ${machine}`, 'the binding shows only its fields, and which state they make is for statewalk to say', scenario);
      else if (reply.state !== expected.state) states.push({ instance, expected: expected.state, observed: String(reply.state) });
      for (const [field, value] of Object.entries(expected.fields)) {
        if (shown[field] == null) {
          this.note(`${machine}.${field}`, NOT_SHOWN, scenario);
          continue;
        }
        this.everShown.add(`${machine}.${field}`);
        const observed = readValue(types[field], shown[field]);
        if (observed === undefined) data.push({ instance: `${instance}.${field}`, expected: show(value), observed: `${JSON.stringify(shown[field])} (not a ${types[field]})` });
        else if (observed !== value) data.push({ instance: `${instance}.${field}`, expected: show(value), observed: show(observed) });
      }
    });
    if (states.length > 0) throw new Stopped('fail', 'state-mismatch', `the observed state differs from the model ${when}`, [...states, ...data]);
    if (data.length > 0) throw new Stopped('fail', 'data-mismatch', `the observed data differs from the model ${when}`, data);
  }
}

/** A readable account of a scenario that failed. */
export function describePlayFailure(s: PlayedScenario): string {
  const f = s.failure!;
  const lines = [`${f.kind} at ${f.at ?? '(reset)'}: ${f.message}`];
  for (const m of f.mismatches) lines.push(`  ${m.instance}: expected ${m.expected}, observed ${m.observed}`);
  if (f.onlyInWalk) lines.push('  only in the long walk: played alone from a fresh mount, this scenario passes. Something an earlier step left behind matters.');
  else if (s.joined) lines.push('  it fails from a fresh mount too, and this is that path');
  lines.push(`  path from the mount (${f.path.length} steps): ${f.path.join(' -> ')}`);
  return lines.join('\n');
}
