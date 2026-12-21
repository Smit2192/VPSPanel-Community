# GitHub connection, repository selection and detection

Phase one adds an administrator-owned GitHub App connection and a repository,
branch and detected-application picker in New project → Deployment. Manual URL
entry remains available. Detection reads manifests and a commit-pinned file tree;
it never clones, installs dependencies, runs scripts or modifies a repository.
One-click workflow setup, build progress and activation are described in
[One-click deployment](OneClickDeployment.md). Import-only accounts can keep
read-only permissions; deploying requires Contents, Workflows and Actions write
permissions approved on the App installation.

## Register your GitHub App

For Node/React builds that run Prisma during `npm ci`, the generated workflow passes the repository Actions secret `DATABASE_URL` into the build step. Add that secret in GitHub repository Settings → Secrets and variables → Actions. The panel's runtime Environment page stores values for the VPS and does not populate GitHub build secrets. A build that actually connects to PostgreSQL still needs network access from the runner; keep the database port closed unless a deliberate remote-access policy is configured.

1. Open https://github.com/settings/apps/new and choose a unique App name.
2. Set Homepage URL to your panel URL. Set User authorization callback URL to
   `https://YOUR-PANEL-HOST/GitHub/Callback`. In this local WSL environment use
   `https://localhost:5443/GitHub/Callback`. The browser handles this callback;
   phase one does not require an inbound public webhook endpoint.
3. Enable expiring user access tokens. Leave device flow disabled. Disable
   webhook delivery for this phase; no webhook URL is needed.
4. Give repository **Contents: Read-only** permission. Metadata read permission
   is included. No account permissions, Actions permissions or workflow writes
   are needed. Choose installation availability for just your account, or any
   account if administrators need to connect other accounts/organizations.
5. Create the App, copy its **Client ID** (not App ID), generate a **Client
   secret**, and note the slug in `https://github.com/apps/YOUR-SLUG`.
6. Set protected server environment variables:

   ```text
   GitHub__ClientId=YOUR_CLIENT_ID
   GitHub__ClientSecret=YOUR_CLIENT_SECRET
   GitHub__AppSlug=YOUR_APP_SLUG
   GitHub__CallbackUrl=https://YOUR-PANEL-HOST/GitHub/Callback
   ```

   Keep the Client secret out of appsettings files, source control and chat.
   The callback must be HTTPS, use the exact `/GitHub/Callback` path, and have
   no query string or fragment. Do not derive it from untrusted Host headers.

7. Restart the panel and open **GitHub connection**. Click Connect GitHub and
   authorize the App. After returning, click Continue to panel and Finish
   connecting while signed into the same administrator account. This explicit
   confirmation preserves the panel's existing Strict authentication cookie.
8. Click **Choose repositories on GitHub**, install the App using **Only select
   repositories**, and return to the project wizard. Click Refresh connection.

For WSL, edit `/etc/vps-panel-wsl/panel.env` as root and add these four settings,
using `https://localhost:5443/GitHub/Callback`. Restart with:

```powershell
wsl -d Ubuntu-24.04 -u root -- systemctl restart vps-panel-wsl
```

Use the browser's existing local certificate exception for localhost. Production
requires your public HTTPS hostname and a valid certificate.

## Project wizard behavior

Connect/manage GitHub opens in another tab so the current project draft stays
in the wizard. Choose an account/organization, filter repositories, choose a
repository and branch, then click Detect application settings. A repository
with multiple applications offers separate source-folder suggestions. A single
React app paired with a single ASP.NET Core app also offers a combined preset.
Click **Use detected settings** to update the selected technology and component
paths; no settings are changed silently. Review ports, paths and build output
before submitting. Next.js is not classified as a static React app.

Each panel administrator sees only repositories accessible to both their GitHub
account and the installed App. Organization policy/SSO may require additional
approval. Connections cannot be shared with restricted panel users. Disconnect
removes the locally stored tokens; revoke the App in GitHub settings as well if
you want to remove the external authorization.

## Storage and operational limits

Access/refresh tokens are encrypted with ASP.NET Core Data Protection, with the
panel user ID included in the protection purpose, in the existing Identity
`AspNetUserTokens` table. Persist and protect the panel's Data Protection keys.
No database migration is needed. Client secrets remain server configuration.
The OAuth flow uses a short-lived protected correlation cookie, random state,
PKCE S256 and an administrator/security-stamp check. OAuth callback completion
requires the same panel account and an antiforgery-protected confirmation.

Pending confirmation is held in memory for up to ten minutes. The current
implementation targets a single panel instance; multiple instances would need
shared pending-flow storage and a distributed token-refresh lock before use.
Token refresh is serialized within the instance. Expired/revoked authorizations,
permission failures and rate limits produce safe errors rather than fake data.

Listing is capped at 2,000 repositories/branches and 2,000 installations.
Detection rejects truncated trees, scans at most 20 manifests, ignores symlinks
and dependency/build folders, and reads manifests up to 128 KiB. HTTP responses
are limited to 8 MiB. Large/ambiguous applications can use manual setup.

References: [GitHub App user authorization](https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-a-user-access-token-for-a-github-app),
[installation access](https://docs.github.com/en/rest/apps/installations), and
[Git trees](https://docs.github.com/en/rest/git/trees).
