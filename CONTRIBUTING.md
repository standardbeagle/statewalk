# Contributing to statewalk

Bug reports with the smallest model and scenario that show the problem help most. Pull requests are welcome.

## What you need

- .NET SDK 10.
- Docker, for `statewalk tlc` and its tests.

## Build and test

```sh
dotnet build Statewalk.slnx
dotnet test Statewalk.slnx
```

## Making a change

- Keep a pull request to one behaviour, with a test that fails without it.
- `docs/cli.md` is the stable contract: names, exit codes and JSON fields change only with a new schema
  version. A new field or value is fine in a minor release; say so in `docs/cli.md` and `CHANGELOG.md`.
- A change to the model language updates `README.md`'s model section and, where it fits,
  `samples/timer/timer.kdl`, which uses all of it.
- Warnings are errors. `dotnet build` must be clean.

## CI runners

Pull requests from forks run on GitHub-hosted runners. Pushes, tags and pull requests from branches of this
repository run on the project's self-hosted runners. Two things keep a fork off those machines, and neither
depends on the workflow files, which a fork's pull request can edit:

- Every self-hosted runner runs a job-started hook that fails any job whose event comes from a fork.
- Workflows from outside contributors wait for a maintainer's approval before they run.

The `runs-on:` expressions in `.github/workflows/` send an honest fork pull request to hosted runners so it
works. They do not stop a dishonest one.

Releases (`release.yml`) run only for a `v*` tag pushed to this repository, in the `release` environment, which is
limited to v* tags and waits for a maintainer's approval. Publishing uses nuget.org trusted publishing: no API key is
stored. The job trades its GitHub OIDC token for a one-hour key that nuget.org grants only to this repository's
`release.yml` in the `release` environment.

## Licence

statewalk is dual-licensed under MIT or Apache-2.0, at your option. Unless you say otherwise, a contribution you
submit for inclusion is licensed the same way, without any additional terms or conditions.
