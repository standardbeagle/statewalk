#!/usr/bin/env bash
# Puts a recorded film where the pages expect it: public/videos/<film>-{wide,tall}.{webm,mp4,webp} and <film>.vtt.
# publish.sh <film> [poster second]      It publishes nothing: that takes a commit and the site's own run by hand.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd); film=${1:?usage: publish.sh <film> [poster second]}; videos=$here/../public/videos
mkdir -p "$videos"
for size in wide tall; do
	from=$here/out/$film-$size/out/statewalk-$film-$size
	[ -f "$videos/$film-$size.webm" ] && [ ! -f "$from.webm" ] || cp "$from.webm" "$videos/$film-$size.webm"
	[ ! -f "$from.vtt" ] || cp "$from.vtt" "$videos/$film.vtt"
	ffmpeg -v error -y -i "$videos/$film-$size.webm" -c:v libx264 -preset slow -crf 21 -pix_fmt yuv420p -c:a aac -b:a 128k -movflags +faststart "$videos/$film-$size.mp4"
	ffmpeg -v error -y -ss "${2:-10.4}" -i "$videos/$film-$size.webm" -frames:v 1 -quality 82 "$videos/$film-$size.webp"
done
