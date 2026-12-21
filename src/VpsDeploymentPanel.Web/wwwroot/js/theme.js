// Runs before styles load so the stored theme is applied before first paint.
(() => {
    'use strict';
    const key = 'vps-panel-theme';
    const root = document.documentElement;
    const system = window.matchMedia('(prefers-color-scheme: dark)');
    const valid = value => value === 'light' || value === 'dark';
    let preference = null;
    try { const saved = localStorage.getItem(key); if (valid(saved)) preference = saved; } catch { }
    function apply() {
        const theme = preference || (system.matches ? 'dark' : 'light');
        root.setAttribute('data-bs-theme', theme);
        root.style.colorScheme = theme;
        const button = document.getElementById('theme-toggle');
        if (button) {
            button.setAttribute('aria-pressed', String(theme === 'dark'));
            button.setAttribute('aria-label', theme === 'dark' ? 'Switch to light mode' : 'Switch to dark mode');
            button.title = theme === 'dark' ? 'Switch to light mode' : 'Switch to dark mode';
        }
        window.dispatchEvent(new CustomEvent('panel:themechange', { detail: { theme } }));
    }
    apply();
    document.addEventListener('DOMContentLoaded', () => {
        const button = document.getElementById('theme-toggle');
        if (button) button.addEventListener('click', () => {
            preference = root.getAttribute('data-bs-theme') === 'dark' ? 'light' : 'dark';
            try { localStorage.setItem(key, preference); } catch { }
            apply();
        });
        apply();
    });
    system.addEventListener('change', () => { if (!preference) apply(); });
    window.addEventListener('storage', event => {
        if (event.key !== key && event.key !== null) return;
        preference = valid(event.newValue) ? event.newValue : null;
        apply();
    });
})();
