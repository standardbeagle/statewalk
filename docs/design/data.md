# Data in models: records, flows, views and node bindings

Status: accepted on 26 December 2026, being built on a branch. It starts with a trial that can stop it (see "The trial"). It builds on
[binders](binders.md) and [variants](variants.md). The syntax below is a sketch.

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
- **They behave the same from here on:** `check` reports them and never merges them silently. A rule may tell them apart, or the product should
  and the model forgot it. In the rewritten `runaway` model 17 worlds have 12 behaviours.

## Shared record types

Models share a record type: its fields, identity and references, with its binding. They do not share lifecycles: templates were
[measured](binders.md#templates) and dropped.

## Node bindings

A binding belongs to a node of the flow and says what it needs and what it gives. statewalk connects them, and `check` finds a flow that lacks
something before anything runs.

```kdl
bind "Order.create"  { needs "as: Session" "tenant: Tenant"; gives "order: Order" }
bind "Order.approve" { needs "as: Session" "order: Order" }

run "order-life" {
    cast "creator"  "owner" "colleague"
    cast "approver" "owner" "colleague" "other-tenant" "anonymous"
    data "orders.json"
}
```

- Nodes pass on identities (ids, sessions, version tokens), never expected values. What a record should hold comes from the model, what it does
  hold is read fresh. Otherwise a wrong value from one node confirms itself in the next.
- A binding reports fields and statewalk derives the state name, so a renamed or split state does not touch the driver.
- When a node fails, the nodes that need its result are not checked. One fault gives one failure.
- The same diagram runs for each cast and data row, and the model says what each may do. Every role is tried on every arrow, every row runs once,
  the rest is covered in pairs, and the report lists what was left out.
- A row or a result changes the path only through a guard in the model, never in a driver.

## Configurations

A configuration says which binding serves each node and what stands behind it: domain code with a simulated database, a real server on one of its
databases, or a browser. One flow can mix them. The validations are written once.

- A simulated part runs through the same model as the real one. Where the two differ, results from it do not count.
- A pass counts for its configuration only. The report is a table of obligation by configuration.
- **Choice by change** (testwalk's work; statewalk names the obligations and where each can be proven). Each run records which code an obligation
  touched, per configuration. A change selects those, its kind picks the configuration, and an unclear reach (shared code, settings, migrations, a changed
  model) runs more. The full set runs at merge and release and counts what the choice would have missed.

## Fast and honest

- A field that no guard, rule or view reads adds no worlds; the runner still compares it.
- `check` names the field that costs most. A search that was cut short never passes.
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
| `week-approval` | BifrostQL | | | | | | | | | | | |

- `runaway` and `fix-queue` share a record type and its binding: the notice that stands in the user's inbox. Their drivers share 105 more lines for it.
- `class-ceiling-passes` keeps its three faults in a shell script that five models share; about 16 of its 119 lines are this model's, and are not counted above.
- `week-approval` is the BifrostQL flow with several roles: a week is submitted, sent back, approved or opened again, and nobody approves a week they
  created or submitted. No model of it exists; two C# test files (591 lines) hold its rules. Its row is filled in from a model in today's language, written by
  the people who keep those tests, before it is rewritten.

**How limit 1 is measured.** Over the six models together, both the lines and the characters fall by at least a third, so that packing two statements into one
line gains nothing. Descriptions and observe sentences are carried over word for word. **Limit 2:** each fault above is a variant of the rewritten model that breaks
the rule it broke before. **Limit 3:** a workaround is a machine, state or field that stands for no thing in the product, or a guard that names one instance
where it means any.

Then, in this order: views and diagrams, comparison with product tables, choice by change.
