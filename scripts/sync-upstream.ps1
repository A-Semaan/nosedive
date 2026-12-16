<#
.SYNOPSIS
  Brings upstream Freefall changes into a Nosedive branch for review.

.DESCRIPTION
  Fetches walidboulanouar/freefall main, creates the branch sync/upstream-<date> from
  origin/main and merges upstream/main into it (a normal merge, no rebase, no force).
  Conflicts are left for you to resolve. With -Push it pushes the branch and opens a PR
  with the GitHub CLI. It never merges the PR and never touches main.

.EXAMPLE
  ./scripts/sync-upstream.ps1
  ./scripts/sync-upstream.ps1 -Push
#>
[CmdletBinding()]
param(
    [string]$Upstream = 'https://github.com/walidboulanouar/freefall.git',
    [switch]$Push
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Git { git @args; if ($LASTEXITCODE -ne 0) { throw "git $($args -join ' ') failed ($LASTEXITCODE)" } }

if ((git status --porcelain) -ne $null) { throw 'The working tree has changes. Commit or stash them first.' }

$remotes = git remote
if ($remotes -notcontains 'upstream') { Git remote add upstream $Upstream }
Git fetch origin main
Git fetch upstream main

$behind = [int](git rev-list --count origin/main..upstream/main)
if ($behind -eq 0) { Write-Host 'Nosedive main already contains upstream/main. Nothing to do.'; return }

$branch = 'sync/upstream-' + (Get-Date -Format 'yyyy-MM-dd')
Git switch -c $branch origin/main
git merge --no-ff --no-edit upstream/main -m "chore(sync): merge upstream Freefall main ($behind commits)"
if ($LASTEXITCODE -ne 0) {
    Write-Warning "Merge conflicts on $branch. Resolve them (keep Nosedive branding in README and docs; keep clients/windows-dotnet), commit, then rerun with -Push or push by hand."
    exit 1
}

Write-Host "Merged $behind upstream commits into $branch."
if ($Push) {
    Git push -u origin $branch
    gh pr create --base main --head $branch --title "chore(sync): merge upstream Freefall ($behind commits)" `
        --body "Merges walidboulanouar/freefall main into Nosedive. Review the diff, run CI, and merge by hand."
}
