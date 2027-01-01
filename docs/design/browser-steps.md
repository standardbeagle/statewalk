# Browser steps: what a screen supports

Status: built.

## The problem

A model says what the actions do and nothing about the browser they are done in. In an evaluation a model of a small shop passed
on four planted faults:

| fault | what it takes to see it |
|---|---|
| a double press makes two orders | press twice |
| going back and ordering again makes a second order | back, and send again |
| a typed address is lost on reload | reload |
| a second tab shows an empty cart | a second tab |

The same model with a layer of browser steps, written by a script, found all four. Two things were wrong with that script. It assumed that
a reload changes nothing everywhere, and that fired on four of five correct apps. It also paired each of its steps with every other, which took the
shop from 13 scenarios to 282.

So a model **declares** what a screen supports, and only what is declared is tried. A list that comes back to where it was after a reload, or a form
with code to keep its draft, has that as a feature. A screen without it is not wrong.

## The spelling

The shop:

```kdl
machine "Order" {
    state "Empty" initial=#true { unsupported "reload" "back" "forward" "second-tab" "idle" "click-away" reason="there is nothing to come back to"; }
    state "InCart" { supports "reload" "second-tab"; }
    state "Addressed" { supports "reload" "back" "forward" "second-tab" "idle" "click-away" keeps="address"; }
    state "Ordered" terminal=#true { supports "reload" keeps="orders address"; }
    instance "order"
    field "address" one-of="none mill-lane high-street"
    field "orders" type="int" initial=0 bound=2
    action "add" sends=#true {
        unsupported "twice" "again-after-back" reason="a second press puts a second one in, which this model does not count"
        roles "buyer"
        move from="Empty" to="InCart"
    }
    action "address" sends=#false {
        roles "buyer"
        param "street" one-of="mill-lane high-street"
        move from="InCart" to="Addressed"
        move from="Addressed" to="Addressed"
        set "address" "street"
    }
    action "place" sends=#true {
        roles "buyer"
        move from="Addressed" to="Ordered"
        add "orders" 1
    }
}
```

A list with a filter:

```kdl
machine "List" {
    state "Shown" initial=#true {
        supports "reload" "back" "forward" keeps="filter position"
        unsupported "second-tab" reason="a second tab may start with the whole list"
    }
    state "Open" description="one entry of the list, which states nothing: check lists it"
    instance "list"
    field "filter" one-of="all open done"
    field "position" type="int" initial=1 min=1 max=3
    action "filter" sends=#false {
        roles "reader"
        param "by" one-of="all open done"
        move from="Shown" to="Shown"
        set "filter" "by"
        set "position" 1
    }
    action "next" sends=#false {
        roles "reader"
        move from="Shown" to="Shown"
        requires "position < 3"
        add "position" 1
    }
    action "open" sends=#false { roles "reader"; move from="Shown" to="Open"; }
    action "close" sends=#false { roles "reader"; move from="Open" to="Shown"; }
}
```

Both are in `samples/browser`.

- **`supports "step" ... keeps="field ..."`** in a state: after each of these steps the record is in the same state, and the fields named have
  the values they had. Several `supports` in a state can keep different fields for different steps.
- **`sends=#true`** on an action: it sends something. Pressing it twice does what pressing it once does, and going back and sending again changes nothing. `sends=#false`
  says that it sends nothing.
- **`unsupported "step" ... reason="..."`** in a state or a sending action: this is not promised. In an action the reason is required, since there
  the step is expected otherwise. In a state it may be left out. Nothing is tried either way.

"Not supported" and "nobody has said" are told apart, and `check` lists the second.

## The steps

The names are fixed, so one driver of a user interface can perform them for every app. Each is performed as an action of that name, with the instance and
the actor as for any other.

| action | declared on | the driver | what must hold then |
|---|---|---|---|
| `reload` | a state | reloads the page | the same state and the fields kept |
| `back` | a state | goes on to another page, then back | the same |
| `forward` | a state | goes back, then forward | the same |
| `second-tab` | a state | opens the same address in a second tab and stays there | the same |
| `idle` | a state | lets time pass until nothing is pending (a delayed save) | the same |
| `click-away` | a state | clicks where nothing is | the same |
| `ACTION-twice` | a sending action | presses the control twice, the second time before the first is answered | all that ACTION does, once |
| `ACTION-again-after-back` | a sending action | after ACTION, goes back and sends it again with the same values | nothing has changed |

`back` and `forward` both end on the screen they started from. Leaving a screen for good is an action of the model.

A driver that cannot perform one answers `unsupported`, as for any step: the scenario is not checked, and the run says so.

## What it expands to

The loader writes the declarations out as ordinary actions, after a variant's edits. `expand` prints them, and that text loads by itself:

```kdl
action "reload" browser="reload" {
    move from="InCart" to="InCart"
    move from="Addressed" to="Addressed" keeps="address"
    move from="Ordered" to="Ordered" keeps="orders address"
}
action "place-twice" browser="twice" of="place" { ... }              // place, word for word
action "place-again-after-back" browser="again-after-back" of="place" { // stays in the states place leads to
    roles "buyer"
    move from="Ordered" to="Ordered"
}
```

The declarations stay in that text, and what is written out already is not written out again. The protocol with the driver is as it was.

`browser=` marks the step, and the mark does this:

- Nobody tries it where it is not declared: it has no refusals, in scenarios or in random walks.
- It is no part of the search. It leads nowhere the action itself does not lead, so the states, transitions, pairs, `eventually`, the TLA+ module and the state spaces are those of
  the model without it. It is no way out of a deadlock either.
- Its parameters are not varied.
- Only a binder at the level `ui` performs it. There each is placed as a `browser` obligation of its own.

## What is generated

`gen` writes `browser.feature`: each step once for each state that supports it, and each of the two sends once for each action. They are not combined: `gen --browser-pairs` also writes
`browser-pairs.feature`, with each step followed by every step possible there, and after every step that leads there.

**A reload of a screen in its first state shows nothing**: a list that forgets its filter looks right when no filter was set. So the way to a step that keeps
fields ends where as many of them as possible differ from what the record starts with, and is the shortest such way. Parameters take the values `check` tries.
The search for it stops after 20,000 states, and then the best way found by then is used.

## Choices

**Only the state and the fields named are judged after a state's step.** A field that is not named is not assumed to survive, and neither is what other records show, such as a dialog that a reload closes. The run
takes those as it sees them and goes on from there. If a later step of the scenario is then not possible, the scenario is not checked, and says why. An `Expect` of
another record after the step is still held to what is seen. So are the rules of the model: they speak of every state the product shows.

After `twice` and `again-after-back` everything is judged, since they promise all of it.

**`check` lists what states nothing only for a model that declares some browser support**: states with neither `supports` nor `unsupported`, and actions without `sends`. The output
for other models is unchanged. It is information and never a failure: a model is not wrong because nobody decided yet.

**`again-after-back` comes right after its action.** In any other place there is nothing to go back to, and a scenario that has it elsewhere is invalid.

**A name that is taken is an error.** A model with an action `reload` of its own cannot declare support for `reload` on the same machine.

**No general rule.** There is no switch for a whole model or machine. "Every state survives a reload" is the assumption that was wrong four times out of five.

**Not a template.** [Templates](binders.md#templates) were not built, since they did not earn their place. This is no way for a user to write such a layer, but one fixed layer with fixed names, which is
what lets a driver know the steps.
