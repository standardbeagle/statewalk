# The teaser films

Short films for people who have never heard of statewalk, each 20 to 40 seconds and one idea. Each is recorded twice, at 1920x1080 and at
1080x1350, from the same lines and the same scene. Nothing here is published by a build.

| File | What it is |
|---|---|
| `films/<film>.json` | the words, spoken and on screen, the closing card, and every figure the film says |
| `figures.md` | the run behind each figure |
| `capture.mjs` | runs the film's sample and stops when a figure is no longer the one the film says |
| `segments/film.mjs`, `stage/` | the scenes and the pages they are drawn on |
| `build.mjs`, `voice.mjs`, `record.sh` | the spec for [agnt's demo engine](https://github.com/standardbeagle/agnt/tree/main/site/screenshots), the voice, the take |
| `og.mjs` | the pictures a shared link shows |

```bash
AGNT_ENGINE_DIR=<agnt>/site/screenshots MINIMAX_API_KEY=... node voice.mjs every-order
AGNT_ENGINE_DIR=<agnt>/site/screenshots ./record.sh every-order     # out/every-order-{wide,tall}/out/*.webm
```
