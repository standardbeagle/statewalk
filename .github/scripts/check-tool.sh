#!/bin/sh
# Installs Statewalk from a folder of packages, the way a user does, and checks what was installed.
#   check-tool.sh FEED PORTABLE compiled|portable
# FEED is the folder with the packages, PORTABLE the Statewalk.dll of `dotnet build`. The last word is what this platform has to get:
# code compiled ahead of time, or the package for platforms without one of their own. `check` and `gen` of every sample have to say and
# write the same as PORTABLE. It is plain sh, because the Alpine images have no bash.
set -eu
[ $# -eq 3 ] || { echo "usage: check-tool.sh FEED PORTABLE compiled|portable" >&2; exit 2; }
root=$(cd "$(dirname "$0")/../.." && pwd)
feed=$(cd "$1" && pwd)
portable=$(cd "$(dirname "$2")" && pwd)/$(basename "$2")
expected=$3
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
# Git Bash on Windows: dotnet wants C:/..., not /c/...
if command -v cygpath >/dev/null; then
  root=$(cygpath -m "$root") feed=$(cygpath -m "$feed") portable=$(cygpath -m "$portable") work=$(cygpath -m "$work")
fi

# Only this feed: nuget.org may have a package with the same version.
cat > "$work/nuget.config" <<XML
<configuration><packageSources><clear /><add key="feed" value="$feed" /></packageSources></configuration>
XML
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")
NUGET_PACKAGES="$work/packages" dotnet tool install Statewalk --version "$version" --tool-path "$work/tool" --configfile "$work/nuget.config"

# A number of the file at an offset, little-endian.
number() { od -An -v -t "u$3" -j "$2" -N "$3" "$1" | tr -d ' \n'; }

# Whether an assembly has native code: its CLI header then points to a ReadyToRun header (ECMA-335 II.25.3.3, ManagedNativeHeader).
has_native_code() {
  pe=$(number "$1" 60 4)
  optional=$((pe + 24))
  case $(number "$1" $optional 2) in 523) directories=$((optional + 112)) ;; *) directories=$((optional + 96)) ;; esac
  cli=$(number "$1" $((directories + 14 * 8)) 4)
  section=$((optional + $(number "$1" $((pe + 20)) 2)))
  for _ in $(seq "$(number "$1" $((pe + 6)) 2)"); do
    at=$(number "$1" $((section + 12)) 4) size=$(number "$1" $((section + 16)) 4) raw=$(number "$1" $((section + 20)) 4)
    if [ "$cli" -ge "$at" ] && [ "$cli" -lt $((at + size)) ]; then
      [ "$(number "$1" $((cli - at + raw + 68)) 4)" -ne 0 ]
      return
    fi
    section=$((section + 40))
  done
  echo "no CLI header in $1" >&2
  exit 1
}

dll=$(find "$work/tool/.store" -name Statewalk.dll)
[ "$(echo "$dll" | wc -l)" -eq 1 ] && [ -n "$dll" ] || { echo "expected one Statewalk.dll, found: $dll" >&2; exit 1; }
if has_native_code "$portable"; then echo "$portable is not portable" >&2; exit 1; fi
if has_native_code "$dll"; then got=compiled; else got=portable; fi
# Programs start statewalk.exe; a statewalk.cmd they could only start through cmd.exe.
if [ "${OS:-}" = Windows_NT ] && [ ! -f "$work/tool/statewalk.exe" ]; then echo "no statewalk.exe: $(ls "$work/tool")" >&2; exit 1; fi
echo "installed: $got, ${dll#"$work"/tool/.store/}"
[ "$got" = "$expected" ] || { echo "expected: $expected" >&2; exit 1; }

# Runs a command in a folder of its own and keeps what it said, its exit code and its files there.
keep() {
  dir=$1
  shift
  mkdir -p "$dir"
  (cd "$dir" && code=0 && "$@" > said.txt 2>&1 || code=$?; echo "$code" > "$dir/exit.txt")
}

count=0
for model in $(find "$root/samples" -name '*.kdl' | sort); do
  grep -q '^model ' "$model" || continue # an included file or a binder
  # Both commands end at their memory bound there, and what they then say differs from run to run (docs/cli.md, "Memory of a search").
  case $model in */spaces/amounts.kdl) continue ;; esac
  for command in check gen; do
    keep "$work/installed" "$work/tool/statewalk" $command "$model" --out files
    keep "$work/portable" dotnet "$portable" $command "$model" --out files
    diff -r "$work/portable" "$work/installed" || { echo "$command of $model differs" >&2; exit 1; }
    rm -rf "$work/installed" "$work/portable"
    count=$((count + 1))
  done
done
[ "$count" -gt 0 ] || { echo "no samples found" >&2; exit 1; }
echo "same output: $count commands"
