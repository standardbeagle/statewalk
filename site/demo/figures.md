# Where the films' and pages' figures come from

`capture.mjs` runs a film's commands again before every take and stops when a figure is not the one in `films/<film>.json`.
The films use statewalk built from the same checkout; the released 1.10.0 gives the same figures.

## Write down what can happen (`every-order`)

Sample `samples/order/order.kdl`, commit `0749f0e`.

| Figure | Run |
|---|---|
| 57 lines, blank lines and comments included | `wc -l samples/order/order.kdl` |
| 6 actions | the `action` nodes in that file; `statewalk check` prints `6 actions` |
| 165 paths: 14 moves, 114 pairs of moves, 36 for what is forbidden, 1 for a parameter value | `statewalk gen samples/order/order.kdl --out paths`, one line for each file it writes |
| 165 passed | `statewalk run samples/order/order.kdl paths --driver "dotnet samples/order/Order.Driver/bin/Release/net10.0/Order.Driver.dll"`, its last line, exit code 0 |
| one path is draft, submit, reject, revise, submit | in `pairs.feature`: `revise o1: Rejected -> Draft, then submit o1: Draft -> Submitted`, with the steps that lead there |
| a customer cannot cancel a submitted order | in `refusals.feature`, order submitted: `Do cancel on o1 as cara   # forbidden: state`, `Expect refused` |
| after every step the code's state is compared with the file's | `docs/cli.md`, `run`; the table in the film is the path above, which passed, so both columns are the same |

A path here is what the tool calls a scenario. "Every order worth trying" is each move, each pair of moves that can follow each other, and in
each situation all that is forbidden there. It is not every sequence.

## Would your test notice? (`would-it-notice`)

Sample `samples/sign-in/sign-in.kdl`, commit `0749f0e`. Only the model is checked: no application code runs, and the film says so.

| Figure | Run |
|---|---|
| three wrong passwords, and the account is still open | `statewalk check samples/sign-in/sign-in.kdl --variants`: `variant never-locks: breaks three-wrong-lock-it, as expected`, and its shortest path is three sign-ins with `password=wrong` |
| three lines take the lock out; the model above them is not changed | the node `variant "never-locks"` at the end of the file; README, "Variants" |
| if the rule had not noticed, the check would have failed | `docs/cli.md`, "Variants": the exit code is 1 when a rule a variant's `expect` names does not break |
| with the lock, the third wrong password locks the account | the same run: the model itself passes with the rule `wrong == 3 => lock != none` in every state it reaches |

## One model. Classes, API, page. (`one-model`)

Samples `samples/order` (with `binders.kdl`) and `samples/queues`, commit `0749f0e`. Both faults are built into the samples and switched on for the
film, which says that they are planted. The order sample's page is a few objects in memory, not a browser. The test names in the first
scene are made up.

| Figure | Run |
|---|---|
| the model is a 57-line text file | `wc -l samples/order/order.kdl` |
| the state diagram | drawn from the `move` lines of `order.kdl` |
| 140 tests at the classes, the same 140 at the API, 25 at the page | `statewalk run samples/order/order.kdl --binders samples/order/binders.kdl`, exit code 0: the `scenarios:` line of each level. `docs/cli.md`, "Levels", says what each level is asked for |
| classes and API pass, only the page still says Submitted | the same with `ORDER_BUG=stale-page`, exit code 1: `level classes PASS`, `level api PASS`, `level ui FAIL ... (the observed state differs from the model after approve on o1 as max)`, and the last line, which the film shows |
| just the classes, or one page | `docs/cli.md`, "Levels" (`--binder NAME`) and "Pages" (`--page NAME`) |
| the race: nine steps, a thread sleeps beside a waiting item | `statewalk check samples/queues/mutex.kdl --variants`: the shortest path of `lost-wake-up` to `nobody-sleeps-beside-an-item` |
| the nine steps fail in real code every time | `statewalk run samples/queues/mutex.kdl samples/queues/faults/lost-wake-up.feature --variant lost-wake-up --driver "dotnet samples/queues/Queues.Race/bin/Release/net10.0/Queues.Race.dll mutex LostWakeUp"`, exit code 1, 20 times out of 20 |
| with the bug fixed, the queue's tests all pass | `statewalk gen samples/queues/mutex.kdl`, then `statewalk run` on those paths with the same driver without `LostWakeUp`: `199 scenarios: 199 passed`, five times out of five. The nine steps themselves cannot happen in the right code, so the film does not say that they pass |

## Your first model (`start/first-model`)

Sample `samples/post`, commit `ed04d55`, statewalk 1.10.0, Python 3.

| Figure | Run |
|---|---|
| `post.kdl` 18 lines, `driver.py` 32, `blog.py` 25 | `wc -l samples/post/*` |
| 11 paths: 4 moves, 4 pairs, 3 for what is forbidden | `statewalk gen post.kdl --out paths` |
| 9 passed, 2 failed; delete, then publish | `statewalk run post.kdl paths --driver "python3 driver.py" --refusals`, exit code 1 |
| 11 passed after the one-line fix | the same command with `if self.status != "draft":` in `publish`, exit code 0 |
