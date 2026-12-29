// Injected into the WebView with ChatForm's other helpers. Keep pending
// messages until they settle, including messages displaced by another reply.
function startReplyMonitor() {
    if (window.top !== window) return;
    const pending = new Map();
    const delivered = new Map();
    const nodeKeys = new WeakMap();
    let seq = 0, seeded = false, scanTimer = 0, settleTimer = 0;
    const settleMs = 1400;

    function recent() {
        const selectors = ['[data-message-author-role="assistant"]', 'main .markdown',
            'main [class*="prose"]', 'main article', '[class*="markdown"]'];
        const valid = [];
        for (const selector of selectors) {
            const nodes = document.querySelectorAll(selector);
            for (let i = Math.max(0, nodes.length - 48); i < nodes.length; ++i) {
                const el = nodes[i];
                if (el.closest('form, [data-message-author-role="user"]')) continue;
                const text = (el.innerText || el.textContent || '').trim();
                if (text.length < 4) continue;
                const trustedRole = selector === selectors[0];
                if (!trustedRole && (isLikelyUserBubble(el, text) ||
                    /(?:^\[TASK_ID[：:]|【(?:前置基线自检|任务内容|验收标准|量化验收标准|强制验证|强制收尾|执行与收尾要求|高优插队|自动续跑|自动攻关推进|自动换思路|自动兜底收口|静默探活|并行槽静默探活|回执核对)】|回复最后一行必须严格输出)/.test(text))) continue;
                // A markdown renderer may have several siblings in ONE turn.
                let id = trustedRole && el.getAttribute('data-message-id');
                if (!id) {
                    if (!nodeKeys.has(el)) nodeKeys.set(el, ++seq);
                    id = nodeKeys.get(el);
                }
                valid.push({id, el, text});
            }
            if (valid.length) break;
        }
        return valid;
    }

    function scan() {
        clearTimeout(scanTimer);
        scanTimer = 0;
        const list = recent();
        const now = Date.now();
        const latest = list[list.length - 1];
        let activity = false;
        // Dot renders the latest turns first, then prepends older pages.
        // A previously unseen node ABOVE a known turn is scrollback, not
        // a live reply. An existing node can still finish streaming there.
        let boundary = -1;
        for (let i = list.length - 1; i >= 0; --i) {
            if (pending.has(list[i].id) || delivered.has(list[i].id)) {
                boundary = i;
                break;
            }
        }
        for (let i = 0; i < list.length; ++i) {
            const row = list[i];
            const old = pending.get(row.id);
            if (delivered.get(row.id) === row.text) {
                pending.delete(row.id);
                continue;
            }
            if (old && old.text === row.text) {
                old.el = row.el;
                continue;
            }
            // On page load only replay receipts for reconciliation. No
            // historical status/blocked messages except the most recent one.
            const backfill = i < boundary && (old ? old.initial : !delivered.has(row.id));
            row.initial = backfill || (!seeded && !window.__dotLastSentUserText);
            row.since = now;
            pending.set(row.id, row);
            if (!row.initial) activity = true;
        }
        if (latest) seeded = true;
        if (activity) postMsg('dot_activity');

        clearTimeout(settleTimer);
        let next = Infinity;
        for (const [id, row] of pending) {
            const remaining = row.since + settleMs - now;
            const streaming = row.el.isConnected &&
                (row.el.matches('.result-streaming, [aria-busy="true"]') ||
                 row.el.querySelector('.result-streaming, [aria-busy="true"]') ||
                 (latest && id === latest.id && /^(生成中|输出中)$/.test(detectDotState().detail)));
            if (remaining > 0 || streaming) {
                next = Math.min(next, remaining > 0 ? remaining : 750);
                continue;
            }
            const older = !latest || id !== latest.id;
            if (!row.initial || !older || /PUSHED\s*[:：]/i.test(row.text)) {
                // Do not slice off the beginning of a long multi-task reply.
                postMsg({type: 'dot_reply', text: row.text, initial: row.initial, older});
            }
            pending.delete(id);
            delivered.set(id, row.text);
        }
        while (delivered.size > 128) delivered.delete(delivered.keys().next().value);
        if (next !== Infinity) settleTimer = setTimeout(scan, Math.max(20, next));
    }

    // Throttle instead of restarting a debounce on every unrelated DOM update.
    const observer = new MutationObserver(function () {
        if (!scanTimer) scanTimer = setTimeout(scan, 120);
    });
    observer.observe(document.body, {childList: true, subtree: true, characterData: true});
    scan();
    setInterval(scan, 3000);
}
