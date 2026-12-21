(() => {
    'use strict';
    const button = document.querySelector('.password-toggle');
    const password = document.getElementById('Input_Password');
    if (!button || !password) return;
    button.hidden = false;
    button.addEventListener('click', () => {
        const visible = password.type === 'password';
        password.type = visible ? 'text' : 'password';
        button.textContent = visible ? 'Hide' : 'Show';
        button.setAttribute('aria-label', visible ? 'Hide password' : 'Show password');
        button.setAttribute('aria-pressed', String(visible));
    });
})();
