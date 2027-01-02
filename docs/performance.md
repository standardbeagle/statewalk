# Performance

How long `check`, `gen` and `run` take, against the least the same work can take. The goal is half of a limit set by computing, or
80% of a limit set by waiting. `run` reaches it. `check` and `gen` do not, and [below](#why-check-and-gen-stay-under-half) is why.

## Measuring

```sh
dotnet run --project bench/Statewalk.Bench -c Release
```

It prints the time achieved, the limit, and the limit divided by the time achieved. `--only check|gen|run|batch` measures one command, `--runs N` sets how often each is
timed (5), `--large N` the size of the large model (8 instances, 4^8 states), and `--tool PATH` times another build, such as an older one or an installed one. Without `--tool` it publishes this checkout's, which is compiled ahead
of time as the packages for most platforms are ([below](#compiled-ahead-of-time)).

The benchmark is not in `Statewalk.slnx`, so neither CI nor `dotnet test` runs it. Each limit is a program that is timed in turn with the tool, on the same machine, so load falls on both.
The shortest time of each counts. Measure on a machine with little else to do: at a load of 3 to 5 on 8 cores, the same build still differed by up to about 110 ms on small models, and by a quarter on large ones, between two series.

## The limits

| Work | What binds | How the limit is found |
| --- | --- | --- |
| `check`, `gen` of a sample | Starting .NET | A program that starts, reads the model and writes files of the same sizes. It does not parse or search. |
| `check`, `gen` of a large model | One core and its memory | A program that knows the model: a state is two bits an instance, a step one byte. It does the same search and counts, and writes the same `gen` files byte for byte. |
| `run`, a driver that answers at once | Round trips through a pipe | A program that sends the driver the recorded requests of the run, one at a time, and reads each answer. |
| `run`, a driver that takes 1 ms | The driver's time × requests | The same program. The product's own time is in the limit. |

The large model has N instances that go round four states on their own: 4^N states and N × 4^N steps. The benchmark fails if the bare program counts or writes anything else than statewalk.
It leaves out two samples: `samples/spaces/orders.kdl` has more states than the limit, and `check` of `samples/spaces/amounts.kdl` needs more memory than most machines have, so it ends at its memory bound. Every command that searches a model has that bound ([cli.md](cli.md), "Memory of a search").

A run's limit depends on its number of requests. With `observe-all` ([cli.md](cli.md), "Driver protocol") a run sends fewer, so its limit is lower too.

## Results

Measured 2026-12-30 on an Intel Core i7-1165G7 (4 cores, 8 threads), Linux, .NET 10.0.15, at a load of 3 to 5: the machine was not idle. `check` and `gen` ran 7 times, `run` 3 times. Before is
commit `77dfa94`. Times are in ms, and each ratio is to the limit measured in the same series.

| | Before | Limit | Ratio | After | Limit | Ratio |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `check`, 12 samples | 161–1520 | 26–38 | 2–19% | 147–395 | 27–41 | 7–20% |
| `check`, 4,096 states | 615 | 46 | 7% | 156 | 43 | 27% |
| `check`, 65,536 states | 4428 | 87 | 2% | 710 | 74 | 10% |
| `gen`, 12 samples | 144–1446 | 27–37 | 2–20% | 116–282 | 23–31 | 9–21% |
| `gen`, 4,096 states | 915 | 74 | 8% | 213 | 58 | 27% |
| `gen`, 65,536 states | 5640 | 320 | 6% | 1460 | 239 | 16% |
| `run`, driver answers at once | 12791 | 5712 | 45% | 7737 | 4815 | **62%** |
| the same, driver has `observe-all` | 11853 | 4981 | 42% | 5582 | 2837 | **51%** |
| `run`, driver takes 1 ms | 10487 | 9437 | 90% | 9891 | 9408 | **95%** |
| the same, driver has `observe-all` | 10430 | 9432 | 90% | 5336 | 4885 | **92%** |

The two fast runs send 249,026 requests, and 83,010 with `observe-all`. The two slow ones send 8,706 and 4,354. Before, `observe-all` did not exist and all were asked one by one.

The samples that gained are the larger ones: `check` of `mutex.kdl` went from 1520 to 395 ms and of `messages.kdl` from 653 to 293. The smallest are start-up and did not change by more than the noise.

These are of a portable build, which every platform got then and those without a package of their own still get.

## Compiled ahead of time

statewalk has a package for each common platform with code compiled ahead of time (ReadyToRun), and a portable one for the others ([cli.md](cli.md), "Install"). This is the installed tool, before (the one
portable package of commit `7c22be1`) and after (`Statewalk.linux-x64`), timed with `--tool`:

| | Before | Ratio | After | Ratio | Less time |
| --- | ---: | ---: | ---: | ---: | ---: |
| `check`, 13 samples | 70–183 | 9–23% | 45–120 | 13–36% | 34–46% |
| `check`, 4,096 states | 96 | 27% | 63 | 41% | 34% |
| `check`, 65,536 states | 469 | 11% | 388 | 13% | 17% |
| `gen`, 13 samples | 67–190 | 11–27% | 42–133 | 15–43% | 27–47% |
| `gen`, 4,096 states | 143 | 29% | 94 | 45% | 34% |
| `gen`, 65,536 states | 1056 | 16% | 973 | 18% | 8% |

Measured 2027-01-01 on an AMD Ryzen 9 9955HX (4 cores booked of a shared machine, which was busy), Linux, .NET 10.0.16, in ms. Each build was timed in two series in turn, of 7 runs each, and the
shortest time of both counts. Ratios are to the shortest limit of all four series. All samples together took 39% less time in `check` and 35% less in `gen`. The machine is faster than the one of the results
above, so compare the ratios and not the times. For 65,536 states the series of one build differ by up to 15%, so the 8% of `gen` is within the noise.

The packages, as version 1.11.0 would be:

| Package | Size in KB |
| --- | ---: |
| `Statewalk` before, for every platform | 763 |
| `Statewalk` now, which only names the others | 28 |
| `Statewalk.any` | 783 |
| `Statewalk.linux-x64`, `.linux-musl-x64`, `.win-x64` | 2,137, 2,137, 2,142 |
| `Statewalk.linux-arm64`, `.linux-musl-arm64`, `.win-arm64`, `.osx-arm64` | 1,992, 1,993, 2,019, 1,990 |

An install downloads `Statewalk` and one of the others: up to 2.2 MB instead of 0.8. `Statewalk.any` is larger than the old package because statewalk itself grew in between.

## Many small checks

20 checks of `samples/timer/timer.kdl`, one after another (`--only batch --runs 7`):

| | ms |
| --- | ---: |
| 20 processes | 1450 |
| one `statewalk batch` ([cli.md](cli.md), "Several commands in one process") | 98 |
| one check by itself | 70 |

So a check after the first takes about 1.5 ms instead of 70. Measured 2027-01-01 with the build compiled ahead of time, on an AMD Ryzen 9 9955HX (4 cores booked of a shared machine, at a load of about 7 on its 32
threads), Linux, .NET 10.0.16. The shortest of 7 runs each.

## Profiles

Sampled with `dotnet-trace` on a shared build machine. The totals include the tracing and, for `run`, add up all threads, so compare them with each other and not with the table above.
Shares are inclusive and overlap.

| | Before | After |
| --- | --- | --- |
| `check`, 65,536 states | 6713 ms: coverage targets 39%, search 32%, working out moves (in both) 31% | 909 ms: search 66%, coverage targets 15%, diagram 9%, loading 5% |
| `gen`, 16,384 states | 2850 ms: working out moves 27%, refusals 22%, search 21%, pairs 14% | 516 ms: refusals 55%, search 20%, loading 11% |
| `check` of `mutex.kdl` | 1938 ms: working out moves 41%, listing transitions 26%, coverage targets 14% | 353 ms: search 36%, loading 34%, coverage targets 5% |
| `run`, `observe-all` | 18887 ms: thread-pool workers 79%, spread over several threads | 3428 ms: the driver's thread 94%, of which reading the pipe 36% and writing 10% |

What went:

- Every step was worked out several times: by the search, the coverage targets, the diagram and each `gen` file. The search now keeps it.
- A step to a known state built that state before looking it up. Now it is looked up first.
- `gen` wrote the same few steps and refusals anew for every state. Each text is now made once.
- A request went through several threads of the pool. Now one thread per driver writes it and reads the answer.
- Text for a failure was made for every request. Now it is made when there is a failure.
- The runtime profiled code of commands that end within a second (`TieredPGO` is off).

## Why `check` and `gen` stay under half

**Small models: starting a larger program.** The limit is a program with next to no code. statewalk has a parser, a search and exports, and .NET compiles each method of a portable build the first time it runs.
A trial on 2026-12-30, on the machine of the results above, gave:

| | Portable | Compiled ahead |
| --- | ---: | ---: |
| `check`, 12 samples | 147–395 ms, 7–20% | 70–190 ms, 12–35% |
| `gen`, 12 samples | 116–282 ms, 9–21% | 70–185 ms, 14–39% |
| `check`, 4,096 states | 156 ms, 27% | 91 ms, 49% |
| `gen`, 4,096 states | 213 ms, 27% | 127 ms, 42% |

So it takes a third to two thirds off the samples, and still does not reach 50%. The installed tool [gains a third or more on most](#compiled-ahead-of-time).

**Large models: a state is general.** The limit packs a state into two bits an instance because it knows the model. statewalk keeps a state as names and values that guards, views and invariants
read, and keeps every step for the coverage targets. For 65,536 states that allocates 119 MB. Repeated in one process, so that compiling no longer counts, `check` of that model still took about
270 to 410 ms on a loaded machine, of which 100 to 170 ms was garbage collection. Compiled ahead it reaches 13%, and `gen` 20%. Coming closer needs states packed into integers and guards
compiled to work on them. That would replace the engine's representation of a state, and has not been tried.
