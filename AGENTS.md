# Repository Guidelines

## Project Structure & Module Organization
`src/VpsDeploymentPanel.Web/` contains the ASP.NET Core MVC application targeting .NET 10. Keep request handling in `Controllers/`, business logic and workers in `Services/`, persistence in `Data/` and `Migrations/`, and domain types in `Models/`. Razor pages live in `Views/`; local Bootstrap, CSS, and JavaScript are under `wwwroot/`. Linux installation and privileged helpers live in `scripts/`. Tests are under `tests/`, and operational guides are in `Docs/`.

## Build, Test, and Development Commands
- `dotnet build src/VpsDeploymentPanel.Web`: restore dependencies and compile the application, including Razor views.
- `dotnet run --project src/VpsDeploymentPanel.Web`: run locally after configuring the SQL Server connection and required secrets.
- `dotnet test tests/VpsDeploymentPanel.Tests`: run the xUnit suite.
- `python -m unittest discover -s tests -p "test_*.py"`: run Python helper tests.
- `node --check src/VpsDeploymentPanel.Web/wwwroot/js/charts.js`: check JavaScript syntax without launching the application.

## Coding Style & Naming Conventions
Follow surrounding code. Use four spaces in C# and Python, PascalCase for C# types and public members, and camelCase for JavaScript variables and functions. Keep controller actions thin and asynchronous I/O cancellable. Reuse theme variables in `workspace.css` rather than hardcoding surface colors. Follow `.editorconfig` and `.gitattributes`: Linux scripts require UTF-8 without BOM and LF endings.

## Testing Guidelines
Use xUnit for validation and service behavior; Python tests exercise helper behavior. Name test files after the component, with descriptive behavior-based test methods. Cover failure cases, authorization-sensitive changes, and malformed imports. No numerical coverage threshold is established. For UI changes, check light and dark themes, mobile widths, keyboard navigation, and empty data states.

## Commit & Pull Request Guidelines
This workspace has no available Git history, so no historical convention is confirmed. Use concise imperative messages describing the affected feature. PRs should explain the problem, behavior changes, validation performed, and any migration or installation steps. Link relevant issues and include screenshots for visual changes.

## Security & Configuration
Keep credentials, exported backups, and encryption keys out of source control. Preserve the unprivileged web process and restricted helper boundary. Publish into staging output; stop the service before replacing deployed assemblies. Document configuration changes in `Docs/`.
