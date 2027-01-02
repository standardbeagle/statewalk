# statewalk

You write down how an order, post, or account changes state in a short file called a model. statewalk writes paths: short lists of actions with expected states. It runs them against your code and names the shortest failing path. Try [your first model](https://dev.standardbeagle.com/statewalk/start/first-model/).

Here's what statewalk printed for a small Python blog where a deleted post could be published again. It compared each step against the model, named the shortest path it found, and replayed it to be sure.

```text
smallest path that fails (1 attempts): reset → delete on p1 as ann → publish on p1 as ann (expect refused)  [reproduced by replaying this path]
```

It's a free, open-source command line tool (MIT or Apache-2.0) that you install with the .NET 10 SDK.

```bash
dotnet tool install -g Statewalk
```

Rather than trying every sequence, it writes each move, each following pair, and each action that should be refused.

A small program you write, the driver, runs each action on your code and reports its state. Because it reads and writes JSON lines, you can test any language. statewalk sits beside your tests, only checks what's in the model, and isn't for calculations or layout.

statewalk explores the model, writes the paths, walks them through your code, and judges each one. [The testwalk runner](https://dev.standardbeagle.com/testwalk/) starts and schedules those runs beside your unit and end-to-end tests in one command, though statewalk works without it.

The same model runs through each level of the program, its classes, its API and its UI, so a fault is named at the level where it first shows. It exports the model as a formal specification (TLA+) and a Mermaid diagram, checks the specification with TLC, and can replay the model’s shortest path to see whether a mismatch recurs.

In the terminal program BeagleTerm, a desktop is a tab. Closing it puts it away; shutting it down removes it for good.

In `models/desktops.kdl` ([commit a335bf7e8](https://github.com/standardbeagle/beagle-term/tree/a335bf7e80f44162e30bd034fb4d348afee270a3/tests/Statewalk)), this action states that a desktop that was put away can be brought back; one that is already open or was shut down cannot:

```kdl
action "reattach" description="desktop.reattach {id}: back as a tab, with everything it had" {
    move from="Detached" to="Attached"
    roles "user"
    refusal "already-attached" from="Attached" reason="state" text="desktop.reattach: reattached false, known true"
    refusal "unknown" from="Gone" reason="state" text="desktop.reattach: known false"
}
```

The test has two desktops:

| Item | Count |
| --- | --- |
| Each state change once | 20 scenarios |
| Every pair of changes, one after the other | 234 scenarios |
| Everything forbidden in a situation | 12 scenarios, one per situation, 16 attempts in all |
| Total | 266 scenarios, all passed |
| Different expected refusals checked | 4 of 4 |
| Lines written for this feature | 79 model + 112 driver |
| Driver lines shared by all BeagleTerm models | 621 |

The scenarios ran against BeagleTerm's real request code with a temporary database, not the window on the screen.

statewalk does not promise less code. An estimated 10 or 20 conventional tests would usually be shorter. It is not for calculations, layout, or simple cases. It only knows what the model holds. A state or rule missing from it is not tested.

```
statewalk check    <model.kdl> [--out DIR]        validate, explore states and data, write .tla .cfg .mmd
statewalk tlc      <model.kdl> [--out DIR]        TLC in a container (--rm, labelled tman.run)
statewalk gen      <model.kdl> --out DIR          transitions, pairs, refusals, params and combinations .feature files
statewalk run      <model.kdl> --binders FILE     the model through the classes, the API and the UI, each with its driver
statewalk run      <model.kdl> <features|DIR>... --driver "<command>" [--adapter NAME]
                   [--refusals] [--junit FILE] [--coverage FILE] [--deadline S] [--jobs N] [--no-confirm]
                   [--shrink-limit N]
statewalk contract <model.kdl>                    the public contract: observations, codes, controls
statewalk batch                                   many commands in one process, one a line on stdin
statewalk --version
```

Every command takes `--json` and then prints one JSON object on stdout. Exit codes are the same for every
command: **0** pass, **1** failures (a violation, a failed scenario, a TLC finding), **2** a model,
scenario or usage error, **3** a driver fault, a tool that could not run or a file that could not be read or written. `docs/cli.md` is the full
reference, including every JSON shape.

## Install

statewalk is a .NET global tool. Installing it takes the .NET 10 SDK or later, running it the .NET 10 runtime or later, and `tlc` also docker:

```
dotnet tool install -g Statewalk
statewalk --version
```

On Windows and Linux (x64 and arm64, Alpine included) and on Macs with Apple silicon it comes compiled ahead of time, so it starts faster.
Elsewhere the same command installs a portable build.

A .NET driver references the driver kit: `dotnet add package Statewalk.DriverKit`. A driver in any other
language needs nothing from statewalk but the JSON-lines protocol below.

To build it from source instead: `dotnet pack src/Statewalk -c Release -o ./nupkg` and
`dotnet tool install -g Statewalk --add-source ./nupkg`.

## A model

```kdl
model "order"
fixture "empty-store"                   // the driver's reset puts the product here
levels "classes" "api" "ui"             // it has to run at each of these
actor "cara" role="customer"
actor "max" role="manager"

machine "Order" {
    state "None" unborn=#true           // not created yet: the product has no identity for it
    state "Draft" initial=#true
    state "Submitted"
    state "Approved" terminal=#true
    instance "o1" initial="None"

    action "draft" creates=#true { move from="None" to="Draft"; roles "customer"; }
    action "submit" { move from="Draft" to="Submitted"; roles "customer"; }
    action "approve" { move from="Submitted" to="Approved"; roles "manager"; }
}
invariant "bounded" "count(Order, Approved) <= 2"
```

Here is what the model language covers:

- **What the model is for**, on the `model` node. An `application` model (the default) describes the application and is driven against its real code.
  Until a driver runs it, it tests nothing: `check` proves the model sound, not the application right. A `concept` model
  (`model "lease-idea" kind="concept"`) thinks a design through, on its own or with an abstract driver, and is never reported as testing the application.
  Every command says which kind it read ([docs/cli.md](docs/cli.md), "What a result proves").
- **Where it has to run**, as `levels` with any of `"classes"`, `"api"` and `"ui"`. Each needs a binder of its own, and one that is missing fails
  ("One model through every level"). A `concept` model has none.
- **States** can carry these properties:
  - `initial`;
  - `terminal`, for a state an instance may end in. A world with no step out is a deadlock unless every instance
    is in a terminal or unborn state. A machine with no actions of its own (a lock, a file, moved only by other
    machines' effects) never acts, so it may end in any state; mark some of its states `terminal` when only those
    are a proper end, and a lock still held once everyone is done is reported;
  - `unborn`, for an instance the product has not created yet;
  - `observe-as`, for two model states the product shows the same way: a save on its way, and one with another waiting behind it
    (`state "Queued" observe-as="Pending"`). `gen` then goes on from there until what happens next tells the two apart;
  - `observe="..."`, the contract's sentence for how a person or client sees the state;
  - `when="lock == none and wrong > 0"`, for a state that is a view of the machine's own fields. Then all its states are, no step sets
    one, and `check` proves that every reachable world is in exactly one. A driver may leave the state out of its reply: the fields say it;
  - `description`.
- **Fields** (`field "minutes" type="minutes" initial=0 tolerance=1 bound=1500 observe="..."`) are typed
  values every instance of the machine carries: `int`, `minutes` (an int the product may show as `H:MM`)
  `string`, `bool`, or one of a few words (`field "lock" one-of="none timed manual"`; without `initial` it starts as the first). `field "voters" set-of="actor"`
  holds any of the model's actors, of a machine's instances (`set-of="Runner"`) or of the words given, and starts empty: `none`. An int
  with `min=` and `max=` never leaves that range: a step that takes it out is reported. `tolerance` is how far an observed int may be from the model's and still agree (values that
  depend on real time); `bound` limits model checking: a world past it is checked, never explored further.
  A string field's `initial` is the value as written (`initial="inbox"`); quotes inside it (`initial="'inbox'"`) are
  refused, since they would be compared as part of the value. Quotes mark a string only inside an expression.
- **Data ops** change fields, on the action (whichever move is taken) or inside a `move { }` block (only
  when that move is taken): `set "field" "<value>"`, `add "field" "<value>" [cap=N]` and `keep "field"`.
  A target is `field` (the acting instance) or `inst.field`. A value is an int, `'text'`, `param.NAME`,
  `reported.NAME`, `field`, `inst.field`, `$instance` (the acting instance's name) or a sum with `+`
  (string `+` concatenates). Every value reads the world before the step; a field nothing sets is kept.
  An `add` with no `cap` needs a `bound` on its field, so model checking ends.
- **Actions** can carry these:
  - one or more `move from= to=` lines. A move may hold its own data ops and `effect`s, which apply only
    when it is the move taken, and `surface="api"`, naming the adapters that can perform it: on any other
    adapter it is never sent (a move that changes nothing is passed over, any other is not checked) and
    coverage counts it as satisfied (`no_surface`). Mark a no-op self-loop the ui offers no control for
    (resume while Running) this way;
  - or, in place of moves, `case "<expression>" { ... }` lines and an `else { ... }`. They are tried in order and the first that holds is
    taken. A case holds `to "State"`, data ops and `effect`s, or nothing. When none holds, the action is refused as from a state it has no
    move from. An action with data ops or effects and neither moves nor cases does them in every state:

    ```kdl
    action "sign-in" {
        param "password" one-of="right wrong"
        requires "lock == none"
        case "password == right" { set "wrong" 0; }
        case "wrong >= 2" { add "wrong" 1; set "lock" "timed"; }
        else { add "wrong" 1; }
    }
    ```

  - `roles`;
  - `requires "<expression>"`, or `requires "<expression>" bound=#true` when it states the model's own
    limit rather than a product rule, so that it is never probed. `self` is the acting instance
    (`self is Stopped`), except on a creating action. A guard can also name which instance acts, for two
    instances of one machine that share an action (two threads, two requests): `self == pA`, `self != pA`,
    or `self is pA` / `self in (pA, pB)` when the names are instances rather than states (a name that is
    both reads as the state);
  - `requires "<expression>" waits=#true` when the product neither performs nor refuses the action where the
    expression does not hold, but holds the call until it does (a lock another has). It is not asked for a
    refusal there. `gen` writes one scenario for each such wait (`waits.feature`);
  - `follows=#true`, on an action nobody performs: it is taken in the same step as whatever makes its `requires` true. A commit frees the
    lock, and the statement that waited for it runs on:

    ```kdl
    action "resume" follows=#true {
        move from="Waiting" to="Wrote"
        requires "row is Free"
        effect instance="row" from="Free" to="Locked"
    }
    ```

    It reads the world and the data as the action before it left them, and may bring the next one with it. A driver is never sent it: it
    answers `done` to the commit once the product has woken the waiter too. Where two could follow and their order matters, the model has to say
    which goes first, or `check` reports `ambiguous-follow`;
  - `effect instance=` or `effect machine=`, which change other instances (the machine form changes the
    machine's other instances);
  - `param "name" type= default=` with a typed domain: `int`/`minutes` take `min=`/`max=`, `string` takes
    `min-length=`/`max-length=`, `choice` lists `choice "a"` children or has `one-of="a b"`, `bool` is true or false.
    `refusal="code"` is the code the product answers a value outside the domain with. Generation tries
    each parameter's boundaries and one value of each class (`params.feature`), and every two values of
    two parameters together (`combinations.feature`);
  - `report "name" type= min= max= default=`: a value the driver reports in its `done` reply's `fields`
    (for example the minutes a timer really ran), read as `reported.name`;
  - `refusal "code" from="S1,S2" reason="state|guard|role|param" role="r" when="<expression>" text="..."`: the code the spec
    names for a refusal and when; the first that fits is meant. A probe the model expects refused is then expected to carry it;
  - `control "Name" "Then name" adapter="ui" from="S"`: the accessible names of the controls a person
    uses for the action, in order;
  - `no-route "role"...`: roles that have no route to even attempt the action (no control, no page). Their
    refusal probes are listed not checked and never sent;
  - `creates=#true`, for an action that brings an unborn instance into being;
  - `environment=#true`, for something that happens to the product, such as time passing, rather than
    something a person asks for. It is never probed for refusal;
  - `clock by="P7D"` or `clock to="deadline"` (or a bare `clock`) on an environment action that is time
    passing: the runner sends it as `advance`, and the driver moves the system's clock.
- **Invariants** go at the top level, or inside a `machine` block, where they hold for each instance that
  exists and bare field names (and `self`) mean that instance: `invariant "day-cap" "minutes <= 1440"`.
- **New, and may still change:** the next four points, `case`/`else`, `one-of`, `set-of` and `when=` above, and `configuration`, `cast` and `data` in `binders.kdl`. A later
  minor release can alter a form of them, and the changelog will say so ([docs/design/data.md](docs/design/data.md)).
- **Data that decides.** A guard or a case may read fields and the action's parameters. The fields that a guard, a case, a view or a rule
  reads are then part of each state `check` explores, with everything their values are made from. A field nothing reads adds no state; a run
  still compares it, and `check` names it. Each value of a parameter that decides is tried, so such an int needs `min=` and `max=` and a
  string needs `one-of=`. What the driver reports, and a field with a `tolerance`, cannot decide. `explain` does not read such a model yet.
- **Records that refer to each other.** An instance is a record of its machine, and it can start with values of its own:
  `instance "big" { set "cores" 3; }`.
  - `field "runner" ref="Runner"` holds the name of one record of that machine, or `none`, which it starts as. `param "on" ref="Runner"` asks
    for one. `runner is Up` and `runner.cores` read the record it names. `check` reports a world where such a read finds `none` and something that
    decides depends on it, or a `change` goes through it, unless what stands before it settles the matter: `runner != none and runner is Up`.
  - `any(Job where runner == self)`, `all(...)`, `count(...)` and `sum(Job.cores where state is Running)` look at every record that exists.
    After `where` a bare name is a field of the record looked at, `state` is its state and `it` is the record itself; `self.cores` is the acting one's.
  - `let "used" "sum(Job.cores where runner == self)"` in a machine names an expression, which is then read like a field: `used`, `on.used`.
  - `change "on" { to "Down"; }` changes the record a reference names, which has to be another than the acting one (`requires "on != self"`), and `change "Job" where="runner == self" { to "Waiting"; set "runner" "none"; }`
    every other record that fits. It stands in an action or a case, and is made after every `set` and `add` there. A value reads the acting record, or with `it.` the one changed.
- **Who acts.** `actor` is the name of whoever performs the action: `requires "actor != submitter"`. `field "submitter" ref="actor"` holds such
  a name, or `none`. `submitter is lead` and `actor in (lead, guest)` ask for a role: everybody who has it.
  `check` then tries the action as every actor whose role allows it, and `run --refusals` tries the one the guard stops.
- **Records that models share.** `record "Notice" { field ... }` is a machine that only holds data: no states, no actions, and one instance with
  its name in lower case (`notice`) unless it lists others. `include "notice.kdl"` reads the records of a file beside the model.
  An included file holds nothing else: models share what a thing is, not what happens to it.
- **`eventually "name" "expression" within=N`**, at the top level, says what comes true again: from every reachable world, once
  nothing marked `fault=#true` happens any more, every way on gets there in at most N steps.

  ```kdl
  action "crash" fault=#true { move from="Working" to="Idle"; }
  eventually "is-released" "lease is Free" within=1
  ```

  `check` looks at every way on, so a circle that never gets there breaks the rule, however unlikely it is in the product. It prints the way.
  A step that changes no state does not count. The expression reads states and fields (`entryP.lock`).
- **Fairness: whose turn comes.** Without `within=`, an `eventually` has no step bound: it has to come true in the end on every way that is *fair*. What is
  fair, the model declares, on an action or on a whole `machine`. By default nothing is.

  ```kdl
  machine "Consumer" fair="weak" {
      action "lock" fair="strong" { requires "lock is Free" waits=#true; move from="Outside" to="Locked"; }
  }
  eventually "is-consumed" "item is Consumed"
  ```

  - `fair="weak"`: a step that stays possible is taken in the end.
  - `fair="strong"`: a step that is possible again and again is taken in the end, even if it is not possible all the time. A thread that waits for a lock which
    others take and release needs this. Whether the real lock is that fair is for you to know: many are not.
  - Each instance is owed its own turn, whatever the parameters are. An action's own value goes before its machine's. An action that `follows` or is a `fault` is never owed
    a turn: a machine's declaration passes it by, and `fair=` on it is an error.
  - It is an **assumption**. `check` prints what each result relies on, and does not test it. A rule with `within=` ignores it.
- **What a screen supports in a browser.** A state says what comes back after a reload, back or forward, in a second tab, after a wait (`idle`) or a click beside everything
  (`click-away`). An action says that it sends something, and is then pressed twice, and sent again after going back:

  ```kdl
  state "Addressed" { supports "reload" "back" "forward" "second-tab" keeps="address"; }
  action "place" sends=#true { ... }
  ```

  Nothing is assumed: a state that says nothing gets no such scenario, and `check` lists it. `unsupported "reload"` says that it is not promised. `gen` writes each once, in `browser.feature`.
  The steps have fixed names, so one UI driver can perform them for every app ([docs/cli.md](docs/cli.md#browser-steps), [docs/design/browser-steps.md](docs/design/browser-steps.md)).
- **Expressions** can use these forms:
  - `inst is State` and `inst in (A, B)`;
  - `count(Machine, State...)`;
  - the comparisons `== != < <= > >=`;
  - `and`, `or`, `not` and `=>`;
  - `lock in (timed, manual)` and `if(<condition>, a, b)`. A bare name is a field, else a parameter of the action, else a word of the
    `one-of` it is compared with or set to; a word that is a field's name too goes in single quotes. A `bool` is a condition by itself (`not told`);
  - `actor in voters`, for a set, and `voters == none`. `add "voters" "actor"` puts a member in, `set "voters" "none"` empties it. A driver reports a list;
  - field reads, literals, `+` and the value forms above. An expression that reads a value nobody knows
    (a field the driver did not report) neither holds nor breaks.

`samples/timer/timer.kdl` uses all of it but data that decides, which is in `samples/sign-in/sign-in.kdl`, records that refer to each other, in `samples/runners/runners.kdl`, who acts, in `samples/weeks/weeks.kdl`, sets, in `samples/poll/poll.kdl`, and browser steps, in `samples/browser/shop.kdl` and `list.kdl`. `statewalk contract <model>` prints the parts a product builder
or driver author reads: each state's observation, the data, each action's refusal codes, parameters and
controls, and the roles with no route.

## Variants

A model says more when it is shown that its protection matters: take the guard out, and the rule must break. Write that
as a variant, in the model's own file, not as a second copy of it. Say only one order may be approved: `approve` has
`requires "count(Order, Approved) == 0"`, and the rule is `invariant "only-one-approved" "count(Order, Approved) <= 1"`.

```kdl
variant "anyone-may-approve" expect="only-one-approved" description="the limit is not looked at" {
    remove "Order.approve" "requires" from="count(Order, Approved) == 0"
}
```

- `remove "Order.approve" "requires"`, `remove "Order.cancel"` or `remove "a-rule"` takes something out.
- `change ... from="..." to="..."` changes a guard, a rule's expression, or where a move or an effect ends. In a block it
  changes properties: `change "Order.Draft" { terminal #true; }`.
- `add "Order.submit" { effect instance="o2" from="Draft" to="None"; }` adds nodes to what it names, and `add { ... }` adds to the model.
- `expect` names what must break: an invariant, an `eventually`, or `deadlock`.

`statewalk check order.kdl --variants` checks the model and that each variant breaks what it names. An edit must find
exactly one thing and change it. When the model has moved on and an edit no longer fits, every command says so. `statewalk
expand order.kdl --variant anyone-may-approve` prints the variant as a plain model, and every other command takes
`--variant` too. The design is in [docs/design/variants.md](docs/design/variants.md).

## Scenarios

```
Feature: orders
Scenario: a customer cannot approve
  Navigate o1 to Submitted          # shortest path by the actions the model allows (as <actor> to restrict)
  Do approve on o1 as cara
  Expect refused                    # or: Expect refused <code>
  Expect o1 is Submitted
```

`Expect waiting` after a `Do` says that the product holds the call. It is a scenario's last line, since the call stays open.

There is also `Given o1 is Draft`, which asserts a state. The runner validates every scenario against the
model before running it.

## A driver

A driver is any program that speaks JSON lines on stdin and stdout. It handles these operations:

- `hello`, which reports its adapters and its `capabilities` (`clock` when it can move the system's clock,
  `observe-all` when it can look at every instance in one request, `ready` when it can say what the product does next of itself);
- `reset {fixture}`, which answers `unsupported` when the build cannot set up the fixture: the scenario is
  then NOT CHECKED (`fixture-unsupported`), with the reset named;
- `perform {machine, action, instance, actor, role, args, expect}`;
- `advance {…, clockBy, clockTo}`, for an environment action with a `clock`: move the system's clock and
  answer `done` once the product has acted on it, or `unsupported` when the build has no test clock. Sent
  only to a driver whose hello lists `clock`; otherwise the step is NOT CHECKED;
- `observe {machine, instance}`, which answers with a `state` and the instance's data as `fields`. A field
  left out is not checked; every one returned is compared after every step. It may add `probe`, the same instance
  read inside the product: where the two differ, that is a finding of its own, and the verdict stays. A driver that
  lists `observe-all` gets `observe {all}` instead, with every instance to look at, and answers for each of them at
  once ([docs/cli.md](docs/cli.md), "Driver protocol"): that is most of a run's requests;
- `ready`, sent only to a driver that lists it, which answers with the steps the product is about to take by itself. One that the model
  does not have there fails the scenario (`extra-step`). No scenario asks for such a step, so without this it goes unseen.

A perform answers in one of five ways:

- `done`;
- `refused`, with a `code`, and `uncoded: true` when the adapter cannot see the product's code (a page
  that shows only a sentence, a disabled button). The refusal is still checked; its code is not;
- `waiting`, when the product holds the call, neither performing nor refusing it. Answer it once that is known (the
  database lists the session as blocked, the product says so), not because no answer came for a while. The next
  `reset` has to end the call;
- `unsupported`, when the driver has no way to attempt the action through its adapter. For an attempt
  the model forbids, the refusal is listed not checked and the scenario goes on. For a step the model
  allows, the scenario ends NOT CHECKED: never passed, never an error, never a failed exit code.
- `fault`, when the driver broke. This is never a product verdict.

`run --jobs N` starts N copies of the driver and runs one scenario on each at a time, reporting in scenario
order. Each copy must stand alone (its own directory, data and ports), since two resets run at once. Two things
differ from a serial run:

- With `--refusals`, each forbidden attempt is still tried once per reachable world, but which scenario tries it
  depends on timing. A failing refusal probe can therefore be reported on a different scenario from one run to
  the next. Pass or fail, the counts and the coverage do not change.
- A driver that crashes fails the scenario it was running as an error (exit 3). That scenario is not retried,
  the crashed driver takes no more, and the other drivers finish the rest.

React hooks have a driver kit of their own, run under Vitest: `drivers/react-hooks`, described in
[docs/react-hooks.md](docs/react-hooks.md).

A .NET driver references `Statewalk.DriverKit` and implements `IDriverHandler`. See `samples/order` for a
toy one. [testwalk's members sample](https://github.com/standardbeagle/testwalk/tree/main/samples/members) is a
Python driver that drives a running web app over HTTP. statewalk never
waits on a timer. Waiting for the product is the driver's job, done on events such as a Playwright wait
for a state with a deadline.

### A driver answers only from what the product shows

Answer a look from the product: the page, the API's answer, the request that is on its way. Never answer it from the driver's own notes of what it has done.
Such a driver repeats the model's expectation and passes on the bug: one that counted the saves it had asked for said `Queued` while the product had dropped the second.
Where the product shows two states the same way, give them the same `observe-as` in the model and answer with that name. The generated scenarios then
go on to the step that tells them apart.

### A large driver is a finding about the application

Where the application's state is explicit, a driver is one call for an action and one read for a look, simple enough to need no tests of its own.
Where it is not, the driver has to work out the state, control the timing and fake the setup, and it grows. So its size says how hard the
application is to test. `statewalk testability tests/Drivers` lists the drivers of more than 200 lines and the places that made them so;
`run --driver-source` adds the same to a run, and never fails it.

Making such a driver shorter only hides this. Turn each place into a refactoring task of the application instead: make the state explicit, and give it a direct
way in. The steps are under "Large drivers" in [docs/cli.md](docs/cli.md).

### One model through every level

This is the normal way to use a model of an application. The model names the levels it has to run at, and a `binders.kdl` gives each its driver:

```kdl
binder "classes" driver="dotnet out/Orders.Driver.dll classes" { performs "Order.*"; observes "Order"; }
binder "api" driver="dotnet out/Orders.Driver.dll api" { performs "Order.*"; observes "Order"; }
binder "ui" driver="node test/ui-driver.mjs" { performs "Order.*"; observes "Order"; }
```

`statewalk run order.kdl --binders binders.kdl` runs them one after the other, lowest first:

| level | runs |
|---|---|
| `classes` | every move, every pair of moves, every refusal, parameter value and invariant |
| `api` | the same, where it can be reached |
| `ui` | every move once, and the refusals a user can see |

Each level is built on the one below it, so the lowest that fails is where to look. With a fault in the page alone, the sample's run ends with

```
level classes  PASS        transitions 14/14, refusals 52/52, params 1/1, invariants 1/1, pairs 114/114
level api      PASS        transitions 14/14, refusals 52/52, params 1/1, invariants 1/1, pairs 114/114
level ui       FAIL        transitions 12/14, refusals 2/52  (the observed state differs from the model after approve on o1 as max)
the product first differs from the model at level ui; it agrees at classes and api
```

What a level did not do is listed with its reason, such as `the page shows a customer no approve button on this order`: the driver gives that as the
message of `unsupported`. A level nothing ran at fails, and so does one where something that can be done was not. `samples/order` is the whole example.

### Models too large to drive

A model stops being fully drivable long before it is as large as the product. A `spaces.kdl` lists the state spaces of a project, and each says what is known of it: `complete`, `partial`,
`fuzzed` (seeded walks), `proved` (for every value, about the model) or `concept`. `statewalk spaces spaces.kdl` holds each to its claim and reports by kind, `--estimate` says how large each is
before a long run, a small concept model can pick the paths worth the product's time, and a rule that two spaces share is checked in a small home of its own.
`samples/spaces` has all of it; see "State spaces" in [docs/cli.md](docs/cli.md).

### One page alone

While you work on one page, a walk through the whole flow to it is slow. The model can name the page, the states it starts from and the actions on it:

```kdl
page "my-order" { starts "Order.Draft" "Order.Rejected"; actions "Order.submit" "Order.revise" "Order.cancel"; }
```

`statewalk run order.kdl --binders binders.kdl --page my-order` gets to each of those states through the API, or restores a checkpoint of it, and does every move of the page
through the UI. The API then reads the result too, so a page that looks right and saved the wrong thing fails. See "Pages" in [docs/cli.md](docs/cli.md).

### Several ways into one product

When running everything at every level costs too much, leave `levels` out, and each thing is checked once, where that is cheapest. A model never says how the product is reached. A `binders.kdl` lists the ways, cheapest first, each with its driver, the actions it
performs and the machines it observes. `statewalk place` sends every transition, refusal, parameter value and invariant to the first
binder that can check it, and lists what no run has checked and what no binder can. `statewalk run --binder api` then
runs only what is placed there, and each action once through that layer. A `configuration` in that file joins several binders into one way in, and they hand
each other ids and sessions; `cast` and `data` run the scenarios for several people and rows (`samples/weeks/binders.kdl`). `statewalk run --variants` tests the driver itself: on the path
where a variant breaks its rule, a driver that looks at the product must report a mismatch. Try it with `samples/weeks/binders.kdl`; the details are in
[docs/cli.md](docs/cli.md) and [docs/design/binders.md](docs/design/binders.md).

### Executions somebody else drove

Existing tests, and the product in use, take paths too. `statewalk explain order.kdl trace.jsonl` reads what they did as JSON lines and says
whether the model allows it, even when events overlap or some were not seen. See "Explaining a trace" in [docs/cli.md](docs/cli.md).

### A second look, inside

What the product shows decides whether a scenario passes. A driver may also say what the product holds inside, as `probe` in its observe
reply. When the two differ, `run` reports `probe-disagrees` beside the verdict: a failed scenario then tells whether the product did the wrong
thing or only shows it wrongly, and a passed one can still uncover a page that is right by accident. In .NET, `Seams.Probe($"order.{id}.state", state)` from
[Statewalk.Seams](src/Statewalk.Seams/README.md) hands the value out, and is compiled out of every normal build.

### Races: pause points

A race model's actors are threads or processes, and each of its actions is one atomic step (a lock, a
compare-and-swap, a rename, a timer). To drive its interleavings through the real code, put a pause point between
the steps with [Statewalk.Seams](src/Statewalk.Seams/README.md): `Seams.At("lease.proven")` is compiled out of every
normal build, and the driver's `SeamControl` (in process) or `SeamDirectory` (across processes) parks each actor at
the point its next step begins. `SeamsAbsence.Assert` proves a shipped build carries none of it. The guide:
[Finding races with pause points](https://dev.standardbeagle.com/testwalk/models/races/).

[`samples/queues`](samples/queues/README.md) is a whole example: a queue on a mutex and one on message passing, held to the same promises, with faults
that each break one of them in the model and in the real code.

## Try it

```
dotnet test Statewalk.slnx
dotnet run --project src/Statewalk -- check samples/order/order.kdl
dotnet build samples/order/Order.Driver
dotnet run --project src/Statewalk -- run samples/order/order.kdl --binders samples/order/binders.kdl
ORDER_BUG=cancel-submitted ...   # the same run with a defect in the classes fails there, with its path
ORDER_BUG=stale-view ...         # in the API alone
ORDER_BUG=stale-page ...         # in the UI alone

# one page, from where the API gets it
dotnet run --project src/Statewalk -- run samples/order/order.kdl --binders samples/order/binders.kdl --page my-order
ORDER_BUG=unsaved-submit ...     # the page looks right and never sends the order

# one driver, without levels
dotnet run --project src/Statewalk -- gen samples/order/order.kdl --out out/order-features
dotnet run --project src/Statewalk -- run samples/order/order.kdl out/order-features \
    --driver "dotnet samples/order/Order.Driver/bin/Debug/net10.0/Order.Driver.dll" --refusals

# a shop in a browser (python3; a stand-in for the browser)
dotnet run --project src/Statewalk -- gen samples/browser/shop.kdl --out out/shop
dotnet run --project src/Statewalk -- run samples/browser/shop.kdl out/shop --driver "python3 samples/browser/shop_driver.py"
    # with `shop_driver.py double`, a double press makes two orders; also: back, draft, tab

# a shop with a state space of every kind of evidence (python3, and docker for the proof)
dotnet run --project src/Statewalk -- spaces samples/spaces/spaces.kdl
dotnet run --project src/Statewalk -- spaces samples/spaces/spaces.kdl --space orders --driver "python3 samples/spaces/shop_driver.py paid-cancel-keeps"
```

DESIGN.md explains why it works the way it does.

## Use it with testwalk

[testwalk](https://github.com/standardbeagle/testwalk)'s `models` tier runs `statewalk check`, `tlc` and `run`
beside a project's other test tiers, fails an application model that no driver runs, and reports each failing scenario the moment it fails, with the command that
reproduces it. `statewalk serve` is a driver for testwalk instead: each scenario is then a test that testwalk can select, run in
parallel, and leave out when a run that was cut short is resumed.

## Licence

Licensed under either of

- Apache License, Version 2.0 ([LICENSE-APACHE](LICENSE-APACHE) or http://www.apache.org/licenses/LICENSE-2.0)
- MIT license ([LICENSE-MIT](LICENSE-MIT) or http://opensource.org/licenses/MIT)

at your option.

Unless you explicitly state otherwise, any contribution intentionally submitted for inclusion in this project by
you, as defined in the Apache-2.0 license, shall be dual licensed as above, without any additional terms or
conditions.
