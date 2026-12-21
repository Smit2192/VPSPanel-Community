# Self-hosted GitHub Actions runner

Use this when the GitHub-hosted Actions compute allowance is exhausted. GitHub
does not charge Actions compute minutes for self-hosted runners, but the machine
uses its own CPU, memory and disk. Artifact and cache storage limits still apply.

The panel-generated workflows target `ubuntu-latest` by default. Set
`GitHub__UseSelfHostedRunner=true` in the panel service environment to generate
`runs-on: [self-hosted, linux, vps-panel]` for both managed artifact builds and
downloadable workflows. Restart the panel after changing the setting. Download
and commit a fresh workflow for projects using the downloadable workflow; the
managed artifact workflow is generated again when deployment is requested.

## Register a runner

You need terminal access to a Linux machine, either SSH or the VPS provider's
web console. In each GitHub repository that should use this runner, open
**Settings → Actions → Runners → New self-hosted runner** and follow GitHub's
current Linux installation commands. Register it under a dedicated non-root
account and add the custom label `vps-panel`. Use the generated `svc.sh` steps
to run it as a service. Keep the registration token and runner credentials out
of source control, logs and chat. Repeat registration for each repository, or
use an organization runner group with access restricted to the intended
repositories.

For multiple repositories in one GitHub organization, register the runner at
the organization URL, not an individual repository URL. In the organization's
Actions runner group settings, grant the intended private repositories access.
One organization runner can then accept jobs from all of those repositories;
only one job runs on a single runner at a time. Repositories under different
personal accounts require separate runner registrations or moving them into
an organization.

Check that the runner shows **Idle** in GitHub before enabling the panel setting.
Then trigger a single deployment and confirm the job is assigned to that runner.
If a job stays queued, check that the runner is online and has all three labels:
`self-hosted`, `linux`, and `vps-panel`.

The workflow needs its existing build tools on the runner: `rsync`, `tar`,
Node.js or .NET as applicable, and Docker for container builds. The workflow
can install Node.js and .NET using its setup actions. Docker builds require
Docker access, which gives substantial control over the host; avoid attaching
the runner to a public repository or allowing untrusted contributors to run
workflows on it. A separate build machine is preferable to the production VPS.

The runner does not need root access to the panel service or its restricted
provisioning helper. Keep the panel's service account separate from the runner
account. If the production VPS is used, monitor available disk space and CPU
while a build runs.
