#!/usr/bin/env bash
# What CI has to run for a change (.github/workflows/ci.yml): prints backend, web and packages, each true or false.
#   scripts/ci-changes.sh <base> <head>
# A path it doesn't know counts as backend, which runs every check: a new folder is tested until someone adds it here.
set -euo pipefail

base=$1
head=$2
backend=false
web=false
packages=false

# --no-renames: a moved file counts at its old and its new place.
files=$(git -c core.quotePath=false diff --name-only --no-renames "$base" "$head")
while IFS= read -r file; do
  case $file in
    "") ;;
    # Compared with the code, so they need its build.
    web/openapi.json | web/src/api/schema.d.ts) backend=true ;;
    web/package-lock.json) packages=true ;;
    web/*) web=true ;;
    docs/* | README.md | CLAUDE.md) ;;
    *) backend=true ;;
  esac
done <<< "$files"

# The server's own packages. The tests' packages aren't in the app, so the walkthrough says nothing about them.
projects=$(git diff --unified=0 --no-renames "$base" "$head" -- 'src/*.csproj' Directory.Build.props)
if grep -qE '^[-+][^-+]*<PackageReference' <<< "$projects"; then packages=true; fi

if $packages; then backend=true; fi
if $backend; then web=true; fi

echo "backend=$backend"
echo "web=$web"
echo "packages=$packages"
