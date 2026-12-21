(() => {
    'use strict';
    const root = document.documentElement;
    let timer;
    function finish() { root.classList.remove('page-loading'); clearTimeout(timer); }
    function start() {
        root.classList.add('page-loading');
        clearTimeout(timer);
        timer = setTimeout(finish, 8000); // Never leave a stalled request blocking the interface.
    }
    start();
    document.addEventListener('DOMContentLoaded', () => {
        requestAnimationFrame(() => requestAnimationFrame(finish));
        document.addEventListener('click', event => {
            const link = event.target.closest('a[href]');
            if (!link || event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey || link.hasAttribute('download') || (link.target && link.target !== '_self') || link.hasAttribute('data-no-loading')) return;
            const url = new URL(link.href, location.href);
            if (url.origin !== location.origin || !['http:', 'https:'].includes(url.protocol) || (url.pathname === location.pathname && url.search === location.search)) return;
            start();
        });
        document.addEventListener('submit', event => {
            if (!event.defaultPrevented && event.target.matches('form[data-page-loading]')) start();
        });
    });
    window.addEventListener('pageshow', finish);
    window.addEventListener('pagehide', finish);
})();
