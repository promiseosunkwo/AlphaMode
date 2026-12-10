const selector = '.tournament-modal, .tournament-confirm';
const focusTargets = 'button:not([disabled]), a[href], input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';
const stack = [];
let lastTrigger;
document.addEventListener("click", event => {
    const button = event.target.closest?.("button");
    if (button) lastTrigger = button;
}, true);
const visible = element => element.getClientRects().length > 0 && !element.closest('[inert]');
function syncDialogs() {
    const dialogs = Array.from(document.querySelectorAll(selector));
    for (let i = stack.length - 1; i >= 0; i--) {
        const entry = stack[i];
        if (dialogs.includes(entry.dialog)) continue;
        const wasTop = i === stack.length - 1;
        stack.splice(i, 1);
        if (wasTop && entry.trigger?.isConnected && visible(entry.trigger)) entry.trigger.focus();
    }
    for (const dialog of dialogs) {
        if (stack.some(entry => entry.dialog === dialog)) continue;
        const active = document.activeElement;
        const trigger = active?.matches(focusTargets) ? active : lastTrigger;
        stack.push({ dialog, trigger });
        (dialog.querySelector('button[aria-label="Close"]:not([disabled])') ?? dialog).focus();
    }
}
document.addEventListener('keydown', event => {
    const top = stack.at(-1)?.dialog;
    if (!top?.isConnected) return;
    if (event.key === 'Escape') {
        const close = top.querySelector('button[aria-label="Close"]:not([disabled])');
        if (close) {
            event.preventDefault();
            close.click();
        }
    }
    if (event.key !== 'Tab') return;
    const targets = Array.from(top.querySelectorAll(focusTargets)).filter(visible);
    const next = event.shiftKey ? targets.at(-1) : targets[0];
    const boundary = event.shiftKey ? targets[0] : targets.at(-1);
    if (!top.contains(document.activeElement) || document.activeElement === boundary || !targets.length) {
        event.preventDefault();
        (next ?? top).focus();
    }
});
new MutationObserver(syncDialogs).observe(document.body, { childList: true, subtree: true });
syncDialogs();
