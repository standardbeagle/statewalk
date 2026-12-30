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
otherwise). Vitest's output goes to stderr; stdout carries only the protocol.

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
