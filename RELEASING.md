# Releasing

Pushing a version tag on `main` publishes the package to nuget.org. Stable tags (`v2.0.0`) publish a stable version; tags with a suffix (`v2.0.0-beta.1`) publish a prerelease.

## One-time setup

1. On nuget.org, open your username menu, then **Trusted Publishing**, and add a policy:
   - Repository owner: `johnfager`
   - Repository: `AsYouLikeIt.FileProviders`
   - Workflow file: `release.yml`
   - Environment: `nuget`
2. In the GitHub repo, go to **Settings → Environments**, create an environment named `nuget`, and add yourself as a required reviewer.
3. Add a repository secret `NUGET_USER` with your nuget.org profile name (not your email).

No API key is stored: each run exchanges a GitHub OIDC token for a nuget.org key that expires within an hour.

## Each release

1. Merge the release's PRs to `main`.
2. In `CHANGELOG.md`, rename `Unreleased` to the version and date (for example `## [2.0.0] - 2026-12-10`), add a new empty `Unreleased` section, and merge that PR.
3. Tag the merge commit and push the tag:

   ```
   git checkout main && git pull
   git tag v2.0.0
   git push origin v2.0.0
   ```

4. The **Release** workflow builds, tests (with Azurite) and packs with the tag's version, then waits for you to approve the `nuget` environment. After approval it pushes to nuget.org and creates a GitHub release with the `.nupkg` attached.

## Choosing the version

- Patch (`2.0.1`): bug fixes only.
- Minor (`2.1.0`): new, backward-compatible API.
- Major (`3.0.0`): anything marked **Breaking** in the changelog.
- Prerelease (`2.0.0-beta.1`): try a build from nuget.org before committing to it.
