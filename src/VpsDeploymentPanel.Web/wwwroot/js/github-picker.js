(() => {
    'use strict';
    const form = document.getElementById('project-wizard');
    document.querySelectorAll('[data-repository-source]').forEach(wireDetector);
    if (!form) return;
    const byId = id => document.getElementById(`github-${id}`);
    const actions = byId('picker-actions');
    if (!actions) return;
    actions.hidden = false;
    const status = byId('status');
    const account = byId('account');
    const repository = byId('repository');
    const branch = byId('branch');
    const detect = byId('detect');
    const manual = byId('manual');
    const repositoryUrl = document.getElementById('RepositoryUrl');
    const branchInput = document.getElementById('Branch');
    let repositories = [];
    let applications = [];
    let connected = false;
    let pickerMode = false;
    let requestController;

    function options(select, rows, placeholder) {
        select.replaceChildren(new Option(placeholder, ''));
        rows.forEach(([label, value]) => select.add(new Option(label, value)));
    }
    function startRequest() {
        requestController?.abort();
        requestController = new AbortController();
        return requestController.signal;
    }
    async function get(path, signal) {
        const response = await fetch(`/GitHub/Api/${path}`, { signal, credentials: 'same-origin', headers: { Accept: 'application/json' } });
        if (!response.headers.get('content-type')?.includes('application/json'))
            throw new Error('Sign in as an administrator again to use the GitHub connection.');
        const result = await response.json();
        if (!response.ok) throw new Error(result.error || (response.status === 429 ? 'Too many requests. Wait a minute and refresh.' : 'GitHub request failed. Check your connection.'));
        return result;
    }
    function wireDetector(source) {
        const repository = source.querySelector('[data-detection-repository]');
        const branch = source.querySelector('[data-detection-branch]');
        const widget = source.querySelector('[data-repository-detection]');
        const detect = widget.querySelector('[data-detect-application]');
        const status = widget.querySelector('[data-detection-status]');
        const preview = widget.querySelector('[data-detection-preview]');
        const select = widget.querySelector('[data-detected-application]');
        const note = widget.querySelector('[data-detection-note]');
        const apply = widget.querySelector('[data-apply-detection]');
        const technology = source.dataset.detectionTechnology;
        const index = source.dataset.componentRepository;
        const selection = () => new URLSearchParams({ repositoryUrl: repository.value.trim(), branch: branch.value.trim(),
            dockerOnly: String(technology === 'Docker') }).toString();
        const canDetect = () => Boolean(repository.value.trim() && branch.value.trim());
        let request;
        let suggestions = [];
        let detectedSelection;

        function reset() {
            request?.abort();
            request = undefined;
            suggestions = [];
            detectedSelection = undefined;
            preview.hidden = true;
            status.textContent = '';
            detect.disabled = !canDetect();
        }
        function showSelection() {
            const suggestion = suggestions[select.value];
            apply.disabled = !suggestion;
            if (!suggestion) { note.textContent = ''; return; }
            const component = suggestion.components[0];
            const details = [`${component.technology === 'Docker' ? 'Build context' : 'Source folder'} ${component.sourceDirectory}`];
            if (component.projectFile) details.push(component.projectFile);
            if (component.port) details.push(`Container port ${component.port}`);
            note.textContent = `${details.join(' · ')}. ${suggestion.note}`;
        }

        repository.addEventListener('input', reset);
        branch.addEventListener('input', reset);
        select.addEventListener('change', showSelection);
        detect.addEventListener('click', async () => {
            if (!canDetect()) return;
            reset();
            const current = new AbortController();
            const requestedSelection = selection();
            request = current;
            detect.disabled = true;
            status.textContent = 'Scanning the selected branch…';
            try {
                const found = await get(`Detect?${requestedSelection}`, current.signal);
                if (current !== request || requestedSelection !== selection()) return;
                suggestions = found.filter(app => app.components.length === 1 && (!technology || app.components[0].technology === technology));
                if (!suggestions.length) {
                    status.textContent = technology === 'Docker' ? 'No Dockerfile was found on this branch.' : 'No matching application was found on this branch.';
                    return;
                }
                const preferred = index === undefined ? technology : form.elements.namedItem(`Components[${index}].Technology`).value;
                const preferredIndex = suggestions.findIndex(app => app.components[0].technology === preferred);
                options(select, suggestions.map((app, i) => [app.name, String(i)]), 'Select an application');
                select.value = String(Math.max(0, preferredIndex));
                detectedSelection = requestedSelection;
                showSelection();
                preview.hidden = false;
                status.textContent = 'Review the detected settings before applying them.';
            } catch (error) {
                if (current === request && error.name !== 'AbortError') status.textContent = error.message;
            } finally {
                if (current === request) { request = undefined; detect.disabled = !canDetect(); }
            }
        });
        apply.addEventListener('click', () => {
            const component = suggestions[select.value]?.components[0];
            if (!component || detectedSelection !== selection()) { reset(); return; }
            if (index !== undefined)
                form.dispatchEvent(new CustomEvent('github:apply-component-detection', { detail: { index: Number(index), component } }));
            else
                source.querySelectorAll('[data-detected-field]').forEach(input => {
                    const value = component[input.dataset.detectedField];
                    if (value !== null && value !== undefined && value !== '') input.value = String(value);
                });
            status.textContent = 'Detected settings applied. Review them before saving.';
        });
        reset();
        widget.hidden = false;
    }
    function showError(error) {
        if (error.name !== 'AbortError') status.textContent = error.message;
    }
    function setMode(usePicker) {
        pickerMode = usePicker && connected;
        byId('selectors').hidden = !pickerMode;
        byId('manual-fields').hidden = pickerMode;
        repositoryUrl.required = !pickerMode;
        branchInput.required = !pickerMode;
        [account, repository, branch].forEach(select => { select.required = pickerMode; });
        if (pickerMode) account.disabled = false;
        manual.hidden = !connected;
        manual.textContent = pickerMode ? 'Enter URL manually' : 'Use GitHub picker';
    }
    function clearDetection() {
        applications = [];
        byId('detection').hidden = true;
        detect.disabled = !repository.value || !branch.value;
    }
    function resetBranches() {
        branchInput.value = '';
        options(branch, [], 'Select a branch');
        branch.disabled = false;
        clearDetection();
    }
    function filterRepositories() {
        const selected = repository.value;
        const filter = byId('filter').value.trim().toLowerCase();
        options(repository, repositories.filter(repo => repo.fullName.toLowerCase().includes(filter))
            .map(repo => [`${repo.fullName}${repo.private ? ' (private)' : ''}`, repo.fullName]), 'Select a repository');
        repository.value = selected;
        if (!repository.value && selected) { requestController?.abort(); repositoryUrl.value = ''; resetBranches(); }
    }
    async function loadRepositories() {
        const signal = startRequest();
        repositories = [];
        repositoryUrl.value = '';
        resetBranches();
        options(repository, [], 'Loading repositories…');
        repository.disabled = false;
        if (!account.value) { options(repository, [], 'Select an account first'); return; }
        status.textContent = 'Loading repositories…';
        try {
            repositories = await get(`Repositories?installationId=${encodeURIComponent(account.value)}`, signal);
            byId('filter').value = '';
            filterRepositories();
            repository.disabled = false;
            status.textContent = repositories.length ? `${repositories.length} repositories available. Select one to choose its branch.`
                : 'No repositories are available. Grant this App access to selected repositories in GitHub, then refresh.';
        } catch (error) { showError(error); }
    }
    async function loadBranches() {
        const signal = startRequest();
        resetBranches();
        repositoryUrl.value = repository.value ? `https://github.com/${repository.value}` : '';
        if (!repository.value) return;
        status.textContent = 'Loading branches…';
        try {
            const branches = await get(`Branches?repository=${encodeURIComponent(repository.value)}`, signal);
            options(branch, branches.map(name => [name, name]), 'Select a branch');
            branch.disabled = false;
            const selected = repositories.find(repo => repo.fullName === repository.value);
            if (selected && branches.includes(selected.defaultBranch)) branch.value = selected.defaultBranch;
            branchInput.value = branch.value;
            clearDetection();
            status.textContent = branches.length ? 'Repository selected. Detect application settings, or configure them manually in the next step.'
                : 'This repository has no branches. Push your application code first.';
        } catch (error) { showError(error); }
    }
    async function refresh() {
        const signal = startRequest();
        status.textContent = 'Checking GitHub connection…';
        try {
            const state = await get('Status', signal);
            connected = state.configured && state.connected;
            setMode(connected && !repositoryUrl.value);
            if (!state.configured) { status.textContent = 'GitHub App setup is required. Open Connect / manage GitHub for instructions, or enter the repository URL manually.'; return; }
            if (!state.connected) { status.textContent = 'Connect your GitHub account in the new tab, then refresh here. You can also enter the URL manually.'; return; }
            const installations = await get('Installations', signal);
            options(account, installations.map(item => [item.account, String(item.id)]), 'Select an account');
            account.disabled = false;
            status.textContent = installations.length ? `Connected as ${state.login}. Choose a GitHub account and repository.`
                : 'Connected, but the App has no accessible installations. Choose repositories on the GitHub connection page, then refresh.';
            if (installations.length === 1 && pickerMode) { account.value = String(installations[0].id); await loadRepositories(); }
        } catch (error) { showError(error); }
    }
    byId('refresh').addEventListener('click', refresh);
    manual.addEventListener('click', () => { requestController?.abort(); setMode(!pickerMode); if (pickerMode && account.value && !repositories.length) loadRepositories(); });
    account.addEventListener('change', loadRepositories);
    repository.addEventListener('change', loadBranches);
    byId('filter').addEventListener('input', filterRepositories);
    branch.addEventListener('change', () => { requestController?.abort(); branchInput.value = branch.value; clearDetection(); });
    detect.addEventListener('click', async () => {
        const signal = startRequest();
        byId('detection').hidden = true;
        detect.disabled = true;
        status.textContent = 'Reading application manifests. Repository code is not executed…';
        try {
            applications = await get(`Detect?repository=${encodeURIComponent(repository.value)}&branch=${encodeURIComponent(branch.value)}`, signal);
            if (!applications.length) { status.textContent = 'No supported application was detected. Keep your selected technology and configure its paths manually.'; return; }
            options(byId('application'), applications.map((app, index) => [app.name, String(index)]), 'Select detected application');
            byId('application').value = '0';
            byId('detection-note').textContent = applications[0].note;
            byId('detection').hidden = false;
            status.textContent = 'Review the detected application and source folder before applying its settings.';
        } catch (error) { showError(error); }
        finally { detect.disabled = !repository.value || !branch.value; }
    });
    byId('application').addEventListener('change', () => { byId('detection-note').textContent = applications[Number(byId('application').value)]?.note || ''; });
    byId('apply').addEventListener('click', () => {
        if (!byId('application').value) return;
        const application = applications[Number(byId('application').value)];
        if (!application) return;
        form.dispatchEvent(new CustomEvent('github:apply-detection', { detail: application }));
        status.textContent = 'Detected settings applied. Continue to review the technology-specific configuration.';
    });
    refresh();
})();
