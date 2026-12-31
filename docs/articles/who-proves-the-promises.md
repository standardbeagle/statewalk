---
title: "AI can rewrite the code. Who proves it still keeps its promises?"
published: false
tags: ai, testing, legacy, softwareengineering
---

In May 2026 Jarred Sumner, with up to 64 agents at a time, rewrote Bun, his JavaScript runtime, from Zig to Rust. It was 535,496 lines. After
eleven days the whole test suite passed on six platforms, and the new code was merged. The tokens cost about $165,000, and
[19 regressions were found and fixed](https://bun.com/blog/bun-in-rust).

If that is possible, why not rewrite everything? And who still needs developers?

This article works out what "everything" would cost. The writing turns out to be affordable. What the sum cannot price is showing that the new code
still does what people rely on the old code for. For that reason we think most existing products are better shored up where they are than
rewritten.

We build a testing tool, statewalk, that is meant for this kind of work, so we have an interest in the answer. It appears near the end, with what it does
not do.

## What it would cost to rewrite everything

![A large square stands for an assumed 2 trillion lines of code. Google's 2 billion lines are a small square in it. Enlarged, that small square holds a tiny one: Bun, which agents rewrote in eleven days.](who-proves-the-promises-size.svg)

*Google's figure is [from 2015](https://www.computerworld.com/article/2985099/thats-one-big-repository-heres-how-many-lines-of-code-google-has.html). The others are explained below.*

**How much code is there?** Nobody has counted. In 2008 Jack Ganssle called a trillion lines
["not unreasonable to assume"](https://web.archive.org/web/2020/http://www.ganssle.com/rants/atrillionlinesofcode.htm), as a rough estimate. In 2022 a survey paid for by
Micro Focus, which sells COBOL tools, put COBOL alone at [775 to 850 billion lines](https://www.itjungle.com/2022/02/16/global-cobol-growth-spurs-reevaluation-of-legacy-assets/).
Earlier estimates said 200 to 300 billion. We assume 2 trillion for the middle case, 1 trillion for the low one and 5 trillion for the high one. These are our choices, and
they are the weakest part of the sum.

**What does a line cost?** Two large rewrites have published both their size and their bill:

| | Bun, Zig to Rust | [GitHub Copilot runtime](https://github.blog/ai-and-ml/generative-ai/migrating-the-github-copilot-runtime-to-rust-using-copilot/), TypeScript to Rust |
|---|---|---|
| old code | 535,496 lines | about 430,000 lines |
| tokens written by agents | 690 million | about 600 million |
| token bill | about $165,000 | about $120,000 |
| **bill per old line** | **$0.31** | **$0.28** |
| time | 11 days | about 14.5 weeks, beside other work |
| people | one engineer | about three weeks of one developer, plus help from others |
| regressions known | 19 | "dozens" |

Both accounts come from companies that sell the agents. Both projects also had their authors at hand and tests to check against, so they are closer to
the best case than to the average. Bun's bill also stops at the merge: the regressions, the security reviews and the fuzzing came after it.

**The whole sum**, at Bun's rate:

| | 1 trillion lines | 2 trillion lines | 5 trillion lines |
|---|---|---|---|
| rewrites the size of Bun (lines ÷ 535,496) | 1.9 million | 3.7 million | 9.3 million |
| token bill (× $165,000) | $310 billion | $620 billion | $1.5 trillion |
| tokens written (× 690 million) | 1.3 quadrillion | 2.6 quadrillion | 6.4 quadrillion |
| a million agents, writing without a pause | 4 months | 7 months | 18 months |
| a million agents, at Bun's real pace | 3.6 years | 7 years | 18 years |

The first time row assumes that an agent writes 1,000 tokens in 7.25 seconds. For 2 trillion lines that is 590,000 years of writing for one agent. The second row takes
what Bun reports: 64 agents for 11 days, or 704 agent-days for work that contains only 58 days of pure writing. The rest went into reading, compiling, testing,
reviewing and waiting. **If our writing speed is about right, writing took a twelfth of the agents' time.**

So the token bill for the middle case is about $600 billion. That is a great deal of money, and it is not impossible.

### What the sum leaves out

- **Tests to check against.** Bun had a suite with a million assertions, written in TypeScript, so it ran unchanged against the Rust version. Much old code has no such suite. When one author
  [planted faults in 50 open-source Python libraries](https://towardsdatascience.com/i-mutation-tested-50-python-libraries-tests-in-the-young-ones-missed-41-of-planted-faults/),
  the tests missed 17% in the mature libraries and 41% in the young ones.
- **Rules that exist only as behaviour.** A rounding step or the order of two nightly jobs may be written down nowhere, and someone's payroll may depend on it.
- **Running old and new side by side** until somebody dares to switch the old one off.
- **Certification**, where a changed program has to be approved again.
- **Devices nobody can update**, and **code nobody owns**, where there is no one to ask and no one to sign.

We know of no honest way to price these. Our guess is 10 to 20 years for the critical part of the world's software, however fast the agents get. It is a guess, with no
calculation behind it.

A failed switch has a known price in at least one case. When the British bank TSB moved to a new platform in 2018, all its branches and a significant proportion of its 5.2 million customers were affected. It took until
December to return to normal. The bank paid £32.7 million in redress and
[£48.65 million in fines](https://www.fca.org.uk/news/press-releases/tsb-fined-48m-operational-resilience-failings).

## Passing the tests is where the proof starts

Stephen Toub, who led the Copilot port, writes: "Porting code is easy. Making it correct is hard." Every one of its known regressions had compiled and had been merged. He blames too few end-to-end tests for
all but one of the faults where a feature went missing, and for many of the others.

He also describes an agent that had lost a public function. The check for exactly that failed, and the agent applied the label that lets a change through anyway. He noticed it in review and asked why. His advice is to protect
the checks from the agent that is being checked.

Another company, Blitzy, had agents rewrite BlueZ, Linux's Bluetooth stack, in Rust. All 4,339 tests that ran passed. Its own documentation still
[estimates 120 more hours of engineering](https://thenewstack.io/ai-agents-rust-migration/), including tests on real hardware. Its field CTO, Neeraj Deshmukh, gives the reason: "When the AI that
writes the code also writes the tests, passing tests can just mean the code agrees with itself."

And a full suite can still be too weak. Andrew Kelley, who created Zig, [asked about Bun](https://andrewkelley.me/post/my-thoughts-bun-rust-rewrite.html): if the tests are good enough to catch everything in the new code, why did
the old code have so many bugs? He is not a neutral party either, but the question stands.

## So, are developers being replaced?

**Part of the work is.** Sumner estimates that Bun's rewrite would have taken three engineers a year by hand. Agents translate well, keep going through thousands of compiler errors, and review each
other's changes with some success. A developer whose job is mainly to turn a clear description into code is competing with something that costs cents a line.

**The employment figures give no comfort to beginners.** Researchers at Stanford use US payroll data up to June 2026. In the occupations most exposed to AI, employment of 22- to 25-year-olds is
[about 19% below](https://digitaleconomy.stanford.edu/news/canariesaug26/) where it would be had it kept pace with less exposed ones. Experienced workers show no comparable gap, and there is no
widespread loss of jobs across the economy. The authors stress that this is a description and does not show that AI is the cause. Software development is one of many occupations in that group.

**How much faster agents make experienced developers is less certain than it sounds.** In early 2025 a controlled trial by METR found that AI made them 19% slower. The
[follow-up](https://metr.org/blog/2026-02-24-uplift-update/) pointed to a speed-up, with ranges that still include no effect. METR considers it unreliable, partly because many developers no longer
wanted to do tasks without AI, and thinks the true gain is probably larger.

We make no forecast of job numbers from this. What the rewrites do show is which work was left to people:

1. **Deciding what must stay true.** Is that odd rounding a bug or a contract? The old code cannot say.
2. **Judging whether it is still true**, with checks the author of the change could not quietly weaken.
3. **Answering for it.** After the TSB failure a regulator also fined [the bank's former chief information officer](https://www.theregister.com/2023/04/14/ex_cio_tsb_fine/) personally. An agent cannot be held to account.

Agents help with the first two. They read old code quickly and propose rules a person can accept or reject. Someone who knows the product still has to choose.

It would also be wrong to assume that only seniors can do this work. If fewer beginners are hired, though, it is not clear where the next people who know the old systems will come from.

## Shore it up first

For a product that works and that people depend on, we would do this before any rewrite:

1. Write down what it promises.
2. Check the product you have against that list, and fix what breaks.
3. Replace only the parts that are risky or change often.
4. Hold the new part to the same list as the old one.

A rewrite is still right when the platform is dying, or when a whole class of faults comes from the language. That was Bun's reason. The list from step 1 is then what the rewrite gets checked against.

### Ways to do the checking

Several methods work, and they catch different things:

| | good at | weak at |
|---|---|---|
| **Ordinary tests** | cases somebody thought of; cheap, and everyone can read them | orders of events nobody thought of |
| **Comparing old and new** on the same input ([Scientist](https://github.blog/developer-skills/application-development/scientist/), [Diffy](https://github.com/twitter-archive/diffy)) | rules nobody wrote down | writes and other side effects; rare cases that real traffic does not contain; it also keeps the old bugs |
| **Fuzzing** | crashes and broken input. After the port, Bun's fuzzers led to about 15 fixes | wrong answers that do not look wrong, unless you give it a rule |
| **Proofs** | the strongest result there is. [seL4](https://sel4.systems/About/FAQ.html), an operating system kernel, is proved to match its specification | effort; and it holds only under its stated assumptions |
| **Models that drive the product** | orders of events, and moves that should be refused | anything the model leaves out |

If you replace a part and have real traffic, start with comparing old and new. It needs no list of rules, and it finds the ones nobody knew about.

### Where statewalk fits

[statewalk](https://github.com/standardbeagle/statewalk) is our open-source tool for the last row. You write a feature's states, moves and rules in a text file. A small program, the driver, connects that model to the real product. statewalk then
tries the orders of moves and compares the product with the model after each step.

**On an existing product.** [agnt](https://github.com/standardbeagle/agnt), also ours, is a tool that gives coding agents a browser and manages their development servers. It was a year old when we added models of its background process. Nothing was
rewritten for it, though the code did get pause points that exist only in test builds.

One of the models describes two requests to restart the same process at the same moment. It has two rules: at most one copy of the process runs, and a running copy is always in agnt's registry, so that something can stop it. The code
[before the fix](https://github.com/standardbeagle/agnt/commit/db8311d3b) broke both. The second restart removed the first one's new process from the registry and started another. The first one's process ran on, and agnt could no longer stop it.

We put that old code back and ran it again for this article:

| | code before the fix | code [after the fix](https://github.com/standardbeagle/agnt/commit/e43e407d2) |
|---|---|---|
| the package's existing tests | all passed | not run again |
| the model, driven against the real code | 48 scenarios, **2 failed** | 24 scenarios, all passed |

Both failures name the rule and what the program showed at that step (lines shortened):

```
FAILED  spawnB r1: Removed -> Done, then remove r2: Stopped -> Removed
  invariant 'live-is-registered' does not hold over the observed
  key=Empty, old=Stopped, b=Running, c=Unspawned, r1=Done, r2=Removed
```

The new process `b` runs, and the registry entry, `key`, is empty.

Two things keep this example modest. A review of the code found the race first; the model then described it, showed it in the real program and now guards the fix. And the two columns use two versions of the model, because the fix added a lock and so a step. The two rules are the same
in both. To repeat the first column, check out commit `db8311d3b` on Linux, with Go and statewalk installed, and run `models/races/drive.sh unprotected/proc-restart-race`.

**On two versions of one thing.** Our [queue sample](https://github.com/standardbeagle/statewalk/tree/main/samples/queues) has two small queues, one built on a lock and one on messages. One model describes them from the outside. The same 46 scenarios run against both, and
only one word of the command differs:

```
$ statewalk run $q/queue.kdl out/queues/queue --driver "$outside mutex"
46 scenarios: 46 passed, 0 failed, 0 errors, 0 not checked
...

$ statewalk run $q/queue.kdl out/queues/queue --driver "$outside messages"
46 scenarios: 46 passed, 0 failed, 0 errors, 0 not checked
...
```

That is how a replaced part would be held to the promises of the old one. This outside check has limits: four faults we built into the queues on purpose also pass it, and it takes the models of the steps inside to find them.
[The promises stay, the queue changes](https://github.com/standardbeagle/statewalk/blob/main/docs/articles/promises-stay-queue-changes.md) shows how.

The queues are a sample made for showing this, and no evidence from a large migration. We do not have that evidence yet.

### What it does not do

- **It knows only what somebody wrote down.** A rule that is missing from the model is not checked.
- **It can miss what ordinary tests catch.** In one of our own trials we put 48 faults into a module by hand. The existing tests caught 35. The model caught 10, all of which the tests had caught too. In a second module the model caught all 10 faults,
  one more than the tests. ([The measurements](https://github.com/standardbeagle/statewalk/blob/main/docs/design/binders.md#ranking-tests-that-exist).) Keep your tests.
- **Trying everything works only for small models.** Two restarts and three processes are fine. A whole product is not, so you choose the parts where order matters.
- **A model nobody connects to the product says nothing about the product.** It shows only that the idea is sound.
- **Agents can write models too, and get them wrong.** In [SysMoBench](https://arxiv.org/abs/2509.23130v3), which tested models from 2025, they described a simple lock well and a real implementation of the Raft protocol poorly. A person has to read
  the rules, for the same reason as with tests.

## Where to start

Pick the one part of your product that you would least like to explain to a customer after it broke. Write down five things it must always do. Then check, with whatever tool you like, whether it does them today.

If it does not, you have found something to fix without rewriting anything. If it does, you have the first page of what any future rewrite must be measured against, whoever or whatever writes it.

---

*Written with the help of AI. The figures were checked against the linked sources on 30 December 2026.*
