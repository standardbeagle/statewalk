# Modelling React hooks

A React hook has a lifecycle as real as an order's: it mounts, re-renders with new arguments, starts
requests that answer in any order, subscribes to things, sets timers, and unmounts while some of that is
still going. The bugs live in the interleavings: an older response overwrites a newer one, a state update
lands after unmount, a StrictMode remount subscribes twice, an interval outlives its component. A unit
test checks the order its author thought of. A statewalk model names every order the outside world can
pick, and the driver plays each one against the real hook.

`drivers/react-hooks` is a driver kit for that. It runs under [Vitest](https://vitest.dev) with
`@testing-library/react`'s `renderHook` in jsdom (or happy-dom), so the hook renders with the project's
own transforms, aliases and providers.

## Get the kit

It is not on npm. Copy it into the project, pinned to a statewalk commit:

```sh
git clone https://github.com/standardbeagle/statewalk /tmp/statewalk
node /tmp/statewalk/drivers/react-hooks/vendor.mjs test/statewalk-react-hooks
```

`vendor.mjs` copies `src/`, `cli/` and `LICENSE` notes into the target and writes `VENDORED`, naming the
commit. Re-run it to update. Vendoring was chosen over a git dependency because the kit is TypeScript
source: Vitest transforms it in place like the project's own files, with no build step, no install
scripts (which pnpm blocks for git dependencies by default) and no lockfile entry. The project needs
`vitest`, `react`, `react-dom`, `@testing-library/react` and a DOM environment, which it already has
if it tests React; and `statewalk` on PATH, or `STATEWALK` naming the command.

## A model and a driver

`drivers/react-hooks/sample` is the worked example: `use-search.ts` holds a correct search hook and the
usual first draft, `use-search.kdl` is the model, and `use-search.model.test.ts` runs both. The draft
fails on both of its bugs, and the correct hook passes.

The model has two machines. `Hook` is the component's lifecycle; `Request` is each request the hook
starts, which the network answers whenever the scenario says:

```kdl
machine "Hook" {
    state "None" unborn=#true
    state "Mounted" initial=#true
    state "Changed" observe-as="Mounted"   // re-rendered with a new query: a second request is out
    state "Unmounted" terminal=#true
    field "shown" type="string" initial="none"
    field "lateUpdates" type="int" initial=0   // the kit's lifetime fields: nothing sets them
    field "stale" type="int" initial=0
    instance "h1" initial="None"
    action "mount" creates=#true { move from="None" to="Mounted"; roles "app"; effect instance="r1" from="None" to="Pending"; }
    action "rerender" {
        move from="Mounted" to="Changed" {
            effect instance="r2" from="None" to="Pending"
            effect instance="r1" from="Pending" to="Superseded"
        }
        roles "app"
    }
    action "unmount" { /* ... */ effect machine="Request" from="Pending" to="Orphaned"; }
}
machine "Request" {
    state "Pending" initial=#true
    state "Superseded" observe-as="Pending"     // a newer request replaced it
    state "Resolved" terminal=#true
    state "Ignored" observe-as="Resolved" terminal=#true
    instance "r1" initial="None"
    instance "r2" initial="None"
    action "resolve" environment=#true {
        move from="Pending" to="Resolved" { set "h1.shown" "$instance"; }
        move from="Superseded" to="Ignored"      // a superseded answer changes nothing
        roles "network"
    }
}
```

The driver is a spec: how to call the hook, how its props follow from the scenario, and what an
observation reads off its return value.

```ts
import { vi } from 'vitest';
import { defineHookDriver, hookModel } from './statewalk-react-hooks/src/index.ts';
import { useSearch } from '../src/use-search';

vi.mock('react', async (importOriginal) =>
  (await import('./statewalk-react-hooks/src/react-instrument.ts')).instrumentReact(await importOriginal()));

hookModel(
  defineHookDriver<{ query: string }, ReturnType<typeof useSearch>>({
    name: 'use-search',
    setup: (kit) => kit.installFetch(),                  // every fetch is request N, pending until told
    hook: ({ query }) => useSearch(query),
    props: (_args, prev) => ({ query: prev ? prev.query + '!' : 'a' }),   // each rerender: a new query
    observe: ({ phase, result }) => ({
      state: phase,                                      // None, Mounted, Unmounted, Crashed
      shown: result?.data?.request ?? null,              // feeds the generic `stale` check
      fields: { shown: result?.data ? `r${result.data.request}` : 'none' },
    }),
  }),
  { model: 'models/use-search.kdl' },
);
```

`hookModel` registers one Vitest test. It runs `statewalk check`, `gen` and `run`; statewalk starts the
kit's relay as its driver command, and the relay joins this test's worker over a Unix socket, so the hook
renders here.

`check` and `gen` run once for a model, however many hooks and Vitest workers use it: their result is kept
in `node_modules/.cache/statewalk-react-hooks` of the working directory. A changed model, a changed file it
`include`s, or another statewalk command or version makes it again, and a model that fails its check fails
every test that uses it. A statewalk rebuilt with the same version number is not noticed: delete the folder
then. Old results stay until it is deleted, which is safe whenever no test is running.

A failure reads like any statewalk failure:

```
FAIL pair: rerender on h1 as app then resolve on r2 as net
  data-mismatch at resolve on r1 as net: the observed data differs from the model
    h1.shown: expected r2, observed r1
    h1.stale: expected 0, observed 1
  shortest path: mount on h1 as app -> rerender on h1 as app -> resolve on r2 as net -> resolve on r1 as net
```

The `vi.mock('react', ...)` line is what lets the kit see state updates after unmount, which React 18
stopped warning about. It wraps only the hooks that modules Vitest transforms import, so React itself and
libraries in node_modules keep the real ones.

## Playing a plan

`hookModel` is one Vitest test for a whole model, and every step goes to statewalk and back. For a component with hundreds of
scenarios, such as a grid, `planTests` plays them in the test's own process instead:

```ts
planTests(gridDriver, { model: 'models/stock-grid.kdl' });
```

statewalk writes a plan before the tests start: the steps of each scenario, and everything that must be seen after each. The
player sends the steps to the same bindings `hookModel` uses, reads every instance in one go and compares. It knows no rules
of the model. The plan is kept in `node_modules/.cache` like the result of `check` and `gen`. Each of the two
caches holds the 100 results used last.

- **Each scenario is a Vitest test**, so `-t` runs one and a debugger stops in one.
- **Tests that follow one another share a mount.** This is a deliberate exception to the rule that tests are independent: the plan
  joins scenarios into long walks on one mounted component. A test that is run alone, or follows a failure, mounts fresh and does
  all of its own steps. So does one whose first steps were left to an earlier test that did not pass or was not run. `walks: false` mounts for every scenario.
- **A failure in a walk is played again alone**, and that is what the test reports. When it passes alone, the test still fails and says
  `only in the long walk`, with every step since the mount: something an earlier step left behind matters. Long walks find faults this way
  that no fresh mount shows.
- **Tests are not retried**, whatever the project's `retry`: a second try would mount fresh and hide such a failure.
- **A project's own `afterEach` still runs between tests.** The player does not render through `@testing-library/react`, so its cleanup does
  not unmount a walk, but a hook that empties `document.body` or resets a store the component reads does break one. Use `walks: false` there.
- **What is not checked is listed** as skipped tests with the reason, and never counts as passed: refusals and roles, waits, levels, pairs of values `gen` had no room for, values only a run can
  know, steps the binding answers `unsupported`, fields it never shows. Failures are not made smaller, as `hookModel` does.

`features` plays scenarios you wrote, each one whole. `sample/stock-grid` is the worked example.

### Which one to use

| | shows | does not show |
|---|---|---|
| the player (`planTests`) | that the component does what the model says, in the most scenarios for the time | refusals, roles, layout, anything about the real server |
| [the page](#one-page-for-any-browser) | the same scenarios in a real browser, so also what a person can see of the component there | refusals, roles, anything about the real server |
| the main driver (`hookModel`) | the same scenarios, refusals too with `refusals: true`, and the shortest path to a failure | anything about the real server |
| the API level | that the real server keeps the rules, refusals and roles included | that a page shows it |
| the whole app (UI level, `agnt crawl`) | that page, browser and server work together | rare orders and timings: too slow for all of them |

A component test uses a stand-in for the server. It says what the component does when the server answers so, and proves nothing about
the real one, however many scenarios pass. That holds for the page too: a real browser does not make the server real. None of the player, the page and
`hookModel` counts as coverage of a level. The first two rows and the main driver need no app that runs; `agnt crawl` and the API level do.

Use the unit test while you work and in CI. Use the page for a component that measures, clips, scrolls or handles focus, and before you say it works in
Safari. In jsdom nothing has a size, so a fault of the layout passes every unit test.

### One page for any browser

`statewalk-page` writes one HTML file with the component, its bindings and stand-in server, the plan, the player and React. Open it in any browser, from disk
or from a server:

```sh
node test/statewalk-react-hooks/cli/statewalk-page.mjs --model models/stock-grid.kdl --spec src/stock-grid.page.tsx --out stock-grid.html
```

The spec module's default export is the spec, the same one the unit test uses. It must not import Vitest or `src/index.ts` of the kit, which brings Vitest: take
`defineHookDriver` from `src/driver.ts` and `memoryRouter` from `src/routers.tsx`. `--config` names a Vite config file whose plugins and aliases the component
needs. The project needs `vite`, `@sinonjs/fake-timers` and React 18.3 or later; the page has React's development build, for its `act`.

- **It asks the network for nothing.** Its content security policy refuses every request, so a component that tries gets an error. `test/page.test.ts`
  plays the sample and fails on any request.
- **A result names what it is of**: the fingerprint of the plan, and that of the build (component, bindings, player and React). Compare two results only when they
  name the same plan. A fault put in on purpose is another build.
- **What was not checked is listed with the reason**, and never counts as passed. That is all that `planTests` lists, and the lifetime fields that need the
  tracked `react` or the name of a source file: a bundle has neither.
- **It says when its window has no focus.** A browser then fires no `focus` and no `blur`, so a component that saves on blur fails without a fault. The result lists
  it as not checked.
- **The page plays, whoever started it.** It lets the browser answer between scenarios, so somebody outside can ask how far it is.

A program calls `statewalk`, a global of the page:

| | |
|---|---|
| `await statewalk.run()` | plays everything, and gives the counts, the first 20 failures, how many more there are, and what was not checked |
| `await statewalk.run({ scenario: 'name' })` | plays one. `statewalk.scenarios` has the names. `walks: false` mounts afresh for each |
| `statewalk.progress()` | `ready`, `running` with how many are done, `done`, or `broken` with the error |
| `statewalk.result()` | the whole last result, each scenario with its time |

Where nothing can call it, `#run` and `#run=<name>` in the address start a run, and the whole result is the JSON in `#statewalk-result`.

**With agnt**, the `automation` tool does it as it is: `start` with the page's `file://` address, `evaluate` with `statewalk.run()`, `stop`. An agnt whose headless pages have no focus gives wrong failures for components
that listen for blur; the result says so. To test a whole running
app, use `agnt crawl`: this page has no app and no server.

**On BrowserStack**, `cli/browserstack.mjs` plays pages in Safari, Firefox and Chrome, one session each, through BrowserStack's tunnel. It needs
`BROWSERSTACK_USERNAME`, `BROWSERSTACK_ACCESS_KEY` and the `BrowserStackLocal` binary. Each session costs, and the page's code goes to BrowserStack. `--hub` names
another WebDriver server, such as a local geckodriver, which costs nothing. Results are written after each page, and Ctrl-C ends the session and keeps them.

To play a plan in a page of your own, `PlanPlayer` takes a spec, a plan and a host (`src/player/player.ts`, `src/player/page-host.ts`).

### How good it is at finding faults

`sample/stock-grid` is a grid with sorting, filtering, paging, selection, cell editing and saves that come late, get lost or are refused. Its model has three rows
and quantities of 0 and 1. It leaves out text that is no number, a second save while one is out, adding and removing rows, and more than two pages.

After the model was finished, somebody else chose 12 faults without seeing it (`faults.json`). Put in one at a time, 8 were caught and 4 missed. The main driver, the player and the
page in Chromium, Chrome (also through agnt), Firefox, WebKit and, on BrowserStack, Safari gave the same verdict on all 485 scenarios, with each of them and without. Three of the missed ones are in what the model leaves out. The fourth, a page number
that stays past the last page, breaks a rule the model has, but `gen` covers moves and pairs of moves, and none of its scenarios gets there: write such a scenario yourself.

A 13th fault needs a layout: the table's box cuts off what does not fit, so an open editor pushes the last row out of sight. The bindings read whether a row can be
seen. The unit test passes all 485 scenarios, since jsdom lays nothing out. Chromium, Chrome, Firefox and Safari fail 408. Playwright's WebKit
on Linux fails all 485: its buttons make a row 32 px high and not 28, so the last row is cut off before any editor opens. So that WebKit does not stand in for Safari where sizes matter.

### How long it takes

The grid's 485 scenarios, four rounds one after another on one 32-core machine that others used too (load 14 to 19, 2026-12-30). Times are for all scenarios,
with the model's check, scenarios and plan already made:

| | median | from to | per scenario |
|---|---|---|---|
| `hookModel` before this version | 12.6 s | 9.3 to 12.7 s | 26 ms |
| `hookModel` | 9.4 s | 9.0 to 9.9 s | 19 ms |
| `planTests`, a mount for each scenario | 4.3 s | 4.3 to 4.6 s | 9 ms |
| `planTests`, long walks (9 mounts) | 1.4 s | 1.2 to 1.6 s | 3 ms |

The same scenarios in walks, as the page plays them (2026-12-30). The machine was shared, so numbers of different runs compare only roughly:

| run | | per scenario |
|---|---|---|
| side by side, five workers | unit test (`planTests`) | 3 ms |
| | page in Chromium 159 | 3 ms |
| | page in Firefox 159 | 4 ms |
| another run, busier machine | page in Chromium 159 | 10 ms |
| | page in WebKit 27.2, in a container | 25 ms |
| | page in Firefox 162, through WebDriver | 16 ms |
| on its own | page in Chrome 159, through WebDriver | 3 ms |
| on another machine, busy | page in headless Chrome, through agnt | 14 ms |
| on BrowserStack (2026-12-31) | page in Safari 18.4, macOS Sequoia | 9 ms |
| | page in Firefox 162 and Chrome 159, Windows 11 | 6 ms |

Safari took 2,700 ms at first, and got slower as it went: React's `act` opens a message channel for each step and closes none, and Safari's messages take longer with each open one.
The page gives React a `setImmediate` that closes them (`src/bundle.ts`).

The page is 1.2 MB, 210 KB compressed.

After a change of the model, `check` and `gen` take 7 s for both, and the plan another 10 s, once. So a model you are still changing gains less than these numbers
say, and a component you are changing gains all of it.

## The actions

Each action name in the model binds to the kit's built-in action of that name, unless `actions` in the
spec binds it first. The machine an action belongs to does not matter to the binding.

| action | does | args |
|---|---|---|
| `mount` | renders the hook in its providers | passed to `props(args)` |
| `mount_strict` | the same, inside `<StrictMode>` (effects mount, clean up, mount again) | as `mount` |
| `rerender` | re-renders with new props | `props(args, previous)`; default merges the args |
| `rerender_same` | re-renders with equal props (a parent re-render); its effect runs count as `churn` | |
| `unmount` | unmounts; every update after this is a late update | |
| `resolve`, `reject`, `abort` | settles request N, where N is the instance's trailing number (`r2`) | `value`, `error` |
| `tick` | advances fake timers | `ms` |
| `emit` | emits on the kit emitter named `channel` | `channel`, `value` |
| `navigate`, `back`, `forward` | drive the router harness | `to`, `replace` |

An environment action with a `clock` (`clock by="PT30S"`) arrives as `advance` and moves the fake clock;
`clock to="name"` reads `spec.clock[name]` in ms. A custom action is
`(ctx) => void | 'unsupported' | { refused: code } | { fields }`, run inside `act()`; `ctx` has `kit`,
`setup`, `props`, `result` (the hook's latest return), `args`, `rerender(props)`, and the machine,
instance, actor and role. A call the user makes on a returned function is a custom action:
`save: ({ result }) => { result.save(); }`.

After every action the kit drains promise callbacks, React's act queue and zero-delay timers (TanStack
Query notifies through `setTimeout(0)`, on fake timers or real ones), then keeps rendering until two rounds in a row
change nothing: no render, no new request, no timer due. A step's consequences land in it: a read answered at mount
renders, and the write its effect starts is request 1 by the time the mount is observed. Nothing in TanStack Query
needs configuring for this (`test/settle.test.tsx`).

A zero-delay timer set inside another timer's callback is due 1 ms later on the fake clock. The kit moves the clock
that 1 ms to run it, once for each such timer in a chain and at most 50 ms in a step, so after such a step the clock
is a little past the time the scenario named. Without such a timer the clock does not move.

## What the kit controls

Everything comes from `kit`, fresh for each scenario, in `setup(kit)` and every callback:

- **Requests.** `kit.installFetch({ respond })` replaces `fetch`; `kit.deferred(label, opts)` makes any
  promise-returning stand-in (a GraphQL client's `query`, a route loader, a lazy import). Each call is
  request N, in start order, pending until a `resolve`, `reject` or `abort` names it. An AbortSignal the
  hook passes is honoured: the hook's abort rejects its promise with an `AbortError`, as `fetch` does, and
  is recorded as `abortedByHook` on the request. A request the hook starts and aborts within one step, as a
  correct hook does in a StrictMode remount, gets no number. The `Request` machine's observation is what
  the scenario did to the request (`Pending`, `Resolved`, `Rejected`, `Aborted`) and is the kit's own.
- **Timers.** Fake timers are on by default (`fakeTimers: false` turns them off, an object picks what is
  faked).
- **Subscriptions.** `kit.emitter(name)` and `kit.store(initial)` (for `useSyncExternalStore`) count
  their subscribers. `kit.installMatchMedia(matches)` gives `window.matchMedia` whose lists are counted
  `EventTarget`s, with `set(query, matches)` to fire `change`.
- **Probes.** `<kit.Probe name="Profile">` counts commits (`kit.renders(name)`) and live mounts
  (`kit.mounted(name)`). Wrap protected content in one to prove it never rendered for a signed-out user,
  even for one commit of a race.
- **Stubs.** `kit.stub(obj, key, value)` sets a global (localStorage, `window.location`) for the
  scenario and puts it back at the next reset.

## The lifetime fields

Every observation of the hook machine carries these, whether or not the spec's `observe` mentions them.
statewalk compares only the fields a model declares, so declare the ones the hook must keep at 0 as int
fields that start at 0 and that no action sets; any other value fails the step that caused it. A machine
invariant over the same field says why, in the model.

| field | is | catches |
|---|---|---|
| `lateUpdates` | setState or dispatch calls after unmount | a response or timer that outlived the component |
| `leaks` | the hook's live timers, intervals, animation frames, DOM listeners, observers and kit subscriptions, after unmount (0 while mounted) | a missing or wrong cleanup |
| `duplicateListeners` | (target, event) pairs holding two of the hook's listeners | a StrictMode remount that subscribed twice; a cleanup that removes a different function |
| `stale` | 1 when the shown request (`observe`'s `shown`) is older than one that has resolved since | out-of-order responses: the latest request must win |
| `cleanupFaults` | a cleanup that ran twice for one effect run | |
| `churn` | runs of effects with a dependency array caused by `rerender_same` (an effect with no array runs every render by design and is not counted) | unstable dependencies: an object or function recreated every render |
| `renderErrors` | 1 when a render threw (the state is then `Crashed`) | |

Raw counts ride beside them for models that want them: `liveTimers`, `liveListeners`, `liveObservers`,
`liveSubscriptions`, `inFlight`, `effectRuns`, `effectCleanups`.

A resource counts as the hook's when the first stack frame outside the kit is outside `node_modules`.
React's scheduler and a data library's own timers are not the hook's leak. Pass `ownCode(file)` to draw
the line elsewhere.

## Routers

A spec's `router` puts the hook inside one; `navigate`, `back` and `forward` drive it, and
`kit.router.location()` is the current path for an observation. The spec's `wrapper` wraps the router, so a page the
route table renders beside the hook (a dialog, a form the hook drives) has the same providers without wrapping it
again; a provider that needs the router's own context goes in the route table, around the hook.

- `virtualRouter(module, { initial })` takes `@standardbeagle/virtual-router` (or any module with its
  shape: a `PathProvider` and `useNavigation()`). It has no replace, so `navigate` with `replace` answers
  unsupported and the scenario reads as not checked.
- `memoryRouter(module, { initialEntries, routes })` takes `react-router`. `routes(hook)` builds the route
  table with the hook's element where it lives; a loader made with `kit.deferred` stays pending until the
  scenario resolves it, so loaders can answer in any order.

```ts
import * as router from '@standardbeagle/virtual-router';
defineHookDriver({
  name: 'record-page',
  router: () => virtualRouter(router, { initial: '/tables/users' }),
  hook: () => useRecordPage(),
  observe: ({ kit, result }) => ({ state: kit.router!.location(), fields: { shownFor: result.path } }),
});
```

## Under testwalk

testwalk's models tier runs statewalk itself, which reports every scenario on its own. The kit's CLI is the
driver command there: it starts Vitest on one model file, with the file's `hookModel` serving the protocol
instead of running statewalk.

```kdl
tier "models" {
  statewalk "check" "models/use-search.kdl"
  statewalk "gen" "models/use-search.kdl" "--out" "out/use-search"
  statewalk "run" "models/use-search.kdl" "out/use-search/transitions.feature" "out/use-search/pairs.feature" \
    "--driver" "node test/statewalk-react-hooks/cli/statewalk-react-driver.mjs test/use-search.model.test.ts"
}
```

`--model <file.kdl>` and `--test <name>` pick one `hookModel` when a file declares several (the first,
otherwise). Vitest's output goes to stderr; stdout carries only the protocol. The command needs Node 22.18 or
later, which reads TypeScript.

## What a model can and cannot say

- **Bound the requests.** Two or three request instances cover the orders that matter (older after newer,
  reject then resolve, answer after unmount). Encode the count in the hook's states, as the sample's
  `Changed` does, and leave further rerenders out: the model stays finite and `check` stays fast.
- **Refusals are off by default.** A hook model's forbidden attempts are mostly its own bounds, which the
  hook has no reason to refuse, so `hookModel` runs `transitions.feature` and `pairs.feature` (and
  `params.feature` and `combinations.feature`), and runs `refusals.feature` only with `refusals: true`.
- **Steps are sequential.** statewalk does not model two things happening at once. The kit makes
  interleavings sequential and exact: a response is answered between two renders, never during one. Where
  a hook's correctness depends on genuine concurrency (two tabs, a worker), model that part in TLA+ with
  `statewalk tlc`.
- **One component.** The kit renders one hook. A hook whose bug only shows across two components
  (a shared cache evicting under another reader) needs a custom action that mounts the second one.
  A whole component goes in the spec's `wrapper`, beside the hook, as in `sample/stock-grid`.
