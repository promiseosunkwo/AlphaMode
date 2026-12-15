const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { mkdtemp, readFile } = require('node:fs/promises');
const { tmpdir } = require('node:os');
const { join } = require('node:path');
const { setTimeout: delay } = require('node:timers/promises');

const app = 'https://localhost:5714';
const lab = '/admin/development-test-lab';
const playerPage = '/dashboard/my-tournaments';
const [browser, mode] = process.argv.slice(2);
const onboardingSecurity = mode === '--onboarding-security';
const managerPassword = process.env.PILOT_TEST_MANAGER_PASSWORD;
const operatorPassword = process.env.PILOT_TEST_OPERATOR_PASSWORD;

async function until(check, label, attempts = 100) {
    for (let index = 0; index < attempts; index++) {
        try {
            if (await check()) return;
        } catch (error) {
            if (index === attempts - 1) throw error;
        }
        await delay(250);
    }
    throw new Error(label);
}

async function run() {
    assert.ok(browser && (onboardingSecurity || (managerPassword && operatorPassword)),
        'Provide the browser and transient pilot credentials for this mode.');
    const directory = await mkdtemp(join(tmpdir(), 'AlphaModePilotBrowser-'));
    const child = spawn(browser, ['--headless=new', '--disable-gpu', '--no-first-run', '--disable-background-networking',
        '--disable-extensions', '--remote-debugging-port=0', '--user-data-dir=' + directory, 'about:blank'],
    { windowsHide: true, stdio: 'ignore' });
    let socket;
    try {
        let port;
        await until(async () => port = (await readFile(join(directory, 'DevToolsActivePort'), 'utf8')).split('\n')[0], 'Browser startup failed');
        const pages = await (await fetch('http://127.0.0.1:' + port + '/json/list')).json();
        socket = new WebSocket(pages.find(page => page.type === 'page').webSocketDebuggerUrl);
        await new Promise((resolve, reject) => {
            socket.addEventListener('open', resolve, { once: true });
            socket.addEventListener('error', reject, { once: true });
        });
        const pending = new Map();
        let sequence = 0;
        socket.addEventListener('message', event => {
            const reply = JSON.parse(event.data);
            if (!pending.has(reply.id)) return;
            const { resolve, reject } = pending.get(reply.id);
            pending.delete(reply.id);
            if (reply.error) reject(new Error(reply.error.message));
            else resolve(reply.result);
        });
        const call = (method, params = {}) => new Promise((resolve, reject) => {
            const id = ++sequence;
            pending.set(id, { resolve, reject });
            socket.send(JSON.stringify({ id, method, params }));
        });
        const evaluate = async expression => (await call('Runtime.evaluate', {
            expression, returnByValue: true, awaitPromise: true
        })).result.value;
        const navigate = async path => {
            await call('Page.navigate', { url: app + path });
            await until(() => evaluate('document.readyState === "complete"'), 'Page load did not complete');
        };
        const contains = text => evaluate('document.body?.innerText.includes(' + JSON.stringify(text) + ')');
        const pathIs = path => evaluate('location.pathname === ' + JSON.stringify(path));
        async function signIn(account, password) {
            await navigate('/login');
            await until(() => pathIs('/login'), 'Login page did not load');
            await evaluate(`(() => {
                const email = document.querySelector('#login-email');
                email.value = ${JSON.stringify(account)};
                document.querySelector('#login-password').value = ${JSON.stringify(password)};
                email.form.requestSubmit();
            })()`);
            await until(() => pathIs('/'), 'Pilot sign-in did not complete');
        }
        async function signOut() {
            const status = await evaluate("fetch('/Account/Logout', {method:'POST'}).then(r => r.status)");
            assert.equal(status, 200);
        }
        async function operation(name, expected, confirmed = true) {
            await navigate(lab);
            await until(() => contains('Run operation'), 'Pilot operation form unavailable');
            await evaluate(`(() => {
                const form = document.querySelector('.lab-section form');
                form.querySelector('select').value = ${JSON.stringify(name)};
                form.querySelector('input[type=checkbox]').checked = ${confirmed};
                form.querySelector('input[type=number]').value = '2';
                form.requestSubmit();
            })()`);
            await until(() => contains(expected), 'Pilot operation did not report success for ' + name);
        }

        await call('Network.enable');
        if (onboardingSecurity) {
            await navigate('/admin/pilot-admin-onboarding');
            await until(() => pathIs('/login'), 'Anonymous issuance access was allowed');
            const path = '/pilot-admin-onboarding';
            await navigate(path);
            await until(() => contains('Activate pilot Admin'), 'The trusted HTTPS activation page did not load');
            assert.equal(await evaluate("location.protocol === 'https:' && window.isSecureContext"), true);
            const checks = await evaluate(`(async () => {
                const route = ${JSON.stringify(path)};
                const response = await fetch(route);
                const form = document.querySelector('form:has(#pilot-activation-code)');
                const data = new FormData(form);
                const antiForgery = [...data.keys()].find(key => key.toLowerCase().includes('requestverificationtoken'));
                if (!antiForgery) throw new Error('Missing anti-forgery form token');
                const malformed = await fetch(route, { method: 'POST', body: new URLSearchParams(data) });
                data.delete(antiForgery);
                const forged = await fetch(route, { method: 'POST', body: new URLSearchParams(data) });
                let limited = false;
                for (let request = 0; request < 10 && !limited; request++) {
                    limited = (await fetch(route, { method: 'POST', body: new URLSearchParams(data) })).status === 429;
                }
                return {
                    cache: response.headers.get('cache-control'), referrer: response.headers.get('referrer-policy'),
                    malformed: malformed.status, refused: (await malformed.text()).includes('invalid, expired, or unavailable'),
                    forged: forged.status, limited
                };
            })()`);
            assert.ok(checks.cache?.split(',').map(value => value.trim()).includes('no-store'));
            assert.equal(checks.referrer, 'no-referrer');
            assert.equal(checks.malformed, 200);
            assert.equal(checks.refused, true);
            assert.equal(checks.forged, 400);
            assert.equal(checks.limited, true);
            console.log('PASS trusted loopback HTTPS, anonymous issuer denial, invalid code, anti-forgery, and rate limiting.');
            return;
        }
        await navigate(playerPage);
        await until(() => pathIs('/login'), 'Anonymous player route was not protected');
        await navigate(lab);
        await until(() => pathIs('/login'), 'Anonymous Admin route was not protected');
        await signIn('pilot-testlab-manager@pilot.alphamode.invalid', managerPassword);
        assert.equal(await evaluate(`fetch(${JSON.stringify(lab)}, { redirect: 'manual' }).then(r => r.status)`), 404,
            'Admin without the Test Lab grant must receive 404');
        await signOut();
        await signIn('pilot-testlab-operator@pilot.alphamode.invalid', operatorPassword);
        await navigate(lab);
        await until(() => contains('Run operation'), 'Granted pilot Admin could not access the Test Lab');
        const cookie = (await call('Network.getCookies', { urls: [app] })).cookies
            .find(candidate => candidate.name === '.AlphaMode.DevelopmentPilot.Identity');
        assert.ok(cookie, 'Pilot identity cookie was not issued');
        await call('Network.deleteCookies', { name: cookie.name, url: app });
        await call('Network.setCookie', { name: '.AspNetCore.Identity.Application', value: cookie.value, url: app });
        await navigate(lab);
        await until(() => pathIs('/login'), 'The normal cookie was accepted by the pilot');
        await call('Network.deleteCookies', { name: '.AspNetCore.Identity.Application', url: app });
        await signIn('pilot-testlab-operator@pilot.alphamode.invalid', operatorPassword);
        await navigate(lab);
        for (const width of [1440, 1024, 768, 390]) {
            await call('Emulation.setDeviceMetricsOverride', { width, height: 900, deviceScaleFactor: 1, mobile: false });
            await until(() => evaluate('innerWidth === ' + width), 'Browser viewport did not resize');
            assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth'), true, 'Horizontal overflow at ' + width);
        }
        console.log('PASS Admin and player route protection, missing grant, pilot cookie isolation, and all four viewport widths');
        await evaluate(`(() => {
            const form = Array.from(document.forms).find(form =>
                form.querySelector('button[type=submit]')?.textContent.trim() === 'Run settlement operation');
            form.requestSubmit();
        })()`);
        await until(() => contains('Enter a fixture or operation ID and confirm the simulation.'),
            'Settlement form did not render validation on first submission');
        await until(() => contains('Run operation'), 'Posting settlement validation broke the player operations form');
        await operation('GeneratePlayers', 'Choose a valid operation and confirm it.', false);
        await operation('GeneratePlayers', '32 dedicated pilot players are ready.');
        await operation('GeneratePlayers', '32 dedicated pilot players are ready.');
        if (process.env.PILOT_TEST_RESUME !== 'true')
            await operation('Create', 'Tournament created successfully.');
        await operation('Create', 'This scenario already exists.');
        await operation('Register', 'All pilot players are registered.');
        await operation('Register', 'All pilot players are registered.');
        const close = await evaluate(String.raw`document.querySelector('.lab-section p:nth-of-type(2)').innerText.match(/\d{4}-\d{2}-\d{2} \d{2}:\d{2}/)?.[0]`);
        assert.ok(close, 'Registration deadline was not rendered');
        await delay(Math.max(0, Date.parse(close.replace(' ', 'T') + ':00Z') + 61_000 - Date.now()));
        await operation('CheckIn', 'All pilot players are checked in.');
        await operation('Fixtures', 'fixtures generated successfully.');
        await operation('Start', 'Tournament started');
        for (const count of [16, 8, 4, 2, 1])
            await operation('Results', 'Submitted ' + count + ' eligible results.');
        await operation('Complete', 'Tournament completed');
        console.log('PASS confirmed operations, player and tournament retry, and all 31 championship results');
        await navigate(lab);
        await evaluate(`(() => {
            const form = document.querySelector('.lab-section form');
            form.querySelector('select').value = 'SignInAsPlayer';
            form.querySelector('input[type=checkbox]').checked = true;
            form.requestSubmit();
        })()`);
        await until(() => pathIs('/'), 'Generated player sign-in did not complete');
        await navigate(playerPage);
        await until(() => pathIs(playerPage), 'Generated player could not access the portal');
        await navigate(lab);
        await until(() => pathIs('/Account/AccessDenied'), 'Generated player could access the Admin Test Lab');
        await signOut();
        await navigate(playerPage);
        await until(() => pathIs('/login'), 'Pilot sign-out did not clear the player session');
        await signIn('pilot-testlab-operator@pilot.alphamode.invalid', operatorPassword);
        await navigate(lab);
        await until(() => contains('Run operation'), 'Returning to Admin sign-in did not restore authorized Test Lab access');
        await signOut();
        console.log('PASS credential-free generated player sign-in, player portal, Admin denial and logout');
    } finally {
        socket?.close();
        child.kill();
    }
}

run().catch(error => { console.error(error.message); process.exitCode = 1; });
