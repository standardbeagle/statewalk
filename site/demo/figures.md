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

## Your first model (`start/first-model`)

Sample `samples/post`, commit `ed04d55`, statewalk 1.10.0, Python 3.

| Figure | Run |
|---|---|
| `post.kdl` 18 lines, `driver.py` 32, `blog.py` 25 | `wc -l samples/post/*` |
| 11 paths: 4 moves, 4 pairs, 3 for what is forbidden | `statewalk gen post.kdl --out paths` |
| 9 passed, 2 failed; delete, then publish | `statewalk run post.kdl paths --driver "python3 driver.py" --refusals`, exit code 1 |
| 11 passed after the one-line fix | the same command with `if self.status != "draft":` in `publish`, exit code 0 |
