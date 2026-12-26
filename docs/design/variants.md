# Variants, and the expansion they share with templates

Status: variants are built. Templates are designed here and will not be built: [measured](binders.md#templates), they do not earn their place.

## The problem

A model proves more when its protection is shown to matter: take the guard out, and `check` must find the rule broken.
Until now that second model was a full copy. In one repository with 243 models there were 370 such copies, 44,943 lines
of them. Three quarters (274) differ from their model in three places or fewer. A copy also ages: 13 of the 370 no
longer matched their model in behaviour, because the model had changed and the copy had not. Nothing reported it.

What the 370 copies change (a copy can be in several rows):

| change | copies | places |
|---|---|---|
| a guard (`requires`) changed | 118 | 201 |
| an effect added | 92 | 173 |
| an effect removed | 84 | 173 |
| an action removed | 82 | 182 |
| a move that ends in another state | 80 | 104 |
| an action added | 79 | 103 |
| a guard removed | 45 | 66 |
| a state removed | 34 | 58 |
| an effect that ends in another state | 25 | 42 |
| an invariant removed | 20 | 30 |
| a state added | 17 | 18 |
| a machine removed | 16 | 39 |
| a move removed | 15 | 42 |
| a guard added | 14 | 16 |
| a move added | 13 | 15 |
| an invariant changed | 12 | 16 |
| anything else (a flag, a data op, an instance, a fixture) | 4 or fewer each | |

So three verbs are enough: `change`, `remove` and `add`. There is no verb for a special case.

## A variant

A variant stands in its model's file, after what it changes:

```kdl
variant "not-held-is-proof" expect="a-running-terminal-keeps-its-manager" description="'not held' is taken as proof, whatever still runs" {
    change "Manager.retire" "requires" from="t is Ended" to="t in (Left, Ended)"
}
```

| edit | means |
|---|---|
| `remove "Manager"` / `remove "Manager.retire"` | a machine; an action, state, field, instance or invariant of it |
| `remove "invariant-name"` | a top-level invariant (or an actor) |
| `remove "Manager.retire" "requires"` | the whole guard |
| `remove "Manager.retire" "move" from="Open"` | the one child with these properties |
| `change "Manager.retire" "requires" from="old" to="new"` | the guard, whose text is repeated so a new guard in the model is noticed |
| `change "Manager.retire" "move" from="Open" to="Kept"` | the move from Open now ends in Kept; an effect likewise |
| `change "Manager.Open" { terminal #true }` | properties of the node; `#null` takes one away |
| `change "invariant-name" from="old" to="new"` | an invariant's expression |
| `add "Manager.retire" { effect ... }` | children for a named node, written as in a model |
| `add { invariant ... }` | nodes at the top of the model |

**Loud when the model moves on.** Each edit must find exactly one node. None, or more than one, is a model error naming the
variant's line, and so is a `from=` text that is no longer there, a change that changes nothing (a property the kind of node does not have,
a flag it already lacks) or an `add` of what is there already. A variant cannot
fall behind its model in silence.

`from=` finds and `to=` is the new value, for a guard as for a move. A name that means two things (a state and an action
`Open`) is an error until `kind="state"` says which.

**`expect` is required.** It names the rule that must break: an invariant, an `eventually`, or `deadlock`; several are separated by spaces, and
each must break. `check --variants` fails when a variant breaks nothing, or not what it names. What else breaks is printed.

**Edits run in order**, each on the result of the one before. A variant does not build on another variant.

## Commands

- Every command that reads a model takes `--variant NAME`: the model is the expanded one, named `<model>-<variant>`.
- `statewalk check <model.kdl> --variants` checks the model and then each variant against its `expect`.
- `statewalk expand <model.kdl> [--variant NAME]` prints the model as plain KDL with no `variant` in it. That text loads as a
  model by itself, and two of them can be diffed.

Without `--variant` a model means what it meant before; its variants are still expanded and validated, so one that no
longer fits is an error at once. Loading them costs parsing only, no exploration.

## Templates (not built)

A template is the same kind of expansion, one step earlier:

```kdl
use "lease" as="Claim" { holder "worker" }
```

1. Parse the file to nodes.
2. Replace each `use` by the template's nodes, with its parameters put in and its names prefixed by `as`.
3. Apply the variant's edits.
4. Read the nodes as a model.

Because 2 comes before 3, a variant can edit what a template brought by its expanded name (`Claim.renew`). `expand` prints
the result of step 3, so a template's upgrade can be read as a diff. Templates take parameters only, no conditions: where a flag
would be needed, change the use with ordinary nodes or write another template.

## Where a copy is still right

Where the edits are as long as the copy, or the two models share only a name, a copy says it better. Say why in its header.
