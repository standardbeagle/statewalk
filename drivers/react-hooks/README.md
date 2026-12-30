# statewalk react-hooks driver kit

A statewalk driver for React hooks, run under Vitest with `@testing-library/react`'s `renderHook`. The
scenario actions are the React lifecycle and the outside world: mount (optionally in StrictMode),
rerender, unmount, settle request N in any order, advance fake timers, emit on a subscription, call a
returned function, and drive a router. Observations add the hook's lifetime: updates after unmount, live
timers, listeners and subscriptions after unmount, duplicate listeners, stale responses and effect churn.

The guide is [docs/react-hooks.md](../../docs/react-hooks.md).

| path | what it is |
|---|---|
| `src/index.ts` | the API: `defineHookDriver`, `hookModel`, `runHookModel`, `HookSession`, `virtualRouter`, `memoryRouter` |
| `src/driver.ts` | the session: the protocol, the built-in actions, the kit and the lifetime fields |
| `src/requests.ts` | controllable deferreds, a deferred `fetch`, counted emitters and stores |
| `src/resources.ts` | timer, listener and observer accounting, attributed to the code under test |
| `src/react-instrument.ts` | the tracked `react` module for `vi.mock('react', ...)` |
| `src/routers.tsx` | the virtual-router and react-router harnesses |
| `src/vitest.ts` | `hookModel`: a Vitest test that runs statewalk with this worker as the driver |
| `src/generated.ts` | the result of `check` and `gen`, shared by the tests and workers that use one model |
| `cli/relay.mjs` | statewalk's driver command for `hookModel` |
| `cli/statewalk-react-driver.mjs` | a driver command for statewalk or testwalk that starts Vitest on one model file |
| `vendor.mjs` | copies the kit into a project, pinned to a commit |
| `sample/` | a correct and a racy search hook, their model, and the test that tells them apart |
| `test/` | the kit's own tests |

```sh
npm install
npx vitest run        # needs statewalk on PATH, or STATEWALK naming the command
```
