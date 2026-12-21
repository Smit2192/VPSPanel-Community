'use strict';
document.addEventListener('DOMContentLoaded', () => {
    document.querySelectorAll('.app-toast').forEach(element => {
        window.bootstrap?.Toast.getOrCreateInstance(element).show();
    });
    document.querySelectorAll('.side-link.active').forEach(link => link.setAttribute('aria-current', 'page'));
    const toggle = document.querySelector('.nav-toggle');
    const nav = document.getElementById('workspace-nav');
    if (toggle && nav) {
        toggle.addEventListener('click', () => {
            const open = toggle.getAttribute('aria-expanded') !== 'true';
            toggle.setAttribute('aria-expanded', String(open));
            nav.classList.toggle('is-open', open);
        });
        document.addEventListener('keydown', event => {
            if (event.key === 'Escape' && nav.classList.contains('is-open')) {
                nav.classList.remove('is-open'); toggle.setAttribute('aria-expanded', 'false'); toggle.focus();
            }
        });
        document.body.classList.add('navigation-ready');
    }
    document.querySelectorAll('.copy-secret').forEach(button => button.addEventListener('click', async () => {
        const field = document.getElementById(button.dataset.copyTarget);
        if (!field) return;
        const original = button.textContent;
        button.disabled = true;
        let feedback = button.parentElement.querySelector('.copy-feedback');
        if (!feedback) { feedback = document.createElement('span'); feedback.className = 'copy-feedback small'; feedback.setAttribute('role', 'status'); button.parentElement.append(feedback); }
        try {
            await navigator.clipboard.writeText(field.value);
            feedback.textContent = 'Copied to clipboard';
        } catch {
            feedback.textContent = 'Copy unavailable. Select the value and copy it manually.';
            field.focus(); field.select();
        } finally { button.disabled = false; button.textContent = original; }
    }));
    document.querySelectorAll('.toggle-secret').forEach(button => button.addEventListener('click', () => {
        const field = document.getElementById(button.dataset.secretTarget);
        if (!field) return;
        const visible = field.type === 'password';
        field.type = visible ? 'text' : 'password';
        button.textContent = visible ? 'Hide' : 'Show';
        button.setAttribute('aria-pressed', String(visible));
    }));
    const grid = document.getElementById('projectGrid');
    if (!grid) return;
    const cards = Array.from(grid.querySelectorAll('.project-card'));
    const search = document.getElementById('projectSearch');
    const environment = document.getElementById('projectEnvironment');
    const sort = document.getElementById('projectSort');
    if (!search || !environment || !sort) return;
    function filterProjects() {
        const query = search.value.trim().toLocaleLowerCase();
        let visible = 0;
        cards.sort((a, b) => sort.value === 'name' ? a.dataset.name.localeCompare(b.dataset.name) : Number(b.dataset.created) - Number(a.dataset.created));
        cards.forEach(card => {
            card.hidden = ![card.dataset.name, card.dataset.domain, card.dataset.key].join(' ').toLocaleLowerCase().includes(query) || (environment.value !== '' && card.dataset.environment !== environment.value);
            if (!card.hidden) visible++;
            grid.append(card);
        });
        document.getElementById('projectResults').textContent = `${visible} of ${cards.length} projects`;
        document.getElementById('projectNoResults').hidden = visible !== 0;
    }
    search.addEventListener('input', filterProjects);
    environment.addEventListener('change', filterProjects);
    sort.addEventListener('change', filterProjects);
    document.getElementById('resetProjectFilters').addEventListener('click', () => {search.value = ''; environment.value = ''; filterProjects(); search.focus();});
    filterProjects();
});

// Explicit confirmation for removal of retained server exports.
document.querySelectorAll('form[data-confirm]').forEach(form => form.addEventListener('submit', event => {
    if (!window.confirm(form.dataset.confirm)) event.preventDefault();
}));
