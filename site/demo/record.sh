#!/usr/bin/env bash
# Records and cuts a film in both sizes.   record.sh <film> [wide|tall]
# Needs .NET, node, ffmpeg, git and the voice voice.mjs made. AGNT_ENGINE_DIR is a checkout of agnt's site/screenshots with
# playwright installed. It runs the film's sample first and stops when a figure is not the one the film says.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd); film=${1:?usage: record.sh <film> [wide|tall]}
engine=${AGNT_ENGINE_DIR:?a checkout of agnt/site/screenshots with playwright installed}
for project in src/Statewalk samples/order/Order.Driver; do dotnet build "$here/../../$project" -c Release -v q --nologo > /dev/null; done
# binders.kdl starts the driver from its Debug build, as the sample's own words tell a reader to make it.
[ "$film" != one-model ] || { dotnet build "$here/../../samples/order/Order.Driver" -v q --nologo; dotnet build "$here/../../samples/queues/Queues.Race" -c Release -v q --nologo; } > /dev/null
node "$here/capture.mjs" "$film"
export FILM_DATA=$here/out/$film/film.json AGNT_DEMO_STRICT=1
# The engine asks for a key before it looks at its cache. Every line is in the cache already, so this one is never used.
export MINIMAX_API_KEY=${MINIMAX_API_KEY:-not-needed}
for size in ${2:-wide tall}; do
	dir=$(node "$here/build.mjs" "$film" "$size")
	mkdir -p "$dir/out/.work" && cp -r "$here/out/voice/cache" "$dir/out/.work/"
	(cd "$engine" && timeout --kill-after=30s 15m node engine/demo.mjs "$dir")
done
