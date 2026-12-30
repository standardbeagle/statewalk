# State spaces and their kind of evidence

Status: accepted. Built as described; "Measured" has the numbers.

## The problem

`check` explores every state or fails. A model stops at 200,000 states, and driving becomes too slow long before that: 1,024 states with all their
refusals are 249,026 requests, twenty minutes at 5 ms each. So a large model has two ways out today, and both hide something: make it smaller until it
fits, or run some scenarios and not say what they leave out.

A project has several state spaces, and what is known about each differs in kind. This page gives each kind one word, says what earns it, and keeps the
kinds apart in the report.

## The words

| Evidence | What it says | What earns it |
|---|---|---|
| `complete` | every reachable state, move and refusal was driven against the product | the exploration ended, and the run left nothing out |
| `partial` | chosen moves, pairs and refusals were driven | the run, with a list of what it left out |
| `fuzzed` | seeded random walks and values were driven | the run, with its seed, what it reached and what it did not |
| `proved` | the rules hold in the model for every value and every length of path | an inductive proof; it is about the model |
| `concept` | the design was checked | the exploration; it never counts as testing the application |

These are the words of a file, of the report and of testwalk. No other word means the same thing ("sampled", "random", "verified" are not used).

- `kind="concept"` on a model stays. A concept model can only be a `concept` space, and a `concept` space needs a concept model. Anything else is refused.
- **Undriven** is not a sixth kind. It is a space that claims `complete`, `partial` or `fuzzed` and names no driver, and it fails. `known-undriven` stays what
  it is: testwalk's list of old application models that may be undriven for now. statewalk has no list of its own.
- Results are given per kind. There is no total and no percentage over kinds: a proof and a walk do not add up.

## Where a project declares its spaces

In a file of its own, `spaces.kdl`, beside the models. Not in a model: a space names a model, one model can be in two spaces, and a rule can span several.

```kdl
space "shelf" model="shelf.kdl" evidence="complete" driver="python3 shop_driver.py" covers="two orders, their returns and the shelf"
space "orders" model="orders.kdl" evidence="fuzzed" driver="python3 shop_driver.py" seed=1 requests=20000 covers="eight orders at once"
space "amounts" model="amounts.kdl" evidence="proved" driver="python3 shop_driver.py" covers="any amount"
space "shelf-idea" model="shelf-idea.kdl" evidence="concept" covers="who gets the last one"

rule "shelf-is-real" home="shelf" {
    spans "orders" "returns"
}
```

`statewalk spaces spaces.kdl` judges them all, `--space NAME` one, `--estimate` runs nothing and only says how large each is. The other commands keep their
meaning, and `check` still fails on a model it cannot explore to the end: a model by itself declares no kind.

| On a space | Meaning |
|---|---|
| `model`, `evidence`, `covers` | required. `covers` is a sentence for the reader of the report |
| `driver` | the command, as `run --driver` takes it. Refused on a `concept` space |
| `requests`, `minutes` | the budget. No scenario starts once it is spent. `requests` gives the same run every time, `minutes` does not |
| `seed`, `steps` | for walks: the seed (default 1) and the length of a walk (default 30) |
| `scout "space" { }` | on a `partial` space: where its paths come from ("The scout") |

## How large, before a long run

Before it drives anything, statewalk prints how many states there are and about how many requests driving all of them takes:
`(moves + refusals) x (1 + instances)`, since every attempt is followed by a look at every instance. Where the exploration is cut off, the numbers are
"at least". It then suggests:

- `complete` when the space is explored to its end and driving it takes 50,000 requests or fewer; `partial` when it takes more; `fuzzed` when it is cut off;
- a split, when a space is too large and no action, guard or rule connects some machines with the others. The parts add up where the whole multiplies.
  With no such split it names the machine that multiplies most.

A suggestion is a line in the report. **The kind is never changed**: what a project claims is a decision, and one that changes by itself is no claim.

## Complete

Every edge of the explored graph is walked, and in every state each forbidden attempt is made. Paths are strung together, so that the way to one state is
used for the next. It fails when the exploration is cut off, a rule breaks, the product differs, or anything was left out, with the list. That includes what the
driver answers `unsupported` to. Roles with no route count as satisfied, as everywhere.

## Partial

The same walk with a smaller aim: each local transition once, each pair of them once, and each distinct refusal once (by action, state, role and reason) in place
of once per state. This is the covering set of refusals testwalk asked for. The report says how many states, moves and refusals were left out, and what the
budget ended before.

## Fuzzed

A walk is made from the model alone: at each step a random allowed action, or one time in five an attempt the model forbids, on a random instance, by a random actor,
with a random value of each parameter (half of them at a boundary). So a walk is an ordinary scenario. It can be written down, replayed with `run` and shrunk.

- Walk `k` of seed `s` depends on `s` and `k` and nothing else. The numbers come from a generator of our own (SplitMix64), since .NET's may change.
- A failure names its walk: `--space orders --seed 1 --walk 17` runs that one alone. The walk is also written to a `.feature` file.
- Walks do not stop at the state limit. A rule that breaks in the model on the way is reported as well: this is the sampled exploration past the limit.
- The run ends at the first failure. One that finds nothing says so in these words: **found nothing, which is not complete**, with the moves and refusals it
  never reached.

## Proved

**Bounded checking does not count.** TLC explores the states of one size; so does testwalk's `kw verify`, which runs TLC. For a model of that size this is what
`check` does already, and it says nothing about the next size.

| Tool | Verdict |
|---|---|
| TLC, `kw verify` | bounded. Stays as the second opinion on `check` |
| Apalache, bounded (`--length=k`) | bounded in path length. No |
| Apalache, inductive | **chosen**: two short checks give every length of path and every value. Runs in a container without network, as TLC does |
| TLAPS, Lean | any size, and a person writes the proof. Too much to ask of a project |

An inductive proof has two parts: the rules hold at the start, and any step from *any* state in which they hold, reachable or not, leads to one where they hold.
What is assumed is the model's own invariants together with the types and ranges of its fields. A rule that is true and not inductive is **not proved**. The report
then shows the state and the step, and the way on is a second invariant that rules the state out. That is the usual work of such a proof, and it is
written in the model, where `check` reads it too.

The proof takes parameters over their whole range, and `bound` does not limit it.

**Any number of instances.** The checker sees the instances the model declares. For some machines that is enough for every number. Call a machine
*alike* when it has two instances or more, all start the same, and nothing names one of them or looks at all of them: no guard, effect, reference, `count` or
`sum`. Suppose a rule broke with N instances. The step was one instance's, and the rule breaks for one instance. Keep these two and the other machines, and drop the
rest. Nothing that was dropped is read by the step or the rule, and the rules still hold for those kept. So the same step breaks the same rule with two instances, which the
proof excludes. The report says "any number of Order" for a machine that is alike, and "2 of Order, as declared" for one that is not.

What it does not take, and refuses by name: actions that follow others (the export needs recursion), free text that decides something, what is read through a reference that
can be none (a checker takes some value for it, and would prove what follows from that), and a rule about data that decides nothing. It proves invariants only: an
`eventually`, and a state with no way on, are looked for in the first states, and the report says so.

**A proof is about the model.** The space can name a driver too. Then walks are driven after the proof, and the report has two sentences: what is proved for the
model, and what was driven. Without a driver it says "model only".

## Concept

Explored as `check` does. A broken rule fails. One that is cut off passes and says "in the first N states". As the home of a rule that is not enough
(see below).

## The scout

Exploring costs microseconds a step and driving costs milliseconds. So a small conceptual model can look at everything and pick the few paths worth
the product's time. `scout "shelf-idea"` on a `partial` space takes its paths from that concept space:

| Reason | A path that ends where |
|---|---|
| `variant` | a declared variant of the scout breaks a rule: the step that the taken-out condition would have stopped |
| `rule` | an attempt is forbidden, and a rule breaks at once if it were let through |
| `contention` | two steps are both allowed, and the first forbids the second: two who want the same thing, or one who asks twice |
| `look-alike` | two states show the same and differ in what is allowed next |
| `rare` | the states farthest from the start |

Each reason ranks its own paths, one per kind of case, shortest first. The list takes from each reason in turn, so that one reason with many paths does not
crowd out the others. It is written to `NAME.scout.feature` with the reason above each path, and `run` takes the file as it is; `run --requests N` or
`--minutes N` gives it a budget there.

**Steps of the scout are steps of the driver.** A step whose action and instance exist in the driven model under the same names needs nothing. Otherwise:

```kdl
space "orders-scouted" model="orders.kdl" evidence="partial" driver="..." requests=3000 fuzz=25 {
    scout "shelf-idea" {
        step "Buyer.take" { do "Order.place" with="units={n}"; }
        step "Buyer.leave" { do "Order.pay"; do "Order.ship"; }
        step "Buyer.thinks"            // the scout's own: nothing is sent
        instance "ann" "o1"
    }
}
```

The path is walked through the driven model, which says what to expect of each step. A path with a step that has no counterpart, or that the driven model does
not allow on the way, is **reported and not run**.

A variant gives a path where it lets a step through that the scout forbids. One that only changes an amount no guard or case reads forbids nothing, and gives none.

**A scout knows only what its model knows.** So `fuzz=25` percent of the requests (the default; it cannot be 0) go to walks over the whole driven model, and the
report names the actions no scout step stands for. When the product differs, the report says where that was found. If it was in a walk at an action the scout does
not have, the scout's model is what should learn it.

## Rules that span spaces

An order takes from the shelf and a return puts back. Each flow is a space of its own and neither has all that "the shelf holds what it says" reads. Such a rule is
the first thing a split loses.

**Declared once.** The expression stands in one model, the rule's *home*, as an invariant of the rule's name. `rule` in `spaces.kdl` names the home and the
spaces it spans. The home is a small space with only the parts of each flow the rule depends on. It can be of any kind that sees every state: `complete`,
`proved`, or a `concept` that is explored to its end. It may serve as a scout as well.

It **fails** when

- the rule names no home, the home is not in the file, or the home has no invariant of that name;
- the rule reads a machine or field that none of the spaces it spans has;
- the home does not hold, or was cut off;
- the parts have drifted (next paragraph);
- for one of the flows, no variant of the home changes an action of that flow and breaks the rule. Without it nobody has shown that the rule depends on the flow.

**Drift.** Reading the same declarations (an `include` for actions) was the other choice. It would hold the texts together, and a home that has to be smaller cannot
have the same text. What matters is the direction: the home must allow *everything* the full model allows. So each explored
move of a spanned space is made in the home, with the acting record and the shared ones as the full model has them. The home must allow it with the same result on what they share, whatever the records
are doing that only the home has: the full model does not know them, so the home may not make its steps depend on them. A step that touches nothing of the home's is allowed. A state the home does not tell apart is named:
`state "Order.Paid" as="Placed"`. The home may allow more; that costs a false alarm, never a missed one. Where the full space is cut off, its
first states are not enough: no order of eight has been shipped in the first few thousand. So 200 walks through the full model are looked at too, and the report says over how many moves. The rule itself is judged in every one of those states as well, with what the full model lacks as the home starts it.

The home is still smaller: two orders and a shelf of two stand for eight and six. A rule that breaks only with larger numbers than the home has shows in neither. Where that is a
worry, the home can be `proved`.

**On the product.** A rule checked in the home holds for the model. When the home is driven, statewalk looks for a passed scenario that takes a step of every flow
the rule spans (one that no other flow has) and in which the rule was judged on what the driver observed. Until there is one, the report says **holds for the model only**. This does not fail: it is the
truth about a design nobody has built yet.

A product that differs in the home need not break the rule: accepting one return too many is not yet a wrong shelf. So after a failure there, the product is taken along the way
each variant breaks the rule, with the variant saying what to expect. Where the rule then breaks on what is observed, the report names the variant and the way.

## Not here

- Counting interchangeable instances once, and symbolic exploration in place of the search: testwalk's item 5 keeps them. Nothing here needs them.
- Several drivers at a time. A budget in requests has to give the same run each time, which one driver does.

## Measured

On `samples/spaces`: ten faults of an order are put back in the driver one at a time, and each is looked for with five seeds, so 50 searches for each way. The scouted way runs the 24 paths the
scout finds and the driven model has a place for, and then walks. The other runs walks alone, from the same seeds. A budget is in requests, up to the first failure.

| requests | found by scouted paths, then walks | found by walks alone |
|---|---|---|
| 100 | 15 | 11 |
| 200 | 25 | 26 |
| 400 | 25 | 32 |
| 800 | 40 | 33 |
| 1,600 | 42 | 40 |
| 3,200 | 47 | 45 |

**The scout is no better at everything.** It is ahead at four of the six budgets, behind at 200 and 400, and nearly level from 1,600. What it is good for is one sort of fault:

- Sooner with every seed: what goes wrong at the edge. Selling what is not there (31 requests; walks need 131 to 1,841), the last piece promised twice (31; walks 151 to 2,101), cancelling what
  has left (441; walks need 821 to 3,911, and miss it in two of five seeds within 6,000).
- Later: what goes wrong on nearly every path. A cancelled order that puts nothing back takes the scouted way 110 requests and walks 30 to 100. Cancelling twice (751 against 161 to 1,581) and paying what
  is cancelled (611 against 101 to 1,401) are later with four seeds of five.
- Much later: what the scout does not know. When only a *paid* order puts nothing back, it takes 1,590 to 1,690 requests against 70 to 170, since only the walks after its paths find it.
- Neither is good at an order that leaves unpacked: 2,511 requests at the least against 991, and each misses it with one seed. The scout knows no packing.

So a scout goes with walks and does not replace them, which is why a share of its budget (`fuzz=`) is always theirs. An earlier version of the walks often tried what was forbidden for two reasons at
once; against those the scout was ahead at every budget. A better walk took much of its lead.

The scouted paths are the same for every seed, so its 50 searches are not 50 independent ones: they are ten faults, and one scout. `ScoutTests` makes the measurement again on every run.
