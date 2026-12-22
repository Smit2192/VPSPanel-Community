# Your first contribution

[Pick a small task](https://github.com/Smit2192/VPSPanel-Community/issues?q=is%3Aopen+label%3A%22good+first+issue%22) and comment with your plan. A documentation fix can start entirely in GitHub. Edit the file in your fork, preview it and open a pull request against main.

Read the [documentation hub](Docs/README.md), [code of conduct](CODE_OF_CONDUCT.md), and [security policy](SECURITY.md) before contributing.

## Working locally

Fork the repository, clone your fork and create a focused branch.

```bash
git switch -c docs/first-run
dotnet build src/VpsDeploymentPanel.Web
dotnet test tests/VpsDeploymentPanel.Tests
```

Use the [.NET 10 setup guide](README.md#local-setup) for the running application. No VPS is needed to edit docs. For helper tests use the [isolated test command](README.md#verify-changes). Never run the application as root.

## Before review

- Link the issue and describe how someone can reproduce the result.
- Check relative links for docs. For UI changes include both themes, keyboard navigation, mobile widths and empty states.
- Follow [repository conventions](AGENTS.md). Add a regression test for changed behavior and list skipped checks.
- Use fictional data. Exclude environment files, keys, backup archives and raw logs. Keep suspected vulnerabilities out of public issues.
