using System.Text;
using System.Text.Json;
using VpsDeploymentPanel.Web.Models;

namespace VpsDeploymentPanel.Web.Services;

public sealed class GitHubWorkflowGenerator(ProjectConfigurationValidator validator, IConfiguration? configuration = null)
{
    private const string Checkout = "df4cb1c069e1874edd31b4311f1884172cec0e10"; // actions/checkout v6.0.3
    private const string SetupDotNet = "a98b56852c35b8e3190ac28c8c2271da59106c68"; // actions/setup-dotnet v6.0.0
    private const string SetupNode = "2028fbc5c25fe9cf00d9f06a71cc4710d4507903"; // actions/setup-node v6.0.0

    public string Generate(DeploymentProject project, IReadOnlyDictionary<Guid, Dictionary<string, string>>? componentBuildArguments = null) =>
        GenerateCore(project, false, null, componentBuildArguments: componentBuildArguments);

    public string GenerateArtifact(DeploymentProject project, DeploymentComponent? component = null,
        IReadOnlyDictionary<string, string>? publicBuildArguments = null, string? dockerTarget = null,
        IReadOnlyDictionary<Guid, Dictionary<string, string>>? componentBuildArguments = null) =>
        GenerateCore(project, true, component, publicBuildArguments, dockerTarget, componentBuildArguments);

    private string GenerateCore(DeploymentProject project, bool artifact, DeploymentComponent? selected,
        IReadOnlyDictionary<string, string>? publicBuildArguments = null, string? dockerTarget = null,
        IReadOnlyDictionary<Guid, Dictionary<string, string>>? componentBuildArguments = null)
    {
        var errors = validator.Validate(project);
        if (errors.Count != 0) throw new ArgumentException("Project configuration is invalid: " + string.Join(" ", errors));
        var source = DeploymentRequests.GitHubSource(project, selected);
        var components = project.ComponentsForDeployment();
        var buildComponents = selected is null ? components : [selected];

        var yaml = new StringBuilder();
        if (artifact) yaml.AppendLine("# Managed by VPS Panel project " + source.Id.ToString("D"));
        yaml.Append("name: ").AppendLine(Yaml(source.Name + (artifact ? " panel build" : " deployment")));
        if (artifact) yaml.AppendLine("run-name: 'VPS Panel ${{ inputs.panel_request_id }}'");
        yaml.AppendLine("on:");
        if (!artifact)
        {
            var branchFilter = project.Branch.Replace("+", "\\+", StringComparison.Ordinal);
            if (branchFilter.StartsWith('!')) branchFilter = "\\" + branchFilter;
            yaml.AppendLine("  push:");
            yaml.AppendLine("    branches:");
            yaml.Append("      - ").AppendLine(Yaml(branchFilter));
        }
        yaml.AppendLine("  workflow_dispatch:");
        if (artifact)
        {
            yaml.AppendLine("    inputs:");
            yaml.AppendLine("      panel_request_id:");
            yaml.AppendLine("        description: Panel deployment request identifier");
            yaml.AppendLine("        required: true");
            yaml.AppendLine("        type: string");
        }
        yaml.AppendLine("permissions:");
        yaml.AppendLine("  contents: read");
        yaml.AppendLine("concurrency:");
        var concurrencyKey = selected is null ? project.Key : project.Key + "-" + selected.Id.ToString("N");
        yaml.Append("  group: ").AppendLine(Yaml("deploy-" + concurrencyKey + "-${{ github.ref }}"));
        yaml.AppendLine("  cancel-in-progress: false");
        yaml.AppendLine("jobs:");
        yaml.AppendLine("  deploy:");
        yaml.AppendLine(configuration?.GetValue<bool>("GitHub:UseSelfHostedRunner") == true
            ? "    runs-on: [self-hosted, linux, vps-panel]"
            : "    runs-on: ubuntu-latest");
        if (!artifact) yaml.Append("    environment: ").AppendLine(Yaml(project.Environment));
        yaml.AppendLine("    timeout-minutes: 30");
        yaml.AppendLine("    steps:");
        yaml.AppendLine("      - name: Check out source");
        yaml.AppendLine("        uses: actions/checkout@" + Checkout);
        yaml.AppendLine("        with:");
        yaml.AppendLine("          persist-credentials: false");

        var hostedReact = project.Strategy == DeploymentStrategy.AspNetCoreHostedReact;
        var hasNode = hostedReact || buildComponents.Any(c => c.Technology is ComponentTechnology.React or ComponentTechnology.Node);
        var hasDotNet = buildComponents.Any(c => c.Technology == ComponentTechnology.AspNetCore);
        var hasPhp = buildComponents.Any(c => c.Technology == ComponentTechnology.Php);
        if (hasNode)
        {
            yaml.AppendLine("      - name: Set up Node.js");
            yaml.AppendLine("        uses: actions/setup-node@" + SetupNode);
            yaml.AppendLine("        with:");
            yaml.AppendLine("          node-version: '22'");
        }
        if (hasDotNet)
        {
            yaml.AppendLine("      - name: Set up .NET 10");
            yaml.AppendLine("        uses: actions/setup-dotnet@" + SetupDotNet);
            yaml.AppendLine("        with:");
            yaml.AppendLine("          dotnet-version: '10.0.x'");
        }
        if (hasPhp)
        {
            yaml.AppendLine("      - name: Install PHP and Composer");
            yaml.AppendLine("        run: sudo apt-get update && sudo apt-get install --yes php-cli php-xml php-mbstring php-curl composer");
        }

        for (var i = 0; i < components.Count; i++)
        {
            var component = components[i];
            if (selected is not null && component != selected) continue;
            if (hostedReact && component.Technology == ComponentTechnology.React) continue;
            if (component.Technology is ComponentTechnology.Docker or ComponentTechnology.NextJs)
            {
                var arguments = componentBuildArguments?.GetValueOrDefault(component.Id) ?? publicBuildArguments;
                AppendContainerBuild(yaml, component, i, project.RuntimeKey ?? project.Key, project.Components.Count, arguments, dockerTarget);
                continue;
            }

            AppendBuild(yaml, component, i);
            var entryPoint = ProvisioningComponentRequest.FromComponent(component).EntryPoint
                ?? (component.Technology == ComponentTechnology.Php ? "index.php" : "index.html");
            yaml.AppendLine($"      - name: Verify and stage component {i + 1}");
            yaml.AppendLine("        env:");
            yaml.AppendLine("          SOURCE_PATH: " + Yaml(component.SourceDirectory));
            yaml.AppendLine("          OUTPUT_PATH: " + Yaml(component.OutputDirectory));
            yaml.AppendLine("          ENTRY_POINT: " + Yaml(entryPoint));
            if (hostedReact) yaml.AppendLine("          WEB_ENTRY_POINT: \"wwwroot/index.html\"");
            yaml.AppendLine("          DEPLOYMENT_DESTINATION: " + Yaml(project.Components.Count == 1 ? "." : component.DeploymentDestination));
            yaml.AppendLine("        shell: bash");
            yaml.AppendLine("        run: |");
            yaml.AppendLine("          set -euo pipefail");
            yaml.AppendLine("          output=\"$GITHUB_WORKSPACE/$SOURCE_PATH/$OUTPUT_PATH\"");
            yaml.AppendLine("          if [ ! -f \"$output/$ENTRY_POINT\" ]; then");
            yaml.AppendLine("            printf 'Missing required deployment file %s in output folder %s\\n' \"$ENTRY_POINT\" \"$OUTPUT_PATH\" >&2");
            yaml.AppendLine("            exit 1");
            yaml.AppendLine("          fi");
            if (hostedReact)
            {
                yaml.AppendLine("          if [ ! -f \"$output/$WEB_ENTRY_POINT\" ]; then");
                yaml.AppendLine("            printf 'Missing %s in the ASP.NET Core publish output. Configure the .NET project to publish the React build into wwwroot.\\n' \"$WEB_ENTRY_POINT\" >&2");
                yaml.AppendLine("            exit 1");
                yaml.AppendLine("          fi");
            }
            yaml.AppendLine("          staging=\"$GITHUB_WORKSPACE/.ftp-staging\"");
            yaml.AppendLine("          destination=\"$staging/$DEPLOYMENT_DESTINATION\"");
            yaml.AppendLine("          mkdir -p \"$destination\"");
            yaml.AppendLine("          rsync -a --exclude='.git' --exclude='.env*' --exclude='.ftp-staging' --exclude='.deploy-trigger' -- \"$output/\" \"$destination/\"");
            if (component.Technology == ComponentTechnology.Node && component.OutputDirectory == ".next")
            {
                yaml.AppendLine("          if [ -f \"$destination/standalone/server.js\" ]; then");
                yaml.AppendLine("            if [ -d \"$destination/static\" ]; then cp -a \"$destination/static\" \"$destination/standalone/.next/static\"; fi");
                yaml.AppendLine("            if [ -d \"$GITHUB_WORKSPACE/$SOURCE_PATH/public\" ]; then cp -a \"$GITHUB_WORKSPACE/$SOURCE_PATH/public\" \"$destination/standalone/public\"; fi");
                yaml.AppendLine("          fi");
            }
            yaml.AppendLine("          for manifest in package.json package-lock.json pnpm-lock.yaml yarn.lock; do if [ -f \"$GITHUB_WORKSPACE/$SOURCE_PATH/$manifest\" ]; then cp \"$GITHUB_WORKSPACE/$SOURCE_PATH/$manifest\" \"$destination/$manifest\"; fi; done");
        }

        if (artifact)
        {
            yaml.AppendLine("      - name: Upload application artifact for the panel");
            yaml.AppendLine("        uses: actions/upload-artifact@ea165f8d65b6e75b540449e92b4886f43607fa02");
            yaml.AppendLine("        with:");
            yaml.AppendLine("          name: panel-" + source.Id.ToString("N"));
            yaml.AppendLine("          path: .ftp-staging/");
            yaml.AppendLine("          include-hidden-files: true");
            yaml.AppendLine("          if-no-files-found: error");
            yaml.AppendLine("          retention-days: 7");
        }
        else AppendFtpUpload(yaml, project);
        return yaml.ToString();
    }

    private static string ReactBuildCommand(DeploymentComponent component)
    {
        var version = component.PackageManagerVersion?.Trim();
        var prepare = string.IsNullOrWhiteSpace(version) ? string.Empty : $"corepack prepare {component.PackageManager}@{version} --activate\n";
        var packages = component.NodePackages.OrderBy(package => package.Name).Select(package => ShellQuote(package.Name + "@" + package.Version)).ToArray();
        var packageInstall = packages.Length == 0 ? string.Empty : component.PackageManager?.ToLowerInvariant() switch
        {
            "pnpm" => $"pnpm add --lockfile=false {string.Join(' ', packages)}\n",
            "yarn" => $"yarn add --mode=skip-builds --no-lockfile {string.Join(' ', packages)}\n",
            _ => $"npm install --no-save --package-lock=false {string.Join(' ', packages)}\n"
        };
        return component.PackageManager?.ToLowerInvariant() switch
        {
            "pnpm" => $"corepack enable\n{prepare}pnpm install --frozen-lockfile\n{packageInstall}pnpm run --if-present test\npnpm build",
            "yarn" => $"corepack enable\n{prepare}yarn install --immutable\n{packageInstall}yarn test --if-present\nyarn build",
            _ => $"{(string.IsNullOrWhiteSpace(version) ? string.Empty : $"npm install --global npm@{version}\n")}npm ci\n{packageInstall}npm test --if-present\nnpm run build"
        };
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static void AppendContainerBuild(StringBuilder yaml, DeploymentComponent component, int index, string projectKey,
        int componentCount, IReadOnlyDictionary<string, string>? publicBuildArguments, string? dockerTarget)
    {
        var isNextJs = component.Technology == ComponentTechnology.NextJs;
        var imageTag = $"vps-panel-{projectKey}-{index + 1}:${{{{ github.sha }}}}";
        var technology = isNextJs ? "Next.js" : "Docker";
        yaml.AppendLine($"      - name: Build {technology} image for component {index + 1}");
        yaml.AppendLine("        env:");
        yaml.AppendLine("          SOURCE_PATH: " + Yaml(component.SourceDirectory));
        if (!isNextJs)
            yaml.AppendLine("          DOCKERFILE_PATH: " + Yaml(component.ProjectFile ?? "Dockerfile"));
        var hasBuildArguments = !isNextJs && (publicBuildArguments?.Count > 0 || dockerTarget is not null);
        if (hasBuildArguments)
        {
            var args = dockerTarget is null ? "" : $"--target\0{dockerTarget}\0";
            if (publicBuildArguments is not null)
                args += string.Concat(publicBuildArguments.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => $"--build-arg\0{pair.Key}={pair.Value}\0"));
            yaml.AppendLine("          BUILD_ARGUMENTS: " + Yaml(Convert.ToBase64String(Encoding.UTF8.GetBytes(args))));
        }
        yaml.AppendLine("          IMAGE_TAG: " + Yaml(imageTag));
        yaml.AppendLine("          DEPLOYMENT_DESTINATION: " + Yaml(componentCount == 1 ? "." : component.DeploymentDestination));
        yaml.AppendLine("        shell: bash");
        var buildCommand = isNextJs
            ? """
                context=$(mktemp -d)
                trap 'rm -rf -- "$context"' EXIT
                rsync -a --exclude='.git' --exclude='node_modules' --exclude='.next' --exclude='.env*' \
                  --exclude='.ftp-staging' --exclude='.deploy-trigger' -- "$SOURCE_PATH/" "$context/"
                docker build --file - --tag "$IMAGE_TAG" "$context" <<'DOCKERFILE'
                FROM node:22-bookworm-slim
                WORKDIR /app
                RUN chown node:node /app
                USER node
                COPY --chown=node:node . .
                RUN npm ci
                RUN npm test --if-present && npm run build
                ENV NODE_ENV=production
                CMD ["./node_modules/.bin/next", "start", "--hostname", "0.0.0.0"]
                DOCKERFILE
                """
            : hasBuildArguments
                ? "mapfile -d '' -t build_args < <(printf '%s' \"$BUILD_ARGUMENTS\" | base64 --decode)\ndocker build \"${build_args[@]}\" --file \"$SOURCE_PATH/$DOCKERFILE_PATH\" --tag \"$IMAGE_TAG\" \"$SOURCE_PATH\""
                : "docker build --file \"$SOURCE_PATH/$DOCKERFILE_PATH\" --tag \"$IMAGE_TAG\" \"$SOURCE_PATH\"";
        AppendRun(yaml, "set -euo pipefail\n" + buildCommand);

        yaml.AppendLine("          destination=\"$GITHUB_WORKSPACE/.ftp-staging/$DEPLOYMENT_DESTINATION\"");
        yaml.AppendLine("          mkdir -p \"$destination\"");
        yaml.AppendLine("          docker save --output \"$destination/vps-docker-image.tar\" \"$IMAGE_TAG\"");
        yaml.AppendLine("          printf 'IMAGE_TAG=%s\\n' \"$IMAGE_TAG\" > \"$destination/vps-docker-image.env\"");
    }

    private static void AppendBuild(StringBuilder yaml, DeploymentComponent component, int index)
    {
        var command = component.Technology switch
        {
            ComponentTechnology.React or ComponentTechnology.Node => ReactBuildCommand(component),
            ComponentTechnology.Static => "test -d \"$OUTPUT_PATH\"",
            ComponentTechnology.Php => "if [ -f composer.json ]; then composer install --no-dev --prefer-dist --no-interaction; fi\nif [ \"$OUTPUT_PATH\" != \".\" ]; then mkdir -p \"$OUTPUT_PATH\"; rsync -a --delete --exclude \"/$OUTPUT_PATH/\" --exclude \"/.git/\" ./ \"$OUTPUT_PATH/\"; fi",
            ComponentTechnology.AspNetCore => DotNetBuildCommand(),
            _ => throw new ArgumentOutOfRangeException(nameof(component.Technology))
        };
        yaml.AppendLine($"      - name: Build component {index + 1} ({component.Technology})");
        var isDotNet = component.Technology == ComponentTechnology.AspNetCore;
        yaml.AppendLine("        working-directory: " + Yaml(isDotNet ? "." : component.SourceDirectory));
        yaml.AppendLine("        env:");
        var outputPath = isDotNet ? CombineRelative(component.SourceDirectory, component.OutputDirectory) : component.OutputDirectory;
        yaml.AppendLine("          OUTPUT_PATH: " + Yaml(outputPath));
        if (component.Technology is ComponentTechnology.React or ComponentTechnology.Node)
            yaml.AppendLine("          DATABASE_URL: ${{ secrets.DATABASE_URL }}");
        if (component.ProjectFile is not null) yaml.AppendLine("          PROJECT_FILE: " + Yaml(component.ProjectFile));
        yaml.AppendLine("        shell: bash");
        AppendRun(yaml, command);
    }

    private static string DotNetBuildCommand() => """
        set -euo pipefail
        dotnet restore "$PROJECT_FILE"
        test_count=0
        while IFS= read -r -d '' test_project; do
          is_test=$(dotnet msbuild "$test_project" -nologo -restore -getProperty:IsTestProject)
          if grep -qi '^true$' <<< "${is_test//$'\r'/}"; then
            test_count=$((test_count + 1))
            dotnet test "$test_project" -c Release
          fi
        done < <(find . -type d \( -name .git -o -name bin -o -name obj -o -name node_modules -o -name .ftp-staging \) -prune -o -type f -name '*.csproj' -print0)
        if [ "$test_count" -eq 0 ]; then
          echo 'No test projects were found. Skipping tests.'
        fi
        dotnet publish "$PROJECT_FILE" -c Release -o "$OUTPUT_PATH"
        """;

    private static void AppendFtpUpload(StringBuilder yaml, DeploymentProject project)
    {
        yaml.AppendLine("      - name: Upload application to FTP staging");
        AppendFtpDeployAction(yaml, project.Key, ".ftp-staging/", "/incoming/app/", "ftp-sync",
            includeNodeModules: project.Components.Any(component => component.Technology == ComponentTechnology.Node));
        yaml.AppendLine("      - name: Create deployment marker");
        yaml.AppendLine("        run: |");
        yaml.AppendLine("          mkdir -p .deploy-trigger");
        yaml.AppendLine("          printf '%s\\n' \"${GITHUB_SHA}\" > .deploy-trigger/deploy-id.txt");
        yaml.AppendLine("      - name: Upload marker after application files");
        AppendFtpDeployAction(yaml, project.Key, ".deploy-trigger/", "/incoming/", "ftp-trigger");
    }

    private static void AppendFtpDeployAction(StringBuilder yaml, string projectKey, string localDirectory, string remoteDirectory,
        string statePrefix, bool includeNodeModules = false)
    {
        yaml.AppendLine("        uses: SamKirkland/FTP-Deploy-Action@v4.4.0");
        yaml.AppendLine("        with:");
        yaml.AppendLine("          server: ${{ vars.FTP_SERVER }}");
        yaml.AppendLine("          port: ${{ vars.FTP_PORT }}");
        yaml.AppendLine("          username: ${{ secrets.FTP_USERNAME }}");
        yaml.AppendLine("          password: ${{ secrets.FTP_PASSWORD }}");
        yaml.AppendLine("          protocol: ftps");
        yaml.AppendLine("          local-dir: ./" + localDirectory);
        yaml.AppendLine("          server-dir: " + remoteDirectory);
        yaml.AppendLine("          state-name: ." + statePrefix + "-" + projectKey + ".json");
        yaml.AppendLine("          dangerous-clean-slate: false");
        if (includeNodeModules)
        {
            // Node build output can contain bundled runtime dependencies. The action excludes them by default.
            yaml.AppendLine("          exclude: |");
            yaml.AppendLine("            **/.git*");
            yaml.AppendLine("            **/.git*/**");
        }
    }
    private static void AppendRun(StringBuilder yaml, string command)
    {
        yaml.AppendLine("        run: |");
        foreach (var line in command.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            yaml.AppendLine("          " + line);
    }

    private static string CombineRelative(string source, string output) => source == "." ? output : source + "/" + output;

    private static string Yaml(string value) => JsonSerializer.Serialize(value);

}








