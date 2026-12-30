/** A plan, as `statewalk plan` writes it (statewalk.plan/1): the steps to send, and what has to be seen after each. */
import type { ProtocolRequest } from '../driver.ts';

/** A step by its number in `requests`, and what has to be seen after it by its number in `looks`. */
export interface PlannedStep {
  do: number;
  see: number;
}

/** What one instance has to look like. */
export interface PlannedLook {
  state: string;
  fields: Record<string, string | number | boolean>;
  /** Fields whose value nobody can say before the run. The plan's `notChecked` has the reason. */
  open?: string[];
}

export interface PlannedScenario {
  name: string;
  /** The feature file it is from. */
  feature: string;
  /** The whole scenario, from a reset. */
  steps: PlannedStep[];
  /**
   * How it goes on from where the scenario before it ended: the way there, the first of its own steps still to play, and the
   * scenarios that showed the steps before that one. Unless all of those passed, it has to be played whole.
   */
  join?: { way: PlannedStep[]; at: number; needs: number[] };
}

/** Something that was not checked, and why. */
export interface NotChecked {
  what: string;
  why: string;
  /** How many scenarios the plan leaves out for it. */
  count?: number;
  /** The scenarios it is about, where it is about some; without them for a file that is left out whole. */
  scenarios?: string[];
}

export interface Plan {
  schema: 'statewalk.plan/1';
  statewalk: string;
  model: string;
  fixture: string | null;
  /** Per machine: whether its states are views of its fields, and each field's type. */
  machines: Record<string, { view: boolean; fields: Record<string, string> }>;
  instances: Array<{ machine: string; instance: string }>;
  requests: Array<{ text: string; request: ProtocolRequest }>;
  /** Each look has one entry per instance, in the order of `instances`. */
  looks: PlannedLook[][];
  /** The look after a reset. */
  start: number;
  scenarios: PlannedScenario[];
  notChecked: NotChecked[];
}
