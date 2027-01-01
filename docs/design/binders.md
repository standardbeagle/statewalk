# One model, several binders

Status: accepted. Steps 1 to 5 are built. Step 6 was measured and ended there: no templates.
Step 8 is built, and step 7 is testwalk's. This page builds on
[variants](variants.md).

## The rule

**A model never names an implementation, and a binder never asserts.** The model says what must hold. A binder says how to do a
step and how to look, for one way into the product: its domain code, its API, its page. What nobody binds is reported as
NOT CHECKED, never left out.

A binder is what is called a driver today: any program that speaks the JSON-lines protocol. That protocol stays the base,
and a run with `--driver` works as before.

## Binders and obligations

Binders stand in a file of their own, `binders.kdl`, cheapest first:

```kdl
binder "domain" driver="dotnet out/Orders.Domain.dll" { performs "Order.*"; observes "Order"; }
binder "api"    driver="node test/api-driver.mjs"     { performs "Order.*" "Claim.*"; observes "Order" "Claim"; }
binder "ui"     driver="node test/ui-driver.mjs"      { performs "Order.submit"; observes "Order"; }
```

An **obligation** is what `gen` already counts as a coverage target (each transition, refusal and parameter class), and each
invariant. Pairs of transitions are a way to search, not an obligation, except at a level (below).

**Where an obligation goes.** For each binder, statewalk explores the model with only the actions that binder performs. An
obligation it can reach there, on machines it observes, can be checked there. It goes to the first binder in the file that can.

That one rule also places faults. A lost reply or a restart does not exist in domain code, so that binder does not list the
action, and everything that only follows from it moves to the next binder. No tag in the model is needed.

- `place "refusal" reason="role" at="api"` overrides it, where a rule lives higher up (roles checked in middleware). `code="..."`
  does the same for one refusal code (one that only the layer proving the caller gives). What the named binder cannot reach goes to
  the next one that can.
- Each later binder also gets its wiring: every action it performs, once allowed and once refused.

**What counts as checked.** A transition: taken, with every machine and field it changes observed, so a binder that sees half of its
result does not get it. A refusal: refused, with every machine the action could have changed observed and unchanged, and with the code the
model names, whatever code a scenario expects. A parameter's value: taken by a step, or refused for being that value. An invariant: judged
after every transition that binder can take that touches what the rule reads, with something there for it to hold for; one that nothing there
can disturb is not placed there. A failure outweighs any pass, at whichever binder it came.

**At levels nothing is shared out.** A model that names its levels (`levels "classes" "api" "ui"`) asks each of them for all it can reach. Each
has one binder, placed as if it stood alone in the file, so every rule above holds within the level and no other level counts for it. The classes and
the API then also owe each pair of transitions. The UI owes the transitions, the refusals and the values that are refused. Placing by cost, as above, is
for models without levels: it finds a rule that is broken, and not which level breaks it.

**The report**, `statewalk place <model> [coverage files] --binders FILE`, is a table of obligation by binder:

| | means |
|---|---|
| checked | a run did it and observed the result |
| not checked | placed, and no run has done it, or the binder answered `unsupported` |
| not bindable | no binder can reach it |

It reads the `--coverage` files of the binders' runs. One made from another version of the model, or by a binder declared differently, counts
for nothing, and is named.

**A declaration is checked.** A run fails as a driver fault when a binder answers `unsupported` to a step it says it performs. To an
attempt the model forbids it may (a page has no button to press): that refusal is not checked.

**A binder is tested with variants.** The product is right and the model is wrong on purpose: run the shortest path of a variant
against the real product, and the binder must report a mismatch. One that sees none is blind to that rule. This needs no
change to the product. It cannot test a guard marked `bound`, which is the model's own limit.

The path ends at the first step where the variant and the model differ in something the binder observes. It runs as the model has it first,
and has to pass: otherwise a product or driver that is wrong on that path would look like one that noticed the variant. Every rule of
every variant gets an outcome, and one that cannot be tested at this binder says why.

## Traces

`statewalk explain <model> <trace.jsonl>` asks whether an execution somebody else drove is one the model allows. The product, or
its test harness, writes events:

```json
{"sees": ["Order.*", "Order"]}
{"action": "approve", "id": "o-17", "actor": "max", "begin": 12, "end": 15, "outcome": "done"}
{"state": "Approved", "machine": "Order", "id": "o-17", "at": 16}
```

- **Overlap.** One event is before another only when it ended before the other began. Otherwise every order is tried.
- **Unseen steps.** What `sees` leaves out may happen in between, up to a limit that is printed.
- **Identity.** An id takes a free instance of its machine. With more ids than instances, each group is judged alone, and rules
  that count over a machine are listed as not judged. When the ids share something, a group that is not explained leaves the trace not judged.

| outcome | means |
|---|---|
| explained | at least one order of the events, with unseen steps, is a path of the model |
| broken | an observed state breaks an invariant by itself, in whatever order |
| not explained | no such path was found: the longest explained part and the next event are shown |

A state alone seldom breaks a rule that counts, so an event may also say what was seen of several instances at one moment (`states`). An action
whose reply was lost has the outcome `unknown`. A trace with no event is `empty`, never explained.

*Not explained* is neither pass nor fail. The model may be too narrow, an event may be missing, or the product may be wrong; a
person decides. It has its own count and does not change the exit code.

## Probes

An `observe` reply may carry a second reading, `probe`, taken inside the product. The public reading alone gives the verdict. Where the two
differ, that is a finding of its own, `probe-disagrees`, and the scenario's verdict stays. `Statewalk.Seams` gets
`Seams.Probe(name, value)`, compiled out of normal builds like its pause points, and `SeamsAbsence` proves that too.

The probe is compared with the public reading, not with the model: a rule only the inside can see belongs to a binder that observes it. What
one reading has and the other lacks is counted as not compared, so a probe that compares nothing shows.

## Templates

As designed in [variants](variants.md): `use "lease" as="Claim" { ... }` expands to plain KDL. The first is a lease: claim, renew,
expire, reply lost, holder restarts, given back. It comes with a domain and an API binder.

**It has to earn its place.** Take one real module with a lease and its existing tests. Compare the faults found, the run time, and
the test lines touched when the module's last 20 changes are replayed. Fixed before measuring: templates go on only if
the model version touches at least a third fewer lines in total and finds every fault the tests find. If not, the result is
published here and the work on templates stops.

**Measured in December 2026: it does not, so templates are not built.** The module hands out leases on shared machines, and has
unit tests, models and drivers. Its last 20 changes were taken as they are in the history, lines added plus lines removed. No template
was written: the lines alone settle it, even if a template cost nothing.

| the 20 changes touched | lines |
|---|---|
| unit tests of the module | 1703 |
| of these, in changes about the life of a lease or a reservation (claim, reply lost, holder restarts, given back) | 351 (21%) |
| models of those same changes | 607 |
| drivers of those same changes | 959 |

- A lease template can only replace tests about the life of a lease. That is 21% of the lines, and a third had to go. The rest is
  about who may stop a run, a command that has gone silent, the order of a queue: rules of this product.
- Leave out the five changes that are not about leases, and 351 of 727 lines remain. To save a third of 727, the model version would have
  109 lines for what the tests say in 351. The drivers alone took 959. A template brings no driver for a product's own pause points and
  messages.
- The nine models of leases and reservations have little in common to put in a template: 113 different moves, none of them in more than three
  models. Each describes its own race.

Not measured: faults found and run time, since both conditions had to hold. The changes were sorted by one reader. The numbers
speak about templates, not about models: most of these were written for orders of events, which unit tests rarely force.

## Eventually, within a bound

Built. `eventually "is-released" "l1 is Free" within=6`, with the actions that are faults marked `fault=#true`: from every reachable world, once no fault
happens any more, every way on reaches it in at most 6 steps. No fairness is assumed, so a loop that avoids it is reported
with its path. Without `within=` it has to come true in the end, on the ways that are fair as the model declares it (`fair="weak"`, `fair="strong"`; see "Fairness" in [DESIGN.md](../../DESIGN.md)).

## Waiting is not refusing

Two gaps in the language that race models had to work around:

- Built: a step blocked on a lock is not refused. `requires "lock is Free" waits=#true` generates no refusal probe; a driver answers
  `waiting`.
- Built: a commit that ends another's wait is one step. An action marked `follows=#true` is taken in the same step as whatever makes its
  guard true.

## Ranking tests that exist

A test's trace that the model explains and a variant does not is a test that tells the two apart: it *kills* that variant.
So the variants give a first kill matrix without changing the product. It speaks only about what is modelled; faults put into the code
come beside it. testwalk owns the matrix, the ranking and the quarantine before any deletion.

**Measured in December 2026: the ranking says what to read first, not what to delete.** Two modules of one product, with faults put into the
code by hand. The rules were fixed before the second module was run. A random half of the caught faults ranks the tests. A test the
ranking leaves out is flagged, and the flag is wrong when that test catches a fault of the other half that no kept test catches. 500 rounds.

| | desktops | leases |
|---|---|---|
| tests judged | 227 | 353 |
| faults put in / caught by a test | 10 / 9 | 48 / 35 |
| caught faults that only one test catches | 2 | 21 |
| flag "others catch the same faults" is right | 88% | 63% |
| flag "catches nothing" is right | 98% | 99% |
| any test not kept, flagged blindly, would be right | 97% | 97% |
| faults of the other half lost, keeping only the ranked tests | 22% | 44% |
| the same, keeping as many tests at random | 95% | 93% |

- The ranking is far better than chance at choosing tests that find faults nobody has thought of yet. It still loses up to 44% of them.
- "Others catch the same faults" is a worse reason to drop a test than no reason at all: a test that catches one fault is likely to
  catch the next. testwalk ships no such rule.
- "Catches nothing" is hardly better than flagging blindly. It says that the faults did not reach the test.
- The row "flagged blindly" was worked out after the results were known; the others were fixed before.
- Of the 13 lease faults no test caught, one changes nothing the module can do. The other 12 were gaps in the tests: the list of
  faults nobody catches was the most useful part of the matrix.
- Walking the lease model against the same module caught 10 of the 48, each with a real mismatch, and all 10 were caught by tests too. The
  model leaves out kinds, capacity above one and restarts. For desktops the walk caught 10 of 10, one more than the tests.

A static rule, "a test without an assertion", was tried on the 13,484 tests of the same product. After following helper methods 25 were left. Nearly all
of them check on purpose that nothing is thrown, a few were mistakes of the scan, and one was hollow. testwalk ships no such rule either.

Two modules of one product, faults chosen by one author: another code base can differ.

## Mining rules

Rules can be proposed from recorded states: what never happened in any of them, though the model allows it. A person would accept or drop each.

**Measured in December 2026: not built.** The cases are 484 variants, in one product's models, that break a rule and reach states their model
does not. Random walks of the model, 8 steps each, stand for the recordings. The variant stands for a model somebody forgot a guard in. Three
kinds of rule are proposed: no instance is ever in a state, at most n are, two states never occur together. They are ordered by how surprising it is
that chance never broke them. A proposal is right when the full model never breaks it. The table gives the average over 5 sets of walks.

| | 20 walks | 100 walks | 500 walks |
|---|---|---|---|
| a right one among the first five | 77% | 85% | 88% |
| the same, proposals in random order | 73% | 83% | 86% |
| proposals that are right | 21% | 28% | 36% |
| 103 cases with 100 states or more: a right one among the first five | 46% | 64% | 76% |
| the same, proposals in random order | 40% | 60% | 68% |
| the same 103: proposals that are right | 8% | 12% | 17% |

- The mark set before the run was a right one among the first five in half of the cases, at 100 walks. Mining passed it, but the mark was too
  easy: random order passes it as well, since many cases have only a few proposals.
- Real recordings can be thinner than walks. The desktops module's tests recorded 194 states. With a fourth kind of rule added, a number that equals
  a count, they give 5 proposals. One is right, and the model has it already. The other four say what the tests happened to do, such as "at most two
  desktops are attached".
- A guard missing from the model needs no mining where a driver exists: `run` takes the step the model allows, and the product refuses it.

What is left is a product with recordings and no driver, and there most proposals would be wrong. If that case comes up, measure on its recordings first.

## Who does what

| | |
|---|---|
| statewalk | the language, expansion, exploring, placement, traces, probes |
| testwalk | which binder runs in which tier, the report over a project, the ranking |
| the runner of the machine | when and where it runs |

statewalk also speaks testwalk's driver protocol, so a scenario is a unit testwalk can list, split, stop and resume. Its id is
`<model>/<feature>/<scenario>`, and `inputs` is a digest of everything its result depends on.

## Decided

| question | answer |
|---|---|
| a new layer above both tools? | no |
| one place for each obligation, or all at every level? | at every level the model names; one place when it names none |
| templates? | no: measured, see "Templates" |
| mining rules? | no: measured, see "Mining rules" |
| obligations to binders: declared or inferred? | what a binder can do is declared; the place follows from exploring; runs check both |
| languages for the helper kits | .NET first, then TypeScript; others use the protocol |

## Steps, each useful alone

1. `binders.kdl`, `place`, and `run --binder NAME` with only that binder's scenarios.
2. Binder tests by variant.
3. The driver protocol towards testwalk.
4. `explain`, first on one product area whose tests exist: how many of their assertions does the model already make?
5. Probes.
6. The lease template and its measurement: stopped, see "Templates".
7. The kill matrix in testwalk: built. No rule that calls a test redundant, see "Ranking tests that exist".
8. `eventually`, `waits` and `follows`.
9. Mining rules from recorded states: measured, not built, see "Mining rules".
