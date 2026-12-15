const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { readFile, mkdtemp, mkdir, writeFile } = require('node:fs/promises');
const { tmpdir } = require('node:os');
const { join } = require('node:path');
const { setTimeout: delay } = require('node:timers/promises');

const [browser, app, player, admin, ...tournaments] = process.argv.slice(2);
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

        const completionRoutes = process.env.ALPHAMODE_LEAGUE_COMPLETION_BROWSER?.split(',')
            .map(id => '/admin/league-seasons/' + id);
        const adminRoute = completionRoutes?.[0] ?? '/admin/dashboard';
        await navigate(adminRoute);
        await waitPath('/login');
        assert.equal(await contains('Draft tournaments'), false);
        await signIn(player);
        if (process.env.ALPHAMODE_MANUAL_CHECKOUT_BROWSER === 'true') {
            await navigate('/dashboard/tournaments');
            await waitPath('/dashboard/tournaments');
            const button = text => `Array.from(document.querySelectorAll('button')).find(item =>
                item.textContent.trim().startsWith(${JSON.stringify(text)}) && !item.disabled)`;
            await until(() => evaluate(`(() => { const start = ${button('Start bank transfer')}; start?.click(); return !!start; })()`),
                'The paid tournament registration action did not render');
            await until(() => evaluate("location.pathname.startsWith('/dashboard/manual-payment/')"),
                'The paid tournament did not open checkout');
            await until(() => contains('Awaiting Payment'), 'Checkout did not load the transfer request');
            assert.equal(await contains('Checkout Test Bank'), true);
            assert.equal(await contains('Fixture Holder'), true);
            assert.equal(await contains('1234567890'), true);
            assert.equal(await contains('NGN 250.00'), true);
            assert.equal(await evaluate(`Boolean(${button('Copy reference')}) && Boolean(${button('Copy account number')})`), true);
            const origin = new URL(app).origin;
            await cdp.call('Browser.grantPermissions', { origin, permissions: ['clipboardReadWrite', 'clipboardSanitizedWrite'] });
            await evaluate(`${button('Copy account number')}.click()`);
            await until(() => evaluate("navigator.clipboard.readText().then(text => text === '1234567890')"),
                'The copy account number button did not copy the displayed number');
            await evaluate(`${button('Copy reference')}.click()`);
            await until(() => evaluate("navigator.clipboard.readText().then(text => /^AM-[A-Z2-9]{12}$/.test(text))"),
                'The copy reference button did not copy the displayed reference');
            for (const width of [1440, 1024, 768, 390]) {
                await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, 'Checkout overflows at ' + width);
            }
            await evaluate(`(() => {
                const fields = {
                    'sender-name': 'Browser Sender', 'sender-bank': 'Browser Bank',
                    'transfer-time': new Date(Date.now() - 300000).toISOString().slice(0, 16)
                };
                for (const [id, value] of Object.entries(fields)) {
                    const input = document.getElementById(id);
                    input.value = value;
                    input.dispatchEvent(new Event('change', { bubbles: true }));
                }
            })()`);
            await evaluate(`${button('Submit transfer details')}.click()`);
            await until(() => contains('Your registration is still pending'), 'Payment submission did not remain pending');
            assert.equal(await contains('1234567890'), false);
            await navigate('/dashboard/manual-payments');
            await until(() => contains('Awaiting Admin Confirmation'), 'Submitted request did not appear in the player list');
            return;
        }
        if (process.env.ALPHAMODE_PLAYER_PORTAL_BROWSER === 'true') {
            const pager = '.portal-pagination';
            const range = (from, to, total, path) => until(() => contains(`Showing ${from}–${to} of ${total} records`),
                'The page range did not update on ' + path + ' to ' + from + '–' + to + ' of ' + total);
            const click = label => evaluate(`Array.from(document.querySelectorAll('button')).find(button =>
                button.textContent.trim() === ${JSON.stringify(label)})?.click()`);
            const size = value => evaluate(`(() => {
                const select = document.querySelector('${pager} select');
                select.value = ${JSON.stringify(value)};
                select.dispatchEvent(new Event('change', { bubbles: true }));
            })()`);
            for (const route of ['tournaments', 'my-tournaments', 'ranking', 'payments', 'notifications', '../tournaments']) {
                const path = route === '../tournaments' ? '/tournaments' : '/dashboard/' + route;
                const total = route === 'notifications' ? 106 : ['ranking', 'payments'].includes(route) ? 56 : 57;
                await navigate(path);
                await waitPath(path);
                await range(1, 10, total, path);
                await until(() => evaluate("Array.from(document.querySelectorAll('.portal-pagination button')).some(button => button.textContent === 'Next' && !button.disabled)"),
                    'The pager did not become interactive on ' + path);
                if (route === 'tournaments') {
                    await cdp.call('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Tab', code: 'Tab', windowsVirtualKeyCode: 9 });
                    await cdp.call('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Tab', code: 'Tab', windowsVirtualKeyCode: 9 });
                    await evaluate("Array.from(document.querySelectorAll('.portal-pagination button')).find(button => button.textContent === 'Next').focus()");
                    assert.equal(await evaluate("document.activeElement.matches('.portal-pagination button:focus-visible')"), true);
                    await cdp.call('Input.dispatchKeyEvent', { type: 'keyDown', key: ' ', code: 'Space', windowsVirtualKeyCode: 32, text: ' ' });
                    await cdp.call('Input.dispatchKeyEvent', { type: 'keyUp', key: ' ', code: 'Space', windowsVirtualKeyCode: 32 });
                } else {
                    await click('Next');
                }
                await range(11, 20, total, path);
                if (route === 'ranking')
                    assert.equal(await evaluate("document.querySelector('.ranking-table-row > strong').textContent.trim()"), '#11');
                await size('25');
                await range(1, 25, total, path);
                await size('50');
                await range(1, 50, total, path);
                await click('Next');
                await range(51, Math.min(100, total), total, path);
                for (const width of [1440, 1024, 768, 390]) {
                    await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                    await delay(70);
                    assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, path + ' overflows at ' + width);
                }
                if (route === 'tournaments') {
                    await evaluate(`(() => {
                        const search = document.querySelector('[aria-label="Search tournament names"]');
                        search.value = 'Portal Action Cup';
                        search.dispatchEvent(new Event('input', { bubbles: true }));
                    })()`);
                    await range(1, 1, 1, path);
                    await click('Register now');
                    await until(() => evaluate("location.pathname.startsWith('/dashboard/my-tournaments/')"), 'Registration did not open the joined tournament');
                }
                if (route === 'my-tournaments') {
                    await click('Previous');
                    await range(1, 50, total, path);
                    await click('Check in');
                    await until(() => contains('Checked in ✓'), 'Check-in did not refresh the tournament card');
                }
                if (route === 'payments') {
                    assert.equal(await contains('private-provider-reference'), false);
                    assert.equal(await contains('OTHER-PRIVATE'), false);
                    await click('Previous');
                    await range(1, 50, total, path);
                    await click('Continue');
                    await until(() => evaluate("location.pathname.startsWith('/dashboard/checkout/')"), 'Continue did not open checkout');
                }
                if (route === 'notifications') {
                    await evaluate("Array.from(document.querySelectorAll('.portal-filter-row button')).find(button => button.textContent.trim().startsWith('Unread')).click()");
                    await range(1, 50, 53, path);
                    await click('Next');
                    await range(51, 53, 53, path);
                    await evaluate("document.querySelector('[aria-label=\"Mark notification as read\"]').click()");
                    await range(51, 52, 52, path);
                    await until(() => evaluate("document.querySelector('.notification-button span')?.textContent === '52'"), 'The inbox badge did not refresh');
                    await click('Read');
                    await range(1, 50, 54, path);
                }
            }
            console.log('Authenticated Player Portal pagination passed at 1440, 1024, 768, and 390 pixels.');
        }
        await navigate(adminRoute);
        await waitPath('/Account/AccessDenied');
        assert.equal(await contains('Draft tournaments'), false);
        await cdp.call('Network.clearBrowserCookies');
        await signIn(admin, process.env.ALPHAMODE_BROWSER_TEST_ADMIN_PASSWORD ?? password);
        if (completionRoutes) {
            const action = label => `[...document.querySelectorAll('button')].find(button =>
                button.textContent.trim() === ${JSON.stringify(label)} && !button.disabled)`;
            const click = label => until(() => evaluate(`(() => {
                const button = ${action(label)};
                button?.click();
                return Boolean(button);
            })()`), 'Missing completion action ' + label);
            const state = value => evaluate(`document.querySelector('.adm-panel h2')?.nextElementSibling
                ?.textContent.trim().endsWith(' ' + ${JSON.stringify(value)}) === true`);

            for (const [index, route] of completionRoutes.slice(1).entries()) {
                await navigate(route);
                await until(() => contains('Complete the Tier ' + (index + 1) + ' tournament'), 'Incomplete tier was not reported');
                assert.equal(await evaluate(`Boolean(${action('Complete Season')})`), false);
            }
            await navigate(completionRoutes[0]);
            await until(() => state('Active'), 'Active season did not load');
            await click('Complete Season');
            await until(() => contains('Complete this season now that both tier tournaments have finished?'),
                'Completion confirmation did not appear');
            assert.equal(await state('Active'), true, 'Season changed before confirmation');
            await click('Confirm season completion');
            await until(() => contains('Season completed.'), 'Completion feedback did not appear');
            await until(() => state('Completed'), 'Season did not reach Completed');
            const originalDocument = await evaluate('performance.timeOrigin');
            await cdp.call('Page.reload');
            await until(() => evaluate(`performance.timeOrigin !== ${originalDocument}`), 'The season page did not reload');
            await until(() => state('Completed'), 'Completed state did not survive reload');
            assert.equal(await evaluate(`Boolean(${action('Complete Season')})`), false);
            console.log('PASS authenticated season completion, confirmation, reload, and incomplete-tier and unauthorized route checks.');
            return;
        }
        if (process.env.ALPHAMODE_PAID_LEAGUE_TRANSFER_BROWSER) {
            const click = label => until(() => evaluate(`(() => {
                const button = [...document.querySelectorAll('button')]
                    .find(item => item.textContent.trim() === ${JSON.stringify(label)} && !item.disabled);
                if (!button) return false;
                button.click();
                return true;
            })()`), 'Missing paid transfer action: ' + label);
            const responsive = async name => {
                for (const width of [1440, 1024, 768, 390]) {
                    await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                    assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, name + ' overflows at ' + width);
                }
            };
            await navigate('/admin/payments/verification');
            await click('Review');
            await until(() => contains('Fixture payer'), 'Player payment evidence did not load');
            await evaluate(`(() => {
                const fields = {
                    'verification-note': 'Matched against the bank statement',
                    'bank-transaction': 'BROWSER-TIER-TWO-CREDIT',
                    'credited-amount': '25',
                    'credited-currency': 'NGN',
                    'bank-posted': new Date(Date.now() - 1000).toISOString().slice(0, 19)
                };
                for (const [id, value] of Object.entries(fields)) {
                    const input = document.getElementById(id);
                    input.value = value;
                    input.dispatchEvent(new Event('change', { bubbles: true }));
                }
            })()`);
            assert.equal(await evaluate("document.getElementById('independent-confirmed').validity.valueMissing"), true);
            await evaluate("document.getElementById('independent-confirmed').click()");
            await click('Save decision');
            await until(async () => {
                const error = await evaluate("document.querySelector('[role=alert]')?.textContent.trim()");
                if (error) throw new Error('Tier 2 verification: ' + error);
                return contains('Verification decision saved.');
            }, 'Tier 2 bank credit was not verified');
            await until(() => contains('BROWSER-TIER-TWO-CREDIT'), 'Verified credit was missing from the payment record');
            await navigate(process.env.ALPHAMODE_QUALIFICATION_PLAYOFF_BROWSER);
            await click('Offer next qualification place');
            await until(() => contains('Qualification invitation issued.'), 'Tier 1 invitation was not issued');
            await cdp.call('Network.clearBrowserCookies');
            await signIn(player);
            await navigate('/dashboard/league-invitations');
            await click('Request Tier 1 transfer');
            await waitPath('/dashboard/league-transfers');
            await until(() => contains('Awaiting financial approval'), 'Player transfer request was not recorded');
            await responsive('Player transfer request');
            await navigate('/admin/league-transfers');
            await waitPath('/Account/AccessDenied');
            await cdp.call('Network.clearBrowserCookies');
            await signIn(admin, process.env.ALPHAMODE_BROWSER_TEST_ADMIN_PASSWORD ?? password);
            await navigate('/admin/league-transfers');
            await click('Review approval');
            await until(() => contains('Allocate NGN 25.00'), 'Approved allocation preview did not load');
            await responsive('Admin financial review');
            await evaluate(`(() => {
                const input = [...document.querySelectorAll('label')].find(item => item.textContent.includes('Approval reason')).querySelector('input');
                input.value = 'Independently reviewed ownership and original credit';
                input.dispatchEvent(new Event('input', { bubbles: true }));
            })()`);
            await click('Approve exact terms');
            await until(() => contains('Transfer terms approved.'), 'Financial approval was not recorded');
            await cdp.call('Network.clearBrowserCookies');
            await signIn(player);
            await navigate('/dashboard/league-transfers');
            await until(() => contains('Credit carried forward NGN 25.00'), 'Player exact terms did not render');
            await responsive('Player transfer terms');
            await click('Accept these exact terms');
            await until(() => contains('Transferred to Tier 1.'), 'Tier 1 transfer did not complete');
            await responsive('Completed Tier 1 transfer');
            console.log('Authenticated paid Tier 1 request, Admin approval, consent and commit passed at all four widths.');
            return;
        }

        if (process.env.ALPHAMODE_QUALIFICATION_PLAYOFF_BROWSER) {
            const qualificationPath = process.env.ALPHAMODE_QUALIFICATION_PLAYOFF_BROWSER;
            const click = label => until(() => evaluate(`(() => {
                const b = [...document.querySelectorAll('button')].find(x => x.textContent.trim() === ${JSON.stringify(label)} && !x.disabled);
                if (!b) return false;
                b.click();
                return true;
            })()`), 'Missing qualification action: ' + label);
            const set = (label, value) => until(() => evaluate(`(() => {
                const field = [...document.querySelectorAll('label')].find(x => [...x.childNodes]
                    .filter(n => n.nodeType === Node.TEXT_NODE).map(n => n.textContent).join('').trim() === ${JSON.stringify(label)})?.querySelector('select, input');
                if (!field) return false;
                const value = ${JSON.stringify(value)};
                if (field.tagName === 'SELECT') {
                    const option = [...field.options].find(x => x.textContent.trim() === value);
                    if (!option) return false;
                    field.value = option.value;
                } else field.value = value;
                field.dispatchEvent(new Event('change', { bubbles: true }));
                return true;
            })()`), 'Missing qualification field: ' + label);
            await navigate(qualificationPath);
            await set('Source tournament', 'League qualification browser source');
            await click('Save qualification rule');
            await until(() => contains('Qualification rule saved.'), 'Rule confirmation did not render');
            await click('Capture qualification candidates');
            await until(() => contains('Official playoff required'), 'The disputed cutoff did not render');
            for (const width of [1440, 1024, 768, 390]) {
                await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, 'Qualification page overflows at ' + width);
            }
            await click('Create official playoff');
            await click('Enter score');
            await set('Home goals', '1');
            await set('Away goals', '0');
            await click('Save official score');
            await until(() => contains('Official score saved.'), 'Playoff score confirmation did not render');
            await click('Finalize playoff');
            await until(() => contains('Playoff finalized.'), 'Playoff finalization did not render');
            await navigate('/admin/league-transfers');
            await until(() => contains('No transfers requested.'), 'Admin transfer workspace did not load');
            for (const width of [1440, 1024, 768, 390]) {
                await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, 'Admin transfer workspace overflows at ' + width);
            }
            await cdp.call('Network.clearBrowserCookies');
            await signIn(player);
            await navigate('/dashboard/league-invitations');
            await until(() => contains('No league invitations'), 'Player invitation inbox did not load');
            await navigate('/dashboard/league-transfers');
            await until(() => contains('No paid Tier 1 opportunities.'), 'Player transfer workspace did not load');
            for (const width of [1440, 1024, 768, 390]) {
                await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, 'Player transfer workspace overflows at ' + width);
            }
            await navigate('/admin/league-transfers');
            await waitPath('/Account/AccessDenied');
            await navigate(qualificationPath);
            await waitPath('/Account/AccessDenied');
            console.log('Authenticated qualification setup, decisive playoff, and invite inbox checks passed at 1440, 1024, 768 and 390 pixels.');
            return;
        }

        if (process.env.ALPHAMODE_LEAGUE_RECOVERY_BROWSER) {
            const path = '/admin/league-seasons/' + process.env.ALPHAMODE_LEAGUE_RECOVERY_BROWSER;
            await navigate(path);
            await until(() => contains('Fixture eligibility blocked'), 'Suspension did not surface on the tier');
            assert.equal(await contains('PhaseOnePlayer3'), true);
            assert.equal(await contains('Player suspended'), true);
            const click = (label, scope = 'document') => until(() => evaluate(`(() => {
                const button = [...${scope}.querySelectorAll('button')].find(x => x.textContent.trim() === ${JSON.stringify(label)} && !x.disabled);
                if (!button) return false;
                button.click();
                return true;
            })()`), 'Missing recovery action: ' + label);
            const reason = (label, value) => evaluate(`(() => {
                const field = [...document.querySelectorAll('label')].find(x => x.textContent.trim() === ${JSON.stringify(label)})?.querySelector('input');
                field.value = ${JSON.stringify(value)};
                field.dispatchEvent(new Event('input', { bubbles: true }));
            })()`);
            for (const width of [1440, 1024, 768, 390]) {
                await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, 'Recovery panel overflows at ' + width);
            }
            assert.equal(await evaluate("document.querySelector('section[aria-label=\"Fixture eligibility\"] form').checkValidity()"), false);
            await reason('Recovery reason', 'Confirmed ineligible player before play');
            await evaluate("document.querySelector('section[aria-label=\"Fixture eligibility\"] input[type=checkbox]').click()");
            await click('Confirm roster recovery');
            await until(() => contains('Superseded fixtures (3)'), 'Original fixtures were not preserved');
            assert.equal(await contains('Fixture eligibility blocked'), false);
            await reason('Underfilled approval reason', 'Two eligible players confirmed');
            await click('Approve underfilled roster');
            await until(() => contains('Underfilled roster approved for this revision.'), 'New approval did not persist');
            await click('Reconcile and lock roster');
            await until(() => contains('Roster reconciled and locked'), 'New roster lock did not persist');
            const fixturePath = await evaluate("[...document.querySelectorAll('a')].find(a => a.textContent.trim() === 'Fixtures').getAttribute('href')");
            await navigate(fixturePath);
            await click('Generate fixtures');
            await click('Generate fixtures', "document.querySelector('.confirm-dialog')");
            await until(() => contains('saved tournament fixtures'), 'Replacement fixtures did not save');
            await navigate(path);
            await until(() => contains('Superseded fixtures (3)'), 'History disappeared after regeneration');
            assert.equal(await contains('Fixtures generated'), true);
            console.log('Authenticated league integrity recovery passed at 1440, 1024, 768, and 390 pixels.');
            return;
        }

        if (process.env.ALPHAMODE_LEAGUE_SEASON_BROWSER) {
            const path = '/admin/league-seasons';
            const button = label => evaluate(`(() => {
                const control = [...document.querySelectorAll('button')].find(x => x.textContent.trim() === ${JSON.stringify(label)} && !x.disabled);
                control?.click();
                return Boolean(control);
            })()`);
            const click = label => until(() => button(label), 'Missing league action: ' + label);
            const set = (label, value, ordinal = null, event = 'change') => evaluate(`(() => {
                const scope = ${ordinal} === null ? document : [...document.querySelectorAll('fieldset')].find(x => x.querySelector('legend')?.textContent.trim() === 'Tier ' + ${ordinal});
                const control = [...scope.querySelectorAll('label')] .find(x => [...x.childNodes].filter(node => node.nodeType === Node.TEXT_NODE).map(node => node.textContent).join("").trim() === ${JSON.stringify(label)})?.querySelector('input, select');
                if (!control) return false;
                const value = ${JSON.stringify(value)};
                if (control.tagName === 'SELECT') {
                    const option = [...control.options].find(x => x.textContent.trim() === value || x.value === value);
                    if (!option) return false;
                    control.value = option.value;
                } else control.value = value;
                control.dispatchEvent(new Event(${JSON.stringify(event)}, { bubbles: true }));
                return true;
            })()`);
            async function setup(code, existing, hybrid = false) {
                await navigate(path);
                await click('Create season');
                await until(() => contains('Save Draft season'), 'League setup did not open');
                await until(() => evaluate("(() => { const control = document.getElementById('league-season-game'); const choice = [...(control?.options ?? [])].find(x => x.textContent.trim() === 'Phase One Browser Game'); if (!choice) return false; control.value = choice.value; control.dispatchEvent(new Event('change', { bubbles: true })); return true; })()"), 'League game option did not load');
                assert.equal(await set('Season code', code), true);
                assert.equal(await set('Season name', 'Browser Season ' + code), true);
                for (let ordinal = 1; ordinal <= 2; ordinal++) {
                    const name = existing[ordinal - 1];
                    if (name) {
                        assert.equal(await set('Tournament setup', 'Link Existing Tournament', ordinal), true);
                        await until(() => set('Existing tournament', name, ordinal), 'Existing tournament option unavailable: ' + name);
                    } else {
                        assert.equal(await set('Tournament name', code + ' New Tier ' + ordinal, ordinal), true);
                    }
                }
                if (hybrid) assert.equal(await set('Admission mode', 'Hybrid', 1), true);
                await click('Save Draft season');
                await until(() => evaluate('location.pathname.startsWith("/admin/league-seasons/")'), 'Draft season failed to save: ' + code);
                await until(() => contains('Activate season'), 'Created season details did not load: ' + code);
                if (hybrid) {
                    await click('Activate season');
                    await until(() => evaluate("document.querySelector('[role=alert]')?.textContent.includes('Qualification activation is disabled.')"), 'Hybrid activation was not rejected');
                    assert.equal(await contains('Tournament links, capacities, admission modes, and place allocations are frozen.'), false);
                } else {
                    await click('Activate season');
                    await until(() => contains('Tournament links, capacities, admission modes, and place allocations are frozen.'), 'Season did not activate: ' + code);
                }
            }
            await setup('NEW', [null, null]);
            await setup('LINK', ['Phase One Existing 1', 'Phase One Existing 2']);
            await setup('MIXED', [null, 'Phase One Existing 3'], true);
            await navigate(path + '/' + process.env.ALPHAMODE_LEAGUE_SEASON_BROWSER);
            await until(() => contains('3 eligible'), 'Roster readiness did not load');
            for (const width of [1440, 1024, 768, 390]) {
                await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, 'League admin page overflows at ' + width);
            }
            assert.equal(await set('Underfilled approval reason', 'Three eligible entrants reviewed', null, 'input'), true);
            await click('Approve underfilled roster');
            await until(() => contains('Underfilled roster approved for this revision.'), 'Approval did not persist');
            await click('Reconcile and lock roster');
            await until(() => contains('Roster reconciled and locked'), 'Roster lock did not persist');
            assert.equal(await contains('Roster unlocked'), true);
            const fixturePath = await evaluate("[...document.querySelectorAll('a')].find(a => a.textContent.trim() === 'Fixtures').getAttribute('href')");
            await navigate(fixturePath);
            await click('Generate fixtures');
            await until(() => evaluate("(() => { const b = document.querySelector('.confirm-dialog .confirm-button.danger:not(:disabled)'); if (!b) return false; b.click(); return true; })()"), 'Fixture confirmation did not open');
            await until(() => contains('saved tournament fixtures'), 'Fixture page did not confirm saved matches');
            await navigate(path + '/' + process.env.ALPHAMODE_LEAGUE_SEASON_BROWSER);
            await until(() => contains('Fixtures generated'), 'Fixtures did not generate');
            assert.equal(await contains('Roster unlocked'), true);
            console.log('Authenticated League Seasons setup and roster verification passed.');
            return;
        }

        if (process.env.ALPHAMODE_RECONCILIATION_BROWSER === 'true') {
            const path = '/admin/payments/reconciliation';
            await navigate(path);
            await waitPath(path);
            await until(() => contains('reconciliation-browser'), 'Unopened reconciliation credit did not load');
            const click = text => until(() => evaluate(`(() => {
                const button = Array.from(document.querySelectorAll('button')).find(item =>
                    item.textContent.trim() === ${JSON.stringify(text)} && !item.disabled);
                button?.click();
                return Boolean(button);
            })()`), 'Button did not become available: ' + text);
            const set = (id, value) => evaluate(`(() => {
                const field = document.getElementById(${JSON.stringify(id)});
                field.value = ${JSON.stringify(value)};
                field.dispatchEvent(new Event('change', { bubbles: true }));
            })()`);
            for (const width of [1440, 1024, 768, 390]) {
                await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, 'Reconciliation overflows at ' + width);
            }
            await navigate('/admin/bank-accounts');
            await waitPath('/admin/bank-accounts');
            const bankPageTimeOrigin = await evaluate('performance.timeOrigin');
            await click('Add account');
            await until(() => contains('Add receiving account'), 'Add account form did not open');
            assert.equal(await evaluate("document.querySelector('section[aria-label=\"Account action\"] form').checkValidity()"), false);
            const setBankField = (label, value, event = 'change') => evaluate(`(() => {
                const field = [...document.querySelectorAll('section[aria-label="Account action"] label')]
                    .find(item => item.textContent.trim() === ${JSON.stringify(label)}).querySelector('input');
                field.value = ${JSON.stringify(value)};
                field.dispatchEvent(new Event(${JSON.stringify(event)}, { bubbles: true }));
            })()`);
            await setBankField('Nickname', 'Browser unused account');
            await setBankField('Bank name', 'Browser Test Bank');
            await setBankField('NIP institution code', '000199');
            await setBankField('Account holder', 'Browser Test Holder');
            await setBankField('Account number', '1122334455');
            await setBankField('Reason', 'Created in browser regression', 'input');
            await click('Create account');
            await until(() => contains('Account created.'), 'Bank account did not submit with Reason entered last');
            assert.equal(await contains('Browser unused account'), true);
            assert.equal(await contains('1122334455'), false);
            await evaluate(`[...document.querySelectorAll('tbody tr')].find(row => row.innerText.includes('Browser unused account'))
                .querySelector('button:last-child').click()`);
            await click('Delete unused account');
            await until(() => contains('Permanently remove this unused account.'), 'Delete confirmation did not render');
            await setBankField('Reason', 'Delete unused browser fixture', 'input');
            await click('Confirm');
            await until(() => contains('Unused account deleted.'), 'Unused account was not deleted');
            assert.equal(await contains('Browser unused account'), false);
            assert.equal(await evaluate('performance.timeOrigin'), bankPageTimeOrigin, 'Bank management triggered a full reload');
            await navigate('/admin/bank-accounts/ownership');
            await waitPath('/admin/bank-accounts/ownership');
            await until(() => contains('Add operating entity'), 'Operating entity workspace did not load');
            assert.equal(await contains('1234567890'), false);
            for (const width of [1440, 1024, 768, 390]) {
                await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, 'Ownership workspace overflows at ' + width);
            }
            await navigate(path);
            await until(() => contains('reconciliation-browser'), 'Reconciliation list did not reload');
            await click('Review');
            await until(() => evaluate("!!document.getElementById('reconciliation-reason')"), 'Case review did not open');
            assert.equal(await contains('1234567890'), false);
            await set('reconciliation-reason', 'Open verified credit for review');
            await click('Save case action');
            await until(() => evaluate("document.getElementById('reconciliation-action')?.value === 'MarkRefundRequired'"),
                'Opening case did not enable refund review');
            await set('reconciliation-reason', 'External refund is required');
            await click('Save case action');
            await until(() => evaluate("!!document.getElementById('refund-confirmed')"), 'Refund confirmation form did not load');
            await set('reconciliation-reason', 'Independent bank statement confirms the debit');
            await set('refund-bank', '000102');
            await set('refund-account', '0098765432');
            await set('refund-reference', 'P4-BROWSER-DEBIT');
            await set('refund-amount', '10');
            await set('refund-posted', new Date(Date.now() - 300000).toISOString().slice(0, 19));
            assert.equal(await evaluate("document.getElementById('refund-confirmed').validity.valueMissing"), true);
            await evaluate("document.getElementById('refund-confirmed').click()");
            await click('Save case action');
            await until(() => contains('P4-BROWSER-DEBIT'), 'Refund did not appear in case history');
            await until(() => contains('Partially refunded'), 'Case did not show partially refunded');
            assert.equal(await contains('NGN 15.00'), true);
            assert.equal(await contains('0098765432'), false);
            const finishRefund = async () => {
                await set('reconciliation-reason', 'Remaining debit confirmed independently');
                await set('refund-bank', '000102');
                await set('refund-account', '0098765432');
                await set('refund-reference', 'P4-BROWSER-FINAL');
                await set('refund-amount', '15');
                await set('refund-posted', new Date(Date.now() - 300000).toISOString().slice(0, 19));
                await evaluate("document.getElementById('refund-confirmed').click()");
                await click('Save case action');
            };
            await until(() => evaluate("!!document.querySelector('#refund-amount') && document.querySelector('#refund-amount').max === '15.00' || document.querySelector('#refund-amount')?.max === '15'"),
                'Final refund form did not refresh');
            await finishRefund();
            await until(() => contains('P4-BROWSER-FINAL'), 'Final refund was not recorded');
            await cdp.call('Network.clearBrowserCookies');
            await signIn(player);
            await navigate('/dashboard/payments');
            await waitPath('/dashboard/payments');
            await until(() => contains('Refunded NGN 25.00'), 'Player payment history did not show the full refund');
            assert.equal(await evaluate("document.querySelector('tbody .portal-status').textContent.trim()"), 'Refunded');
            const transferPath = await evaluate("document.querySelector('tbody a[href^=\"/dashboard/manual-payment/\"]').getAttribute('href')");
            for (const width of [1440, 1024, 768, 390]) {
                await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, 'Payment history overflows at ' + width);
                assert.equal(await evaluate(`(() => {
                    const style = getComputedStyle(document.querySelector('.portal-table-wrap'));
                    const probe = document.createElement('div');
                    probe.style.background = 'var(--portal-panel)';
                    document.querySelector('.user-portal-content').append(probe);
                    const matches = style.backgroundColor === getComputedStyle(probe).backgroundColor
                        && style.backgroundColor !== 'rgb(255, 255, 255)';
                    probe.remove();
                    return matches;
                })()`), true, 'Payment history panel does not match the portal theme at ' + width);
            }
            await navigate(transferPath);
            await until(() => contains('Original verified credit') , 'Player transfer did not preserve the verified credit');
            assert.equal(await evaluate("document.querySelector('.checkout-panel [role=status]').textContent.trim()"), 'Refunded');
            assert.equal(await contains('Remaining reconciliation balance'), true);
            assert.equal(await contains('0098765432') || await contains('1234567890'), false);
            for (const width of [1440, 1024, 768, 390]) {
                await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, 'Refunded checkout overflows at ' + width);
            }
            return;
        }
        if (process.env.ALPHAMODE_MANUAL_VERIFICATION_BROWSER === 'true') {
            const path = '/admin/payments/verification';
            await navigate(path);
            await waitPath(path);
            await until(() => contains('verification-browser-cup'), 'The submitted request did not render');
            assert.equal(await contains('1234567890'), false);
            assert.equal(await contains('7890'), true);
            for (const width of [1440, 1024, 768, 390]) {
                await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, 'Verification overflows at ' + width);
            }
            const click = text => until(() => evaluate(`(() => {
                const button = Array.from(document.querySelectorAll('button')).find(item =>
                    item.textContent.trim() === ${JSON.stringify(text)} && !item.disabled);
                button?.click();
                return Boolean(button);
            })()`), 'Button did not become available: ' + text);
            const set = (id, value) => evaluate(`(() => {
                const field = document.getElementById(${JSON.stringify(id)});
                field.value = ${JSON.stringify(value)};
                field.dispatchEvent(new Event('change', { bubbles: true }));
            })()`);
            await click('Review');
            await until(() => contains('Fixture payer'), 'Player evidence did not display');
            await set('verification-note', 'Matched against the bank statement');
            await set('bank-transaction', 'BROWSER-CREDIT-01');
            await set('credited-amount', '25');
            await set('credited-currency', 'NGN');
            await set('bank-posted', new Date(Date.now() - 300000).toISOString().slice(0, 19));
            assert.equal(await evaluate("document.getElementById('independent-confirmed').validity.valueMissing"), true);
            await evaluate("document.getElementById('independent-confirmed').click()");
            await click('Save decision');
            await until(() => contains('Verification decision saved.'), 'The independent bank credit did not save');
            await until(() => contains('BROWSER-CREDIT-01'), 'The saved bank credit did not appear in the review');
            await until(() => contains('Verified · Registered'), 'The registered fulfilment state did not appear');
            await evaluate(`(() => {
                const select = document.querySelector('option[value="Expired"]').closest('select');
                select.value = 'Expired';
                select.dispatchEvent(new Event('change', { bubbles: true }));
            })()`);
            await click('Apply filters');
            await until(() => contains('verification-expired-no-evidence'), 'Expired request without evidence did not appear');
            await click('Review');
            await until(() => contains('No player submissions.'), 'No-evidence review did not load');
            await set('verification-note', 'Matched an independently verified late credit');
            await set('bank-transaction', 'BROWSER-LATE-NO-EVIDENCE');
            await set('credited-amount', '25');
            await set('credited-currency', 'NGN');
            await set('bank-posted', new Date(Date.now() - 300000).toISOString().slice(0, 19));
            await evaluate("document.getElementById('independent-confirmed').click()");
            await click('Save decision');
            await until(() => contains('Verification decision saved.'), 'Late credit was not confirmed');
            await until(() => contains('Verified · Registered'), 'Late payment did not register the eligible player');
            await until(() => contains('BROWSER-LATE-NO-EVIDENCE'), 'Late credit reference is missing');
            assert.equal(await contains('No player submissions.'), true);
            return;
        }
        if (process.env.ALPHAMODE_MANUAL_CHECKOUT_BROWSER === 'true') {
            await navigate('/dashboard/tournaments');
            await waitPath('/dashboard/tournaments');
            const button = text => `Array.from(document.querySelectorAll('button')).find(item =>
                item.textContent.trim().startsWith(${JSON.stringify(text)}) && !item.disabled)`;
            await until(() => evaluate(`(() => { const start = ${button('Start bank transfer')}; start?.click(); return !!start; })()`),
                'The paid tournament registration action did not render');
            await until(() => evaluate("location.pathname.startsWith('/dashboard/manual-payment/')"),
                'The paid tournament did not open checkout');
            await until(() => contains('Awaiting Payment'), 'Checkout did not load the transfer request');
            assert.equal(await contains('Checkout Test Bank'), true);
            assert.equal(await contains('Fixture Holder'), true);
            assert.equal(await contains('1234567890'), true);
            assert.equal(await contains('NGN 250.00'), true);
            assert.equal(await evaluate(`Boolean(${button('Copy reference')}) && Boolean(${button('Copy account number')})`), true);
            const origin = new URL(app).origin;
            await cdp.call('Browser.grantPermissions', { origin, permissions: ['clipboardReadWrite', 'clipboardSanitizedWrite'] });
            await evaluate(`${button('Copy account number')}.click()`);
            await until(() => evaluate("navigator.clipboard.readText().then(text => text === '1234567890')"),
                'The copy account number button did not copy the displayed number');
            await evaluate(`${button('Copy reference')}.click()`);
            await until(() => evaluate("navigator.clipboard.readText().then(text => /^AM-[A-Z2-9]{12}$/.test(text))"),
                'The copy reference button did not copy the displayed reference');
            for (const width of [1440, 1024, 768, 390]) {
                await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 950, deviceScaleFactor: 1, mobile: false });
                assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, 'Checkout overflows at ' + width);
            }
            await evaluate(`(() => {
                const fields = {
                    'sender-name': 'Browser Sender', 'sender-bank': 'Browser Bank',
                    'transfer-time': new Date(Date.now() - 300000).toISOString().slice(0, 16)
                };
                for (const [id, value] of Object.entries(fields)) {
                    const input = document.getElementById(id);
                    input.value = value;
                    input.dispatchEvent(new Event('change', { bubbles: true }));
                }
            })()`);
            await evaluate(`${button('Submit transfer details')}.click()`);
            await until(() => contains('Your registration is still pending'), 'Payment submission did not remain pending');
            assert.equal(await contains('1234567890'), false);
            await navigate('/dashboard/manual-payments');
            await until(() => contains('Awaiting Admin Confirmation'), 'Submitted request did not appear in the player list');
            return;
        }
        if (process.env.ALPHAMODE_PLAYER_PORTAL_BROWSER === 'true') {
            await navigate('/dashboard/payments');
            await waitPath('/dashboard/payments');
            await until(() => contains('No payments yet'), 'Admin portal payment history did not show its own empty history');
            assert.equal(await contains('PORTAL-00'), false);
        }
        await navigate('/admin/dashboard');
        await waitPath('/admin/dashboard');
        await until(() => contains('Draft tournaments'), 'Admin dashboard data did not load in the interactive circuit');
        assert.equal(await contains('Active players'), true);
        const dashboardSurface = await evaluate("getComputedStyle(document.querySelector('.adm-panel')).backgroundColor");
        const dashboardBackground = await evaluate("getComputedStyle(document.querySelector('.adm-shell')).backgroundColor");
        assert.equal(dashboardSurface, 'rgb(255, 255, 255)');
        const admissionTournament = process.env.ALPHAMODE_LEAGUE_ADMISSION_BROWSER_TOURNAMENT;
        if (admissionTournament) {
            const path = '/admin/tournaments/' + admissionTournament + '/participants';
            await navigate(path);
            await waitPath(path);
            const panel = '[aria-label="League direct admission"]';
            const clickAdmission = label => evaluate(`Array.from(document.querySelectorAll('${panel} button'))
                .find(button => button.textContent.trim() === ${JSON.stringify(label)})?.click()`);
            const fill = (selector, value) => evaluate(`(() => {
                const input = document.querySelector(${JSON.stringify(selector)});
                input.value = ${JSON.stringify(value)};
                input.dispatchEvent(new Event('input', { bubbles: true }));
            })()`);
            await until(() => evaluate(`!!document.querySelector('${panel} input[type=search]')`), 'Direct admission panel did not render');
            await fill(panel + ' input[type=search]', 'DirectPlayer');
            await until(() => evaluate(`Array.from(document.querySelectorAll('${panel} button'))
                .some(button => button.textContent.trim() === 'Search players' && !button.disabled)`), 'Player search did not become interactive');
            await clickAdmission('Search players');
            await until(() => evaluate(`document.querySelectorAll('${panel} input[type=checkbox]').length >= 2`), 'Player search did not render');
            await evaluate(`Array.from(document.querySelectorAll('${panel} input[type=checkbox]'))
                .filter(input => /DirectPlayer0[34]/.test(input.closest('label').textContent))
                .forEach(input => input.click())`);
            await until(() => contains('2 selected'), 'Both players were not selected');
            await clickAdmission('Preview batch');
            await until(() => contains('Selected 2 players but only 1 direct places are available'), 'Capacity preview did not reject both players');
            await evaluate(`document.querySelector('${panel} [aria-label="Remove DirectPlayer04"]').click()`);
            await fill(panel + ' textarea', 'Browser verification of direct league admission');
            await clickAdmission('Preview batch');
            await until(() => evaluate(`Array.from(document.querySelectorAll('${panel} button'))
                .some(button => button.textContent.trim() === 'Confirm admission' && !button.disabled)`), 'Admission confirmation did not become available');
            await clickAdmission('Confirm admission');
            await until(() => contains('1 player(s) registered.'), 'Direct admission did not complete');
            await until(() => contains('0 direct places available'), 'Remaining places did not refresh');
            for (const width of [1440, 1024, 768, 390]) {
                await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 1000, deviceScaleFactor: 1, mobile: false });
                await delay(80);
                assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, path + ' overflows at ' + width);
            }
            console.log('Authenticated Admin direct admission passed search, bulk validation, confirmation, and four viewport widths.');
        }
        const artifacts = process.env.ALPHAMODE_ADMIN_UI_SCREENSHOTS;
        if (artifacts) await mkdir(artifacts, { recursive: true });
        for (let index = 0; index < tournaments.length; index++) {
            for (const route of ['participants', 'fixtures']) {
                const path = '/admin/tournaments/' + tournaments[index] + '/' + route;
                await navigate(path);
                await waitPath(path);
                try {
                    await until(() => evaluate("!!document.querySelector('.tournament-workspace-header')"), 'Tournament workspace did not render');
                } catch (error) {
                    if (artifacts) {
                        const screenshot = await cdp.call('Page.captureScreenshot', { format: 'png' });
                        await writeFile(join(artifacts, index + '-' + route + '-failure.png'), Buffer.from(screenshot.data, 'base64'));
                    }
                    throw new Error(index + ' ' + route + ': ' + error.message);
                }
                await until(() => evaluate("getComputedStyle(document.querySelector('.tournament-workspace-header')).backgroundColor === 'rgb(255, 255, 255)'"), 'Admin tournament header did not use the white Admin surface');
                assert.equal(await evaluate("getComputedStyle(document.querySelector('.adm-shell')).backgroundColor"), dashboardBackground);
                const surfaces = route === 'participants'
                    ? '.tournament-workspace-header, .participant-readiness, .participant-summary-card'
                    : '.tournament-workspace-header, .fixture-summary-card, .qualification-panel-admin, .championship-control';
                assert.equal(await evaluate("Array.from(document.querySelectorAll(" + JSON.stringify(surfaces) +
                    ")).every(card => getComputedStyle(card).backgroundColor === " + JSON.stringify(dashboardSurface) + ")"), true);
                const current = await evaluate("document.querySelector('.tournament-workspace-header [aria-current=page]').textContent.trim()");
                assert.equal(current.toLowerCase(), route);
                if (route === 'participants') await until(() => contains('Tournament readiness'), 'Readiness did not render');
                if (route === 'fixtures' && index >= 3) {
                    await until(() => contains('Knockout qualification'), 'Qualification did not render');
                    await until(() => contains('Championship'), 'Championship did not render');
                }
                if (route === 'fixtures' && index === 0) {
                    const manage = '.fixture-manage-button';
                    await until(() => evaluate("!!document.querySelector('" + manage + "')"), 'DirectEntry fixture management missing');
                    await evaluate("document.querySelector('" + manage + "').focus(); document.querySelector('" + manage + "').click()");
                    await until(() => evaluate("!!document.activeElement.closest('.tournament-modal')"), 'Fixture dialog did not take focus');
                    assert.equal(await evaluate("getComputedStyle(document.querySelector('.tournament-modal')).backgroundColor"), dashboardSurface);
                    await cdp.call('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 });
                    await cdp.call('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 });
                    await until(() => evaluate("!document.querySelector('.tournament-modal') && document.activeElement.matches('" + manage + "')"), 'Fixture dialog did not close and restore focus');
                }
                if (route === 'fixtures' && index === 4) {
                    await until(() => contains('Publish round 1'), 'Private round control missing');
                    assert.equal(await evaluate("getComputedStyle(document.querySelector('.championship-control summary .championship-status')).backgroundColor"), 'rgb(255, 244, 218)');
                }
                if (route === 'fixtures' && index === 5) {
                    await until(() => evaluate("Array.from(document.querySelectorAll('.championship-control summary')).some(s => s.innerText.includes('Published'))"), 'Published championship round missing');
                    assert.equal(await evaluate("getComputedStyle(document.querySelector('.championship-control summary .championship-status')).backgroundColor"), 'rgb(230, 248, 239)');
                    await until(() => evaluate("!!document.querySelector('.championship-control .championship-fixtures button')"), 'Championship management action missing');
                    await evaluate("document.querySelector('.championship-control .championship-fixtures button').click()");
                    await until(() => evaluate("!!document.querySelector('.championship-editor')"), 'Championship management did not open');
                    assert.equal(await contains('Submit result'), process.env.ALPHAMODE_ADMIN_UI_RESULTS === 'true');
                }
                for (const width of [1440, 1024, 768, 390]) {
                    await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 1000, deviceScaleFactor: 1, mobile: false });
                    await delay(80);
                    assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, path + ' overflows at ' + width);
                    if (artifacts) {
                        const screenshot = await cdp.call('Page.captureScreenshot', { format: 'png' });
                        await writeFile(join(artifacts, index + '-' + route + '-' + width + '.png'), Buffer.from(screenshot.data, 'base64'));
                        if (route === 'fixtures' && index >= 4 && [1440, 390].includes(width)) {
                            await evaluate("document.querySelector('.championship-control').scrollIntoView({block:'start',behavior:'instant'})");
                            const championship = await cdp.call('Page.captureScreenshot', { format: 'png' });
                            await writeFile(join(artifacts, index + '-championship-' + width + '.png'), Buffer.from(championship.data, 'base64'));
                            await evaluate("window.scrollTo({top:0,behavior:'instant'})");
                        }
                    }
                }
            }
        }
        if (process.env.ALPHAMODE_ADMIN_PAGING_BROWSER === 'true') {
            const pager = '.adm-pagination';
            const click = label => evaluate(`Array.from(document.querySelectorAll('button')).find(button => button.textContent.trim() === ${JSON.stringify(label)})?.click()`);
            const change = (selector, value) => evaluate(`(() => {
                const control = document.querySelector(${JSON.stringify(selector)});
                control.value = ${JSON.stringify(value)};
                control.dispatchEvent(new Event('change', { bubbles: true }));
            })()`);
            const range = (text) => until(() => evaluate(`document.querySelector('${pager}')?.textContent.includes(${JSON.stringify(text)})`),
                'Page range did not update to ' + text + ' on ' + activeRoute);
            let activeRoute;
            async function verifyWidths(label) {
                for (const width of [1440, 1024, 768, 390]) {
                    await cdp.call('Emulation.setDeviceMetricsOverride', { width, height: 1000, deviceScaleFactor: 1, mobile: false });
                    await delay(80);
                    assert.equal(await evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), true, label + ' overflows at ' + width);
                }
            }
            const pages = [
                ['tournaments', 56], ['games', 56], ['prize-pools', 52], ['notifications', 56], ['reports', 56]
            ];
            for (const [route, total] of pages) {
                const path = '/admin/' + route;
                activeRoute = path;
                await navigate(path);
                await waitPath(path);
                await range('Showing 1–10 of ' + total);
                assert.equal(await evaluate(`document.querySelector('${pager} button').disabled`), true);
                await until(() => evaluate(`getComputedStyle(document.querySelector('.adm-panel')).backgroundColor === 'rgb(255, 255, 255)'`),
                    path + ' did not use the white Admin surface');
                await cdp.call('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Tab', code: 'Tab', windowsVirtualKeyCode: 9 });
                await cdp.call('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Tab', code: 'Tab', windowsVirtualKeyCode: 9 });
                await evaluate(`Array.from(document.querySelectorAll('${pager} button')).at(-1).focus()`);
                assert.equal(await evaluate("document.activeElement.matches('.adm-pagination button:focus-visible')"), true,
                    path + ' did not show a visible keyboard focus indicator');
                await cdp.call('Input.dispatchKeyEvent', { type: 'keyDown', key: ' ', code: 'Space', windowsVirtualKeyCode: 32, text: ' ' });
                await cdp.call('Input.dispatchKeyEvent', { type: 'keyUp', key: ' ', code: 'Space', windowsVirtualKeyCode: 32 });
                await range('Showing 11–20 of ' + total);
                await change(pager + ' select', '25');
                await range('Showing 1–25 of ' + total);
                await click('Next');
                await range('Showing 26–50 of ' + total);
                await change(pager + ' select', '50');
                await range('Showing 1–50 of ' + total);
                await click('Next');
                await range('Showing 51–' + total + ' of ' + total);
                assert.equal(await evaluate(`Array.from(document.querySelectorAll('${pager} button')).at(-1).disabled`), true);
                await verifyWidths(path);
                if (route === 'notifications') {
                    await change('[aria-label="Broadcast read status"]', 'Unread');
                    await range('Showing 1–3 of 3');
                    await change('[aria-label="Broadcast read status"]', 'Read');
                    await range('Showing 1–50 of 53');
                } else if (route === 'games') {
                    await change('[aria-label="Game status"]', 'false');
                    await range('Showing 1–26 of 26');
                } else if (route === 'reports') {
                    await click('Previous');
                    await range('Showing 1–50 of 56');
                    await click('View details');
                    await until(() => contains('QualificationRoundPublished'), 'Audit details did not render');
                    await until(() => evaluate("document.querySelector('[role=dialog]')?.textContent.includes('audit-actor')"), 'Recorded audit actor did not render');
                    assert.equal(await contains('private-test-value'), false);
                    await evaluate("document.querySelector('[role=dialog] [aria-label=Close]').click()");
                    await click('Operational Reports');
                    await until(() => contains('Game participation'), 'Operational report did not render');
                    assert.equal(await contains('Prize-pool summary'), true);
                    await verifyWidths('Operational Reports');
                    await click('Security and Exceptions');
                    await until(() => contains('Security and exception history unavailable'), 'Security empty state did not render');
                    await verifyWidths('Security and Exceptions');
                }
            }
            console.log('Authenticated Admin pagination and Reports passed at 1440, 1024, 768, and 390 pixels.');
        }
        if (tournaments.length) console.log('Admin tournament workspaces passed four viewport widths.');
        console.log('Anonymous challenged, Player denied, Admin interactive dashboard data rendered.');
    } finally {
        if (cdp) cdp.close();
        child.kill();
    }
}

verify().catch(error => {
    console.error(error.stack ?? error.message);
    process.exitCode = 1;
});
