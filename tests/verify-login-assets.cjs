const assert = require('node:assert/strict');
const base = process.argv[2];
if (!base) throw new Error('Usage: node tests/verify-login-assets.cjs http://127.0.0.1:5187');
(async () => {
    const response = await fetch(new URL('/Login', base), {redirect:'manual'});
    assert.equal(response.status, 200, 'Login must be accessible without a session');
    const html = await response.text();
    assert.ok(!html.includes('~/'), 'Razor asset paths must be resolved');
    assert.ok(!html.includes('asp-append-version'), 'Layout tag helpers must run');
    const styles = [...html.matchAll(/<link\b[^>]*href="([^"]+)"/g)].map(m=>m[1]);
    const scripts = [...html.matchAll(/<script\b[^>]*src="([^"]+)"/g)].map(m=>m[1]);
    assert.ok(styles.some(url=>/\/css\/login(?:\.[a-z0-9]+)?\.css(?:\?|$)/i.test(url)), 'Login stylesheet missing');
    assert.ok(styles.length >= 4, 'Expected Bootstrap and panel styles');
    for (const url of [...styles, ...scripts]) {
        const asset = await fetch(new URL(url.replaceAll('&amp;', '&'), base), {redirect:'manual'});
        assert.equal(asset.status, 200, `Anonymous asset request failed: ${url}`);
        const type = asset.headers.get('content-type') || '';
        assert.match(type, url.includes('.css') ? /text\/css/ : /javascript/, `Wrong asset content type: ${url}`);
        assert.ok((await asset.text()).length > 0, `Empty asset: ${url}`);
    }
    for (const path of ['/Projects', '/Backups']) {
        const protectedPage = await fetch(new URL(path, base), {redirect:'manual'});
        assert.equal(protectedPage.status, 302, `${path} must remain protected`);
        assert.match(protectedPage.headers.get('location'), /\/Login/i);
    }
    console.log(`Passed: login HTML, ${styles.length} stylesheets, ${scripts.length} scripts, and protected-page redirects.`);
})().catch(error => { console.error(error.message); process.exitCode = 1; });
