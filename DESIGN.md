# statewalk design

## What it is for

statewalk checks a built product against a model of its lifecycles that was written from the product's
spec. The model is small: the states a person can see, the actions that move between them, who may act,
and the rules that must always hold. From it, statewalk can:

- prove the model itself is sound, with BFS and TLC: no reachable world breaks an invariant, and nothing
  gets stuck;
- generate a covering set of scenarios;
- drive the real product through them, comparing after every step;
- report a disagreement with the model's shortest path to it, and replay that path once to see whether the
  mismatch recurs.

Exploration is breadth-first in declaration order, so the same model always generates the same scenarios and the
same shortest paths. Only a `fuzzed` space draws lots, from a seed that gives the same walks every time.

## What a model proves

A sound model says nothing about the product: `check` and `tlc` never start it. Counted together, models that were only checked read as test
coverage they are not. So a model has a kind. An **application** model is evidence about the application once a driver has run it against the real code; a
**concept** model is evidence about a design and never about the application, whatever driver it runs with.

- The kind is stated, not worked out from the files. Whether a driver runs the real code cannot be seen from here, and a model that should have a driver looks
  the same as one that needs none.
- Left out, it is `application`. The mistake is then a model that asks for a driver it does not need, not one that quietly counts for nothing.
- It changes no verdict: the same model has the same states and violations. Which kinds a project requires to be driven is the test runner's rule (testwalk's models tier).

## State spaces

One model cannot be small enough to explore and large enough to be the whole product. A project therefore has several spaces (`spaces.kdl`), and each names what kind of evidence
it has: `complete`, `partial`, `fuzzed`, `proved` or `concept`. [docs/design/state-spaces.md](docs/design/state-spaces.md) has the reasons and the measurements. In short:

- **The kind is a claim, and the run is held to it.** statewalk says how large a space is and suggests a kind; it never changes one, since a claim that adjusts itself says nothing.
- **Kinds are not added up.** A proof is about the model and a walk is about the product. One percentage over both would be true of neither.
- **Scenarios are the common form.** A tour, a walk and a scouted path are all scenarios of the text kind, so one runner judges them, one shrinker makes them smaller, and `run` takes their files.
- **The home of a rule allows at least what the full models allow.** That is what makes a small model's result count for a large one, so it is checked move by move and not by comparing texts.

## Model semantics

- A **world** is the state of every declared instance. The initial world puts each instance in its
  `initial`, or in the machine's initial state.
- A **step** is (action, instance, actor). It is enabled when the instance's state has a move for the
  action, the `requires` expression holds in the world, and the actor's role is listed.
  - Moves must be deterministic: one move per from-state.
  - The move and every effect are applied to the pre-step world. An `effect machine=` changes the
    machine's other instances, never the acting one. An effect inside a `move { }` applies only when that
    move is taken, after the action's own, so an action whose moves change different neighbours (reactivate
    an archived-active person, or an archived-pending one) says so directly instead of leaning on which
    neighbour happens to be in the effect's from-state.
  - `requires` reads the world with `self` bound to the acting instance, so a guard can depend on the
    instance's own state as well as its neighbours'.
- An **unborn** state is an instance the product has not created yet. The model names it so that scenarios
  can say "a second link". The product has no identity for it until a `creates` action brings it into
  being, so:
  - statewalk never probes refusals on it;
  - the driver binds the product's identity (a token, a row id) when the creating action succeeds.
- An **environment** action is something that happens to the product rather than something a person asks
  for, such as seven days passing. A driver performs it through the product's environment: a clock, or
  SQL on an expiry. statewalk never asks the product to refuse one. An environment action that declares a
  `clock` is time passing as such, and goes to the driver as its own op, `advance`, carrying how far
  (`clockBy`) or to which named instant (`clockTo`): one clock binding in the driver serves every
  time-driven rule (auto-lock and auto-submit at a deadline), instead of a binding per action. A build with
  no test clock answers `unsupported`, and a driver that never declared the `clock` capability is never
  asked, so the rule reads as not checked rather than as an error.
- A `requires` marked `bound=#true` states the model's own limit, such as "the one declared new entry
  is still unborn", rather than a product rule. A world where it fails is never probed for a refusal,
  because the product has no such limit to refuse with.
- A `requires` marked `waits=#true` is a rule the product keeps by waiting: where it fails, the attempt is held.
  To the state space it is a guard like any other, so a world where everybody waits for another is a deadlock.
  Against the product it is an attempt of its own: the driver has to answer `waiting`, and nothing may have
  changed. The held call would act later, on whatever a scenario did next, so the scenario ends there.
- An action marked `follows=#true` is nobody's step. After each step the model takes every such action whose guard holds, one at
  a time in declaration order, each reading the world the one before it left, until none is enabled. Only the end is a world: no
  invariant is judged in between, no scenario stops there, and the TLA+ export goes through the same chain (`Follow`), so TLC counts the same states.
  - Declaration order is only how the model is computed, not a claim about the product. `check` tries every other order and reports
    `ambiguous-follow` when one ends elsewhere, and `endless-follow` when a chain comes back to where it was.
  - Looking at every order costs up to 2^n for n waiters that go on at once. It stops at the state limit, and the exploration then counts as truncated.
  - The driver's `done` speaks for the step performed and never for what followed. Where everything the driver shows would look the same had the
    follower not been taken, its transition is not checked, and `place` says so.
  - Each is a transition of its own for coverage and for binders, shown by the step that brings it about. Pairs are of performed steps only.
- `eventually "name" "expression" within=N` speaks of the ways on from a world, so it is judged on the whole graph and no run of the
  product can show it: it is no obligation of a run or a binder. The TLA+ export leaves a rule with a bound out (`tlc` says so). A driver can still be tested with a variant that breaks it.
  - Actions marked `fault=#true` are taken to reach a world, never to go on from it. The bound is the longest way, not the shortest.
  - With `within=N` no fairness is assumed. In a model where two parties can go on taking turns for ever while the lease waits to expire, the rule breaks, with that circle as
    the way. The model then has to say what ends it, or the rule gives up its bound.
  - A step that leaves the world as it was is no way on. A world at the model's capacity is judged only by the ways on it has (a creation that is a fault makes no capacity: it does not happen any more), and a graph cut off at the state limit is not judged at all.
- **Fairness** (`fair="weak"`, `fair="strong"`, on an action or a machine) is what an `eventually` without `within=` may assume. It is off by default, and `check` and the contract print it beside
  the rules, because their result depends on it and nothing tests it.
  - Without a bound, because under fairness a party may take any finite number of turns before another's comes, so no N could hold.
  - Weak: a step that stays possible is taken in the end. Strong: one that is possible again and again is. Weak is too little for a poller behind a lock: each time it takes the lock, the
    producer's `lock` is not possible, so it never *stays* possible. There `lock` has to be strong, and weak is enough for every step taken while holding it.
  - A turn is an action's on one instance, whatever its parameters. Actions that follow have no turn of their own, and a fault is never owed one.
  - Besides, something goes on as long as any step but a fault can. A rule with a bound takes that for granted too.
  - The search (`FairWays`) looks among the worlds without the expression for one nothing goes on from, and for a fair circle. It takes each strongly connected set: one that
    passes over a weakly fair step which is possible in all of it has no fair circle; where it passes over a strongly fair one, the worlds where that is possible are taken out and the rest is
    looked at again. The way it prints takes each declared turn, so it can be longer than the shortest circle.
  - The TLA+ export says it as `WF_vars` and `SF_vars` in `Spec`, with `WF_vars(Goes)` for "something goes on", and each rule as `<>[][Goes]_vars => []<>(...)`: if faults stop, it comes true again and
    again. `ModelEnds` is the exemption at capacity. Where data decides nothing the search leaves it out, and a step that only counts is no way on, so the property is in a module without the data.
  - TLC stops at the first thing that breaks, and older releases do not name a temporal property. `tlc` then runs each rule by itself. TLC splits on every `SF`, so its cost is exponential in them.
- **Settled** means every instance is terminal or unborn. A world with no enabled step that is not settled
  is a **deadlock**. The exception is a world where a creating action is held back only because every
  declared instance already exists. That world is at the model's capacity, not stuck, and both the BFS and
  the TLA+ export (`AtCapacity`) treat it as an end.
- **Observation** maps model states to what the product shows (`observe-as`). Two model states that look
  the same are told apart only by what happens next, which is what the transition pairs exercise, and what a
  generated scenario goes on to where it ends in such a state ("Coverage").

## Data

States stay names; data rides beside them. A machine's `field`s give every instance typed values
(`int`, `minutes`, `string`), and an action's `set`/`add`/`keep` ops say how a step changes them. Ops on
the action apply whichever move is taken; ops inside a `move { }` apply only on that move, which is how
"stop adds the elapsed time" and "stop on a stopped entry changes nothing" live in one action. Every op
reads the world before the step, so a copy (`set entryC.notes notes`) copies the old value; a field no op
names is unchanged, and `keep` says so out loud for the reader.

Values that come from outside the model have two forms:

- **Parameters** (`param.NAME`): what the scenario asks for, typed and with a domain. A value outside the
  domain is an attempt the model forbids (reason `param`), expected refused with the parameter's
  `refusal` code. For time passing, a parameter of the *environment* is the honest form: the driver makes
  that much time pass (moves a start time back, advances a test clock) and the model adds exactly that.
- **Reported values** (`reported.NAME`): what the driver measured and the model cannot know, declared with
  `report` and returned in the `done` reply's `fields`. Use one when the product has no test clock and the
  driver cannot set the time: the model then checks the product used the delta the driver saw, once.

`check` explores data breadth-first alongside states (`DataSpace`): each parameter a data op reads is
tried at its in-domain boundaries and default, each reported value at its min, default and max. A
parameter no op reads cannot change data and is not varied. A world whose bounded field is past its
`bound` is checked against every invariant but explored no further. The TLA+ export writes the same
bounded system (`\E` over the same values, `InBound` on every action, `Done` when out of bound), so TLC's
distinct-state count equals `check`'s: 47 and 47 on `samples/timer`.

The runner keeps the model's data for the scenario and, after every step, compares every field `observe`
returns. An int agrees within the field's `tolerance`, and an agreeing observation re-anchors the model's
value, so real-time rounding never accumulates over a scenario. A value the model does not know (a
reported value the driver left out) is taken from the first observation. A refusal must change no data.
Machine invariants are judged over the observed data for each instance that exists; a field nobody
observed is unknown, and an unknown read neither holds nor breaks.

## Running a scenario

1. `reset` with the model's fixture, then observe every instance and check the invariants on the observed
   world.
2. For each `Do`:
   - an allowed step must come back `done`. The runner then observes every instance and compares each one
     with the model's next world;
   - a forbidden step must come back `refused`, and a fresh observation must equal the world before it.
     `Expect refused <code>` also checks the code.
3. With `--refusals`, after every step the runner tries every forbidden attempt the model can name in that
   world (state, guard and role, one actor per role). It expects each one refused with no change.
4. The invariants are checked over the observed world, mapped back to model states, after every step. An
   invariant can therefore fail on a product that matches the model state for state, if the model
   permitted the world: TLC and `check` exist to catch that before a run.
5. On the first disagreement the runner stops the scenario and reports:
   - what was expected and what was observed;
   - the smallest path that still fails, and whether the failure came back at all (see below).

The runner never sleeps and never retries. A driver must answer each request by its deadline, or the
reply is a fault. A fault ends the scenario as an Error, which is never a pass. `unsupported` for a step
the model allows ends the scenario as **Not checked**: the adapter has no surface for it, nothing was
attempted, and nothing about the product is known. It is not a pass, and it is not an error either, since
nothing broke; JUnit shows it as skipped and it does not fail the exit code. The same holds for a reset the
driver answers `unsupported` (the build cannot set up the fixture, say a person model on a build without
Invite: `fixture-unsupported`), and for a move the model declares has no surface on the adapter
(`surface="api"`): a no-op self-loop such as resume while Running, which the ui offers no control for, is
passed over and counted as satisfied rather than leaving every scenario through it not checked. An expected refusal the driver
cannot attempt changed nothing, so the scenario goes on, and the attempt is listed on the result as not
checked. So is a probe for a role the model marks `no-route`, which is never sent.

A refusal's code is checked when the model names one (`refusal`, or a parameter's `refusal=`) or the
scenario writes `Expect refused <code>`. A driver whose adapter cannot see the code (a page that shows a
sentence, a disabled control) says `uncoded`, and the code is listed as not checked while the refusal
itself still is. An adapter that can map the sentence to the spec's code should, and then the code is
checked like any other.

## Making a failure smaller

`Shrinker` starts from everything the scenario sent up to the failure, refused attempts included, and replays it from a reset. If the
same failure does not come back, the report says so and nothing is shrunk: the product, or something around it, does not depend on the
path alone.

- **The same failure** has the same kind, the same action, the same reason the model forbids it (if it does), and the same refusal code,
  invariant or set of mismatched instances and fields. Expected and observed values are left out: they change with the parameters.
- **Only what the model allows is sent.** Each candidate is walked through the model first. A step on the way that is no longer allowed, or
  no longer forbidden for the same reason, goes too, so leaving out `submit` takes `reject` and `revise` with it. The last step has to stay
  what it was. A candidate dropped here costs no attempt.
- **Order of the search:** without the refused attempts; the model's BFS shortest path to the world before the last step; then halves,
  quarters and single steps left out; then each value, by bisection between its default and where it is. Steps and values are gone through again
  until nothing changes, so in the end every single step and every move of one place has failed to reproduce it. That is a local minimum: a
  smaller path that needs two values to change at once is not looked for.
- **The simplest value** is the parameter's default, which every parameter has to declare. Actors and instances are not changed.
- **It ends early** at the limit of attempts or when the driver faults, since a driver that has ended would let every candidate look
  harmless. The path so far is then reported as one that may not be the smallest.

Replays count for no coverage. With `--shrink-limit 0`, and in a run of a page, whose way to the page is not the scenario's, the runner
only confirms the BFS shortest path plus the failing step; for a failure that depends on data it reports the path the run took.

## Coverage

- **Transitions** are the local (machine, action, instance, from, to) moves that the reachable worlds
  enable.
- **Pairs** are consecutive transitions along a reachable path.
- **Refusals** are the probe keys `Machine.action instance@state by role (reason)` over all reachable
  worlds.

- **Parameter values** are each parameter's generation variants (`Params.Variants`): min, default, max,
  every choice, and one past each bound when the parameter names its refusal.
- **Data** is counted per `Machine.field`: how many observations compared it, and how many observations of
  an existing instance left it out.

`gen` writes one scenario per transition, per pair, per world that has probes and per parameter value, and
those that have every two values of an action's parameters together. The last are no target of their own: `gen` says what they leave out.

**A scenario does not stop where the product could be in another state and look the same.** A second save that waits behind the first and one that
was dropped look alike until the first is answered, so a scenario that ends there passes on the bug. Where a transition, a pair or an in-domain
parameter value ends in a state that shares its `observe-as` with others of its machine, `gen` compares the world it ended in with the same
world with the other state put in, and adds the shortest further steps after which the two differ: in what is observed, or in whether the step is allowed.

- Of steps that tell equally soon, one of the environment comes first. The answer to what is on its way disturbs less than another act of a person,
  which could repair what it should show.
- Every instance of the end world counts, not only the one that acted: an effect elsewhere is as hidden.
- The steps are the model's own, and at a binder those the binder performs, on the machines it observes. A comment in the scenario says which states they tell apart.
- States that no steps tell apart are left as they are. So are the states of a view, which follow from its fields.
- Where one way cannot tell all look-alikes apart, the one that tells most is taken, then the shortest, then the one with fewest acts of a person.
- Whether a field differs is judged from the data of the shortest path to that world, with every parameter at its default.
- Refusal scenarios stay in the world they probe, and nothing can follow a wait.
- It rests on the model saying which states look alike. A driver that answers `Queued` from its own list of what was done hides the
  same bug, and no scenario can show it: `gen` cannot know that the product never said so.

`run` reports which targets the run actually touched. Probes the driver answered `unsupported`, probes with
no route, allowed steps the driver cannot perform and codes the adapter cannot see are each listed
separately: they were not checked.

## Levels

One model runs through the classes, the API and the UI, each with a driver of its own. The same step at each level gives the same
answer or a fault, and because a level is built on the one below it, the lowest that disagrees is where the fault first shows.

- **The model names its levels**, so forgetting one is an error and not a gap nobody sees.
- **A level is a binder placed alone.** What it can reach, why it cannot reach the rest and what its run showed are worked out as for any
  binder ([docs/design/binders.md](docs/design/binders.md)). Evidence never crosses levels: an API that is right says nothing about the page.
- **The depth is fixed.** Classes and API are asked for all moves, pairs and refusals, the UI for each move and each refusal once: a page is slow, and
  which orders are allowed is decided below it.
- **Nothing is left out unsaid.** Whatever did not run at a level is in the report with its reason: the model gives a role no route or a move no surface there,
  no binder performs the action, or the driver answered `unsupported` and said why.

## The integrity rule: bindings belong to the grader

A driver's bindings decide what "perform approve" and "observe o1" mean. A driver written by the people
who built the product can make any product pass. It might bind `observe` to the same table the action
wrote, or bind an action to an internal call that skips the rule under test. **A lying binding passes
everything.** So when statewalk grades a build:

- the model is written from the spec, not from the build;
- the driver is written by the grader, against the spec's public contract only: the operations and routes
  the spec names, and the accessible names of its controls. It never uses the build's internals, its
  tests, or its implementer's own test helpers;
- an action with no public surface is answered `unsupported`. It is not routed through a back door.
  Environment actions are the one exception, and they are named as such in the model.

A driver that follows this rule cites the spec rule each binding rests on, observes through the same public
routes a person would use, and runs SQL, if at all, only for environment actions such as time passing.

## TLC

`statewalk tlc` writes a TLA+ module with:

- one variable per instance (`st_`) and per instance field (`f_`);
- one action per (action, instance), with effects and per-move data as CASE expressions and `\E` over
  the parameter and reported values its data ops read;
- `InBound` on every action when the model has data;
- `Done` as a stuttering step in a settled, at-capacity or out-of-bound world;
- each invariant, plus `TypeOK`.

It runs TLC from `tla2tools.jar` (v1.8.0, fetched once into `~/.cache/statewalk`) in a container:
`eclipse-temurin:21-jre`, `--rm --network none`, labelled `tman.run=$TMAN_RUN_ID`. It never runs on a host
JVM. It reports each invariant violation and deadlock with the shortest trace TLC gives. The BFS in
`check` covers the same ground and should agree with TLC's distinct-state count; TLC is the independent
second opinion.

## Large drivers

A driver translates. Whatever else it does is work the application left to it: it remembers or infers a state the application
does not name, waits for or moves a time the application does not expose, or stands in for a part it cannot do without. A
driver's size is therefore a measure of the application, and `testability` reports it as a finding about the application.

- **It is never a verdict.** A large driver may test perfectly well, so no exit code depends on its size. A limit that failed
  would be met by moving code into helpers, which hides the finding and leaves the application as it was.
- **It is counted by driver, not by file.** One file may hold several.
- **The reasons are signs in the text of the source**, found without compiling it: a driver may be in any language and need not build
  where statewalk runs. A sign says where to look. A person decides whether the application should take that work over.
- **The driver does not report its own size.** The source is named on the command line, so the protocol stays about the product.

## What it does not do (yet)

- **Unbounded data.** Model checking tries boundary values, not every value, and stops at each field's
  `bound`. Only a `proved` space speaks for every value. A rule that only breaks between the tried values is not found by `check` or TLC (the runner
  still checks every value a scenario uses).
- **Concurrency.** Steps run one at a time, and two tabs racing is not modelled.
- **Time.** Only the environment actions and parameters the model declares touch time.
- **Several instances of the same unborn kind.** These are bounded by the declared instances. That bound
  is the reason for the at-capacity end.
