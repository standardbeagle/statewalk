---
title: "The promises stay, the queue changes"
published: false
description: "Two small C# queues, one built on a mutex and one on messages, checked against the same five rules, and the faults their tests missed."
tags: dotnet, testing, concurrency, csharp
---

This queue passes its tests:

```
$ statewalk run $q/queue.kdl out/queues/queue --driver "$outside messages LostWithItsConsumer"
...
46 scenarios: 46 passed, 0 failed, 0 errors, 0 not checked
```

It also loses items. When a consumer dies with an item in its hands, the queue should put the item back in the line. This one drops it. I switched the fault on for the run above (`LostWithItsConsumer`), and all 46 scenarios still pass, because in none of them does a consumer die. (`$q` and the other variables are set at the end, where you can run all of this yourself.)

I could add a test for that case, now that I know about it. This article is about finding such cases before knowing them: write down what the queue promises, and let a program search for an order of steps that breaks a promise. The code is [a sample in the statewalk repository](https://github.com/standardbeagle/statewalk/tree/main/samples/queues), with two queues in C#. One uses a mutex and the other passes messages. The promises stay the same for both. Only the code that keeps them changes.

## What a queue promises

Two producers put three items into a queue with room for two. Two consumers take them out. Whatever is inside the queue, five rules hold:

1. Every item that was put is waiting, on its way to a consumer, or consumed.
2. No item is consumed twice.
3. Items of one producer are consumed in the order it put them.
4. At most two items are waiting or on their way.
5. Every item is consumed in the end, if the consumers keep running.

None of the rules mentions a lock or a message. In the sample the first four are written once, in `item.kdl`, and every model of a queue includes that file:

```kdl
invariant "nothing-is-lost" "place != lost"
invariant "nothing-is-consumed-twice" "times <= 1"
invariant "a-producers-items-keep-their-order" "after != none and times > 0 => after.times > 0"
invariant "the-capacity-is-kept" "count(Item where place in (waiting, onItsWay)) <= 2"
```

`place` is where an item is, `times` is how often it was consumed, and `after` is the item its producer put before it. The fifth rule is about the future, so it has a form of its own (`eventually`). Each model has a copy.

A model is a text file that lists the states each thread can be in and the steps between them. `statewalk check` starts at the beginning and takes every possible step from every state it reaches, testing the rules at each one. It runs no queue code. When a rule breaks, it prints the shortest list of steps that leads there.

## The mutex queue

`Put` takes the lock, looks for room, writes the item, releases the lock and wakes whoever sleeps. The model has one step for each of these, for each thread. That comes to 1434 states and 3312 steps between them, and the five rules hold in all of them.

Now a small change. The producer looks for room first and takes the lock second (pause points, explained below, are left out here):

```csharp
var saw = HasRoom;
_lock.Enter();
return saw;
```

The write itself still happens under the lock. The sample keeps this fault as a variant of the model, and `check` finds what it breaks:

```
$ statewalk check $q/mutex.kdl --variants
...
variant looks-before-locking: breaks the-capacity-is-kept, as expected
  shortest path: init → look on a → lock on a → look on b → write on a → release on a → lock on b → wake on a → look on a → write on b → release on b → lock on a → write on a
```

`a` and `b` are the producers. Here are the twelve steps with the number of items in the line:

```mermaid
sequenceDiagram
    participant a as Producer a
    participant q as Line (room for 2)
    participant b as Producer b
    a->>q: look: 0 items, there is room
    Note over a: lock
    b->>q: look: 0 items, there is room
    a->>q: write a1 (1 item)
    Note over a: release
    Note over b: lock
    Note over a: wake
    a->>q: look: 1 item, there is room
    b->>q: write b1 (2 items)
    Note over b: release
    Note over a: lock
    a->>q: write a2 (3 items)
```

Producer `a` sees room for its second item, and `b` fills that room before `a` gets the lock. No shorter path breaks the rule: it takes three writes, and the last one has to rely on a look that is out of date.

This faulty queue passes the 46 scenarios too. They call `Put` and `Take` from outside, and each call has ended or is waiting before the next one starts. Two producers are never between their look and their lock at the same time.

## The message queue

In the second queue one thread owns the line, and the others send it messages: here is an item, I want one, I am done with it, I died. The mailboxes that carry the messages have a small lock inside, but no thread ever locks the line. The queue delivers an item to a consumer, and the item counts as consumed when the consumer acknowledges it.

```mermaid
flowchart LR
    unmade -->|send| waiting
    waiting -->|deliver| way["on its way"]
    way -->|acknowledge| consumed
    way -->|consumer dies| waiting
```

The steps are new, so this queue has its own model, with 352 states and 877 steps. The rules are the same file as before, and they hold.

An item can now be in a place the mutex queue does not have. There, a consumer takes an item out of the line under the lock, and that consumes it. "Nothing is lost" could be written for the mutex queue as a sum: items put = items waiting + items consumed. I kept that rule as a variant of the message model:

```
$ statewalk check $q/messages.kdl --variants
...
variant forgets-items-on-their-way: breaks produced-is-queued-plus-consumed, as expected
  shortest path: init → send on a → ask on c → deliver on c with item=a1
```

After the first delivery one item was put, none is waiting and none is consumed. The queue did what it should: `a1` is on its way to consumer `c`. The rule was wrong, because it described how the mutex queue stores items. The first promise in the list names all three places, so it fits both queues.

A failed check therefore leaves a question for a person: is the code wrong, or the rule? The path helps to answer it, since it is short enough to read step by step.

## From the model to the real queue

So far these are results about models. The same command also reports the fault from the start of this article:

```
variant lost-with-its-consumer: breaks nothing-is-lost, as expected
  shortest path: init → send on a → ask on c → deliver on c with item=a1 → receive on c → dies on c
```

These five steps are saved as a scenario file. To run them against the C# code, the sample compiles the queue a second time with pause points in it, places where a test can stop a thread and let it go again. A small driver translates each step of the model into "let this thread run to its next pause point", then reports where every item is. The normal build contains no pause points.

```
$ statewalk run $q/messages.kdl $q/faults/lost-with-its-consumer.feature --variant lost-with-its-consumer --driver "$inside messages LostWithItsConsumer"
...
  send on a as scheduler → done
  ask on c as scheduler → done
  deliver on c as scheduler with item=a1 → done
  receive on c as scheduler → done
  dies on c as scheduler → done
FAILED  a consumer dies before it acknowledges  (lost-with-its-consumer.feature, 0.3 s)
  invariant: invariant 'nothing-is-lost' (place != lost) does not hold for a1 over the observed ... c=Dead, ... a1.place='lost', ...
```

This is the real queue with a real item missing. Without the fault, the same five steps pass:

```
$ statewalk run $q/messages.kdl $q/faults/lost-with-its-consumer.feature --driver "$inside messages"
...
1 scenarios: 1 passed, 0 failed, 0 errors, 0 not checked
```

In that failing run I used a model that knows about the fault. In your own project you would only have the model of the correct queue. `statewalk gen` writes scenarios from that model, enough to cover each step and each pair of steps that can follow one another. The correct message queue passes all 228 of them. The queue that loses items fails 82.

One kind of fault needs more than that. A queue that delivers an item twice stands ready for a step the model does not have, and a run asks only for steps the model has. So the driver also reports, after each step, what the queue and its threads are about to do. A step the model lacks there fails the run, and the queue that delivers twice fails 61 of the 228.

## What this does not show

- **The models are small.** They have two producers, two consumers, three items and room for two. `check` covers every order of steps for those numbers and says nothing about others.
- **Only the orders that were driven were tested on real code.** The scenarios cover every step and every pair of steps in the models. They do not cover every longer order.
- **The model decides what counts as a step.** If the code can be interrupted at a place where the model has no step and the queue no pause point, neither will find a fault there.
- **The order promise was broken only in a model.** The queue has no switch for that fault, so I have not seen the driver catch it in real code.
- **Fairness is an assumption.** Rule 5 holds here without one, because the producers stop after three items and a consumer that finds nothing sleeps. If the consumers polled instead, one of them could take every turn, and the rule would break. A model can declare that turns are fair: weakly (a step that stays possible is taken in the end) or strongly (so is one that is possible again and again, which a thread needs to get a lock that others keep taking). With that declared, polling keeps rule 5 and a lost wake-up still breaks it. But `check` only assumes it. Whether your lock and scheduler are that fair is not tested. Producers that never stop are not in the model.
- **The death of a consumer is played.** Its work throws an exception, and its end of the queue reports that. No process was killed.
- **Giving up is left out.** No call in the models stops waiting. The queues do not support cancelling one call and carrying on.

## Run it yourself

You need git and the .NET 10 SDK. In bash:

```bash
git clone https://github.com/standardbeagle/statewalk
cd statewalk
dotnet build Statewalk.slnx -c Release
statewalk() { dotnet src/Statewalk/bin/Release/net10.0/Statewalk.dll "$@"; }
q=samples/queues
outside="dotnet $q/Queues.Driver/bin/Release/net10.0/Queues.Driver.dll"
inside="dotnet $q/Queues.Race/bin/Release/net10.0/Queues.Race.dll"

# the scenarios of the first run
statewalk gen $q/queue.kdl --out out/queues/queue
statewalk run $q/queue.kdl out/queues/queue --driver "$outside messages LostWithItsConsumer"

# the 228 scenarios: first the correct queue, then the one that loses items
statewalk gen $q/messages.kdl --out out/queues/messages
rm out/queues/messages/refusals.feature
statewalk run $q/messages.kdl out/queues/messages --driver "$inside messages"
statewalk run $q/messages.kdl out/queues/messages --driver "$inside messages LostWithItsConsumer" --no-confirm
```

The other commands are quoted in full above. `gen` also writes `refusals.feature`, with attempts at steps that are not allowed at that moment. Nobody can ask a queue for its inner steps, so the sample deletes that file.

In the output above, `...` marks what I left out. On an Intel i7-11390H with 3 cores for the run, .NET SDK 10.0.405 and Ubuntu 24.04, `check` took 4.1 s for the mutex model and 3.5 s for the message model, each with its variants, and the scenarios of the message model took 10.2 s on the correct queue.

To try this on a queue of your own, start with the five rules and check each one against your design before you write any steps. Ask where an item can be at every moment. In the sample, that question is what separated the right version of "nothing is lost" from the wrong one.
