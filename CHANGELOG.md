# Changelog

## Unreleased

- **A driver that fails at its end is a driver fault.** One that answers `bye` with a fault, or exits with a code other than 0, was dropped: a run whose scenarios passed exited 0. It now exits 3
  and names the code, in `--json` as `endFaults`; the scenarios' results stay as they are. `spaces` and `serve` count it too. A driver statewalk had to end is not judged by its code
  ([docs/cli.md](docs/cli.md), "Driver protocol").
- **`statewalk batch` runs many commands in one process.** It reads `{"args":["check","model.kdl","--json"]}` from stdin, one a line, and answers each with its exit code, stdout and stderr before it reads the
  next. 20 small checks take 98 ms instead of 1450 ([docs/performance.md](docs/performance.md)). `run`, `tlc`, `serve` and `spaces` are refused there ([docs/cli.md](docs/cli.md), "Several commands in one process").
- **A model can say what its screens support in a browser.** `supports "reload" "back" "forward" "second-tab" "idle" "click-away" keeps="filter page"` in a state, and `sends=#true` on an action, which is then
  pressed twice and sent again after going back. `gen` writes each once in `browser.feature` (`--browser-pairs` adds them to pairs), with fixed step names, so one UI driver can perform
  them for every app. Nothing is assumed: what is not declared is not tried, and `check` lists the states and actions that say nothing, without failing. What a model without any of it
  generates is unchanged. `samples/browser` has a shop and a list with the faults this finds ([docs/cli.md](docs/cli.md), "Browser steps"; [docs/design/browser-steps.md](docs/design/browser-steps.md)).
- **statewalk comes compiled ahead of time** on Windows and Linux (x64 and arm64, Alpine included) and on Macs with Apple silicon, so `check` and `gen` of a small model take about a
  third less time ([docs/performance.md](docs/performance.md)). Other platforms get a portable build, as before. The command to install it is the same. Installing takes the .NET 10 SDK or later, as before, and a mirrored feed needs the new packages
  `Statewalk.<platform>` and `Statewalk.any` ([docs/cli.md](docs/cli.md), "Install").
- **A model can declare fairness: `fair="weak"` or `fair="strong"`, on an action or a whole machine.** `within=` on an `eventually` is now optional. Without it the rule has to come true in the end on
  every way that is fair, so a consumer that polls no longer breaks it. Weak: a step that stays possible is taken in the end. Strong: so is one that is possible again and again, which a thread waiting for
  a contended lock needs. It is off by default, and `check` and `contract` print what a result assumes. A rule with `within=` is judged as before.
- **TLC checks an `eventually` without `within=`** as a temporal property with the same fairness, and reports the trace with the state it goes back to. `statewalk.tlc/1` has the new fields `notJudged` and, in
  a finding, `backTo`.
- **A run notices a step that the product is ready to take and the model does not have.** A driver that lists `ready` in its hello capabilities is asked after every step what the
  product is about to do by itself, and a step the model does not have there fails with the new kind `extra-step`. With it, `run --variants` can also test a variant that differs in
  an environment step. A DriverKit handler overrides `ReadyAsync`. A driver that does not list it runs as before, and `run` says in one line what would go unseen. In `samples/queues` the
  queue that delivers twice now fails the right model without a machine made for that fault.
- **Every command that searches a model ends with a message when it needs too much memory**, where it aborted with a core dump: `check`, `gen`, `plan`, `run`, `place`, `serve`, `spaces` and `explain`.
  The search is bounded by half of the free memory, or by `--memory SIZE`; past it the message names the model, the bound and the states reached, and the exit code is 4, with `--json` a
  `statewalk.error/1` of kind `memory`. `run` now explores the model before it starts the driver.
- **`check` and `gen` of a large model are much faster**, and print and write the same. The search keeps what every step came to, and the coverage targets, the diagram and the scenarios
  read it there instead of working it out again. [docs/performance.md](docs/performance.md) has the least time each command can take, what it takes, and how to measure both.
- **A driver can look at every instance with one request.** One that lists `observe-all` in its hello capabilities gets `observe` with `all`, a list of instances, and answers for each of
  them. A DriverKit handler only has to list it, and can override `ObserveAllAsync` to read them all with one question to its product. In a configuration each part is asked as it can be. A
  driver that does not list it is asked as before.
- **A request to a driver costs less**: one thread per driver writes it and reads the answer.
- **Each state space of a project names its kind of evidence** (`statewalk spaces <spaces.kdl>`): `complete`, `partial`, `fuzzed`, `proved` or `concept`. Each is held to what it claims and reported by
  kind, with no total over the kinds. A space that claims `complete` and is cut off fails; a large one that claims a kind that fits it does not. `--estimate` says how large each is before
  a long run, and suggests a kind or a split ([docs/design/state-spaces.md](docs/design/state-spaces.md)).
- **Seeded fuzzing past the state limit.** Walk K of a seed is the same on every system, so a failure is found again with `--seed N --walk K`. A run that finds nothing says what it did not reach.
- **Proofs.** The invariants of a `proved` space are checked to be inductive by Apalache in a container, for every value of a parameter and every length of path.
- **A concept model can scout for the driver**: short paths to where a product is likely to be wrong, each with its reason, in the steps of the driven model.
- **A rule that spans spaces has one home**, a small model that is held against the full ones move by move, and that breaks in a variant of each flow.
- `run --requests N` and `--minutes N` are a budget. What it left out is named, in `--json` as `notRun`.
- `samples/spaces`: a shop with a space of every kind, a scout, a spanning rule, and twelve faults to put back.
- **The React hooks kit's caches no longer grow without end.** Each keeps the 100 results used last.
- **A failure the model's shortest path does not show prints the path the run took**, with its parameters, and says what the shortest path did instead. This is for `--shrink-limit 0` and a run of
  a page, which printed the shortest path all the same. A run that already took the shortest steps now prints their parameters too.
- **The React hooks kit's driver command works under any `TMPDIR`**, as `hookModel` does since 1.11.0, and ends with the path and its length when it cannot bind its socket. It now needs
  Node 22.18 or later.

## 1.11.0 (2026-12-30)

- **A sample of one set of promises over two designs** (`samples/queues`): a queue on a mutex and one on message passing, one model of their outside, a model of the steps inside each, and
  four faults that break a named promise in the model and, with pause points, in the real code.
- **`gen` combines unusual values.** For an action with two or more parameters it also writes `combinations.feature`, in which every two values of two parameters are together at least once,
  with at most one value outside its domain per scenario. `--combinations N` (default 200) is the most scenarios per action and `--seed N` says which; `gen` counts what is left out, in its text
  and in `--json`. The other files are as before, and so is all of `gen` for a model whose actions have one parameter at most.
- **A generated scenario no longer ends where a lost effect cannot be seen yet.** Where a transition, a pair or a parameter value ends in a state that shares its `observe-as` with another,
  `gen` (and `run` and `serve`, which generate too) adds the shortest further steps that tell the two apart, such as the answer to a save on its way. Scenarios of a model without a shared
  `observe-as` are the same text as before; regenerate committed ones of a model that has it.
- **The React hooks kit checks a model once, not once per hook.** `hookModel` keeps what `check` and `gen` make of a model in `node_modules/.cache/statewalk-react-hooks`, for all tests and
  Vitest workers that use it. A changed model, included file or statewalk version makes it again, and a failed check is reported by every test of the model.
- **A component's scenarios can run in its own test process.** `statewalk plan` writes scenarios with what must be seen after every step, and `planTests` of the React hooks kit plays them with no
  statewalk running: a Vitest test for each scenario, many of them on one mount, and a failure played again from a fresh one. It also runs in a plain page. What it does not check, refusals
  and roles above all, is listed as not checked ([docs/react-hooks.md](docs/react-hooks.md), "Playing a plan").
- **The React hooks kit leaves no empty containers on the page.** Each scenario of `hookModel` left one until the test ended, which made every query of the document slower. `confirm: false`
  runs a model without replaying its failures.
- **The kit's socket fits under any `TMPDIR`**, and a socket that cannot be bound fails the test at once.

## 1.10.0 (2026-12-29)

- **A failure is made smaller before it is reported.** `run` and `serve` replay a failed scenario with fewer steps and with parameter values nearer to their defaults, and keep what still fails
  in the same way, until no single step can be left out and no value moved one place. Every attempt starts from a `reset`, and a path the model does not allow is never sent. `shortestPath` is that
  path, and the new `failure.shrunk` has it as fields (`machine`, `action`, `instance`, `actor`, `args`), with the number of `attempts` and whether it is `minimal`. `--shrink-limit N` sets
  the number of attempts (default 100, 0 for the report as it was); a search the limit ends says so. A failure that does not come back is reported as not reproduced and is not shrunk.
- **One model runs through each level of the application: classes, API and UI.** The model names them (`levels "classes" "api" "ui"`), and `binders.kdl` has a
  driver for each. `statewalk run <model> --binders FILE` runs them all, and names the level at which the product first differs from the model. The classes and the API
  are asked for every move, pair and refusal, the UI for every move once and the refusals a user can see. A level without a binder is an input error, and one that was not
  run through fails. This is now the normal way to use a model; one without `levels` is placed and run as before.
- **The report says for each level what ran and what did not, with the reason.** `run` and `place` have `levels` and `firstFailedLevel` in `--json`, and JUnit a `level` property.
- **What a driver says with `unsupported` is kept.** The note of such a row in `place` was `the driver answered unsupported` and now goes on with the driver's message, which is
  in the coverage file as `unsupportedWhy`.
- **One page can be walked alone.** The model names it (`page "my-order" { starts ...; actions ...; }`), and `run --binders FILE --page NAME` gets to the states it starts from through the
  API, does every move of the page once and the refusals a user can see through the UI, and reads the result through the API: a page that looks right and saved the wrong thing fails.
- **A checkpoint can take the place of the way to the page** (`--checkpoint FILE`, made by `--save-checkpoint`). It is refused when the model, the binder, the `--build` or the format of the
  data has changed since, and the product is compared with the model before the page is walked. Drivers get two optional requests for it, `save` and `restore`; others need no change.
- `samples/order` runs at all three levels, with a fault to switch on in each.
- **`run --refusals --jobs N` no longer crashes on a model whose parameters decide something.** Its workers filled one unguarded cache of the model at the same time, which could
  end the run with "Operations that change non-concurrent collections must have exclusive access".

## 1.9.0 (2026-12-29)

- **Large drivers are reported as a finding about the application.** `statewalk testability <FILE|DIR>...` counts the lines of each driver and says, for one of
  more than 200, which state it had to work out, which timing it had to control and which setup it had to fake. `run --driver-source FILE|DIR` adds that to a
  run's report. It never fails a run.
- **A model says whether it is about the application or a design:** `model "x" kind="concept"`, or `kind="application"`, which is also what no `kind` means.
  Every command reports it, in its text, as `kind` in `--json` and as a property in JUnit, and says when no application code ran. No verdict or exit code changes.
- **Drivers start on Windows without WSL.** `run`, `serve` and binders started every driver through `/bin/sh`, so there none could. The command
  is now run by `cmd.exe` there, which finds `npx.cmd` as it finds `python.exe`. Every test runs on macOS and Windows too.
- **The files `check` and `gen` write are the same on every system:** lines end in LF on Windows as well, so scenarios committed there show no change here.
- **`serve --build` on Windows no longer ends with "Access to the path is denied"** for a folder with a file link that names a folder. The link counts as its text.

## 1.8.0 (2026-12-26)

**New, and may still change: data in models.** The first six entries below are a new part of the model language. A later minor release can rename or alter a form of
it, and this file will say so. What was there before stays as it is. What speaks for and against it is in [docs/design/data.md](docs/design/data.md).

- **Guards read data, and an action can have ordered cases.** `requires` and the new `case`/`else` read fields and parameters. Fields can be
  `one-of="a b c"`, `bool` or an int from `min=` to `max=`, and a state can be a view of them (`when="..."`). `check` and `tlc` put the fields
  something reads into each state and leave the others out. Models that use none of this are read, checked and exported as before.
- **Records can refer to each other.** `ref="Runner"` on a field or a param, reads through it (`on.used`), `any`, `all`, `count` and `sum` over
  records with `where`, `let` for an expression with a name, `change` for other records, starting values per instance, and `when=` on a refusal.
- **A field can hold a set.** `field "voters" set-of="actor"`, `requires "not actor in voters"`, `add "voters" "actor"`. Members are actors, the instances
  of a machine or words.
- **A rule can read who acts.** `requires "actor != submitter"`, with `ref="actor"` for a field that holds a name. `approver is lead` is true of everybody with that role.
- **Models can share record types.** `record` is a machine that only holds data; `include "notice.kdl"` reads those of another file.
- **Several binders can work as one: `configuration` in `binders.kdl`.** `bind` says what each step needs and gives (ids, sessions), and a flow that
  lacks something is reported before a driver starts. `cast` and `data` run the scenarios for several people and rows, every two together once.

## 1.7.0 (2026-12-26)

- **`tlc` limits TLC's memory: 1024 MB by default, half of it Java's heap; `--memory 2g` gives it more.** Java took up to a quarter of
  the machine before, so a few runs side by side could fill it. A run that needs more exits 3 and says so.
- **`SeamDirectory.ParkedAt` and `SettleAsync` no longer call an actor parked that has just gone on.** Its files could go between two looks at them.

## 1.6.0 (2026-12-26)

- **`check`, `run` and `tlc` tell the terminal how far they are** (OSC 7501), once they have run for a second: states explored or scenarios
  finished, then the result. Nothing is written when standard output is not a terminal.
- **A stopped `run`, `serve` or `tlc` ends what it started.** SIGTERM left TLC's container running, and a driver that did not watch its input.
  statewalk now ends them (end of input, SIGTERM, then SIGKILL) and exits 143, or 130 after Ctrl-C.
- **A driver that does not exit after `bye` gets SIGTERM and 5 seconds before it is killed** (on Linux; elsewhere it is killed at once, as before).
- `OSC7577_TOKEN`, a secret of the terminal, is no longer passed on to drivers and docker.

## 1.5.0 (2026-12-25)

- **One model, several ways into the product: `binders.kdl`, `statewalk place` and `statewalk run --binder NAME`.** A binder is a driver
  with the actions it performs and the machines it observes. Each transition, refusal, parameter value and invariant goes to the first
  binder that can check it. `place` lists what is checked, what no run has checked, and what no binder can reach.
- **`statewalk run --variants` tests a driver with the model's variants.** The product is right and the variant is wrong, so the driver
  must report a mismatch. One that repeats what is expected, or leaves out what differs, is reported as blind. It takes `--driver` or a binder.
- **`statewalk serve` makes each scenario a test of its own in testwalk.** It speaks testwalk's driver protocol, so testwalk can select,
  order, run again and resume single scenarios. A result counts only while the model, the scenario, the driver command and, with `--build`,
  the driver's build are the same.
- **`statewalk explain` checks an execution something else drove.** The product or its tests write what happened as JSON lines, and statewalk
  looks for a path of the model that fits, with overlapping events and steps nobody saw. What no path fits is "not explained", neither pass nor
  failure; only a state that breaks a rule by itself exits 1.
- **A driver may add a second reading, taken inside the product, to an observe reply (`probe`).** Where it differs from what the product
  shows, `run` reports the finding `probe-disagrees`. The verdict and the exit code rest on the public reading alone. With `--json`, scenarios and
  the summary have `findings`, and the coverage has `probes`.
- **Statewalk.Seams: `Seams.Probe("order.state", value)` hands out what the product holds inside.** The driver reads it with `TryProbed`, in
  process or across processes. A normal build carries neither the call nor its arguments, and `SeamsAbsence` proves it.
- **A guard can say that the product waits: `requires "lock is Free" waits=#true`.** Where it does not hold, the product is not
  expected to refuse. `gen` writes `waits.feature`, with `Expect waiting` at the end of each scenario, and a driver answers
  `waiting`. A product that performs or refuses the step instead fails (`did-not-wait`), and so does one that holds a step the
  model allows (`waited`). With binders, each wait is an obligation of its own.
- **An action can follow another in the same step: `action "resume" follows=#true`.** Nobody performs it: it is taken as soon as its guard
  becomes true, as a commit frees the lock and the statement that waited for it runs on. Until now such a model needed a step of its own for
  the resume, and a driver that kept reporting the wait after the product had ended it. `check` reports a model that does not say how the step
  ends: `endless-follow` when it goes on for ever, `ambiguous-follow` when another order ends elsewhere.
- **A model can say what comes true again in the end: `eventually "is-released" "lease is Free" within=6`.** From every reachable world, once
  no action marked `fault=#true` happens any more, every way on has to get there in at most 6 steps. `check` reports a way that takes longer, ends
  or runs in a circle, and prints it. No fairness is assumed. A variant can name the rule in its `expect`, and `run --variants` then tests the driver with it.
- **The TLA+ export takes the later of two effects that would change an instance from the same state,** as the exploration always did. TLC took the
  first. Only a model with two such effects on one action exports differently.
- **`statewalk gen` no longer searches again for the path of every scenario.** It reads the path off the exploration it has just made, so
  a large model's scenarios no longer cost the square of its worlds. What it writes is unchanged.
- **Several `statewalk tlc` runs may start at once on a machine that has not fetched tla2tools.jar yet.** They shared one temporary file, so one
  could end with "Could not find file ... .jar.part".

## 1.4.0 (2026-12-25)

- **A model can declare variants of itself: `variant "name" expect="rule" { ... }`.** A variant is the model with a few edits
  (`change`, `remove`, `add`) and names the rule that must then break. It replaces a second model file kept to show that a guard
  matters. An edit that no longer fits the model is an error, so a variant cannot fall behind.
- **`statewalk check --variants` checks the model and that each variant breaks what it names.** Every command that reads a
  model takes `--variant NAME`, and `statewalk expand` prints a model or a variant as plain KDL.

## 1.3.2 (2026-12-25)

- **Can break a script: `check` and `tlc` now write to the user's cache by default, no longer to the current folder.**
  A script that reads `out/<model>` must pass `--out out/<model>` to keep the previous location. The last line of the
  output names the folder. With `--json`, the default paths in `files` and `output` are now absolute. If statewalk
  cannot locate a cache folder, it exits with code 2 unless you specify `--out`.
- **File read and write errors now return exit code 3 instead of aborting the command.** This includes failures
  writing `--out`, `--junit` or `--coverage`, even if scenarios have already failed. When output is writable,
  statewalk reports the error and, with `--json`, returns a `statewalk.error/1` object with `kind` set to `fault`.
- **A machine with no actions and no `terminal` states may now finish in any state.** This applies to `check` and the
  TLA+ export. A model that previously reported a deadlock for this reason may now pass. To detect a lock left held at
  the end, for example, mark its `Free` state `terminal=#true`. Existing terminal declarations still apply.
  (standardbeagle/testwalk#7)
- **The React hook kit now runs pending zero-delay timers scheduled by other timers within the same step.** It
  advances the fake clock in 1 ms increments, up to 50 ms beyond the requested time per step. Other timers due during
  that interval also run, which can change the observed state. Run `vendor.mjs` to update a vendored copy. (#12)
- **Test projects can now call `SeamsAbsence` without setting `StatewalkSeams=true`.** The Statewalk.Seams package now
  copies its assembly to the output of projects with `IsTestProject=true` or `IsTestingPlatformApplication=true`.
  Previously, the documented absence test failed with `FileNotFoundException`. (#8)

## 1.3.1 (2026-12-21)

- **Every `requires` of an action holds.** An action with two or more `requires` lines kept only the last, so a guard
  written in two lines let the action through on states the others excluded, and a model could pass `check` on states
  it meant to rule out. They are now one guard joined with `and` (shown so in `contract` and `export`). An action whose
  `requires` mix `bound=#true` and plain is refused: join them in one `requires`.

## 1.3.0 (2026-12-21)

- **`statewalk run --jobs N`** runs a run's scenarios on N driver processes at once (1 to 64, default 1), each
  started from the `--driver` command and each running one scenario at a time from its own reset. Results, the
  log, JUnit, `--json` and the coverage stay in scenario order, counts and exit codes are those of a serial run,
  and `--jobs 1` is the run as before. `run --json` gains `jobs`. Details in `docs/cli.md`. Two things differ
  from a serial run:
  - with `--refusals`, which scenario tries a given refusal probe depends on timing, so a failing probe can be
    reported on a different scenario from run to run; pass or fail and the coverage do not change;
  - a driver that crashes fails the scenario it was running as an error (exit 3), that scenario is not retried,
    and the other drivers finish the rest.
- **A driver that exits between two requests is a fault, not a crash.** A write to its closed input threw
  instead of becoming the `fault` reply an exit already was.
- **A driver kit for React hooks** (`drivers/react-hooks`, guide in `docs/react-hooks.md`). It runs under Vitest
  with `renderHook`: mount (optionally in StrictMode), rerender, unmount, requests settled in any order, fake
  timers, subscriptions, a virtual-router or react-router harness, and calls on what the hook returns. Each
  observation adds lifetime fields: updates after unmount, resources alive after unmount, duplicate listeners,
  stale responses and effect churn. Not on npm: projects vendor it with `vendor.mjs`. The CLI and model language
  are unchanged.
- **`statewalk tlc` runs TLC as the caller.** Its container ran as root, so after a violation it left
  `<out>/states/` behind owned by root, which the caller could not remove (and a test runner's teardown failed on).
  It now runs with `--user <uid>:<gid>` and keeps TLC's state on the container's own disk (`-metadir /tmp/tlc`).
  (statewalk#6)

## 1.2.0 (2026-12-17)

- **A guard can name the acting instance.** Two instances of one machine that share an action (two threads, two
  polls, two requests) can now differ by which one acts: `requires "self == pA and ..."`, `self != pA`, or
  `self is pA` / `self in (pA, pB)` when the names are instances rather than states. A name that is both still
  reads as the state. Before, `self is pA` was refused (`machine 'Poll' has no state 'pA'`), and the workaround was
  one machine per instance with every action duplicated. (standardbeagle/testwalk#6)
- **Statewalk.Seams: pause points, supported.** A new package for driving race models through real code.
  `Seams.At("point")` is compiled out of every build that does not define `STATEWALK_SEAMS`
  (`-p:StatewalkSeams=true`), so a shipped build carries no seam, not even a disabled check. `SeamControl` parks
  and releases in-process threads by scenario actor (an `AsyncLocal` tag) and says whether an actor parked, ended or
  is blocked (neither within 400 ms), on signals rather than a poll. `SeamDirectory` does the same across processes,
  through files and change events. `SeamsAbsence.Assert` is the test that proves a normal build carries none of it.
  Extracted from the hand-built seams in tman and BeagleTerm.

## 1.1.2 (2026-12-17)

- **First release on nuget.org.** Releases are published through nuget.org trusted publishing; no API key is stored.
  The code is unchanged from 1.1.1.

## 1.1.1 (2026-12-17)

- **A quoted string field value is refused at load.** `field "folder" type="string" initial="'inbox'"` loaded, and its
  value carried the quotes, so every observation differed and every scenario failed at reset. It is now a load error
  that names what to write: `initial="inbox"`.

## 1.1.0 (2026-11-30)

- **Fixtures a build lacks.** A driver's `reset` may answer `unsupported`; the scenario is NOT CHECKED
  (`fixture-unsupported`), naming the reset, never failed.
- **Moves with no surface.** `surface="api"` on a move names the adapters that can perform it. On any other
  adapter it is never sent, and coverage counts it satisfied (`no_surface`).
- **Self guards.** `requires "self is Stopped"` reads the acting instance.
- **Per-move effects.** A `move { }` block holds its own data ops and `effect`s.
- **A clock.** `clock by="P7D"` or `clock to="deadline"` on an environment action; the runner sends it as
  `advance` to a driver whose `hello` lists the `clock` capability.
- The tool rolls forward to a newer .NET runtime when a host has no .NET 10.

## 1.0.0 (2026-11-30)

The first release.

- Lifecycle models in KDL: machines, states (`initial`, `terminal`, `unborn`, `observe-as`), typed fields,
  actions with moves, roles, guards, effects, parameters with domains, reported values, refusal codes,
  controls and `no-route` roles; invariants.
- `check` explores every reachable world and data value within bounds and writes TLA+, a TLC config and a
  Mermaid diagram. `tlc` runs TLC in a container.
- `gen` writes scenarios covering every transition, every pair of transitions, every forbidden attempt and
  every parameter boundary.
- `run` drives scenarios through a driver over JSON lines, compares the product with the model after every
  step, and reports the shortest path that reproduces a mismatch.
- `contract` prints what a product builder or driver author needs.
- `--json` on every command, and stable exit codes (0 pass, 1 failures, 2 input error, 3 fault).
- `Statewalk.DriverKit`, the protocol and a host loop for .NET drivers.
