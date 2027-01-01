# Two queues, one set of promises

Two producers put items into a queue with room for two, and two consumers take them. One queue is built on a mutex, the other on
message passing. They are held to the same promises: **the promises stay the same, only the code
that keeps them changes.** Both are small so that they can be read. Neither is for real use.

| | |
|---|---|
| [`Queues/MutexQueue.cs`](Queues/MutexQueue.cs) | lock, look for room, write, release, wake |
| [`Queues/MessageQueue.cs`](Queues/MessageQueue.cs), [`Mailbox.cs`](Queues/Mailbox.cs) | send, deliver, receive, acknowledge |
| [`item.kdl`](item.kdl) | the promises, which all three models include |
| [`queue.kdl`](queue.kdl) | the outside: put, take, full, empty. Run against both queues |
| [`mutex.kdl`](mutex.kdl), [`messages.kdl`](messages.kdl) | the steps inside each queue, with the faults as variants |
| [`Queues.Driver`](Queues.Driver) | the driver of the outside model, on the normal build |
| [`Queues.Race`](Queues.Race) | the same queues compiled with pause points, and the drivers of the inner models |
| [`faults/`](faults) | for each fault the shortest path that `check` found, as a scenario |

## The promises

| promise | in the models |
|---|---|
| Every item put is waiting, on its way, or consumed. | `nothing-is-lost` |
| No item is consumed twice. | `nothing-is-consumed-twice` |
| Items of one producer are consumed in the order it put them. | `a-producers-items-keep-their-order` |
| At most two items are waiting or on their way. | `the-capacity-is-kept` |
| Every item is consumed in the end, if the consumers keep running. | `every-item-is-consumed-in-the-end` |

**Items on their way count towards the capacity**, in both queues. An item is on its way from its delivery until its consumer acknowledges
it. If that consumer dies, the item goes back into the line, and there has to be room for it. The mutex queue never has an item on its way:
an item taken under the lock is consumed.

**"Consumed" means acknowledged** in the message queue. The work a consumer did before it died may be done again. The queue promises only that
one consumer finishes with the item.

**The first four are one text.** A record in an included file can hold invariants, so `item.kdl` states them once. An `eventually` cannot
be included, so each model has a copy, and a test compares the three.

**Rules of one design stand apart**, in that design's own model: `one-thread-holds-the-lock` and `nobody-sleeps-beside-an-item` for the
mutex, `one-consumer-has-an-item` for the messages.

### A rule that looks right and is not

"Produced = queued + consumed" holds for the mutex queue. In the message queue it forgets the items on their way, and breaks at the first
delivery, with nothing wrong in the queue. `messages.kdl` keeps it as the variant `forgets-items-on-their-way`.

### "In the end", without fairness

statewalk's `eventually` with `within=` assumes nothing about whose turn it is. It can state this promise here, for two reasons:

- There are three items. A producer that has put its items is done, so it cannot run for ever and keep the consumers from their turn.
- A thread that finds nothing sleeps. It does not ask again and again.

So every step brings the end nearer, whoever takes it, and `check` proves that all three items are consumed within 60 steps on every way
on. A consumer may die any number of times first (`fault=#true`), and it always returns.

With a step bound it cannot state the promise for consumers that keep asking. The variant `asks-again-and-again` shows that: the queue is right, and the
rule breaks, because one consumer could take every turn.

### "In the end", with fairness

The model can declare that everybody gets a turn, and the rule can then do without its bound. Three changes to `mutex.kdl`:

- `fair="weak"` on both machines: a step that stays possible is taken in the end.
- `fair="strong"` on both `lock` actions: a step that is possible again and again is taken in the end. Weak is too little here. Each time a polling consumer has the
  lock, the producer's `lock` is not possible, so it never *stays* possible.
- no `within=60` on the rule. A consumer may poll any number of times before the producer's turn comes, so no number of steps would do.

With them `asks-again-and-again` keeps the promise, and `lost-wake-up` still breaks it: no turn helps a consumer that nobody wakes. With `fair="weak"` on `lock`, polling
breaks it again. A test makes these changes and compares `check` with TLC on all three. The file itself does not have them, because its rule holds without any assumption, and that says more.

This is an assumption about the lock and the scheduler, not a finding. `check` prints it (`assumed for ...`), and nothing here tests whether the `Lock` of the mutex queue
is that fair.

Producers that never stop are still **not checked**: the model has three items.

No single run can show an `eventually` either. For the real code there are two substitutes: the rule `nobody-sleeps-beside-an-item`, which a run
does judge, and a test that lets every thread go after a lost wake-up and finds the item still in the line.

## Run it

From the root of the repository:

```bash
dotnet build Statewalk.slnx -c Release
statewalk() { dotnet src/Statewalk/bin/Release/net10.0/Statewalk.dll "$@"; }
q=samples/queues
outside="dotnet $q/Queues.Driver/bin/Release/net10.0/Queues.Driver.dll"
inside="dotnet $q/Queues.Race/bin/Release/net10.0/Queues.Race.dll"
```

The output below is real. Lines left out are marked `...`, and long lines are cut there.

### The models alone

```
$ statewalk check $q/queue.kdl --variants                                    # 0.2 s
explored 34 reachable states, 74 steps

$ statewalk check $q/mutex.kdl --variants                                    # 1.7 s
explored 1434 reachable states, 3312 steps
...
variant lost-wake-up: breaks every-item-is-consumed-in-the-end, as expected
...
variant lost-wake-up: breaks nobody-sleeps-beside-an-item, as expected
  shortest path: init → lock on c → look on c → sleep on c → lock on a → look on a → write on a → release on a → wake on a → join on c
  also breaks: deadlock
variant looks-before-locking: breaks the-capacity-is-kept, as expected
  shortest path: init → look on a → lock on a → look on b → write on a → release on a → lock on b → wake on a → look on a → write on b → release on b → lock on a → write on a
  also breaks: deadlock, every-item-is-consumed-in-the-end
variant asks-again-and-again: breaks every-item-is-consumed-in-the-end, as expected
...

$ statewalk check $q/messages.kdl --variants                                 # 0.8 s
explored 352 reachable states, 877 steps
...
variant delivered-twice: breaks nothing-is-consumed-twice, as expected
  shortest path: init → send on a → ask on c → ask on d → deliver on c with item=a1 → receive on c → deliverAgain on d with item=a1 → receive on d → acknowledge on c → acknowledge on d
variant lost-with-its-consumer: breaks nothing-is-lost, as expected
  shortest path: init → send on a → ask on c → deliver on c with item=a1 → receive on c → dies on c
  also breaks: every-item-is-consumed-in-the-end
variant two-of-one-producer-at-once: breaks a-producers-items-keep-their-order, as expected
  shortest path: init → send on a → send on a → ask on c → ask on d → deliver on c with item=a1 → deliver on d with item=a2 → receive on d → acknowledge on d
variant forgets-items-on-their-way: breaks produced-is-queued-plus-consumed, as expected
  shortest path: init → send on a → ask on c → deliver on c with item=a1
```

### Both queues, from outside

One model and one driver. Only the word at the end differs.

```
$ statewalk gen $q/queue.kdl --out out/queues/queue                          # 0.2 s
$ statewalk run $q/queue.kdl out/queues/queue --driver "$outside mutex"      # 0.6 s
46 scenarios: 46 passed, 0 failed, 0 errors, 0 not checked
coverage: transitions 12/12, transition pairs 34/34, refusals 0/0

$ statewalk run $q/queue.kdl out/queues/queue --driver "$outside messages"   # 0.5 s
46 scenarios: 46 passed, 0 failed, 0 errors, 0 not checked
coverage: transitions 12/12, transition pairs 34/34, refusals 0/0
```

The driver takes the name of a fault as well. This queue loses the item of a consumer that dies, and passes:

```
$ statewalk run $q/queue.kdl out/queues/queue --driver "$outside messages LostWithItsConsumer"
46 scenarios: 46 passed, 0 failed, 0 errors, 0 not checked
coverage: transitions 12/12, transition pairs 34/34, refusals 0/0
```

So do the other three faults. The outside model has no consumer that dies, and the driver starts a call only when the one before has ended or is
held. The models of the steps inside are there to find these faults.

### Each queue, from inside

`gen` also writes scenarios that try a step where it cannot happen. The steps inside a queue are nobody's to ask for, so that file
(`refusals.feature`) is left out.

```
$ statewalk gen $q/mutex.kdl --out out/queues/mutex                          # 0.9 s
$ rm out/queues/mutex/refusals.feature
$ statewalk run $q/mutex.kdl out/queues/mutex --driver "$inside mutex"       # 3.9 s
199 scenarios: 199 passed, 0 failed, 0 errors, 0 not checked
coverage: transitions 26/26, transition pairs 169/169, refusals 0/22, waits 4/4

$ statewalk gen $q/messages.kdl --out out/queues/messages                    # 0.4 s
$ rm out/queues/messages/refusals.feature
$ statewalk run $q/messages.kdl out/queues/messages --driver "$inside messages"   # 2.2 s
228 scenarios: 228 passed, 0 failed, 0 errors, 0 not checked
coverage: transitions 20/20, transition pairs 203/203, refusals 0/2, parameter values 3/3, waits 2/2
```

### Each fault, in the real code

The driver takes the name of a fault and switches it on in the queue. Each scenario is the path `check` found above.

```
$ statewalk run $q/mutex.kdl $q/faults/lost-wake-up.feature --variant lost-wake-up --driver "$inside mutex LostWakeUp"   # 1.1 s
FAILED  a consumer sleeps beside an item  (lost-wake-up.feature, 0.1 s)
  invariant: invariant 'nobody-sleeps-beside-an-item' (...) does not hold over the observed ... c=Asleep, ... a1.place='waiting', ...

$ statewalk run $q/mutex.kdl $q/faults/looks-before-locking.feature --variant looks-before-locking --driver "$inside mutex LooksBeforeLocking"   # 0.8 s
FAILED  three items in a queue for two  (looks-before-locking.feature, 0.1 s)
  invariant: invariant 'the-capacity-is-kept' (count(Item where place in (waiting, onItsWay)) <= 2) does not hold for a1 over the observed ... a1.place='waiting', ... a2.place='waiting', ... b1.place='waiting', ...

$ statewalk run $q/messages.kdl $q/faults/delivered-twice.feature --variant delivered-twice --driver "$inside messages DeliveredTwice"   # 0.6 s
FAILED  two consumers acknowledge one item  (delivered-twice.feature, 0.1 s)
  invariant: invariant 'nothing-is-consumed-twice' (times <= 1) does not hold for a1 over the observed ... a1.place='consumed', a1.times=2, ...

$ statewalk run $q/messages.kdl $q/faults/lost-with-its-consumer.feature --variant lost-with-its-consumer --driver "$inside messages LostWithItsConsumer"   # 0.5 s
FAILED  a consumer dies before it acknowledges  (lost-with-its-consumer.feature, 0.1 s)
  invariant: invariant 'nothing-is-lost' (place != lost) does not hold for a1 over the observed ... c=Dead, ... a1.place='lost', ...
```

The wrong rule, on the queue without a fault:

```
$ statewalk run $q/messages.kdl $q/faults/forgets-items-on-their-way.feature --variant forgets-items-on-their-way --driver "$inside messages"   # 0.4 s
FAILED  an item is on its way  (forgets-items-on-their-way.feature, 0.1 s)
  invariant: invariant 'produced-is-queued-plus-consumed' (...) does not hold over the observed ... c=Delivered, ... a1.place='onItsWay', ...
```

After a lost wake-up the item stays in the line although no thread is stopped any more. Without the fault the same steps end with the item
consumed:

```
$ dotnet test tests/Statewalk.Tests -c Release --no-build --filter "FullyQualifiedName~After_a_lost_wake_up"   # 1.5 s
Passed!  - Failed:     0, Passed:     2, Skipped:     0, Total:     2, Duration: 438 ms
```

### Would the ordinary run have noticed?

The runs above follow the variant, which knows the fault. In practice only the right model exists. Run it against each faulty queue, with the
command of "Each queue, from inside", the fault's name after `mutex` or `messages`, and `--no-confirm`:

| fault | scenarios | failed | time |
|---|---|---|---|
| `LostWakeUp` | 199 | 34 | 3.2 s |
| `LooksBeforeLocking` | 199 | 199 | 1.0 s |
| `DeliveredTwice` | 228 | 61 | 1.8 s |
| `LostWithItsConsumer` | 228 | 82 | 2.2 s |

A run only asks for steps the model allows, so by itself it would pass `DeliveredTwice`: the queue stands ready to deliver the item again, and
nobody asks it to. These drivers therefore have the capability `ready` ([docs/cli.md](../../docs/cli.md), "Driver protocol"). After every step they say what
the queue and each thread are about to do, read from the pause points and the queue's books, and a step the model does not have there fails the run:

```
extra-step: the product is about to take Consumer.deliverAgain on d with item=a1, which the model does not have after deliver on c as scheduler with item=a1: Consumer has no action 'deliverAgain'
```

The model needs to know nothing of the fault. The name `deliverAgain` is the driver's, for an item that is already on its way. `LooksBeforeLocking` shows in the same
way, at the reset: a producer is about to look before it has the lock.

`--variants` asks the reverse: would the driver notice if the model were wrong?

```
$ statewalk run $q/mutex.kdl --variants --driver "$inside mutex"             # 1.7 s
4 rules broken by variants: 4 seen, 0 failed, 0 errors, 0 not checked

$ statewalk run $q/messages.kdl --variants --driver "$inside messages"       # 0.7 s
4 rules broken by variants: 3 seen, 0 failed, 0 errors, 1 not checked
```

Not checked is `forgets-items-on-their-way`, which changes only a rule. `looks-before-locking` and `delivered-twice` part from the model at a step that the right
queue never takes: they are seen because the driver would report such a step, and reports none.

## What is shown where

| | in its model | in the real code |
|---|---|---|
| lost wake-up | `every-item-is-consumed-in-the-end` | `nobody-sleeps-beside-an-item` in a run; the item that is never consumed in a test |
| looks before locking | `the-capacity-is-kept` | the same |
| delivered twice | `nothing-is-consumed-twice` | the same |
| lost with its consumer | `nothing-is-lost` | the same |

The order promise breaks in a model only (`two-of-one-producer-at-once`). It is not one of the four faults, and the queue has no switch for it.

No call gives up waiting in these models. The `stop` of a put or take is for shutting the whole queue down.

"Room for two" and "three items" are part of the models: what `check` proves, it proves for these numbers. A consumer's death is played: its
work throws, and its end of the queue reports it. A process that is killed would be noticed by its closed connection.

## Pause points

`Queues` is the normal build. `Queues.Race` compiles the same files with `STATEWALK_SEAMS` defined, so each `Seams.At("...")` in them can stop a
thread there. In `Queues.dll` nothing of them is left, which a test checks with `SeamsAbsence`.

## Measured with

statewalk built from this repository after 1.10.0, .NET SDK 10.0.405, Ubuntu 26.04 on an AMD Ryzen 9 9955HX, with 4 cores for the run, on
2026-12-30. A time is that of the whole command, once. The faulty queues were run from outside later, on another machine, so no time is given.
The counts of the runs from inside were taken again on 2027-01-01, when the drivers had learnt to say which steps are ready. Their times are from before that.
