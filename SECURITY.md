# Security policy

## Supported versions

Security fixes go into the latest release.

## Reporting a vulnerability

Please report it privately, not in a public issue. Use GitHub's private reporting: the repository's
**Security** tab, then **Report a vulnerability**. You will get an answer within a week.

## What counts

statewalk runs the driver command you give it, and `statewalk tlc` runs TLC in a docker container
(`--rm --network none`). A hostile driver or model you chose to run is out of scope. These are in scope:

- a model file or scenario file that makes statewalk run a command, or write outside the `--out` directory;
- the TLC container reaching the network or the host beyond the export directory it is given;
- a driver reply that makes statewalk report a pass for a scenario that did not pass.
