const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { test } = require("node:test");
const { runInNewContext } = require("node:vm");

const script = readFileSync("wwwroot/js/loading.js", "utf8");

function createPage() {
    const location = { href: "https://alphamode.test/" };
    const browserEvents = new Map();
    const documentEvents = new Map();
    const blazorEvents = new Map();
    const timers = new Map();
    let nextTimer = 0;
    let active = false;
    let ariaHidden = "true";

    class Element {
        closest() { return this; }
        hasAttribute(name) { return name === "download" && this.download; }
    }

    class HTMLFormElement {
        classList = { add() {}, remove() {} };
        setAttribute() {}
        removeAttribute() {}
        querySelectorAll() { return (this.buttons ?? []).filter(button => !button.disabled); }
    }

    runInNewContext(script, {
        URL,
        Element,
        HTMLFormElement,
        location,
        window: {
            Blazor: { addEventListener: (name, handler) => blazorEvents.set(name, handler) },
            addEventListener: (name, handler) => browserEvents.set(name, handler)
        },
        document: {
            baseURI: location.href,
            querySelector: () => null,
            getElementById: () => ({
                classList: { toggle: (_, value) => { active = value; } },
                setAttribute: (_, value) => { ariaHidden = value; }
            }),
            addEventListener: (name, handler) => documentEvents.set(name, handler)
        },
        clearTimeout: id => timers.delete(id),
        setTimeout: (handler, delay) => {
            timers.set(++nextTimer, { handler, delay });
            return nextTimer;
        }
    });

    function runTimers(shouldRun) {
        for (const [id, { handler, delay }] of [...timers]) {
            if (!shouldRun(delay)) continue;
            timers.delete(id);
            handler();
        }
    }

    return {
        click(path, { link = {}, ...event } = {}) {
            const target = Object.assign(new Element(), { href: new URL(path, location.href).href }, link);
            const click = { target, button: 0, ...event };
            browserEvents.get("click")(click);
            return click;
        },
        location,
        state: () => ({ active, ariaHidden }),
        dispatchComplete: () => runTimers(delay => delay === 0),
        expire: () => runTimers(delay => delay > 0),
        enhancedLoad: () => blazorEvents.get("enhancedload")(),
        pageShow: () => browserEvents.get("pageshow")(),
        popState: () => browserEvents.get("popstate")(),
        submit(buttons, defaultPrevented = false) {
            const form = Object.assign(new HTMLFormElement(), { buttons });
            documentEvents.get("submit")({ target: form, defaultPrevented });
        }
    };
}

test("enhanced link navigation starts progress and the first rendered response clears it", () => {
    const page = createPage();
    const event = page.click("/tournaments");
    event.defaultPrevented = true;
    page.location.href = "https://alphamode.test/tournaments";
    page.dispatchComplete();
    assert.deepEqual(page.state(), { active: true, ariaHidden: "false" });
    page.enhancedLoad();
    assert.deepEqual(page.state(), { active: false, ariaHidden: "true" });
});

test("irrelevant or canceled clicks leave progress idle", () => {
    const page = createPage();
    page.click("/#tournaments");
    page.click("/tournaments", { ctrlKey: true });
    page.click("/tournaments", { button: 1 });
    page.click("/tournaments", { link: { target: "_blank" } });
    page.click("/export", { link: { download: true } });
    page.click("https://other.test/");
    page.click("/tournaments").defaultPrevented = true;
    page.dispatchComplete();
    assert.equal(page.state().active, false);
});

test("a response arriving before the deferred click check leaves progress idle", () => {
    const page = createPage();
    const event = page.click("/tournaments");
    event.defaultPrevented = true;
    page.location.href = "https://alphamode.test/tournaments";
    page.enhancedLoad();
    page.dispatchComplete();
    assert.equal(page.state().active, false);
});

test("history navigation starts only for a changed path or query and failed navigation expires", () => {
    const page = createPage();
    page.location.href += "#games";
    page.popState();
    assert.equal(page.state().active, false);
    page.location.href = "https://alphamode.test/tournaments";
    page.popState();
    assert.equal(page.state().active, true);
    page.expire();
    assert.equal(page.state().active, false);
});

test("native navigation resets on pageshow and marked forms only set local busy state", () => {
    const page = createPage();
    const button = { disabled: false };
    page.submit([]);
    page.submit([button]);
    assert.equal(button.disabled, true);
    assert.equal(page.state().active, false);
    page.click("/login");
    page.dispatchComplete();
    assert.equal(page.state().active, true);
    page.pageShow();
    assert.equal(page.state().active, false);
    assert.equal(button.disabled, false);
});

test("canceled forms, named submitters, and initially disabled controls are left alone", () => {
    const page = createPage();
    const canceled = { disabled: false };
    const named = { name: "provider", disabled: false };
    const disabled = { disabled: true };
    page.submit([canceled], true);
    page.submit([named, disabled]);
    page.pageShow();
    assert.equal(canceled.disabled, false);
    assert.equal(named.disabled, false);
    assert.equal(disabled.disabled, true);
    assert.equal(page.state().active, false);
});
