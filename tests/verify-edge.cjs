// Some Edge builds exit successfully without producing --dump-dom output.
// Drive a fresh, offline context and require both explicit completion markers.
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const { chromium } = require(require.resolve('playwright-core', {
    paths: [__dirname, path.resolve(__dirname, '../dist/edge-test')]
}));

async function run() {
    const browser = await chromium.launch({
        channel: 'msedge', headless: true, timeout: 15000,
        args: ['--disable-background-networking', '--disable-component-update',
            '--disable-sync', '--disable-extensions', '--disable-gpu']
    });
    try {
        const page = await browser.newPage();
        const errors = [];
        page.on('pageerror', error => errors.push(error.message));
        await page.route('**/*', route => route.request().url().startsWith('file:')
            ? route.continue() : route.abort());
        await page.goto(pathToFileURL(path.join(__dirname, 'ReplyMonitor.html')).href);
        await page.waitForFunction(() => Array.from(document.querySelectorAll('output'))
            .every(el => el.textContent !== 'PENDING'), null, {timeout: 30000});
        const replies = await page.locator('#result').textContent();
        const sender = await page.locator('#send-result').textContent();
        console.log('Edge', browser.version(), 'receipts:', replies, 'sender:', sender);
        if (errors.length || replies !== 'PASS 9' || sender !== 'PASS') {
            throw new Error(errors.join('\n') || 'Incomplete or failed WebView checks');
        }
    } finally {
        await browser.close();
    }
}

run().catch(error => {
    console.error(error);
    process.exitCode = 1;
});
