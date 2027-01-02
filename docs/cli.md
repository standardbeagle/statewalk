# statewalk command line reference

This is the stable surface other tools call (testwalk's models tier runs `check`, `tlc` and `run`). Names,
exit codes and JSON fields below change only with a new schema version (`/2`); a minor release may add a field or a value, never rename or remove one. 1.1 added the `failure.kind` values
`fixture-unsupported` and `no-surface`, the transition and pair status `no_surface`, `transitions.noSurface`
in coverage, the contract's `moves[].effects`, `moves[].surface`, `effects` and `clock`, and the protocol's
`advance` op.

## Install

statewalk ships as a .NET global tool, `Statewalk`, and the driver library as `Statewalk.DriverKit`, both on
nuget.org:

```
dotnet tool install -g Statewalk            # update: dotnet tool update -g Statewalk
dotnet add package Statewalk.DriverKit      # in a .NET driver project
statewalk --version
```

From source: `dotnet pack src/Statewalk -c Release -o ./nupkg`, then
`dotnet tool install -g Statewalk --add-source ./nupkg`.
Installing takes the .NET 10 SDK or later: an older one says that the package's format version is higher than it supports. Running takes the .NET 10
runtime or later. `tlc` also needs docker (it runs TLC in a container, never on the host JVM).

`Statewalk` only names the package to install, and `dotnet tool install` picks it. `Statewalk.<platform>` has code compiled ahead of time, for `win-x64`, `win-arm64`,
`linux-x64`, `linux-arm64`, `linux-musl-x64`, `linux-musl-arm64` (Alpine) and `osx-arm64`. Every other platform gets `Statewalk.any`, which .NET compiles as it runs. They do and print
the same. A feed of your own that mirrors statewalk needs these packages too.

## Commands

| command | does |
|---|---|
| `statewalk check <model.kdl> [--out DIR]` | Validate the model; explore its states (invariants, `eventually`, deadlocks, unreachable moves) and, when it declares data, its data within bounds; write `<name>.tla`, `.cfg`, `.mmd` to DIR. Without `--out` that is a folder of its own in the user's cache (`$XDG_CACHE_HOME` or `~/.cache`, on Windows `%LOCALAPPDATA%`; below it `statewalk/out/<model>-<hash of the model file's path>`), never the current folder; the last line names it. `tlc` does the same. |
| `statewalk tlc <model.kdl> [--out DIR] [--image IMAGE]` | Export and run TLC in a container (default `eclipse-temurin:21-jre`, `--rm --network none`, labelled `tman.run=$TMAN_RUN_ID`). The container gets at most `--memory SIZE` (default `1024m`, at least `256m`), half of it Java's heap; a run that needs more exits 3 and says so. It checks an `eventually` without `within=` as a temporal property, with the fairness the model declares, and names those with `within=`, which it does not check. When something breaks, it runs TLC once more for each rule without a bound, since TLC stops at the first. Its time and memory grow steeply with the number of `fair="strong"` actions times instances: declare it only where weak is too little. |
| `statewalk gen <model.kdl> --out DIR [--combinations N] [--seed N] [--browser-pairs]` | Write `transitions.feature`, `pairs.feature`, `refusals.feature` and, when an action has parameters, `params.feature`, when one has two or more, `combinations.feature` (see "Combined values"), and when a guard is marked `waits=#true`, `waits.feature`, and when a screen or an action declares browser steps, `browser.feature` (see "Browser steps"). A scenario that would end in a state that looks like another one (`observe-as`) goes on until the two differ, after a comment `# goes on, since ...`. |
| `statewalk plan <model.kdl> [<file.feature\|DIR>...] --out FILE [--variant NAME]` | Write scenarios with what has to be seen after every step, for a player without an engine. See "Plans". |
| `statewalk run <model.kdl> <file.feature\|DIR>... --driver "<cmd>" [options]` | Run scenarios against a driver. |
| `statewalk run <model.kdl> [<file.feature\|DIR>...] --binders FILE --binder NAME [options]` | Run as one binder. See "Binders". |
| `statewalk run <model.kdl> [<file.feature\|DIR>...] --binders FILE [options]` | Run a model that names its levels at every one of them. See "Levels". |
| `statewalk run <model.kdl> --binders FILE --page NAME [--checkpoint FILE [--save-checkpoint] --build PATH...]` | Walk one page through the UI, from where the API or a checkpoint gets it. See "Pages". |
| `statewalk run <model.kdl> --variants (--driver "<cmd>" \| --binders FILE --binder NAME)` | Test the driver with the model's variants. See "Testing a driver by variants". |
| `statewalk place <model.kdl> [<coverage.json\|DIR>...] --binders FILE` | Print which binder checks each obligation, and whether a run did. See "Binders". |
| `statewalk serve <model.kdl\|DIR>... (--driver "<cmd>" \| --binders FILE [--binder NAME]) [options]` | Serve every scenario as a test of its own over testwalk's driver protocol. See "Serving scenarios to testwalk". |
| `statewalk spaces <spaces.kdl> [--space NAME] [--estimate] [--out DIR] [options]` | Judge each state space of a project by the kind of evidence it claims, and the rules that span them. See "State spaces". |
| `statewalk explain <model.kdl> <trace.jsonl\|DIR>...` | Say whether executions somebody else drove are ones the model allows. See "Explaining a trace". |
| `statewalk testability <FILE\|DIR>... [--threshold N]` | Say how large each driver is and why the large ones are. See "Large drivers". |
| `statewalk expand <model.kdl> [--variant NAME]` | Print the model, or that variant of it, as plain KDL with no `variant` in it and its browser steps written out. The text loads as a model by itself; comments are not kept. |
| `statewalk contract <model.kdl>` | Print the public contract: per machine, observable states and their observation, data, actions with refusal codes, parameters and controls, roles with no route. |
| `statewalk batch` | Run the commands on stdin one after another in this process. See "Several commands in one process". |
| `statewalk --version` | Version and driver protocol version. |

`run` options:

| option | meaning |
|---|---|
| `--driver "<cmd>"` | Required. The driver command line, run by `/bin/sh -c`, or by `cmd.exe /c` on Windows (quote it). |
| `--adapter NAME` | Adapter the driver should use (`hello` lists them). |
| `--refusals` | After every step, try every forbidden attempt the model names in that world. |
| `--junit FILE` | Write JUnit XML (not checked scenarios are `<skipped>`). |
| `--coverage FILE` | Write the coverage object (the same as `coverage` in `run --json`). |
| `--deadline SECONDS` | Per-request deadline for the driver (default 120). A late reply is a fault. |
| `--jobs N` | Run the scenarios on N driver processes at once, 1 to 64 (default 1). See below. |
| `--no-confirm` | Do not replay a failure: neither to confirm it nor to make it smaller. |
| `--shrink-limit N` | How many times one failure is replayed at most to make it smaller (default 100). 0 only confirms the model's shortest path. See "Smaller failures". Not with `--page` or `--variants`. |
| `--requests N`, `--minutes N` | A budget, with `--driver` only: no scenario starts once that many requests were sent or that much time has gone. The rest is named, in the text and as `notRun`, and is not a failure. The greeting is not counted; replays of a failure are. |
| `--driver-source FILE\|DIR` | Add to the report what `testability` says of this source, with its default threshold. May be given more than once. Not with `--variants`. It never fails the run. |

Every command takes `--json`, but for `serve` and `batch`, and every command that searches a model takes `--memory SIZE` (see "Memory of a search"). An unknown option is a usage error.

### Combined values

`params.feature` tries each value of a parameter with the others at their default. `combinations.feature` finds the fault that needs two values together:
a lower bound at its minimum while the unit is empty, or two limits that are added up.

- Every two values of two parameters of an action are together in at least one scenario of the two files. The values are those of `params.feature`: the bounds,
  the default, every choice.
- At most one value of a scenario is outside its domain, and the refusal its parameter names is expected. Two values inside their domains count as tried only in a scenario
  that is performed, since a refusal would hide what they do together.
- When a parameter decides something in the model, the scenario starts where the model allows the combination. One allowed in no state it reaches is not tried, and is counted.
- A value that may be missing is one the domain has: an empty default, or a choice that stands for it.
- `--combinations N` is the most scenarios for one action (default 200). Those that are performed come first. `--seed N` (default 1) says which of the possible choices is made; the same model,
  budget and seed give the same file.
- `gen` says how many combinations it left out, how many are allowed nowhere, and how many pairs of values the budget did not reach. Raise `--combinations` when that last number is not 0.
- `serve` without `--scenarios` serves these scenarios too, with the default budget and seed. With `--binders` there are none, and the two options are refused.

A failed scenario is made smaller as any other, so its report has only the values that matter.

The number of scenarios `gen` writes, before and after it combined values, for the models in this repository. No action in them has two parameters, so every file is the same,
byte for byte:

| model | before | after |
|---|---|---|
| `samples/order` | 165 | 165 |
| `samples/poll` | 92 | 92 |
| `samples/runners` | 173 | 173 |
| `samples/sign-in` | 44 | 44 |
| `samples/timer` | 95 | 95 |
| `samples/weeks` | 35 | 35 |
| `drivers/react-hooks/sample/use-search` | 107 | 107 |

### Browser steps

A model can say which steps of a browser a screen supports, and only what it says is tried:

```kdl
state "Shown" initial=#true {
    supports "reload" "back" "forward" keeps="filter position"
    unsupported "second-tab" reason="a second tab may start with the whole list"
}
action "place" sends=#true { ... }
action "add" sends=#true { unsupported "twice" "again-after-back" reason="each press adds one more"; ... }
action "filter" sends=#false { ... }
```

Each becomes an action, which a driver is sent as any other (`perform`, with machine, instance, actor and role). **The names are fixed**, so one UI driver can perform them for every app:

| action | the driver | what is checked then |
|---|---|---|
| `reload` | reloads the page | the instance is in the same state, and the fields in `keeps` have their values |
| `back` | goes on to another page, then back | the same |
| `forward` | goes back, then forward | the same |
| `second-tab` | opens the same address in a second tab and goes on there | the same |
| `idle` | lets time pass until nothing is pending (a delayed save) | the same |
| `click-away` | clicks where nothing is | the same |
| `ACTION-twice` | presses twice, the second time before the first is answered; with ACTION's parameters | everything: what ACTION does, once |
| `ACTION-again-after-back` | goes back and sends again with the same values; always right after ACTION | everything: nothing has changed |

- `back` and `forward` end on the screen they started from. A driver that cannot do a step answers `unsupported`, and the scenario is not checked.
- After a step of a state, the fields not in `keeps` and the other records are taken as they are seen, and the run goes on from there. If the model then has no way to do a later step, the
  scenario is not checked, with the kind `browser-step`. Invariants are judged as after any step.
- `gen` writes `browser.feature`: each step once for each state that supports it, and each of the two sends once for each action. The way to a step leaves as many of the fields it keeps as
  possible at another value than they start with, since a list that forgets its filter looks right when none was set. `--browser-pairs` adds `browser-pairs.feature`: each of
  them with every step that can come right before or after it.
- They are no part of the search, so states, transitions, pairs, refusals, `eventually`, the TLA+ module and the state spaces are as without them. Nobody is refused one.
- With `--binders`, only the binder at level `ui` performs them, and `place` has an obligation of the kind `browser` for each.
- `check` lists the states that have neither `supports` nor `unsupported` and the actions without `sends`. That is information and never a failure, and only for a model that declares
  something of this. An `unsupported` in an action needs a reason; in a state it can have one.

`samples/browser` has a shop and a list with faults to put in. The design is in [design/browser-steps.md](design/browser-steps.md).

### Smaller failures

A failed scenario is replayed with fewer steps and simpler values, and the smallest path that still fails is what is printed:

```
FAILED  a busy afternoon  (orders.feature, 0.4 s)
  refused-allowed: the product refused put on c1 as cara (too_many: at most 50), which the model allows
  at: orders.feature:13: Do put on c1 as cara with quantity=93, wrap=ribbon, note=leave it at the door
  smallest path that fails (24 attempts): reset → open on c1 as cara → put on c1 as cara with quantity=51  [reproduced by replaying this path]
```

- Each attempt starts with a `reset` and goes against the real product. It is kept only when it fails in the same way: the same `failure.kind`, action,
  and refusal code, invariant or mismatched instances and fields. The message and the mismatches stay those of the scenario itself.
- A value moves towards its parameter's default. One place is 1 for a number, one position in the list for a choice, and one character for a text.
  Actors and instances stay. A parameter the path does not name has its default.
- A path the model does not allow is never sent.
- "Smallest" means that leaving out any single step, or moving any single value one place, no longer fails. When `--shrink-limit` or a driver fault ends the search
  first, the line reads `shortened path` and says why it may not be the smallest.
- A failure that does not come back when the same path is replayed is reported as `not reproduced`, and is not made smaller.
- The same model, scenario and driver give the same path. A failing scenario takes longer by its attempts; a passing one does not.

### Plans

`plan` writes one JSON file (`statewalk.plan/1`) that a player runs inside a component's test with no statewalk running: `planTests` of `drivers/react-hooks`
is that player ([react-hooks.md](react-hooks.md), "Playing a plan"). A plan proves nothing by itself; what it leaves out is in its `notChecked`.

- Without scenario files it holds what `gen` writes, in an order where a scenario can go on from the end of the one before it (`join`: the steps that lead there, and the first
  of its own steps still to play). It is joined only where the model is in the same state with the same data, and only steps whose transitions, pairs, values and combined values
  earlier scenarios showed are left out. `needs` are those scenarios by number: when one of them did not pass, the scenario has to be played whole. A step into a state
  that looks like another one counts as shown only together with the steps after it that tell the two apart. The scenarios you name are kept in their order and played whole.
- `requests` are the driver protocol's `perform` and `advance`, without `id` and `expect`. `looks` are what every instance has to show, in the order of `instances`. A step names one of each
  by number (`do`, `see`), and `start` is the look after a reset.
- `notChecked` lists each thing the plan cannot check as `{ what, why, count?, scenarios? }`: scenarios that need a refusal or a wait, roles, the model's levels, and every field whose value
  only a run can know (it follows from what a driver reports, or is compared within a tolerance). Such a field is under `open` in the looks it is unknown in.
- With `--json` the command answers `statewalk.planned/1`: `path`, `scenarios`, `walks` (how many of them start from a reset) and `notChecked`.

### What a result proves

A model says what it is for on its `model` node, and every command reports it, in its text and as `kind` in `--json`:

```kdl
model "order" kind="application"     // the same as no kind
model "lease-idea" kind="concept"
```

| kind | command | proves |
|---|---|---|
| `application` | `check`, `tlc` | The model is sound. No application code ran, so nothing is known of the application. |
| `application` | `run`, `serve` | The application does what the model says in the scenarios that passed, as far as the driver runs the application's real code. |
| `concept` | any, `run` with an abstract driver too | The design is sound. Never anything about the application. |

- A model without a `kind` is an `application` model: one that nobody has sorted is not taken for one that needs no driver. Any other word is a model error (exit 2).
- A variant, and what `expand` prints, has the kind of its model.
- The kind changes no verdict and no exit code here, and statewalk cannot see whether a driver runs the real code. To fail an application model that no
  driver runs is the job of testwalk's models tier.
- `run --junit` writes the kind as a property of each suite (`<property name="kind" value="concept"/>`). testwalk's driver protocol has no word for it: `serve` names each concept
  model on stderr, and its scenarios are still listed as tests, so do not serve one in a tier that counts as testing the application.

### State spaces

A project has several state spaces, and what is known of each differs in kind. `spaces.kdl` lists them, each with the kind it claims, and `statewalk spaces spaces.kdl` holds each
to that claim. The reasons are in [design/state-spaces.md](design/state-spaces.md); `samples/spaces` has one of every kind.

```kdl
space "shelf" model="shelf.kdl" evidence="complete" driver="python3 shop_driver.py" covers="two orders, their returns and the shelf"
space "orders" model="orders.kdl" evidence="fuzzed" driver="python3 shop_driver.py" seed=1 requests=6000 covers="eight orders at a time"
space "amounts" model="amounts.kdl" evidence="proved" driver="python3 shop_driver.py" covers="orders of any size"
space "shelf-idea" model="shelf-idea.kdl" evidence="concept" covers="who gets the last piece"
```

| evidence | passes when |
|---|---|
| `complete` | the exploration came to its end, and every move, every refusal and every wait in every state was driven (a wait counts as a refusal). One that is cut off, or left anything out, fails |
| `partial` | every move, pair and kind of refusal was driven once, or the paths of a scout were (below), and the product did not differ. The report says what was left out |
| `fuzzed` | seeded random walks were driven and the product did not differ. It never says more than that: "found nothing, which is not complete" |
| `proved` | the invariants are inductive, for every value of a parameter and every length of path (needs docker: Apalache, `ghcr.io/apalache-mc/apalache:v0.63.0`, `--image` for another). It is about the model and its invariants, not an `eventually`; with a `driver`, walks are driven too |
| `concept` | the concept model holds, as far as it was explored. It has no driver and never counts as testing the application |

- `model`, `evidence` and `covers` are required. Paths of models are relative to the file; a driver's command runs in the folder statewalk was started in.
- A `complete`, `partial` or `fuzzed` space without a `driver` is undriven, and fails. A `concept` space needs a model with `kind="concept"`, and no other space takes one (exit 2).
- `requests=` and `minutes=` are its budget (default for walks: 5,000 requests). `seed=` (default 1) and `steps=` (default 30) are for walks. A run with a budget in requests is the same every time.
- A run ends at the first failure. A failing walk is found again with `--space NAME --seed N --walk K`, as the report says, and is written to DIR as a scenario file that `run` takes.
- `--estimate` runs nothing. It says how many states, moves, refusals and requests each space has, or "more than" where it was cut off, which kind would fit, and how the space
  could be split. The kind in the file is never changed, and an estimate always exits 0 unless the file or a model has an error.
- With `--space NAME`, `--seed`, `--walk`, `--requests`, `--minutes` and `--driver` take the place of what the file says. The rules that span spaces are then not judged, and the report says so.
- The report goes by kind and has no total over the kinds.

**A scout.** A small concept model picks short paths worth the product's time: where a variant breaks a rule, where a rule would break if a refusal were not made, where one step forbids another,
where states look alike and allow different things, and the farthest states. They are run in that order of reasons, in turn, and are also in `NAME.scout.feature`:

```kdl
space "thorny-orders" model="orders.kdl" evidence="partial" driver="python3 shop_driver.py" requests=3000 fuzz=25 covers="orders where the shelf runs out" {
    scout "shelf-idea" {
        step "Buyer.take" { do "Order.place" with="units={n}"; }     // {n}: the scout's own parameter
        step "Buyer.leave" { do "Order.pay"; do "Order.pack"; do "Order.ship"; }
        step "Buyer.thinks"                                          // the scout's own: nothing is sent
        instance "b1" "o1"
    }
}
```

A step or instance that has the same name in both models needs no line. A path that has no counterpart in the driven model is reported and not run. `fuzz=` (default 25) is the percentage of the
budget kept for walks over the whole driven model.

**A rule that spans spaces** is an invariant of one of them, its home, that has the parts of every flow the rule needs:

```kdl
rule "shelf-is-real" home="shelf" {
    spans "orders" "returns"
    state "Order.Paid" as="Placed"       // a state of a spanned space, and what the home takes it for
}
```

It fails without a home; when the home does not hold, was cut off, or is only `partial` or `fuzzed`; when it reads what no spanned space has; when a spanned space allows a move the home does not, or
one with another result, whatever the records only the home has are doing (they have drifted); when a flow has no step in the home that is its alone; and when for one of the flows no variant of
the home changes such a step and breaks the rule. Until a driven scenario of the home has gone
through every flow with the rule judged on what the product showed, the report says it holds for the model only.

### Variants

`--variant NAME` on any command that reads a model means that variant of it: the model with the edits of its
`variant "NAME"` node, called `<model>-NAME` (README, "Variants"). `statewalk check <model.kdl> --variants` checks the model
and then every variant it declares. A variant passes when every rule its `expect` names breaks in it; the exit code is 1 when one does
not, or when the model itself fails. A variant that no longer fits its model is a model error (exit code 2) in every command.

### Levels

The normal way to use an application model: it runs through each level of the application, and a fault is traced to the level where it first shows.
The model names the levels it has to run at, and the binder file has a binder for each:

```kdl
levels "classes" "api" "ui"          // in the model
```

```kdl
binder "classes" driver="dotnet out/Orders.Driver.dll classes" { performs "Order.*"; observes "Order"; }
binder "api" driver="dotnet out/Orders.Driver.dll api" { performs "Order.*"; observes "Order"; }
binder "browser" level="ui" driver="node test/ui-driver.mjs" { performs "Order.*"; observes "Order"; }
```

- `levels` takes `classes`, `api` and `ui`, in any order; they run in this one. A `concept` model has no levels.
- A binder or `configuration` is at the level its `level=` says, else at the one it is called like. A level without one, two that name the same level, and
  a `place` rule are input errors (exit 2). A binder at no level the model names is never asked for anything, and a warning says so.
- What each level is asked for:

  | level | |
  |---|---|
  | `classes`, `api` | every transition, pair of transitions, refusal, parameter value, wait and invariant |
  | `ui` | every transition and every refusal once, and the parameter values that are refused |

- `run --binders FILE` without `--binder` runs them all, lowest first, and goes on after one that fails. With scenario files, each level runs those its binder
  can. With `--binder NAME` it runs that level alone.
- For each level it prints what was checked and lists the rest as `not checked` or `not bindable` with the reason: the model gives the role no
  route or the move no surface there, no binder performs the action, or the driver answered `unsupported`, with the message it gave.
- A level is `pass`, `fail`, `error` (its driver faulted) or `incomplete`: something that can be done there was not (`no run did it`), or nothing at all could
  be checked, and no scenario files were named. `incomplete` exits 1. What a level cannot reach, or its driver answered `unsupported`, is reported and fails nothing.
- `--coverage FILE` holds all levels. `place` reads it, or one file for each level, and exits 1 unless every level passed. There a level with no run is `incomplete`.
- `gen` and `serve` without `--binder` take the scenarios of every level.
- A run with `--driver` counts for no level, and says so.

### Pages

To work on one page of the application, without walking the whole flow to it through the UI each time. The model says which states a page starts from and which actions belong to it:

```kdl
page "my-order" {
    starts "Order.Draft" "Order.Rejected"
    actions "Order.submit" "Order.revise" "Order.cancel"
}
```

`statewalk run order.kdl --binders binders.kdl --page my-order` then does this:

1. **Getting there.** For each record and each state in `starts`, the binder at level `api` performs the shortest way from a reset to a state of the whole product that has it.
2. **Arriving.** The API reads the product and it is compared with the model. A difference fails the scenario with `page-not-reached`, and nothing is pressed.
3. **On the page.** The binder at level `ui` does every move of the page's actions once, and the refusals a user can see. It goes on as far as those actions lead.
4. **Leaving.** The API reads the product again. A page that looks right and saved something else fails with `page-saved-wrong`.

- The model names both levels, and each has one binder, not a `configuration`. The two share a product, so the UI's driver has to be told which: what the API's `bind` nodes
  give (a session, an id) goes to those of the UI that need it (see "Configurations"). `samples/order/binders.kdl` shows it.
- `starts` takes `Machine.State`, and `actions` takes `Machine.action` or `Machine.*`. A variant of the model has no pages.
- A move of the page that none of its starts leads to is listed as `not bindable`. The run exits 1 when it failed or something that can be done on the page was not.
- It takes no scenario files, and of the options of `run` it takes `--binders`, `--junit`, `--deadline`, `--no-confirm` and `--json`. A binder file with casts or rows is a usage error.
- It counts for no level and writes no coverage. The run at every level still walks the flows through the UI from start to finish, and belongs before a merge.

**Checkpoints.** `--checkpoint FILE --save-checkpoint --build PATH` walks through the API as above, and has its driver save each state the page starts from. After that
`--checkpoint FILE --build PATH` restores them in place of step 1; steps 2 to 4 stay the same. `--build` names what the application is built to (a file or folder, may be given more
than once), and is required, since a checkpoint counts for one build.

- The file is refused (exit 2), and what changed is named, when the model, the `api` binder, the content of a `--build` path or the driver's `dataFormat` is another than it was made
  from, or when the file is not as a run wrote it. Make it again with `--save-checkpoint`.
- It is written only when the product was in the right state at every start.
- It holds the product's data as the driver saved it. Treat it as that data, and keep it out of the repository.

### Binders

Without levels, each obligation is checked once, where that is cheapest. A binder file names the ways into the product, cheapest first ([design](design/binders.md)):

```kdl
binder "domain" driver="dotnet out/Orders.Domain.dll" { performs "Order.*"; observes "Order"; }
binder "api" driver="node test/api-driver.mjs" adapter="http" { performs "Order.*" "Claim.*"; observes "Order" "Claim"; }
place "refusal" reason="role" at="api"
```

- `performs` takes `Machine.action` or `Machine.*`, `observes` takes machines. A name the model does not have is an input error (exit 2).
- `place KIND at=BINDER` starts the search for a place at that binder. KIND is `transition`, `refusal`, `param` or `invariant`; a
  refusal also takes `reason=` (`state`, `guard`, `role`) and `code=`. A rule that decides nothing gets a warning from `place`.
- `run --binder NAME` starts that binder's `driver` with its `adapter` (so it takes neither option). Without scenario files it runs what is
  placed there. With files it runs the scenarios whose steps the binder performs and names the others (`leftOut` in `--json`).
  It observes only the machines the binder observes, and judges only the invariants that read no other. `unsupported` to a step the binder declares is
  an `error` (exit 3). The JUnit suite is named `<model>@<binder>`.
- `gen --binders FILE --binder NAME` writes the scenarios of such a run as `binder-NAME.feature`.
- `place` reads the `--coverage` files of binder runs (or folders of them) and exits 0 whatever is not checked, 1 only when the
  exploration was truncated or, for a model with levels, one of them did not pass. Files of another version of the model, of an unknown binder, or of a binder whose driver, adapter, `performs` or
  `observes` has changed since are left out with a warning. Where the product disagreed with the model at any binder, the obligation is not checked.

An action that follows others (`follows=#true`) is nobody's to perform: `performs "Machine.*"` leaves it out, and naming it is an input error.
Its transitions go to a binder that performs the step it follows and observes everything that changes.

#### Configurations

New, and may still change in a minor release, like `given`, `gives`, `cast` and `row` in the driver protocol.

```kdl
binder "domain" driver="python3 weeks_driver.py domain" {
    performs "Week.*"
    observes "Week"
    bind "reset" { gives "actor.session" "Week.store" "Notice.store"; }
    bind "Week.*" { needs "actor.session"; }
}
binder "page" driver="python3 weeks_driver.py page" {
    performs "Week.approve"
    observes "Week"
    bind "Week.approve" { needs "actor.session" "self.store"; }
    bind "Week" { needs "self.store"; }
}
binder "inbox" driver="python3 weeks_driver.py inbox" { observes "Notice"; bind "Notice" { needs "self.store"; }; }

configuration "mixed" { use "page" "Week.approve"; use "domain"; use "inbox"; }

cast "bob" "team-lead" "owner"
data "weeks.json"
```

- **`configuration`** makes one binder of several. Each step goes to the first `use` that serves it, each look to the first that observes the machine.
  `use` takes the actions it serves there; without any, all its binder performs. An action named where a `use` before it serves it already is an
  input error. Run it by its name: `--binder mixed`.
- What a configuration showed counts for it alone. `place` lists every obligation once for each configuration, and binders that are part of one are not
  listed by themselves. `place` rules are for binders on their own.
- **`bind`** says what a step, a look at a machine, or the reset needs and gives. A value belongs to who acts (`actor.session`), to the record acted
  on (`self.id`) or to the one a param names (`on.id`). A reset gives values of `actor` or of a machine, one for each of its records.
  Pass on ids, sessions and tokens only. What a record should hold comes from the model, and a look gives nothing.
- A step that needs what nothing before it gave, on any path of the model, is an input error (exit 2) before a driver starts, with the path.
  A record that is not created yet is looked at without its values: `given` lacks them, and the driver answers with the unborn state. The
  action that creates it gives them, or a later one does. `bind "Week.create"` stands in place of `bind "Week.*"` for that action; the two are not added up.
- **`cast`** says who of the product's people play an actor. **`data`** names a JSON list of objects beside the binders file. Every player and every row
  runs at least once, and so does every two of them together. The run says how many more combinations it leaves out.
- In a row, `"w1.hours": 0` is what a record starts with and `"Week.submit.hours": 0` a param's default, so the model says what follows from them.
  Any name without a dot is the driver's alone. One with a dot that is no field and no param of the model is an input error.
- An obligation counts as checked when every pass that has it saw it come out. What the product did wrong in something only a row asks about is told
  apart, and so is a pass that no scenario runs with.
- `run --variants` takes the first player of each cast and no row. `serve` runs no casts and rows: a file with any is a usage error.

### Testing a driver by variants

`statewalk run <model.kdl> --variants` with `--driver` (and `--adapter`), or with `--binders` and `--binder`, asks whether the driver would
notice. The product is right and each variant is wrong on purpose. For every rule a variant's `expect` names, statewalk takes the
shortest path to where it breaks, up to the first step where the variant and the model differ in something the driver observes, and runs it twice:

1. as the model has it, which must pass;
2. as the variant has it, which the driver must report as a mismatch.

| outcome | means |
|---|---|
| `pass` | the driver told the variant from the product |
| `fail`, kind `blind` | the path passed both ways: the driver repeats what is expected of it, or leaves out what differs |
| `fail`, any other kind | the path failed as the model has it, so nothing is known of the variant: the product or the driver is wrong |
| `not_checked` | the driver cannot be asked, with the reason; the kind is `not-testable`, or what stopped the path as the model has it (`unsupported`) |
| `error` | the driver failed |

Not testable is, for example, a step the binder never gets to, a difference only in a machine it does not observe, an action or instance the
variant adds, an action it gives other parameters, a guard marked `bound=#true`, a difference that is there from the
start, and a variant that changes only the rule. For `deadlock`, when nothing differs on the way, the difference is the step out that the
model has and the variant lacks. A difference in data that what the product reports, or the field's tolerance, can hide is not checked when it was not seen. It takes `--junit`, `--deadline` and `--json` (`statewalk.run/1` without
`coverage`; a scenario is named `variant NAME: rule`). The driver is always asked for the model, never for a variant's name. A model
without variants starts no driver and exits 0.

Where the two part at an environment step that only the variant has there, nobody can ask the product to refuse it. A driver with the `ready` capability can show the
difference all the same. The path runs as the model has it, and the variant counts as seen when the driver lists that action in its `readyActions` and does not report it as
ready at the end of the path. Any other driver gets `not_checked`.

### `run --jobs N`

`run` starts N copies of the `--driver` command (never more than there are scenarios) and sends each one
`hello`. Each driver then takes the next scenario not yet started and runs it from its own reset, one scenario
at a time. Every driver must therefore stand alone: its own working directory, data and ports, so that two
resets in two processes cannot see each other. One process per driver is the unit; statewalk never shares a
driver between scenarios that run at the same time.

- **Output is in scenario order.** A scenario's log lines, the results, JUnit, `--json` and the coverage come
  out in the order of the scenario files and the scenarios in them, never the order they finished in. A
  scenario's lines are held until every scenario before it has been written, so progress arrives in bursts.
  With `--jobs 1` (the default) nothing changes: one driver, its lines as they happen.
- **Counts and exit codes are the same** as a serial run of the same scenarios, and `--deadline` is still per
  request.
- **A driver fault stays with its scenario.** A driver whose process exits fails the scenario it was running
  as an `error` (exit 3) and takes no more scenarios while another driver is alive; stderr names the driver
  and the scenario. Nothing is retried. When the last driver has exited, each scenario left reports the
  fault, as in a serial run.
- **Driver stderr** is prefixed `[driver K]` (`[driver]` with one driver), and the first driver's `hello` is
  the one reported. A refused `hello` from any of them is a fault (exit 3) before any scenario runs.
- **`--refusals`** still tries each forbidden attempt once per reachable world per run: the drivers share one
  ledger. Which scenario tries it depends on which got to that world first, so with more than one driver a
  refusal failure can be reported on a different scenario from one run to the next. The coverage is the same.

### Serving scenarios to testwalk

`statewalk serve` is a driver for [testwalk](https://github.com/standardbeagle/testwalk): it speaks testwalk's driver protocol on stdin and
stdout, so each scenario is a test that testwalk lists, picks with `--select`, orders by history, tells about the moment it fails,
runs again alone, and leaves out with `--resume` when it has passed already.

```kdl
tier "orders" {
  driver-command "statewalk" "serve" "models" "--driver" "dotnet out/Orders.Driver.dll" "--build" "out"
}
```

| option | meaning |
|---|---|
| `--driver`, `--adapter`, `--binders`, `--binder`, `--deadline`, `--no-confirm`, `--shrink-limit` | As for `run`. A binder belongs to one model. |
| `--scenarios FILE\|DIR` | Serve these scenario files, not the ones `gen` would write. May be repeated; for one model. Those a binder cannot perform or see are left out and named on stderr. |
| `--build PATH` | A file or folder the driver is built to; may be repeated. It becomes part of each test's `inputs`; links in it are followed. |
| `--refusals` | As for `run`, but each scenario tries every forbidden attempt on its way. `run` tries each once per run. |
| `--parallel` | Several drivers may run at once, as with `run --jobs`: testwalk then starts one `serve` for each batch, and a model with more than 50 scenarios can be shared out. |
| `--only ID` | Run that one scenario, print what happened and exit as `run` does. A failure's `repro` is this command. |

- **An id is `<model>/<file>/<scenario>`** (`<model>@<binder>/...` for a binder). A test's `group`, which testwalk never splits, is its
  model, and with `--parallel` a part of the model of up to 50 scenarios. Two scenarios of one id are an error of the list.
- **`inputs` is a digest** of the expanded model, the scenario's steps, the driver command, adapter and binder, `--refusals`, statewalk's version
  and what `--build` names. Comments and layout of the model do not count. Without `--build`, a new build of the driver is not noticed here.
- **Outcomes:** a scenario that is not checked is a `skip`, and so is one with an expected refusal or wait that the driver could not attempt.
  With `--refusals`, an attempt of its own that the driver cannot make is named on stderr. When the driver fails, the scenario is a `fail` whose message begins with
  `not judged, the driver failed`, because the protocol has no word for it. A driver that does not start or refuses `hello` is an `error`.
- **One driver process is up at a time.** It is kept for the scenarios of one model, and replaced for the next model or after a fault.
- **How a driver ends counts here too** ("Driver protocol"). When it was replaced during a `run` request, the `done` of that request has `exitCode` 3, unless a scenario failed. When it ends with
  `serve` itself, no reply is left to say so, and `serve` exits 3. Both are written to stderr, and no scenario's outcome changes. `--only` exits 3.
- It writes no coverage: a run may be cut into several processes, or leave out what has passed. Use `run --coverage` for `place`.

### Explaining a trace

`statewalk explain` checks an execution that something else drove: an existing test, a person, the product in use. The product or its
test harness writes what happened as JSON lines, and statewalk looks for a path of the model that fits.

```json
{"sees": ["Order.*", "Order"], "name": "approve an order"}
{"action": "submit", "id": "o-17", "actor": "cara", "begin": 3, "end": 7}
{"action": "approve", "id": "o-17", "role": "customer", "begin": 8, "end": 9, "outcome": "refused", "code": "not_yours"}
{"state": "Submitted", "machine": "Order", "id": "o-17", "at": 10}
{"states": [{"machine": "Order", "id": "o-17", "state": "Approved"}, {"machine": "Order", "id": "o-18", "state": "Draft"}], "at": 16}
```

- **A line with `sees` begins a trace.** It names the actions whose every use is in the trace (`Machine.action`, `Machine.*`) and the machines whose
  states are. Any other action may have happened between two events, up to `--unseen N` in a row (default 5). A file may hold several traces.
- **An action** has an `id`, an `actor` of the model or a `role`, `args`, and `reported` values, all optional; what is left out is not judged. A refusal
  without a role or a value is explained by any role or value the model refuses there.
  `outcome` is `done` (the default), `refused`, with the `code` if there was one, or `unknown` when the reply was lost: it may then have
  happened at any time since, or never. `machine` tells two actions of one name apart.
- **A state** is the model's name for it or its `observe-as`, with `fields` if they were read. `states` is what was seen at one moment;
  with several of one machine, each has its id.
- **Time** is a number: `at`, or `begin` and `end`. One event is before another only when it ended before the other began; otherwise every order
  is tried. Without times, the lines are in order.
- **An `id`** is the product's own. It takes a free instance of its machine, and one that is an instance's name is that instance. A text field in which the
  model has an instance's name (`$instance`) has the product's id there. The path starts where the model starts.
- **More ids than instances:** as many as fit are judged together, in the order they come up. Rules that count over that machine or name one of
  its instances are listed as not judged, and what one group did to another is not considered. A group that is not explained counts only when the ids are independent; when an action changes something they share,
  or depends on how many there are, the trace is not judged. With two such machines it is not judged either. A model with more instances avoids both.
- `note` is free text. Any other property is an error.

| outcome | means |
|---|---|
| explained | Some order of the events, with unseen steps, is a path of the model. |
| broken | What was seen at one moment breaks an invariant, whatever the unseen rest was. The exit code is 1. |
| not explained | No such path was found. The longest part the model has is printed, with the events that could come next and why each does not fit. |
| not judged | Which ids belong together cannot be told, or some of them cannot be judged without the others; the reason is printed. |
| empty | The trace has no event. |

*Not explained* is neither a pass nor a failure and leaves the exit code at 0: the model may be too narrow, an event may be missing, or the product may be
wrong. The search of one trace visits at most `--limit N` places (default 200,000), and says so when it gives up.
A rule with too many instances to try out is listed as not judged.

### Large drivers

A large driver is a finding about the application, not a fault of the driver. Where the application's state is explicit, a driver is one call for an action and
one read for a look. Where it is implicit, the driver does the rest, and its size shows how hard the application is to test.

```
$ statewalk testability tests/Drivers
123 drivers, median 124 lines, 13 over 200
...
FollowDriver: 318 lines (tests/Drivers/Follow/FollowDriver.cs:33)
  state it had to work out:
    _started: remembered from what the driver did, and observe answers from it (line 79)
    ObserveAsync: observe puts the state together under 35 conditions (lines 283, 288, ...)
  timing it had to control:
    StartAgentAsync: Advance (line 82)
```

`--threshold N` changes what counts as large: more than N lines, 200 by default. The exit code is 0 whatever is found.

| reason | the driver | what the application lacks |
|---|---|---|
| state it had to work out | sets a field when it acts and answers observe from it, or puts the observed state together under three or more conditions | a state it says by name |
| timing it had to control | sleeps, polls, waits with a time limit, holds a thread at a point, or moves a fake clock outside `advance` | an event or an answer that says when it is done |
| setup it had to fake | plays an interface of the application, uses a fake, mock or stub, or writes files, SQL, environment variables or private members | a direct way into the state |

**What to do about it.** Do not shorten the driver: with the same work moved into helpers it looks better, and the application is as hard to test as before.
For each place the application should take over:

1. Look in the application's project for an open task about it.
2. If there is none, open one of its own: make this state explicit, and give it a direct way in. Name the driver, the member and the lines.
3. When it is done, take out of the driver what the application now does.

**How it reads the source**

- In C#, a driver is a class with a `Perform` and an `Observe` method (or `...Async`), whatever its interface is called, or a class that inherits from one. A file may hold several, and a partial class is
  one. Its size is the lines from its declaration to its closing brace, blank lines and comments included.
- In Python, JavaScript and TypeScript, a file that names both `perform` and `observe` is one driver, and all its lines count. State is not judged there.
- In a folder, `bin`, `obj`, `node_modules`, links and folders that begin with a dot are left out. When no driver is found, that is a usage error (exit 2).
- The places are signs found in the text; nothing is compiled. One can be harmless, and a large driver without any is listed as such.
- What a driver moved into classes of its own is not in its size. Shared helpers that host or fake the application say the same about it.

### Several commands in one process

Nearly all the time of a small `check` is the start of the program. `statewalk batch` starts once and runs one command after another. Each line of stdin is a command line:

```json
{"args":["check","models/order.kdl","--json","--out","dir"]}
```

and is answered with one line on stdout:

```json
{"schema":"statewalk.batch/1","exitCode":0,"stdout":"…","stderr":"…"}
```

- `args` is what follows `statewalk` on a command line. `exitCode`, `stdout` and `stderr` are what that command gives as a process of its own. Both directions are UTF-8, also on Windows, where a command by itself writes in the
  code page of the console.
- The next line is read only when the one before it is answered, and no command affects the next. At the end of stdin it exits 0.
- A usage, model or fault error is an answer with its exit code, and the process goes on. So is a line that is not such an object: exit 2.
- `run`, `tlc`, `serve`, `spaces` and `batch` itself are answered with exit 2 and a message that names `batch`. Run them as processes of their own.
- When the process ends without an answer (a stack overflow, no memory left), the command it was given last is the one that ended it. Run that one again by itself.
- Relative paths start at the folder `batch` was started in.
- `--memory` bounds the whole process, as always. What earlier commands left is collected first, so it does not count. A command over its bound is answered with exit 4, and the next one runs.
- A statewalk without it answers `unknown command 'batch'` and exits 2.

[performance.md](performance.md#many-small-checks) has what it saves.

## Memory of a search

The state limit of 200,000 does not bound what a search holds: every step is kept, and with parameters that decide, one state can have thousands. So every
command that searches a model also has a bound in bytes, which the search looks at after every step: `check`, `gen`, `plan`, `run`, `place`, `serve`, `spaces` and `explain`.
All take `--memory` the same way.

- `--memory SIZE` sets it, as `512m` or `2g`: the most the process may hold while it searches, its own few megabytes and what it found in earlier searches included.
- Without it, the bound is half of the memory that is free when the command starts, or a sixteenth of all there is when that is more. The limits of a container count.
  The other half is for what comes after the search. A SIZE near all there is leaves no room for that, and the command can still run out of memory.
- Past the bound the command ends with exit 4 and one message on stderr that names the model, the bound and the states reached, with `--json` also a `statewalk.error/1` of kind `memory`. It says
  nothing about the model, and a search that ends before the command's first output leaves no files.
- All searches of a command share it: those of the variants of `check --variants`, of each binder, of each space. The report on the model itself is printed before its variants are searched,
  and its files are written.
- `run` explores the model before it starts a driver, so one that is too large ends before any scenario runs. `spaces` explores each space when its turn comes: the ones before it were driven by then,
  and there is no report on them.
- `serve` ends without a reply to the request that needed the search. The runner sees a driver that exited, and the message is on stderr.
- `tlc` leaves the search to TLC. Its `--memory` is the limit of the container, and a TLC that needs more is exit 3.

## Exit codes

| code | meaning |
|---|---|
| 0 | Pass: no violation, every scenario passed or was not checked, TLC found nothing. |
| 1 | Failures: a model violation or deadlock, a truncated exploration, a failed scenario, a level nothing ran at or that was not run through, a TLC finding. A run with failures and driver faults together exits 1. |
| 2 | Input error: the model does not load or validate, a scenario is invalid (`run` validates every scenario before it starts the driver), a missing file, a bad option. |
| 3 | Fault: the driver could not start, refused `hello`, faulted on a scenario, answered `bye` with a fault or exited with a code other than 0; TLC or docker could not run or did not complete; a file or folder could not be read or written (a full disk, an unwritable `--out`, `--junit` or `--coverage`), also when scenarios failed before it. Never a verdict on the product. |
| 4 | A search needs more memory than its bound (`--memory`, see "Memory of a search"). Never a verdict on the model. |
| 130, 143 | Stopped by SIGINT or SIGTERM before it finished. With `--json` no object is printed. |

`run`, `serve` and `tlc` first end what they started. A driver gets the end of its input (it shuts down as on `bye`) and 5 seconds, then it and
its child processes get SIGTERM and 2 seconds, then SIGKILL (without Linux's `/proc` they are killed at once). `tlc` passes SIGTERM on to its container. A second signal ends statewalk at once, and
after 15 seconds it exits in any case.

## Status in the terminal

`check`, `run` and `tlc` tell the terminal what they are doing ([OSC 7501](https://www.superlogical.com/rex/docs/build/program-status)) once they have
run for a second: `working` (`check` with the states explored, `run` with the scenarios finished), then `done` with the result, `error` when the command itself
or the driver failed, or `idle` when a `run` or `tlc` was stopped. A violation or a failed scenario is a result, so it is `done`. The reports go to `/dev/tty`,
and only when standard output is a terminal: a pipe, a file or a CI log never holds one.

statewalk takes `OSC7577_TOKEN`, a secret the terminal gives to the program it starts, out of the environment of drivers and of docker.

## JSON output

With `--json` a command prints exactly one JSON object on stdout; progress goes to stderr. Every object
carries `schema` (`statewalk.<command>/1`), and the command objects carry `ok` (exit code 0) and
`exitCode`. Fields that do not apply are `null`, never left out.

Every command that reads a model reports its `kind`, `application` or `concept` ("What a result proves"), beside `model`. In
`statewalk.error/1` the `kind` is that of the error, so look at `schema` first.

### Errors: `statewalk.error/1`

Any command that ends with exit 2, 3 or 4 before it can report its own object prints:

```json
{ "schema": "statewalk.error/1", "exitCode": 2, "kind": "model", "message": "…", "problems": ["…"] }
```

`kind` is `model`, `scenarios`, `trace`, `usage`, `fault` or `memory` (exit 4). A file or folder that could not be read or written, on a full
disk for example, is a `fault` (exit 3); an input file that does not exist is `usage` (exit 2). `problems` lists every validation problem at once.

### `statewalk.check/1`

```json
{
  "schema": "statewalk.check/1", "ok": true, "exitCode": 0, "model": "timer", "kind": "application",
  "counts": { "machines": 1, "instances": 2, "actions": 4, "invariants": 2, "dataFields": 4 },
  "states": 8, "steps": 28, "truncated": false,
  "data": { "states": 47, "steps": 366, "outOfBound": 12, "truncated": false },
  "targets": { "transitions": 10, "pairs": 64, "refusals": 12, "params": 13 },
  "warnings": ["no reachable state enables …"],
  "violations": [
    { "kind": "invariant", "rule": "day-cap", "instance": "e1", "state": "e1=Stopped …; e1.minutes=2160 …",
      "path": ["start e1 by olive", "stop e1 by olive with elapsed=2880"] }
  ],
  "files": ["/home/you/.cache/statewalk/out/timer-1f0c9a3e/timer.tla", "…/timer.cfg", "…/timer.mmd"]
}
```

`data` is `null` for a model with no fields, and for one whose guards or cases read them: its `states` hold them. `violations[].kind` is `invariant`, `deadlock`, `eventually`, `view` (an instance is in none or in several of the states that are views), `range` (a field left its `min` to `max`), `none` (something is read of the record a reference names, and it names none),
`endless-follow` or `ambiguous-follow` (the model does not say how a step ends, see `follows=#true`);
`instance` names the instance for a machine invariant and is `null` otherwise; `path` is the shortest
path from the initial world. For `eventually`, `state` is a world from which the rule may not come true in time, `path` the way there, `way` the
steps on from it that show it, and `why` says what is wrong with them. No other kind has `way` and `why`.

A model with an `eventually` without `within=` has `assumed`, which its result relies on and nothing tests: `{ "eventually": [names], "strong": ["Consumer.lock"], "weak": ["Consumer.look"] }`, the
actions with that fairness. It is also assumed that something goes on as long as any step but a fault can. Each object in `variants` has its own. In the text output the line begins with `assumed for`.
Where data decides nothing, `files` then ends with `<name>_control.tla` and `.cfg`, the model without its data, which has these rules.

A model that declares browser steps has `browser`: `steps`, each step that is generated (`"Order.reload in Addressed"`, `"Order.place-twice"`), `silentStates` and `silentActions`, those that do not say.
For others the field is left out.

A model that names its levels has them in `levels`, here and in `statewalk.contract/1`; for others the field is left out.

With `--variants`, `variants` holds one object per variant: `name`, `model` (the expanded model's name), `ok`, `expect`, `missing`
(expected and not broken), `alsoBreaks`, `states`, `truncated` and `violations` (as above). Without it there is no `variants`.

### `statewalk.expand/1`

`ok`, `exitCode`, `model`, `kind`, `variant` (null for the model itself) and `text`, the KDL.

### `statewalk.tlc/1`

```json
{
  "schema": "statewalk.tlc/1", "ok": true, "exitCode": 0, "model": "timer", "kind": "application",
  "completed": true, "tlcExitCode": 0, "statesGenerated": 448, "distinctStates": 47,
  "notJudged": [],
  "findings": [ { "kind": "invariant", "rule": "Inv_day_cap", "backTo": null, "trace": [ { "number": 1, "action": "Initial predicate", "values": { "st_e1": "\"Absent\"" } } ] } ],
  "output": "/home/you/.cache/statewalk/out/timer-1f0c9a3e/tlc.out"
}
```

`distinctStates` equals `check`'s `data.states` (or `states` with no data). `completed: false` exits 3.
A finding of kind `eventually` has the rule as `Ev_<name>`, and `backTo`: the number of the state its trace goes back to for ever, or 0 when nothing happens any more. `notJudged` names the rules without a
step bound for which TLC did not complete; if nothing else broke, that exits 3 too.

### `statewalk.gen/1`

```json
{ "schema": "statewalk.gen/1", "ok": true, "exitCode": 0, "model": "parcel", "kind": "application",
  "files": [ { "path": "gen/transitions.feature", "scenarios": 15 },
             { "path": "gen/combinations.feature", "scenarios": 13, "combinations": 200, "seed": 1,
               "combinationsLeftOut": 170, "combinationsAllowedNowhere": 117, "pairsNotReached": 0 } ] }
```

The fields after `scenarios` are on `combinations.feature` only. `combinations` is the budget per action. The two counts of combinations are whole payloads and can have more digits than a
64-bit integer holds; `pairsNotReached` counts two values together that the budget did not reach.

### `statewalk.run/1`

```json
{
  "schema": "statewalk.run/1", "ok": false, "exitCode": 1, "model": "timer", "kind": "application",
  "driver": "order-sample", "adapter": "api", "jobs": 1,
  "summary": { "scenarios": 12, "passed": 9, "failed": 1, "errors": 0, "notChecked": 2 },
  "scenarios": [
    {
      "name": "stop adds the elapsed minutes once", "file": "gen/transitions.feature",
      "outcome": "fail", "seconds": 1.204, "notChecked": [],
      "failure": {
        "kind": "data-mismatch", "message": "…", "at": "stop e1 by olive with elapsed=25",
        "mismatches": [ { "instance": "e1.minutes", "expected": "25", "observed": "50" } ],
        "path": ["start e1 by olive", "stop e1 by olive with elapsed=25"],
        "shortestPath": ["start e1 by olive", "stop e1 by olive"],
        "reproduced": "reproduced by replaying this path",
        "shrunk": {
          "path": [
            { "machine": "Entry", "action": "start", "instance": "e1", "actor": "olive", "args": {}, "expect": "done", "code": null },
            { "machine": "Entry", "action": "stop", "instance": "e1", "actor": "olive", "args": { "elapsed": "25" }, "expect": "done", "code": null }
          ],
          "attempts": 3, "minimal": true
        },
        "action": { "machine": "Entry", "action": "stop", "instance": "e1", "actor": "olive",
                    "role": "owner", "from": "Running", "forbidden": false },
        "artifacts": [ { "kind": "screenshot", "path": "…", "note": "…" } ]
      }
    }
  ],
  "coverage": { "…": "see below" }
}
```

With a budget (`--requests`, `--minutes`) `notRun` lists the names of the scenarios that did not start; without one there is no such field.

`endFaults` lists what went wrong when a driver ended (`"the driver exited with code 4 after 'bye'"`), with the level, the binder or the number of the driver where there are several.
Without such a fault there is no such field. It changes no `outcome` and no `summary`; `exitCode` is 3 unless it would be 1.

`jobs` is the number of drivers the run used: `--jobs`, or the number of scenarios when that is smaller.
`scenarios` is in scenario order whatever `jobs` is.

`outcome` is one of:

- `pass`;
- `fail`: the product disagreed with the model;
- `error`: the driver faulted or the scenario could not be validated. Never a verdict on the product;
- `not_checked`: nothing about the product could be learnt from the scenario, because the build or the
  adapter lacks what it needs. Neither a pass nor a failure; it does not change the exit code.
  `failure.kind` says why:
  - `unsupported`: the driver answered `unsupported` to an allowed step (its adapter has no surface for
    it), or the step is time passing and the driver has no clock; `failure.action` names the step;
  - `fixture-unsupported`: the driver answered the reset `unsupported`, because the build cannot set up the
    model's fixture (a feature it lacks, such as Invite). `failure.at` is `reset (fixture NAME)`,
    `failure.action` is null and `failure.message` starts `fixture unsupported:`;
  - `no-surface`: the step's move declares a `surface` that leaves out this adapter, and the move changes
    something, so the scenario cannot step past it. Never sent; `failure.action` names it.

Only a driver fault and an invalid scenario are `error`.

Each scenario also has `findings`, one per difference between the driver's two readings of an instance:
`{ "kind": "probe-disagrees", "what": "o1.total", "shown": "12", "inside": "11", "after": "after pay o1 by cara" }`. `summary.findings` counts them.
They change no `outcome` and no exit code. `serve` writes them to stderr.

With `--driver-source` the object also has `testability`: `threshold`, `summary` and `drivers` as in `statewalk.testability/1`. It is not counted in `summary.findings`.

**A run at levels** also has `levels`, lowest first, and `firstFailedLevel`, the first of them whose `outcome` is `fail`, or null:

```json
"firstFailedLevel": "ui",
"levels": [ { "level": "ui", "binder": "ui", "outcome": "fail", "message": "…", "depth": "every move once, and the refusals a user can see",
  "counts": { "transitions": { "checked": 12, "total": 14 }, "refusals": { "checked": 2, "total": 52 } },
  "rows": [ { "status": "not_checked", "kind": "refusal", "obligation": "Order.approve o1@Draft by customer (role)",
              "note": "the driver answered unsupported: the page shows a customer no approve button on this order" } ],
  "driver": "order-sample-ui", "adapter": null, "leftOut": [], "coverage": { "…": "see below" } } ]
```

`outcome` is `pass`, `fail`, `error` or `incomplete` ("Levels"). When all levels ran, each scenario says its `level`, `summary` counts them all, and the outer `driver`,
`adapter` and `coverage` are null. With `--binder` they are not, and the one level has no `driver`, `adapter`, `leftOut` or `coverage` of its own.
JUnit has a `<property name="level" value="ui"/>` in each suite.

**A run of a page** has `page`, a level as above without `driver`, `adapter`, `leftOut` and `coverage`, and with:

```json
"page": { "name": "my-order", "from": "checkpoint", "starts": [ { "state": "o1=Draft, o2=None", "steps": 1, "scenarios": 3 } ],
  "arrivingSeconds": 0.012, "pageSeconds": 0.094, "stepsBesideUi": 14, "checkpointWritten": false, "…": "…" }
```

`from` is `api` or `checkpoint`. `steps` is how far the start is from a reset, and `stepsBesideUi` how many steps of all scenarios did not go through the UI.
The outer `coverage` is null. A scenario's name ends with the start it ran from.

`failure.kind` is one of `page-not-reached` and `page-saved-wrong` (only in a run of a page), `state-mismatch`, `data-mismatch`, `refusal-changed-state`,
`refusal-changed-data`, `wait-changed-state`, `wait-changed-data`, `did-not-wait`, `waited`, `accepted-forbidden`, `refused-allowed`, `wrong-refusal`, `invariant`, `extra-step`,
`unsupported`, `fixture-unsupported`, `no-surface`, `driver-fault`, `invalid-scenario`.

`extra-step`: the driver reported a step that the product is about to take by itself, and the model does not have it there (`ready` in "Driver protocol").
`message` names that step; `failure.action` is the step before it, after which it was ready.

`did-not-wait`: the product performed or refused what the model has it hold (`waits=#true`). `waited`: it held a step the model
allows or has it refuse.

`failure.action` is the step the scenario stopped at, structured (null when the failure is not at a step,
such as an invariant broken by the fixture): `forbidden` is true for an attempt the model forbids (a
probe, `Expect refused` or `Expect waiting`). `from` is the instance's model state before the step.

`notChecked` lists attempts inside a scenario that were not checked and let the scenario go on: an
expected refusal the driver answered `unsupported`, a probe for a role the model marks `no-route`, or a
refusal whose code the adapter could not see (`uncoded`).

`shortestPath` is the smallest path that was found ("Smaller failures"), and `failure.shrunk` has the same path as fields. `args` has every parameter of
the action, each as the text the driver is sent. `expect` is `done`, `refused` or `waiting`, and `code` the refusal code the scenario named for that attempt, else null.
`attempts` counts the replays. `minimal` is true when the search went through, and false when the limit or a driver fault ended it. `shrunk` is null when the
failure did not come back (`shortestPath` is then the path the run took), when the scenario is no `fail`, in a run of a page, and with `--no-confirm` or `--shrink-limit 0`.

`reproduced` is `null` when nothing was replayed (`--no-confirm`), else a sentence: whether the path from a fresh reset fails the same way, and
what ended the search if it was not through. With `--shrink-limit 0` and in a run of a page, `shortestPath` is the model's shortest path to the failing step, without
parameters, when replaying it fails the same way. Otherwise it is the path the run took, with its parameters, and `reproduced` begins with `the run took this path`:

- for a data failure, which is not replayed, since data depends on the values used;
- when the run already took the shortest steps, so that there is nothing to replay;
- when the replay passed, failed differently or could not finish, or the attempt is only forbidden for a value the run sent. `reproduced` then goes on with which it was, as in
  `the run took this path; not reproduced: the model's shortest path passed`.

With `--no-confirm` and a failure that is not about data, it is the model's shortest path, which nobody tried.

#### `coverage` (also written by `--coverage FILE`)

```json
{
  "transitions": { "covered": 10, "total": 10, "noSurface": 2 },
  "pairs": { "covered": 40, "total": 64 },
  "refusals": { "covered": 9, "total": 12, "unsupported": 1, "noRoute": 2, "codesChecked": 6, "codesUnchecked": 1 },
  "params": { "covered": 13, "total": 13 },
  "waits": { "covered": 2, "total": 2, "unsupported": 0 },
  "data": { "Entry.minutes": { "compared": 58, "notObserved": 0 }, "Entry.notes": { "compared": 58, "notObserved": 0 } },
  "items": {
    "transitions": [ { "machine": "Entry", "action": "stop", "instance": "e1", "from": "Running", "to": "Stopped", "status": "covered" } ],
    "pairs": [ { "first": { "machine": "Entry", "action": "start", "instance": "e1", "from": "Absent", "to": "Running" },
                 "second": { "machine": "Entry", "action": "stop", "instance": "e1", "from": "Running", "to": "Stopped" },
                 "status": "covered" } ],
    "refusals": [ { "machine": "Entry", "action": "edit", "instance": "e1", "state": "Running", "role": "owner",
                    "reason": "state", "code": "entry_running", "status": "covered", "codeChecked": true } ]
  },
  "unsupportedSteps": ["Entry.stop@Running"],
  "missingTransitions": []
}
```

- Every item carries its `machine`, so two machines that share an action name are told apart.
- A transition or pair `status` is `covered`, `missing` or `no_surface`: the model declares the move has no
  surface on the run's adapter (`move … surface="api"` on a `ui` run), so it counts as satisfied there
  without being run, in `covered` and never in `missingTransitions`. `transitions.noSurface` counts them.
  A pair is `no_surface` when either of its transitions is.
- A refusal `status` is `covered`, `missing`, `unsupported` (the driver could not attempt it) or `no_route`
  (the model says the role has no route; never sent).
- A refusal's `code` is the code the model expects (null when it names none). `codeChecked` is true when a
  run checked it, false when the adapter could not see it (`uncoded`), and null when no run reached it.
- `unsupportedSteps` lists allowed steps the driver could not perform, as `Machine.action@State`.
- `probes` counts, per `Machine.state` and `Machine.field` a driver read inside the product, how often that was `compared` with the public
  reading and how often it was `notCompared` because the public reading, or the model, has no such field.
- `browser` is there when the model declares browser steps: `{ "targets": 11, "covered": 10, "missing": ["Order.place-twice"] }`.
- `params.total` counts each parameter's generation values. `data` counts, per `Machine.field`, the
  observations that compared it and those of an existing instance that left it out.

A binder's run adds `binder`, which `place` reads: `name`, `modelDigest`, `binderDigest`, the obligations `checked` and `failed`, the
refusals `unsupported` and in `unsupportedWhy` what the driver said of them, in `halfSeen` the obligations of which the driver left out a part (a code, a field) and which, and in `judged` the transitions after which each invariant was judged. Its other numbers count
what that binder can reach, not the whole model. The file of a run through all levels is `{ "levels": { "classes": { … }, "api": { … }, "ui": { … } } }`, with one such object for each.

### `statewalk.place/1`

```json
{ "schema": "statewalk.place/1", "ok": true, "exitCode": 0, "model": "order", "kind": "application", "modelDigest": "…", "binders": ["domain", "api"],
  "counts": { "obligations": 60, "checked": 58, "notChecked": 1, "notBindable": 1 },
  "rows": [ { "status": "not_checked", "binder": "api", "kind": "refusal", "obligation": "Order.approve o1@Submitted by customer (role)", "note": "no run" } ],
  "warnings": [] }
```

`status` is `checked`, `not_checked` or `not_bindable`; `note` says why. `binder` is null where no binder can reach the obligation.
`kind` is `transition`, `refusal`, `param`, `invariant` or `wiring` (an action a later binder performs, once allowed and once
refused); `counts` leaves the wiring out. For a model with levels, `kind` can also be `pair`, there is a row for each level, every row has its level's `binder`, and
`levels` and `firstFailedLevel` are as in `statewalk.run/1`, without `driver`, `adapter`, `leftOut` and `coverage`.

### `statewalk.spaces/1`

```json
{
  "schema": "statewalk.spaces/1", "ok": true, "exitCode": 0, "estimate": false,
  "evidence": {
    "complete": [
      { "name": "shelf", "ok": true, "evidence": "complete", "covers": "two orders, …", "model": "shelf",
        "size": { "states": 94, "moves": 130, "refusals": 516, "requests": 3876, "cutOff": false, "suggested": "complete", "split": null },
        "product": "driven", "proof": null,
        "run": { "driver": "shop", "requests": 4776, "ms": 334, "scenarios": 42, "scouted": 0, "walks": 0, "seed": null,
                 "states": 94, "moves": 130, "refusals": 516, "endedBy": null, "notRun": [], "failure": null },
        "scout": null, "leftOut": [], "problems": [], "fault": null, "files": [] }
    ],
    "fuzzed": [ "…" ]
  },
  "rules": [
    { "name": "shelf-is-real", "ok": true, "home": "shelf", "spans": ["orders", "returns"], "holdsFor": "model and product",
      "judgedIn": 12, "comparedWith": [ { "space": "orders", "moves": 136779, "all": false } ], "problems": [] }
  ],
  "rulesLeftOut": false
}
```

`evidence` has a list for each kind the file uses, and no field adds them up. `size` is of what was explored: at least that much when `cutOff`. `product` is `driven` or `not driven`.
`run.requests` ends at the first failure; `failure` has `scenario`, `from` (`walk`, `scout` or `null`), `walk` (its number), `kind`, `message` and `shortestPath`, as in `run`. `proof` has `proved`, `rules`,
`for` (of how many instances it speaks) and `output`. `scout` has `space`, `paths` (`rank`, `reason`, `why`, `steps`, `ran`, `unmapped`) and `notScouted`. `reason` is `variant`, `rule`, `contention`,
`look-alike` or `rare`. `holdsFor` is `model and product`, `model`, or `null` when the rule fails. `ok`, `product` and `run` are `null` in an estimate. `fault` says why a driver or the proof could not do its
part, and then nothing is known: exit 3.

### `statewalk.explain/1`

```json
{ "schema": "statewalk.explain/1", "ok": true, "exitCode": 0, "model": "order", "kind": "application", "unseen": 5, "limit": 200000,
  "counts": { "traces": 12, "explained": 11, "broken": 0, "notExplained": 1, "notJudged": 0, "empty": 0 },
  "traces": [ { "name": "approve an order", "outcome": "not_explained", "reason": null, "events": 4, "broken": [], "notJudged": [],
    "groups": [ { "ids": [], "explained": false, "gaveUp": false, "path": [ { "line": 2, "step": "submit on o-17 by customer" } ],
      "next": [ { "line": 3, "event": "…", "why": "…" } ] } ] } ] }
```

`outcome` is `explained`, `broken`, `not_explained`, `not_judged` (with the `reason`) or `empty`.
A trace's `notJudged` lists rules. `broken` lists `rule`, `line` and `seen`. A step of `path` whose `line` is null was
not in the trace. `ids` is empty when all ids were judged together.

### `statewalk.testability/1`

```json
{ "schema": "statewalk.testability/1", "ok": true, "exitCode": 0, "threshold": 200,
  "summary": { "drivers": 123, "medianLines": 124, "large": 13 },
  "drivers": [ { "name": "FollowDriver", "file": "tests/Drivers/Follow/FollowDriver.cs", "line": 33, "lines": 318, "large": true,
    "places": [ { "reason": "timing", "file": "tests/Drivers/Follow/FollowDriver.cs", "member": "StartAgentAsync", "what": "Advance", "lines": [82] } ] } ] }
```

`drivers` has every driver, the largest first, with its places whether it is large or not. `reason` is `state`, `timing` or `setup`. `ok` is always true: this
is no verdict.

### `statewalk.contract/1`

```json
{
  "schema": "statewalk.contract/1", "model": "timer", "kind": "application", "fixture": null,
  "actors": [ { "name": "olive", "role": "owner" } ],
  "machines": [ {
    "name": "Entry", "instances": ["e1", "e2"],
    "states": [ { "name": "Running", "observeAs": "Running", "observe": "the row shows the Running badge", "unborn": false, "terminal": false, "description": null } ],
    "fields": [ { "name": "minutes", "type": "minutes", "initial": 0, "tolerance": 1, "bound": 100, "observe": "the row's duration, H:MM" } ],
    "invariants": [ { "name": "day-cap", "text": "minutes <= 1440" } ],
    "actions": [ {
      "name": "stop", "description": null, "roles": ["owner"], "environment": false, "creates": false,
      "moves": [ { "from": "Running", "to": "Stopped", "effects": [], "surface": null } ], "cases": null, "requires": null,
      "effects": ["every other Entry in Running -> Stopped"], "clock": null,
      "params": [ { "name": "elapsed", "type": "minutes", "default": "25", "min": 0, "max": 2880, "minLength": null, "maxLength": null, "choices": null, "refusal": null } ],
      "data": ["add minutes param.elapsed (cap 1440)"],
      "refusals": [ { "code": "entry_running", "from": ["Running"], "reason": "state", "role": null, "text": "Stop the timer first" } ],
      "controls": [ { "names": ["Stop"], "adapter": "ui", "from": [], "description": null } ],
      "noRoute": []
    } ],
    "noRoute": [ { "role": "viewer", "actions": ["start"] } ]
  } ],
  "invariants": []
}
```

An action whose guard is marked `waits=#true` also has `"waits": true`, and one marked `follows=#true` has `"follows": true`.
One marked `fault=#true` has `"fault": true`. A model with an `eventually` has `"eventually": [ { "name", "text", "within" } ]` beside `invariants`; `within` is `null` for a rule without a bound.
An action with fairness has `"fair": "weak"` or `"strong"`, its own or its machine's.

The text form marks anything the model does not state as `(not stated in the model)`.

### `statewalk.batch/1`

`exitCode`, `stdout` and `stderr` of one command, on one line. See "Several commands in one process".

### `statewalk.version/1`

```json
{ "schema": "statewalk.version/1", "version": "1.1.1", "protocol": 1 }
```

## Driver protocol (v1), in brief

JSON lines on the driver's stdin and stdout; `Statewalk.DriverKit` implements it. Requests: `hello`,
`reset {fixture}`, `perform {machine, action, instance, actor, role, args, expect}`,
`advance {machine, action, instance, actor, role, args, expect, clockBy, clockTo}`,
`observe {machine, instance}` or `observe {all}`, `ready`, `save`, `restore {checkpoint, given}`, `bye`. Replies: `ok`, `done` (optional `fields` with reported values),
`refused` (`code`, `uncoded`), `waiting`, `unsupported`, `fault`; an observe reply carries `state` and `fields`, and may carry `probe`. The
README's "A driver" section has the semantics.

- **bye** is the last request: the driver answers it, shuts its product down and exits. **Its exit code counts.** A driver that answers `bye` with a fault, or exits with a code other than 0,
  after `bye` or before it, has failed: a run that would have exited 0 exits 3 and names the code, and the results of the scenarios stay as they are. So let a clean-up that fails end the
  driver with such a code. A driver that statewalk had to end is not judged by its code: one that was stopped with statewalk, or that did not exit after `bye`.

- **given** and **gives** carry what a binder's `bind` declares. `perform` and `observe` have `given`, by the declared names
  (`{"actor.session": "..."}`). A `done`, and the `ok` to a reset, answer with `gives`; at a reset the names are the records' and actors' own
  (`{"ann.session": "...", "w1.store": "..."}`). A value declared and not given, or given and not declared, is a fault. A later part's reset has `given` too.
- **fields** in an observe reply carries a `set-of` field as a JSON list of names, in any order: `{"voters": ["bob", "ann"]}`; `[]` is the empty set.
- **cast** and **row** come with a reset: `{"bob": "owner"}`, and the row as the file has it. Every part of a configuration gets them.

- **reset** may answer `unsupported` when the build cannot set up the fixture: the scenario is
  `not_checked` (`fixture-unsupported`), not an error. A fault stays an error.
- **advance** is time passing: an environment action that declares a `clock` is sent as `advance`, not
  `perform`. The driver moves the system's clock by `clockBy` (ISO 8601, such as `P7D`) or to `clockTo` (a
  named instant it resolves for its fixture, such as `deadline`), or as far as it knows the action needs
  when neither is given, and answers `done` once the product has acted on it. It is sent only when the
  hello reply lists `clock` in `capabilities`; otherwise, or when the driver answers `unsupported` (the
  build exposes no test clock), the scenario is `not_checked` (`unsupported`). `refused` to time passing is
  a driver fault. A DriverKit handler that does not override `AdvanceAsync` answers `unsupported`.
- **probe**: `"probe": {"state": "Paid", "fields": {"total": 12}}` on an observe reply is the same instance read inside the product, at the same
  moment. It is compared with the reply's own `state` and `fields`, within a field's tolerance, never with the model. A difference is a finding,
  `probe-disagrees`: it is printed, and the scenario's verdict and the exit code stay as they are. A state the public reading cannot tell from others (the
  same `observe-as`) agrees. What only one of the two readings has is counted as not compared, and a
  `probe` that is not of this shape is a finding too.
- **save** and **restore** are sent only to a driver whose hello lists `checkpoint` in `capabilities` and has a `dataFormat`, the format its data is in now, such as the last
  migration. `save` is answered `ok` with `checkpoint`, any JSON from which the driver can put the product's data back. `restore` comes after a reset, with that `checkpoint` and in
  `given` the values the records had (`o1.id`); those of the actors are the new reset's. The records keep their ids. A driver that does neither needs no change.
- **all** looks at several instances with one request, and is sent only to a driver whose hello lists `observe-all` in `capabilities`:
  `{"op": "observe", "all": [{"machine": "Order", "instance": "o1", "given": {...}}, ...]}`. The answer is `ok` with `all`: for each instance, in the order asked, what an
  `observe` of it alone would be answered (`{"result": "ok", "state": "Paid", "fields": {...}, "probe": {...}}`). Another number of answers is a fault. A run looks at every instance after every
  step and attempt, so this is most of its requests. A DriverKit handler that lists the capability needs nothing more, since `ObserveAllAsync` calls `ObserveAsync` for each; one that can read
  them with one question to its product overrides it. In a configuration each part is asked as it can be. A driver that does not list it is asked as before.
- **ready** asks which steps the product is about to take by itself, and is sent only to a driver whose hello lists `ready` in `capabilities`. A run asks only for steps
  the model has, so without it a step too many goes unseen: a queue that stands ready to deliver an item a second time passes every scenario. The answer is `ok` with
  `ready`, a list that is empty when there is none: `{"result": "ok", "ready": [{"machine": "Consumer", "action": "deliver", "instance": "c", "args": {"item": "a1"}}]}`.
  - It is asked after the reset and after every step and attempt. Each step named must be one the model allows in that state, or has wait. Any other fails the scenario with
    the kind `extra-step`, and so does an action the model does not know. What the driver leaves out, `instance` or one of the `args`, may be anything: it is enough that the
    model has the step for one of them. No answer, or one without the list, is a driver fault.
  - Report what the product shows, such as the pause point a thread stands at or the job at the head of a queue, not what the model would expect. Give a step the model has no name
    for a name of your own. What the driver itself makes happen, such as a crash it plays, is not the product's step.
  - `readyActions` in the hello lists the actions (`"Consumer.deliver"`) that the driver always reports when they are ready, so that leaving one out means that it is not. It may
    list actions the model does not have. `run --variants` needs it ("Testing a driver by variants"). statewalk takes the list at its word.
  - In a configuration, the parts that list the capability are asked and their answers put together. A step of an action that another binder performs is held against the whole model.
  - A DriverKit handler overrides `ReadyAsync` and lists the capability. Without it nothing changes, except that a `run` of a model with environment steps says in one line that
    a step too many would go unseen. A run of one page (`--page`) and `spaces` do not ask.
  - A step that nothing shows before it is taken stays unseen.
- **no surface**: a move marked `surface="api"` is never sent on another adapter (see the README's
  model reference).

### Model syntax added in 1.1

```kdl
action "resume" {
    move from="Stopped" to="Running"
    move from="Running" to="Running" surface="api"   // the ui has no control for the no-op
    requires "self is Stopped or week is Open"       // self: the acting instance
}
action "reactivate" {
    move from="ArchivedActive" to="Active" {
        effect machine="Invitation" from="Hidden" to="Spent"   // only when this move is taken
    }
    move from="ArchivedPending" to="Pending" {
        effect instance="latest" from="Void" to="Current"
    }
}
action "autoLock" environment=#true {
    move from="Open" to="Closed"
    roles "time"
    clock to="deadline"                              // or clock by="P7D", or a bare clock
}
```

- `surface="a b"` on a move names the adapters that can perform it. On any other adapter a move that
  changes nothing (same state, no effect that changes a world, only `keep` data ops, no reports) is passed
  over, and one that changes something stops the scenario as `not_checked` (`no-surface`). Not allowed on an
  environment action.
- `requires` may read `self` (`self is X`, `self in (A, B)`), the acting instance; not on a creating action,
  whose instance does not exist yet. It may also name which instance acts: `self == pA`, `self != pA`, or
  `self is pA` / `self in (pA, pB)` where the names are instances of the machine and not its states (a name that
  is both reads as the state). The TLA+ export resolves it per instance.
- `effect` inside a `move { }` applies only when that move is taken, after the action's own effects.
- `clock` (`by=` or `to=`, not both) makes an `environment=#true` action time passing, sent as `advance`.
