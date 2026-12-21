# Creating a project

**Projects → New project** guides administrators through five steps, with an extra step for a new database.

1. **Application**: ASP.NET Core, ASP.NET Core hosting React, React, static files, Node.js,
   Next.js, Docker, PHP, separate React and ASP.NET Core, or a custom setup.
2. **Project**: name, domain, environment, optional API domain and HTTPS request.
3. **Deployment**: Select a GitHub repository and branch or enter them manually. For two separately hosted components, select **Use separate GitHub repositories for each component** and enter both repositories and branches. Use **Detect application → Apply settings** under each repository to fill that component’s technology and build paths.
4. **Configuration**: technology-specific repository paths. Advanced sections
   expose service names, ports, routes, destination folders, project key,
   release retention and encrypted runtime environment variables.
   Standard presets display the application selected in step 1; technology and
   component-count dropdowns are shown only for Custom setup. Use **Change
   application** to return to step 1. Irrelevant runtime fields are disabled as
   well as hidden so stale values are neither validated nor submitted.
5. **Database** (when **Create a new database** is selected): choose a running local engine and optionally name the database. Enter the local SQL Server administrator password if the VPS does not already have it saved. The panel generates an application user and keeps its credentials encrypted. Use **Databases** to show the application's connection string, then set the appropriate environment variable for the application. For an existing database, add its connection string under **Environment variables**.
6. **Review & access**: confirm the configuration and assign restricted users.
   Full administrators already have access to every project.

The project key follows the project name until manually edited. Service names
are suggested from the key; ports are suggested from the unassigned range
5001–65535. These are database-based suggestions, not an operating-system port
reservation; server validation still checks stored assignments on submission.
Review repository paths carefully: .NET project files are relative to the
repository root, Dockerfiles to the source folder, and Node entrypoints to the
published output. React defaults to `dist`; static files default to `.`.

Choose **ASP.NET Core hosts React** when the .NET project publishes the frontend into
its own `wwwroot`. The workflow makes Node.js available to the publish step and
checks for both the application DLL and `wwwroot/index.html` in the publish output.
The ASP.NET Core service serves the site from that output. Choose **React + API
separately** when Nginx should serve the frontend from its own build output.

For an existing React and ASP.NET Core project, enable **ASP.NET Core serves React
from wwwroot** in **Project settings → Frontend hosting**. The next managed deployment
regenerates the GitHub workflow and routes the site through ASP.NET Core. The backend
retains its deployment folder and service name.

For an existing two-component project, open **Project settings → Component repositories**. Set each repository, branch, and source folder, then use its button on the **Deploy** page. Roll back individual components in **Deployment history**. The first setup copies any existing active component files into their independent release directories and may restart existing services. Subsequent builds and rollbacks activate only the selected component. Separate repositories use manual managed GitHub deployment. Update the installed helper and apply the ComponentRepositories panel migration before using this feature.

**Detect application** in **Component repositories** suggests paths that match the component’s configured technology.

Changing an application preset replaces component suggestions. Back/Continue
preserves entered values, and edited project keys and service names survive
changes to the display name. Secrets are excluded from the review and cleared
when the server returns a validation error. Creation still saves a provisioning
job; the review explicitly reports when provisioning is disabled.

Project pages include navigation to overview, deployment setup, domains/SSL,
environment, monitoring and project access. The **Access** page changes just
that project's grants. Restricted users' next project request reads the new
assignments directly from the database. No schema migration is required.

With JavaScript disabled all sections remain visible, and component defaults
must be configured manually. Server validation and authorization remain active.
