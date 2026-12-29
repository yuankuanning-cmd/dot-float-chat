// The same embedded helper as the live app, with an offline composer.
window.addEventListener('load', async () => {
    const output = document.getElementById('send-result');
    const reminder = '【磁盘巡检】保留在制文件。\n【本机计算】核对完整对象号。\n【资源检查】检查余量。';
    const result = 'LOCALRESULT1 W34_1 ' + 'f'.repeat(40) + ' FAIL\n【验证结果】请确认对象号。';
    const form = document.createElement('form');
    form.innerHTML = '<textarea id="prompt-textarea"></textarea><button type="button" data-testid="send-button">发送</button>';
    document.body.appendChild(form);
    let box = form.querySelector('textarea');
    const button = form.querySelector('button');
    const sent = [];
    const read = () => box.tagName === 'TEXTAREA' ? box.value : box.innerText;
    const write = s => {
        if (box.tagName === 'TEXTAREA') box.value = s;
        else box.textContent = s;
    };
    let deliver = () => write('');
    button.onclick = () => { sent.push(read()); deliver(); };
    let serial = 0;
    async function attempt(text) {
        const id = 'attempt-' + (++serial);
        window.__dotSendQueuedMessage(id, text);
        for (let n = 0; n < 72 && !sends.some(m => m.id === id); n++) await wait(100);
        const replies = sends.filter(m => m.id === id);
        check(replies.length === 1, 'missing or duplicate response ' + id);
        return replies[0];
    }
    try {
        button.disabled = true;
        let r = await attempt(reminder);
        check(!r.ok && !sent.length && !read(), 'disabled send left its own reminder');
        button.disabled = false;
        r = await attempt(result);
        check(r.ok && sent.length === 1 && sent[0] === result, 'local result after failed reminder');

        deliver = () => {};
        r = await attempt(reminder);
        check(!r.ok && !read() && sent.length === 2, 'uncleared click must fail and roll back');
        deliver = () => setTimeout(() => write(''), 850);
        r = await attempt(result);
        check(r.ok && sent.length === 3 && !read(), 'slow clear must not cause a second click');

        // A real draft can look exactly like the reminder, even if a message
        // containing it was already sent in this session.
        write(reminder);
        r = await attempt(result);
        check(!r.ok && r.reason === 'USER_TYPING' && read() === reminder, 'preexisting draft');
        write('');
        setTimeout(() => {
            write('手写内容');
            box.dispatchEvent(new Event('input', { bubbles: true }));
        }, 60);
        r = await attempt(reminder);
        check(!r.ok && sent.length === 3 && read() === '手写内容', 'user typed before click');

        write('');
        deliver = () => write('稿');
        r = await attempt(reminder);
        check(!r.ok && read() === '稿', 'short changed text is not a receipt');
        write('');
        deliver = () => box.dispatchEvent(new Event('input', { bubbles: true }));
        r = await attempt(reminder);
        check(!r.ok && read() === reminder, 'manual edit restored identical text');
        write('');
        deliver = () => write('');
        button.disabled = true;
        setTimeout(() => { button.disabled = false; }, 470);
        r = await attempt(result);
        check(r.ok && sent.length === 6 && sent[5] === result, 'late button only once');

        const editor = document.createElement('div');
        editor.contentEditable = 'true';
        editor.id = box.id;
        editor.className = 'ProseMirror';
        box.replaceWith(editor);
        box = editor;
        deliver = () => {};
        r = await attempt(reminder);
        check(!r.ok && !read().trim(), 'rich editor rollback');
        deliver = () => write('');
        r = await attempt(result);
        check(r.ok && sent.length === 8 && sent[7].includes('LOCALRESULT1'), 'rich editor result');

        let enterCount = 0;
        box.onkeydown = e => {
            if (e.key === 'Enter') {
                enterCount++;
                form.appendChild(button);
                write('');
            }
        };
        button.setAttribute('aria-disabled', 'true');
        r = await attempt(reminder);
        check(!r.ok && !read().trim() && !enterCount, 'do not bypass a disabled send button');
        button.removeAttribute('aria-disabled');
        button.remove();
        r = await attempt('【任务】\n  缩进文字\n\n下一行');
        check(r.ok && enterCount === 1 && sent.length === 8, 'keyboard fallback must not double-send');

        // A timeout/retry can replace an in-flight script before its timer fires.
        window.__dotSendQueuedMessage('expired', reminder);
        r = await attempt(result);
        check(r.ok && sent.length === 9 && sent[8].includes('LOCALRESULT1') &&
              !sends.some(m => m.id === 'expired'), 'superseded timer');
        output.textContent = 'PASS';
    } catch (e) {
        output.textContent = 'FAIL ' + e.message;
    } finally {
        form.remove();
    }
});
