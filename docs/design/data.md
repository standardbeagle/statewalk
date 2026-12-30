# Data in models: records, flows, views and node bindings

Status: accepted on 26 December 2026. The trial that could stop it is over (see "The trial"), and the language was kept. **It is new and may still
change:** a later minor release can rename or alter a form, and the changelog will say so. Models that use none of it are not affected.
Built: records, cases, references, sets, who acts, shared records, bindings and configurations. Not built, and only a sketch below: lists, taking one member out of
a set, `flow`, any view but a state, finding states that behave the same, naming the field that costs most, and the comparison with product tables. The README's model section is the reference. It builds on
[binders](binders.md) and [variants](variants.md).

A model is a small world of typed records. An action is a guarded change to that world. States, diagrams, flows, tests and docs are views of it.

## Why

A guard reads state names, never fields. Data that decides something therefore becomes more states, more machines or more copies.
A pattern search over 608 different models in 11 repositories found (approximate; not every hit is a workaround):

| Found | Models |
|---|---|
| every machine has one instance: machines used as variables | 450 |
| a guard names one particular instance | 523 |
| a machine with two states (No/Yes, Off/On) | 401 |
| a guard marked `bound` | 313 |
| the same machine declared twice | 47 |
| an int that is only 0 or 1 | 30 |
| a string that only takes fixed words | 26 |
| data multiplied into state names | 16 |

**The rule.** If a problem fits statewalk and its model still needs a workaround, that is a fault in statewalk. A problem that does not fit uses
something else, and `check` and the docs say so early.

| Fits | Does not fit |
|---|---|
| what is allowed next depends on what happened before | one call with one answer: SQL text, rows, parsing, schemas |
| ownership, leases, approvals, queues, budgets, retries, crashes | calculations, money, formats, layout |
| a few values show the rule | exact timing, load, very large data |

## Records

A machine is a record. Its fields are a choice, a flag, an int with a range, a reference to a record or none, a set or a list with a maximum
length, and text and minutes as today. A table row is a record and a foreign key is a reference.

Built: all but the list, and taking a single member out of a set. No model of the trial needs them.

## Actions with cases

Guards read data. An action lists its cases in order and the first that holds is taken, so every step has one result. One form changes other
records, by reference or by condition. Expressions have `count`, `sum`, `any` and `all`.

```kdl
action "look" environment=#true {
    param "saw" one-of="calm waits asleep over spins"
    case "saw in (calm, waits, asleep)" { set "looks" "0"; set "spun" "0"; }
    case "notice == error"
    case "saw == spins and spun >= 1" { set "notice" "error"; }
    else { set "looks" "1"; }
}
invariant "fits" "sum(Job.cores where state is Admitted) <= 32"
```

## Flows

Not built. No model of the trial needed them.

Work in several steps is written as steps. statewalk interleaves the copies and can stop one after any step, as a crash would.

```kdl
flow "move" by="window" copies=2 may-stop=#true {
    step "hold"   { requires "item is Waiting"; change "item" { to "Held"; set "holder" "self"; } }
    step "remove" { requires "item.holder == self"; change "item" { to "Gone"; } }
}
```

## Views

A state can be a named condition on data; `check` proves that every reachable world is in exactly one. Any other view is one line and gives its
own diagram. For a goal, the shortest flow to it is drawn as a sequence diagram. Diagrams are always generated.

A product that keeps its lifecycle as data (a table of states and transitions) has that table read, drawn and compared with the model. It never
becomes the model: the product would be graded against itself. Traces are drawn on the diagram: arrows used, how often, and what is not in the model.

## Equivalent states

- **They look the same:** one view, or `observe-as`.
- **They differ only in which copy is which:** interchangeable copies count once.
- **They behave the same from here on** (not built): `check` reports them and never merges them silently. A rule may tell them apart, or the product should
  and the model forgot it. In the rewritten `runaway` model 17 worlds have 12 behaviours.

## Shared record types

Built. Models share a record type: its fields and references, with its binding. They do not share lifecycles: templates were
[measured](binders.md#templates) and dropped.

```kdl
// notice.kdl
record "Notice" { field "standing" type="int" min=0 max=2 observe="how many notices stand in the inbox" }
// each model
include "notice.kdl"
```

A `record` is a machine without states and actions, and an included file holds nothing else. Its binding is a binder that only looks at it, which every
model's configuration can use.

## Who acts

Built. `actor` in a guard, a case or a value is the name of whoever performs the action, and `ref="actor"` is a field that holds one:
`requires "actor != submitter"`. Without it, a rule such as "nobody approves their own week" needs an instance for each person that
stands for nobody in the product. A role stands for everybody who has it: `approver is lead`, `actor in (lead, guest)`.

## Node bindings

Built, in `binders.kdl`, since a model never names an implementation. A binding belongs to a step or to a look at a record and says what it needs and
what it gives. statewalk connects them, and finds a flow that lacks something before a driver starts.

```kdl
binder "api" driver="..." {
    performs "Week.*"
    observes "Week"
    bind "reset" { gives "actor.session"; }
    bind "Week.create" { needs "actor.session"; gives "self.id"; }
    bind "Week" { needs "self.id"; }
}
cast "approver" "colleague" "team-lead"
data "weeks.json"
```

- Nodes pass on identities (ids, sessions, version tokens), never expected values. What a record should hold comes from the model, what it does
  hold is read fresh. Otherwise a wrong value from one node confirms itself in the next.
- A value belongs to who acts, to the record acted on or to the one a parameter names. That is what a name says (`actor.session`, `self.id`), in place of a type.
- A binding reports fields and statewalk derives the state name, so a renamed or split state does not touch the driver.
- When a node fails, the nodes that need its result are not checked. One fault gives one failure.
- The scenarios run for each cast and each row, every two of them together at least once, and the report says how many combinations it left out.
  `gen` chooses the values of an action's parameters in the same way (`Pairwise`), within a budget: see [Combined values](../cli.md#combined-values).
  People whom the model treats differently are actors with roles of their own; a cast is for people it must treat alike.
- A row or a result changes the path only through the model: a row gives starting values and parameters, never an expectation.

## Configurations

Built. A configuration says which binder serves each step and look: domain code with a simulated database, a real server on one of its
databases, or a browser. One flow can mix them. The validations are written once.

```kdl
configuration "simulated" { use "domain"; use "inbox"; }
configuration "server"    { use "browser" "Week.approve"; use "api"; use "inbox"; }
```

- A simulated part runs through the same model as the real one. Where the two differ, results from it do not count.
- A pass counts for its configuration only. `place` lists every obligation once for each configuration.
- **Choice by change** (testwalk's work, not approved yet; statewalk names the obligations and where each can be proven). Each run records which code an
  obligation touched, per configuration. A change selects those, its kind picks the configuration, and an unclear reach (shared code, settings, migrations, a
  changed model) runs more. The full set runs at merge and release and counts what the choice would have missed.

## Fast and honest

- A field that no guard, rule or view reads adds no worlds; the runner still compares it.
- `check` names the field that costs most (not built). A search that was cut short never passes.
- Scenarios cover every case, each condition true and false, and the edges of each range. They do not grow with the number of worlds.
- Everything exports to TLA+ and TLC finds the same number of distinct worlds. That is why there is no embedded code and no clock type.
- Existing models and drivers keep working unchanged.

## The trial

Fixed before measuring. Six of our hardest models are rewritten. Two of them share a record type and its binding, and one is a BifrostQL flow with several
roles that runs in two configurations. It goes on only if, together:

1. the models are at least a third shorter,
2. every fault their variants and product runs catch now is still caught,
3. none needs a workaround.

Driver lines before and after are counted and published too. If it fails, the work stops and the figures are published here.

### The six models, before

Written down on 26 December 2026, before any of the language was built. Lines and characters leave out blank lines, comment lines and indentation,
and count the variants. "Code" leaves out descriptions and observe sentences too.

| Model | Repository | Lines | Characters | Code | States | Moves | Effects | Data ops | Machines | Variants | Faults caught | Driver lines |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| `overuse` | BeagleTerm | 337 | 17745 | 13318 | 23 | 184 | 0 | 57 | 1 | 2 | 2 | 311 |
| `backlog-rehost` | BeagleTerm | 352 | 15897 | 9809 | 41 | 58 | 24 | 0 | 8 | 9 | 9 | none, checked only |
| `runaway` | fleet tools (private) | 214 | 10625 | 8119 | 12 | 69 | 0 | 84 | 1 | 1 | 4 rules by 1 variant | 141 |
| `fix-queue` | fleet tools (private) | 169 | 7947 | 4846 | 13 | 53 | 0 | 20 | 1 | 1 | 5 rules by 1 variant | 219 |
| `class-ceiling-passes` | tman | 159 | 7038 | 4887 | 19 | 23 | 0 | 0 | 7 | 0 | 3, by text edits in a script | none, checked only |
| `week-approval` | BifrostQL | 134 | 6348 | 4910 | 9 | 31 | 10 | 10 | 2 | 10 | 10 | 200 |

- `runaway` and `fix-queue` share a record type and its binding: the notice that stands in the user's inbox. Their drivers share 105 more lines for it.
- `class-ceiling-passes` keeps its three faults in a shell script that five models share; about 16 of its 119 lines are this model's, and are not counted above.
- `week-approval` is the BifrostQL flow with several roles: a week is submitted, sent back, approved or opened again, and nobody approves a week they
  created or submitted. There was no model of it: two C# test files (591 lines) held its rules. The people who keep those tests wrote one in today's language first,
  and its row is that model.

**How limit 1 is measured.** Over the six models together, both the lines and the characters fall by at least a third, so that packing two statements into one
line gains nothing. Descriptions and observe sentences are carried over word for word. **Limit 2:** each fault above is a variant of the rewritten model that breaks
the rule it broke before. **Limit 3:** a workaround is a machine, state or field that stands for no thing in the product, or a guard that names one instance
where it means any.

### The six models, after

Counted the same way. "Worlds" is what `check` explores, and TLC finds the same number for each.

| Model | Lines | Characters | Code | States | Moves | Machines | Worlds | Driver lines |
|---|---|---|---|---|---|---|---|---|
| `overuse` | 115 | 6902 | 4132 | 9 | 0 | 1 | 325 | 300 |
| `backlog-rehost` | 176 | 8991 | 5513 | 15 | 16 | 2 | 6356 | none |
| `runaway` | 59 | 4510 | 2554 | 5 | 0 | 1 | 17 | with `fix-queue`: 368, was 360 |
| `fix-queue` | 110 | 6633 | 3918 | 8 | 4 | 1 | 13 | |
| `class-ceiling-passes` | 100 | 5387 | 3542 | 9 | 4 | 2 | 448 | none |
| `week-approval` | 96 | 5526 | 4311 | 3 | 0 | 1 | 58 | 217, was 200; it now runs PostgreSQL too |
| `notice.kdl`, shared by two | 3 | 119 | 59 | 0 | 0 | 0 | | |
| **All, before** | 1365 | 65600 | 45889 | 117 | 418 | 20 | | |
| **All, after** | 659 | 38068 | 24029 | 49 | 24 | 8 | | |

**Limit 1: met.** 52% fewer lines and 42% fewer characters. `week-approval`'s binders file (4 lines, 405 characters) is not
counted; with it the characters fall by 41%. It is not met by each model alone: `fix-queue` saves 17% of its characters, `week-approval` 13%.
The drivers did not get shorter.

**Limit 2: met.** Every variant breaks the rule it broke before. The same faults were also put into the products, and the original and the rewritten model each asked:

| Model | Faults | Caught by both | By neither | By the original only |
|---|---|---|---|---|
| `fix-queue` (generated) | 100 | 61 | 39 | 0 |
| `runaway` (generated) | 81 | 41 | 40 | 0 |
| `overuse` (by hand) | 24 | 20 | 4 | 0 |
| `week-approval` (by hand, on two databases) | 15 | 15 | 0 | 0 |

`backlog-rehost` and `class-ceiling-passes` have no driver, so only their variants count. The rewritten models have fewer states and so fewer scenarios:
1779 became 1291 for `overuse`, 446 became 194 for `runaway`, 278 became 226 for `fix-queue`, 543 became 166 for `week-approval`.

**Limit 3: judged by the maintainer on 26 December 2026, who kept the language.** No machine or state stands for nothing any more, and no guard or rule names a person where it means a role. That took two
additions during the trial, sets and roles in expressions, both because of `week-approval`. What is left:

- `week-approval` has two fields the product does not hold: `submitters`, everybody who ever submitted the week, and `offeredTo`. Its rules compare the product's own
  record with them, and the original had both. By the letter they are workarounds; they are also the only way to say what the record should have held.
- Because the driver cannot report them, `run --binder` calls 44 of the 53 obligations of `week-approval` not checked, though the scenarios run and catch the faults.
- No word says that a binder cannot ask for refusals. `run --binder` tries them and fails, for the originals too.

### What speaks against it

- Sets and roles in expressions were added during the trial, because `week-approval` needed them. The language was fitted to one of its own six tests.
- The rewritten models run fewer scenarios (figures above). The faults say nothing was lost by it, but only for those faults: 220 in four models, of which 83 were
  caught by neither side.
- Two of the six models have no driver. Nothing but their variants compares the rewrite with the original.
- Some of what the originals caught is gone. The shared binding of the notice counts notices by key, so a second post of the same notice is no longer seen. The driver of
  `runaway` leaves the field `spun` out while the finding is major. One rule of `overuse` was dropped, since it follows from the states.
- An action cannot have a guard marked `bound` and a product rule in `requires` together. `week-approval` writes its rule as a `case` for that reason.
- `serve` runs no casts or rows, and `explain` does not read a model whose data decides.
- The drivers did not get shorter, and the language is more to learn: `case`, `ref`, `change`, `let`, `where`, `record` and `include`.

Next, in this order, and only when a model needs it: views and diagrams, comparison with product tables, choice by change.
