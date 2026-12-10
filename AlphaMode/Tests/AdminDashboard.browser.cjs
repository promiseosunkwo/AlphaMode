const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { readFile, mkdtemp } = require('node:fs/promises');
const { tmpdir } = require('node:os');
const { join } = require('node:path');
const { setTimeout: delay } = require('node:timers/promises');

const [browser, app, player, admin] = process.argv.slice(2);
const password = process.env.ALPHAMODE_BROWSER_TEST_PASSWORD;

async function until(check, label) {
    for (let attempt = 0; attempt < 80; attempt++) {
        try {
            const result = await check();
            if (result) return result;
        } catch (error) {
            if (attempt === 79) throw error;
        }
        await delay(250);
    }
    throw new Error(label);
}

async function connect(url) {
    const ws = new WebSocket(url);
    await new Promise((resolve, reject) => {
        ws.addEventListener('open', resolve, { once: true });
        ws.addEventListener('error', reject, { once: true });
    });
    let nextId = 0;
    const pending = new Map();
    ws.addEventListener('message', event => {
        const reply = JSON.parse(event.data);
        if (!pending.has(reply.id)) return;
        const { resolve, reject } = pending.get(reply.id);
        pending.delete(reply.id);
        if (reply.error) reject(new Error(reply.error.message));
        else resolve(reply.result);
    });
    return {
        call(method, params = {}) {
            return new Promise((resolve, reject) => {
                const id = ++nextId;
                pending.set(id, { resolve, reject });
                ws.send(JSON.stringify({ id, method, params }));
            });
        },
        close: () => ws.close()
    };
}

async function verify() {
    const profile = await mkdtemp(join(tmpdir(), 'AlphaMode-AdminBrowser-'));
    const child = spawn(browser, [
        '--headless=new', '--disable-gpu', '--no-first-run', '--disable-background-networking',
        '--remote-debugging-port=0', '--user-data-dir=' + profile, 'about:blank'
    ], { windowsHide: true, stdio: 'ignore' });
    let cdp;
    try {
        const port = await until(async () => (await readFile(join(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0],
            'The test browser did not start');
        const pages = await (await fetch('http://127.0.0.1:' + port + '/json/list')).json();
        cdp = await connect(pages.find(page => page.type === 'page').webSocketDebuggerUrl);
        const evaluate = async expression => (await cdp.call('Runtime.evaluate', {
            expression, returnByValue: true, awaitPromise: true
        })).result.value;
        const navigate = path => cdp.call('Page.navigate', { url: new URL(path, app).href });
        const contains = text => evaluate('document.body?.innerText.includes(' + JSON.stringify(text) + ')');
        const waitPath = path => until(() => evaluate('location.pathname === ' + JSON.stringify(path) +
            ' && document.readyState === "complete"'), 'The browser did not reach ' + path);
        async function signIn(email, secret = password) {
            await navigate('/login');
            await waitPath('/login');
            await evaluate('(() => { const email = document.querySelector("#login-email"); const password = ' +
                'document.querySelector("#login-password"); email.value = ' + JSON.stringify(email) +
                '; password.value = ' + JSON.stringify(secret) + '; email.form.requestSubmit(); })()');
            await until(() => evaluate('location.pathname !== "/login" && document.readyState === "complete"'),
                'Browser sign-in did not reach the signed-in page');
        }

        await navigate('/admin/dashboard');
        await waitPath('/login');
        assert.equal(await contains('Draft tournaments'), false);
        await signIn(player);
        await navigate('/admin/dashboard');
        await waitPath('/Account/AccessDenied');
        assert.equal(await contains('Draft tournaments'), false);
        await cdp.call('Network.clearBrowserCookies');
        await signIn(admin, process.env.ALPHAMODE_BROWSER_TEST_ADMIN_PASSWORD ?? password);
        await navigate('/admin/dashboard');
        await waitPath('/admin/dashboard');
        await until(() => contains('Draft tournaments'), 'Admin dashboard data did not load in the interactive circuit');
        assert.equal(await contains('Active players'), true);
        console.log('Anonymous challenged, Player denied, Admin interactive dashboard data rendered.');
    } finally {
        if (cdp) cdp.close();
        child.kill();
    }
}

verify().catch(error => {
    console.error(error.message);
    process.exitCode = 1;
});