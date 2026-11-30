# Releasing

AskDroid uses [release-please](https://github.com/googleapis/release-please) to
derive versions, changelogs, tags, and GitHub releases from Conventional Commits.

## Commit messages

Commit subjects on `main` must follow
[Conventional Commits](https://www.conventionalcommits.org/en/v1.0.0/):

- `fix: ...` → patch release (for example `0.3.0` → `0.3.1`)
- `feat: ...` → minor release (`0.3.1` → `0.4.0`)
- `feat!: ...` or a `BREAKING CHANGE:` footer → major release
- `chore:`, `docs:`, `test:`, `ci:` → no user-facing changelog entry

## Release flow

1. Push conventional commits to `main`. The **Release** workflow opens or updates
   a release PR that bumps `version.txt` and `AskDroid.csproj` and updates
   `CHANGELOG.md`.
2. Review the release PR and merge it when the accumulated changes are ready.
3. The same workflow creates the `vX.Y.Z` tag and GitHub release, publishes
   `AskDroid-win-x64.exe`, and appends its SHA-256 to the release notes.
4. CI still runs independently on every push and pull request.

Version bumps and changelog entries are generated; do not edit `version.txt`,
the `<Version>` in `AskDroid.csproj`, or `CHANGELOG.md` by hand.
