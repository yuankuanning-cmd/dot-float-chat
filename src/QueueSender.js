// Embedded in ChatForm's WebView helper. Only the current document can own
// an injected draft. Never infer ownership from a reminder prefix or task ID.
(function () {
    let owned = null, pending = null, writing = false;
    const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

    function read(el) {
        if (el.tagName === 'TEXTAREA' || el.tagName === 'INPUT') return el.value;
        // ProseMirror represents an empty paragraph with a trailing <br>.
        return el.textContent ? (el.innerText || el.textContent) : '';
    }

    function isOurs(attempt, el) {
        return owned === attempt && el && el === attempt.el &&
            location.href === attempt.url && read(el) === attempt.rendered;
    }

    function write(el, text) {
        writing = true;
        try { setComposerText(el, text); }
        finally { writing = false; }
    }

    function discardUnsent() {
        const el = findComposer();
        if (!owned || !isOurs(owned, el)) return;
        write(el, '');
        if (!read(el)) owned = null;
    }

    function onEdit(event) {
        if (writing || !owned || !owned.el.contains(event.target)) return;
        // Clearing the composer is also how the page finalizes a send.
        if (event.type === 'input' && owned.submitted && !read(owned.el)) return;
        owned = null;
    }
    for (const name of ['beforeinput', 'input', 'paste', 'cut', 'drop', 'compositionstart']) {
        document.addEventListener(name, onEdit, true);
    }
    window.addEventListener('pagehide', () => {
        pending = null;
        discardUnsent();
    });

    window.__dotSendQueuedMessage = async function (id, text) {
        const attempt = {url: location.href, submitted: false};
        pending = attempt;

        function finish(ok, reason) {
            if (pending !== attempt) return;
            pending = null;
            if (ok) owned = null;
            else if (owned === attempt) {
                // Rollback is not delivery. Leave the queue entry and any
                // LOCALRESULT1 identifiers pending for the host's next retry.
                try { discardUnsent(); } catch (_) { reason = 'CLEANUP_FAILED'; }
            }
            postMsg({type: 'queue_send_result', id, ok, reason});
        }

        try {
            const el = attempt.el = findComposer();
            if (!el) return finish(false, 'NO_INPUT');
            if (read(el)) {
                if (!owned || !isOurs(owned, el)) return finish(false, 'USER_TYPING');
                discardUnsent();
                if (read(el)) return finish(false, 'CLEANUP_FAILED');
            }
            owned = null;
            if (el.disabled || el.readOnly) return finish(false, 'SEND_BLOCKED');
            write(el, text);
            const rendered = attempt.rendered = read(el);
            // Contenteditable may render a paragraph break as two newlines.
            const visible = s => s.replace(/\r\n?/g, '\n').replace(/\n+/g, '\n')
                .replace(/\u00a0/g, ' ').replace(/\u200b/g, '').trim();
            if (!rendered || visible(rendered) !== visible(text)) return finish(false, 'INSERT_FAILED');
            owned = attempt;
            window.__dotLastSentUserText = text.trim();

            // Wait for the send control to become enabled. Never combine an
            // Enter event and a click, or click Stop while a reply is streaming.
            const start = Date.now();
            let button, sawControl = false;
            do {
                await delay(150);
                if (pending !== attempt) return;
                if (!isOurs(attempt, findComposer())) return finish(false, 'USER_TYPING');
                button = findSendButton();
                if (button) sawControl = true;
                if (button && !button.disabled && button.getAttribute('aria-disabled') !== 'true' &&
                    !button.matches('[data-testid="stop-button"],[aria-label*="stop" i],[aria-label*="停止"]') &&
                    isVisible(button)) break;
                button = null;
            } while (Date.now() - start < 1500);
            if (Date.now() - start > 5000 || (!button && (sawControl ||
                anyVisible('button[data-testid="stop-button"],button[aria-label*="stop" i],button[aria-label*="停止"],.result-streaming'))))
                return finish(false, 'SEND_BLOCKED');

            attempt.submitted = true;
            window.__dotInternalSending = true;
            try {
                if (button) button.click();
                else el.dispatchEvent(new KeyboardEvent('keydown', {
                    key: 'Enter', code: 'Enter', keyCode: 13, which: 13, bubbles: true, cancelable: true
                }));
            }
            finally { window.__dotInternalSending = false; }

            const clicked = Date.now();
            do {
                await delay(160);
                if (pending !== attempt) return;
                const current = findComposer();
                if (attempt.url !== location.href) return finish(false, 'PAGE_CHANGED');
                if (current && owned === attempt && !read(current)) return finish(true, 'OK');
                if (current && !isOurs(attempt, current)) return finish(false, 'USER_TYPING');
            } while (Date.now() - clicked < 2400);
            finish(false, 'NOT_CLEARED');
        } catch (_) {
            finish(false, 'SEND_ERROR');
        }
    };
})();
