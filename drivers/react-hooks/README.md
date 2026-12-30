# statewalk react-hooks driver kit

A statewalk driver for React hooks, run under Vitest with `@testing-library/react`'s `renderHook`. The
scenario actions are the React lifecycle and the outside world: mount (optionally in StrictMode),
rerender, unmount, settle request N in any order, advance fake timers, emit on a subscription, call a
returned function, and drive a router. Observations add the hook's lifetime: updates after unmount, live
timers, listeners and subscriptions after unmount, duplicate listeners, stale responses and effect churn.

The guide is [docs/react-hooks.md](../../docs/react-hooks.md).

| path | what it is |
|---|---|
| `src/index.ts` | the API: `defineHookDriver`, `hookModel`, `planTests`, `runHookModel`, `HookSession`, `virtualRouter`, `memoryRouter` |
| `src/driver.ts` | the session: the protocol, the built-in actions, the kit and the lifetime fields |
| `src/requests.ts` | controllable deferreds, a deferred `fetch`, counted emitters and stores |
| `src/resources.ts` | timer, listener and observer accounting, attributed to the code under test |
| `src/react-instrument.ts` | the tracked `react` module for `vi.mock('react', ...)` |
| `src/routers.tsx` | the virtual-router and react-router harnesses |
| `src/vitest.ts` | `hookModel`: a Vitest test that runs statewalk with this worker as the driver |
| `src/plan-tests.ts` | `planTests`: a Vitest test for each scenario of a plan, with no statewalk running |
| `src/player/` | the player: plays a plan against a spec, in Vitest or in a plain page. It needs neither Node nor Vitest |
| `src/bundle.ts`, `cli/statewalk-page.mjs` | builds one HTML file that plays a plan in any browser; `src/player/app.ts` is what runs in it |
| `cli/browserstack.mjs` | plays such files in Safari, Firefox and Chrome on BrowserStack, or through any WebDriver server |
| `src/host.ts`, `src/vitest-host.ts` | what a session needs of the place it runs in (clock, `act`, rendering), and Vitest's |
| `src/socket.ts` | the socket between statewalk and the test's worker |
| `src/generated.ts` | the result of `check`, `gen` and `plan`, shared by the tests and workers that use one model |
| `cli/relay.mjs` | statewalk's driver command for `hookModel` |
| `cli/statewalk-react-driver.mjs` | a driver command for statewalk or testwalk that starts Vitest on one model file |
| `vendor.mjs` | copies the kit into a project, pinned to a commit |
| `sample/` | a correct and a racy search hook, their model, and the test that tells them apart |
| `sample/stock-grid/` | a grid, its model, and 13 faults that the player, the main driver and the page in a browser are compared on |
| `test/` | the kit's own tests |

```sh
npm install
npx playwright install --only-shell chromium   # for the grid sample's page
PAGE_BROWSERS=chromium,firefox npx vitest run sample/stock-grid/faults   # the comparison in more browsers
npx vitest run        # needs statewalk on PATH, or STATEWALK naming the command
```
