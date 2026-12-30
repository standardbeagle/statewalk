/**
 * @statewalk/react-hooks: a statewalk driver kit for React hooks, run under Vitest.
 * See docs/react-hooks.md in the statewalk repository.
 */
export {
  defineHookDriver,
  durationMs,
  type ActionContext,
  type ActionResult,
  type HookDriverSpec,
  type Kit,
  type Observation,
  type ObserveContext,
  type ProtocolReply,
  type ProtocolRequest,
} from './driver.ts';
export { HookSession } from './vitest-host.ts';
export type { FakeTimerOptions } from './host.ts';
export { hookModel, runHookModel, describeFailures, assertModelPasses, serveSocket, type HookModelOptions, type StatewalkRun } from './vitest.ts';
export { virtualRouter, memoryRouter, type RouterHarness, type VirtualRouterModule, type ReactRouterModule, type MemoryRouterOptions, type VirtualRouterOptions } from './routers.tsx';
export { Requests, type Request, type RequestStatus, type DeferredOptions, type Emitter, type Store } from './requests.ts';
export { defaultOwnCode, type OwnCode, type ResourceCounts } from './resources.ts';
export { instrumentReact, tracker } from './react-instrument.ts';
export { planTests, playerHost, type PlanTestsOptions } from './plan-tests.ts';
export { PlanPlayer, describePlayFailure, type PlayedPlan, type PlayedScenario, type PlayFailure, type PlayerOptions } from './player/player.ts';
export { pageHost, type FakeTimers } from './player/page-host.ts';
export type { NotChecked, Plan } from './player/plan.ts';
