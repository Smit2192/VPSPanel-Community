(() => {
    'use strict';
    let target = document.getElementById('deployment-progress');
    async function refresh() {
        if (!target || target.dataset.pending !== 'true') return;
        try {
            if (!document.hidden && !target.contains(document.activeElement)) {
                const response = await fetch(location.href, { credentials: 'same-origin' });
                if (!response.ok || response.redirected) return;
                const documentCopy = new DOMParser().parseFromString(await response.text(), 'text/html');
                const updated = documentCopy.getElementById('deployment-progress');
                if (!updated) return;
                target.replaceWith(updated);
                target = updated;
                for (const id of ['deployment-events', 'deployment-jobs']) {
                    const existing = document.getElementById(id);
                    const replacement = documentCopy.getElementById(id);
                    if (existing && replacement) existing.replaceWith(replacement);
                }
            }
        } catch { /* A later poll can recover from a temporary connection error. */ }
        setTimeout(refresh, 5000);
    }
    setTimeout(refresh, 5000);
})();
