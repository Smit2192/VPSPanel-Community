(() => {
    'use strict';
    const form = document.getElementById('project-wizard');
    if (!form) return;
    const panels = [...form.querySelectorAll('[data-step]')];
    const blocks = [...form.querySelectorAll('[data-component]')];
    const progress = form.querySelector('.wizard-progress');
    const back = document.getElementById('wizard-back');
    const next = document.getElementById('wizard-next');
    const submit = document.getElementById('wizard-submit');
    const status = document.getElementById('wizard-step-status');
    const ports = JSON.parse(form.dataset.suggestedPorts || '[]');
    const field = name => {
        const result = form.elements.namedItem(name);
        if (result && !result.tagName && name !== 'SetupTemplate')
            return [...result].find(input => input.type === 'checkbox') || result[0];
        return result;
    };
    const value = name => field(name)?.value.trim() || '';
    const databaseStep = 4;
    const createsDatabase = () => value('DatabaseChoice') === 'New';
    const activeSteps = () => panels.map((_, index) => index).filter(index => index !== databaseStep || createsDatabase());
    function configureDatabase() {
        const enabled = createsDatabase();
        const sqlServer = enabled && value('DatabaseEngine') === 'MSSQL';
        document.getElementById('new-database-fields').disabled = !enabled;
        field('DatabaseEngine').required = enabled;
        field('DatabaseAdminPassword').disabled = !sqlServer;
        if (!sqlServer) field('DatabaseAdminPassword').value = '';
        form.querySelector('[data-database-admin]').hidden = !sqlServer;
        form.querySelector('[data-existing-database]').hidden = value('DatabaseChoice') !== 'Existing';
    }
    const componentField = (index, name) => field(`Components[${index}].${name}`);
    const componentValue = (index, name) => componentField(index, name)?.value.trim() || '';
    const isService = tech => ['AspNetCore', 'Node', 'Docker', 'NextJs'].includes(tech);
    const technologyNames = { AspNetCore: 'ASP.NET Core', React: 'React', Static: 'Static website', Node: 'Node.js', NextJs: 'Next.js', Docker: 'Docker', Php: 'PHP' };
    const separateRepositories = () => !field('SeparateRepositories').disabled && field('SeparateRepositories').checked;
    let current = 0;
    form.noValidate = true;

    // Suggestions follow changes until the user edits that individual field.
    function suggest(input, proposed) {
        if (!input || input.dataset.edited === 'true') return;
        if (input.dataset.suggested === undefined && input.value) return;
        input.value = proposed;
        input.dataset.suggested = proposed;
    }
    function deriveNames() {
        const key = value('Name').normalize('NFKD').replace(/[\u0300-\u036f]/g, '')
            .toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '').slice(0, 50).replace(/-$/, '');
        suggest(field('Key'), key);
        blocks.forEach((_, index) => {
            if (isService(componentValue(index, 'Technology')))
                suggest(componentField(index, 'ServiceName'), value('Key') ? `${value('Key')}-${index + 1}` : '');
        });
    }
    function configure(index) {
        const block = blocks[index];
        const tech = componentValue(index, 'Technology');
        const service = isService(tech);
        const custom = value('SetupTemplate') === 'custom';
        block.querySelector('[data-technology-picker]').hidden = !custom;
        block.querySelector('[data-component-title]').textContent = Number(value('ComponentCount')) === 2
            ? `${value('SetupTemplate') === 'fullstack' ? (index === 0 ? 'Frontend' : 'Backend') : `Component ${index + 1}`} · ${technologyNames[tech] || tech}`
            : technologyNames[tech] || tech;
        const entry = componentField(index, 'ProjectFile');
        const entryLabels = {
            AspNetCore: ['.NET project file', 'Path from repository root, for example src/Api/Api.csproj.', 'src/Api/Api.csproj'],
            Node: ['Node.js entrypoint', 'Path inside the published output, for example server.js or dist/server.js.', 'server.js'],
            Docker: ['Dockerfile', 'Path relative to the source folder. The image must listen on the selected service port.', 'Dockerfile']
        };
        block.querySelector('[data-project-file]').hidden = !entryLabels[tech];
        entry.required = Boolean(entryLabels[tech]);
        entry.disabled = !entryLabels[tech];
        if (entryLabels[tech]) {
            block.querySelector('[data-project-file] label').textContent = entryLabels[tech][0];
            block.querySelector('[data-project-hint]').textContent = entryLabels[tech][1];
            entry.placeholder = entryLabels[tech][2];
        }
        block.querySelector('[data-package-manager]').hidden = !['React', 'Node'].includes(tech);
        block.querySelector('[data-package-version]').hidden = !['React', 'Node'].includes(tech);
        block.querySelector('[data-output-folder]').hidden = ['Docker', 'NextJs'].includes(tech);
        block.querySelector('[data-service-port]').hidden = !service;
        block.querySelector('[data-service-name]').hidden = !service;
        block.querySelector('[data-spa]').hidden = !['React', 'Static'].includes(tech);
        componentField(index, 'Port').required = service;
        componentField(index, 'Port').disabled = !service;
        componentField(index, 'ServiceName').disabled = !service;
        componentField(index, 'PackageManager').disabled = !['React', 'Node'].includes(tech);
        componentField(index, 'PackageManagerVersion').disabled = !['React', 'Node'].includes(tech);
        componentField(index, 'SpaFallback').disabled = !['React', 'Static'].includes(tech);
        componentField(index, 'OutputDirectory').required = !['Docker', 'NextJs'].includes(tech);
        const outputHints = {
            AspNetCore: 'dotnet publish writes here, relative to the source folder. Suggested: publish.',
            React: 'Build output relative to the source folder. Vite usually uses dist; Create React App uses build.',
            Static: 'Folder containing your website files, relative to the source folder. Use . for the source folder itself.',
            Node: 'Folder to upload after the build, relative to the source folder. It must contain your Node entrypoint and runtime dependencies.'
        };
        block.querySelector('[data-output-hint]').textContent = outputHints[tech] || '';
    }
    function componentDefaults(index, tech, pair = false) {
        const defaults = {
            Name: pair ? (index === 0 ? 'Frontend' : 'API') : 'Application',
            Technology: tech,
            SourceDirectory: pair ? (index === 0 ? 'frontend' : 'backend') : '.',
            ProjectFile: tech === 'Docker' ? 'Dockerfile' : '',
            PackageManager: ['React', 'Node'].includes(tech) ? 'npm' : '',
            PackageManagerVersion: '',
            OutputDirectory: ({ AspNetCore: 'publish', React: 'dist', NextJs: '.next' })[tech] || '.',
            DeploymentDestination: pair ? (index === 0 ? 'web' : 'api') : 'app',
            Route: pair && index === 1 ? '/api' : '/',
            Port: isService(tech) ? String(ports[index] || '') : '',
            ServiceName: '', HealthCheckUrl: ''
        };
        Object.entries(defaults).forEach(([name, proposed]) => {
            const input = componentField(index, name);
            input.value = proposed;
            delete input.dataset.edited;
            input.dataset.suggested = proposed;
        });
        componentField(index, 'SpaFallback').checked = tech === 'React';
        configure(index);
        deriveNames();
    }
    function updateComponents() {
        const template = value('SetupTemplate');
        const custom = template === 'custom';
        form.querySelector('[data-component-count]').hidden = !custom;
        form.querySelector('[data-application-summary]').hidden = custom;
        form.querySelector('[data-application-name]').textContent = template === 'fullstack'
            ? 'React + API separately' : template === 'dotnet-react' ? 'ASP.NET Core hosts React' : technologyNames[componentValue(0, 'Technology')];
        form.querySelector('[data-hosted-react-help]').hidden = template !== 'dotnet-react';
        configureRepositories();
        blocks.forEach((block, index) => {
            const active = index < Number(value('ComponentCount'));
            block.disabled = !active;
            block.hidden = !active;
            configure(index);
        });
    }
    function configureRepositories() {
        const pair = Number(value('ComponentCount')) === 2;
        field('SeparateRepositories').disabled = !pair;
        form.querySelector('[data-repository-layout]').hidden = !pair;
        const separate = separateRepositories();
        const sharedFields = document.getElementById('shared-repository-fields');
        const componentFields = document.getElementById('component-repository-fields');
        sharedFields.hidden = sharedFields.disabled = separate;
        componentFields.hidden = componentFields.disabled = !separate;
        componentFields.querySelectorAll('input').forEach(input => { input.required = separate; });
        componentFields.querySelectorAll('[data-repository-component]').forEach(label => {
            const index = Number(label.dataset.repositoryComponent);
            label.textContent = componentValue(index, 'Name') || `Component ${index + 1}`;
        });
        form.querySelector('[data-deployment-strategy]').hidden = !pair || separate;
        field('Strategy').disabled = !pair || separate;
    }
    function applyTemplate(template) {
        if (template === 'custom') { updateComponents(); return; }
        const pair = template === 'fullstack';
        field('ComponentCount').value = pair ? '2' : '1';
        const tech = { dotnet: 'AspNetCore', 'dotnet-react': 'AspNetCore', react: 'React', static: 'Static', node: 'Node', nextjs: 'NextJs', docker: 'Docker', php: 'Php', fullstack: 'React' }[template];
        componentDefaults(0, tech, pair);
        if (pair) componentDefaults(1, 'AspNetCore', true);
        updateComponents();
    }
    function addReviewRow(list, label, text) {
        const term = document.createElement('dt');
        term.textContent = label;
        const description = document.createElement('dd');
        description.textContent = text || '—';
        list.append(term, description);
    }
    function renderReview() {
        const target = document.getElementById('wizard-review');
        const list = document.createElement('dl');
        addReviewRow(list, 'Project', `${value('Name')} · ${value('Environment')}`);
        addReviewRow(list, 'Domain', value('Domain'));
        if (value('ApiSubdomain')) addReviewRow(list, 'API domain', value('ApiSubdomain'));
        if (!separateRepositories()) addReviewRow(list, 'Repository', `${value('RepositoryUrl')} (${value('Branch')})`);
        addReviewRow(list, 'HTTPS', field('SslEnabled').checked ? 'Certificate requested after DNS is ready' : 'Disabled');
        blocks.slice(0, Number(value('ComponentCount'))).forEach((_, index) => {
            const tech = componentValue(index, 'Technology');
            const description = [tech, `source: ${componentValue(index, 'SourceDirectory')}`,
                `path: ${componentValue(index, 'Route') || '/'}`];
            if (separateRepositories()) description.push(`${componentValue(index, 'RepositoryUrl')} (${componentValue(index, 'Branch')})`);
            if (componentValue(index, 'ProjectFile')) description.push(componentValue(index, 'ProjectFile'));
            if (isService(tech)) description.push(`port: ${componentValue(index, 'Port')}`);
            addReviewRow(list, componentValue(index, 'Name'), description.join(' · '));
        });
        addReviewRow(list, 'Environment variables', value('EnvironmentVariables') ? 'Configured (values hidden)' : 'None');
        if (createsDatabase())
            addReviewRow(list, 'New database', [value('DatabaseEngine'), value('DatabaseName') || 'Generated name'].join(' · '));
        else if (value('DatabaseChoice') === 'Existing') addReviewRow(list, 'Database', 'Existing database');
        target.replaceChildren(list);
    }
    function showStep(index, focus = true) {
        current = Math.max(0, Math.min(panels.length - 1, index));
        configureRepositories();
        const steps = activeSteps();
        const position = steps.indexOf(current);
        panels.forEach((panel, panelIndex) => { panel.hidden = panelIndex !== current; });
        progress.querySelectorAll('button').forEach((button, buttonIndex) => {
            const stepPosition = steps.indexOf(buttonIndex);
            button.closest('li').hidden = stepPosition < 0;
            button.querySelector('.wizard-step-number').textContent = stepPosition + 1;
            if (buttonIndex === current) button.setAttribute('aria-current', 'step');
            else button.removeAttribute('aria-current');
        });
        progress.style.setProperty('--wizard-step-count', steps.length);
        back.hidden = current === 0;
        next.hidden = current === panels.length - 1;
        submit.hidden = current !== panels.length - 1;
        status.textContent = `Step ${position + 1} of ${steps.length}`;
        const stepLabel = panels[current].querySelector('.eyebrow');
        stepLabel.textContent = status.textContent.toUpperCase();
        if (current === panels.length - 1) renderReview();
        if (focus) panels[current].querySelector('h2').focus();
    }
    function validateStep(index) {
        const invalid = [...panels[index].querySelectorAll('input, select, textarea')]
            .find(input => input.willValidate && !input.checkValidity());
        if (!invalid) return true;
        showStep(index, false);
        for (let parent = invalid.parentElement; parent && parent !== form; parent = parent.parentElement)
            if (parent.tagName === 'DETAILS') parent.open = true;
        invalid.reportValidity();
        invalid.focus();
        return false;
    }
    function goTo(index) {
        if (index > current) {
            for (const step of activeSteps().filter(step => step < index)) if (!validateStep(step)) return;
        }
        showStep(index);
    }
    form.addEventListener('input', event => {
        if (event.target.matches('input:not([type="radio"]):not([type="checkbox"]), textarea'))
            event.target.dataset.edited = 'true';
        if (['Name', 'Key'].includes(event.target.name)) deriveNames();
    });
    form.querySelectorAll('[name="SetupTemplate"]').forEach(radio => radio.addEventListener('change', () => applyTemplate(radio.value)));
    blocks.forEach((block, index) => block.querySelector('[data-technology]').addEventListener('change', () => {
        field('SetupTemplate').value = 'custom';
        const keep = ['Name', 'SourceDirectory', 'DeploymentDestination', 'Route', 'HealthCheckUrl']
            .map(name => [name, componentValue(index, name), componentField(index, name).dataset.edited]);
        if (isService(componentValue(index, 'Technology')) && !componentField(index, 'Port').disabled)
            ['Port', 'ServiceName'].forEach(name => keep.push([name, componentValue(index, name), componentField(index, name).dataset.edited]));
        componentDefaults(index, componentValue(index, 'Technology'), Number(value('ComponentCount')) === 2);
        keep.forEach(([name, previous, edited]) => {
            componentField(index, name).value = previous;
            if (edited) componentField(index, name).dataset.edited = edited;
        });
        updateComponents();
    }));
    field('ComponentCount').addEventListener('change', () => {
        field('SetupTemplate').value = 'custom';
        if (Number(value('ComponentCount')) === 2 && !componentValue(1, 'Name')) componentDefaults(1, 'AspNetCore', true);
        updateComponents();
    });
    progress.querySelectorAll('button').forEach(button => button.addEventListener('click', () => goTo(Number(button.dataset.goStep))));
    const adjacentStep = direction => {
        const steps = activeSteps();
        return steps[steps.indexOf(current) + direction];
    };
    field('DatabaseChoice').addEventListener('change', () => { configureDatabase(); showStep(current, false); });
    field('DatabaseEngine').addEventListener('change', configureDatabase);
    field('SeparateRepositories').addEventListener('change', () => {
        const separate = separateRepositories();
        if (value('SetupTemplate') === 'fullstack')
            blocks.forEach((_, index) => {
                const folder = componentField(index, 'SourceDirectory');
                if (!folder.dataset.edited) {
                    folder.value = separate ? '.' : (index === 0 ? 'frontend' : 'backend');
                    folder.dataset.suggested = folder.value;
                }
            });
        configureRepositories();
    });
    back.addEventListener('click', () => goTo(adjacentStep(-1)));
    next.addEventListener('click', () => goTo(adjacentStep(1)));
    form.querySelector('[data-change-application]').addEventListener('click', () => showStep(0));
    form.addEventListener('github:apply-component-detection', event => {
        const { index, component } = event.detail;
        if (!separateRepositories() || !blocks[index] || !Object.hasOwn(technologyNames, component.technology)) return;
        if (componentValue(index, 'Technology') !== component.technology) field('SetupTemplate').value = 'custom';
        if (componentValue(index, 'PackageManager') !== (component.packageManager || ''))
            componentField(index, 'PackageManagerVersion').value = '';
        Object.entries({ Technology: component.technology, SourceDirectory: component.sourceDirectory, ProjectFile: component.projectFile,
            PackageManager: component.packageManager, OutputDirectory: component.outputDirectory }).forEach(([name, detected]) => {
            const input = componentField(index, name);
            input.value = detected || '';
            input.dataset.edited = 'true';
        });
        componentField(index, 'SpaFallback').checked = component.spaFallback === true;
        if (isService(component.technology)) suggest(componentField(index, 'Port'), String(ports[index] || ''));
        updateComponents();
        deriveNames();
    });
    form.addEventListener('github:apply-detection', event => {
        const application = event.detail;
        if (!application || !['dotnet', 'react', 'static', 'node', 'nextjs', 'docker', 'php', 'fullstack'].includes(application.template)
            || !Array.isArray(application.components) || application.components.length < 1 || application.components.length > 2) return;
        field('SetupTemplate').value = application.template;
        applyTemplate(application.template);
        field('ComponentCount').value = String(application.components.length);
        const names = ['Name', 'Technology', 'SourceDirectory', 'ProjectFile', 'PackageManager', 'OutputDirectory', 'DeploymentDestination', 'Route'];
        application.components.forEach((component, index) => {
            names.forEach(name => {
                const input = componentField(index, name);
                const detected = component[name[0].toLowerCase() + name.slice(1)];
                input.value = typeof detected === 'string' ? detected : '';
                delete input.dataset.edited;
                input.dataset.suggested = input.value;
            });
            componentField(index, 'SpaFallback').checked = component.spaFallback === true;
        });
        updateComponents();
        deriveNames();
    });
    form.addEventListener('submit', event => {
        if (current !== panels.length - 1) {
            event.preventDefault();
            goTo(adjacentStep(1));
            return;
        }
        for (const step of activeSteps()) {
            if (!validateStep(step)) { event.preventDefault(); return; }
        }
        submit.disabled = true;
        submit.textContent = 'Creating project…';
    });
    window.addEventListener('pageshow', () => { submit.disabled = false; submit.textContent = 'Create project'; });
    updateComponents();
    configureDatabase();
    deriveNames();
    progress.hidden = false;
    const serverError = form.querySelector('.input-validation-error');
    showStep(serverError ? Number(serverError.closest('[data-step]')?.dataset.step || 0) : 0, false);
})();
