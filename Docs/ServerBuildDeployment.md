# Server build deployment plan

## Goal

The panel fetches an exact Git commit with the connected GitHub App, builds it on the VPS, and activates it through the existing artifact helper. No repository workflow is written or dispatched, and GitHub Actions is not involved.

## Source and trigger

- Manual deployment resolves the configured branch to a full commit SHA and records it before fetching.
- Automatic deployment uses the existing one-minute branch-head poll. A webhook can later reduce latency, but it must only signal a recheck; the panel must verify the branch head through GitHub before queuing.
- Fetch a commit-pinned archive through the GitHub API with the connected administrator's token. Never put the token in a process argument, URL, build environment, log, or artifact.
- Require Contents read access for each selected repository. Keep the connected user's repository access check. Do not require Workflows or Actions permissions.

## Isolation and build

The current implementation runs one panel operation at a time while a VPS build is active. Other project provisioning, backup, restore, deletion, and deployment requests wait for that build. This preserves the existing global operation boundary until immutable build snapshots and post-build revalidation can safely allow concurrent operations.

- Run untrusted repository code as a dedicated unprivileged build user, separate from `vpspanel`, project runtime users, and the existing GitHub runner. The build user must not read panel configuration, credentials, other project workspaces, or the Docker socket by default.
- Use a bounded per-release workspace, disk limit, time limit, process limit, and bounded/redacted logs. Extract archives without traversal, symlinks, devices, or duplicate paths. Verify the requested commit before building.
- Support the current component technologies: React, Node, Static, PHP, ASP.NET Core, Docker, and Next.js; support together, independent, hosted React, and separate repository strategies. Docker builds need a separate hardened builder boundary because Docker socket access is root-equivalent.
- Reuse the existing component source/output/destination settings and output verification. Never execute source-provided commands as root or as the panel user.

## Activation and recovery

- Package only verified outputs in the same artifact structure expected by `DeployArtifactAsync`; retain the existing artifact size checks, atomic activation, rollback, and monitoring behavior.
- A failed fetch, build, test, or package leaves the current live release untouched. Persist release stages and safe failure reasons in deployment history.
- Build one release per project at a time. On panel restart, recover queued releases; fail expired in-progress releases without silently building a different commit.

## Rollout gates

1. Add a separate server-build mode behind a disabled feature flag. Keep existing deployments unaffected while implementing and testing it.
2. Test all technologies and strategies with fixture projects, including malformed archives, revoked access, build failure, oversized output, cancellation, and restart recovery.
3. Install the dedicated build user and helper on a staging VPS. Verify the exact active release and rollback.
4. Enable the mode on production only after the above checks; then remove obsolete managed workflows through a separate reviewed cleanup.
