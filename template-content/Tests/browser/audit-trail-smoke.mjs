// Isolated browser regression for the native audit history. No real API mutations.
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { readdirSync, mkdirSync } from 'node:fs';
import path from 'node:path';
const require = createRequire(import.meta.url);
const { chromium } = require(process.env.UI_PLAYWRIGHT_MODULE || 'playwright');
const base = process.env.UI_BASE_URL || 'http://localhost:7007';
const output = process.env.UI_ARTIFACTS;
if (output) mkdirSync(output, { recursive: true });
const prefix = readdirSync('src/Client').find(x => x.endsWith('.Client')).replace(/\.Client$/, '').split('.').at(-1);
const browser = await chromium.launch({ headless: true, ...(process.env.UI_BROWSER_CHANNEL ? { channel: process.env.UI_BROWSER_CHANNEL } : {}) });
try {
    const context = await browser.newContext({ viewport: { width: 1440, height: 900 }, serviceWorkers: 'block' });
    const page = await context.newPage();
    page.setDefaultTimeout(15000);
    const id = '0195d5ee-0961-7000-9000-000000000001';
    const claim = (type, value) => ({ type, value });
    const summary = { id, occurredUtc: '2026-11-30T18:00:00Z', actorId: id, actorName: 'admin', actorFullName: 'مدیر سامانه', source: 'API', entityName: 'AppUser', entityId: id, action: 'Update', changeCount: 2 };
    const detail = { summary, correlationId: 'request-id', changes: [{ property: 'Name', oldValue: 'نام قبلی', newValue: 'نام جدید' }, { property: 'UserName', oldValue: 'old-user', newValue: 'new-user' }] };
    let failDetail = true;
    let detailRequests = 0;
    let requests = 0;
    await context.route('**/api/**', async route => {
        const url = new URL(route.request().url());
        let status = 200, body;
        if (url.pathname.endsWith('/auth-state')) body = { userClaims: [
            claim('http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier', id),
            claim('http://schemas.xmlsoap.org/ws/2005/05/identity/claims/name', 'admin'),
            claim('http://schemas.microsoft.com/ws/2008/06/identity/claims/role', 'Administrators'),
            claim(prefix + '-AuditTrail-View', '') ] };
        else if (url.pathname === '/api/push/configuration') body = { enabled: false, publicKey: null };
        else if (url.pathname === '/api/audit-trail') {
            requests++;
            const get = key => url.searchParams.get(key) || url.searchParams.get(key[0].toUpperCase() + key.slice(1));
            const matches = (!get('search') || summary.actorName.includes(get('search'))) && (!get('action') || get('action') === 'Update');
            body = { data: matches ? [summary] : [], total: matches ? 1 : 0, skip: 0, take: 25 };
        } else if (url.pathname === '/api/audit-trail/' + id) {
            detailRequests++;
            if (failDetail) { status = 500; body = { title: 'Fixture detail failure', status }; }
            else body = detail;
        } else body = {};
        await route.fulfill({ status, contentType: status >= 400 ? 'application/problem+json' : 'application/json', body: JSON.stringify(body) });
    });
    await page.goto(base);
    await page.locator('#main-content').waitFor();
    await page.locator('.workspace-sidebar a[href="/audit-trail"]').click();
    await page.getByRole('heading', { name: 'تاریخچه تغییرات' }).waitFor();
    const show = page.getByRole('button', { name: 'مشاهده جزئیات عملیات' });
    await show.waitFor();
    assert.equal(detailRequests, 0, 'Details must be loaded only on demand');
    if (output) await page.screenshot({ path: path.join(output, 'audit-desktop.png') });
    await page.getByLabel('نوع عملیات').selectOption('Delete');
    await page.getByText('نتیجه‌ای برای فیلترها یافت نشد').waitFor();
    await page.getByRole('button', { name: 'پاک کردن فیلترها' }).click();
    await show.waitFor();
    await show.click();
    const dialog = page.getByRole('dialog', { name: 'جزئیات تغییر' });
    await dialog.waitFor();
    assert(await dialog.evaluate(el => el.matches(':modal')));
    const retry = dialog.getByRole('button', { name: 'تلاش دوباره' });
    await retry.waitFor();
    failDetail = false;
    await retry.click();
    await dialog.getByText('نام جدید', { exact: true }).waitFor();
    await dialog.getByText('نام قبلی', { exact: true }).waitFor();
    assert.equal(detailRequests, 2);
    await dialog.getByText('مدیر سامانه', { exact: true }).waitFor();
    await dialog.getByText('(admin)', { exact: true }).waitFor();
    assert(!await dialog.getByText(id, { exact: true }).count());
    assert(!await dialog.getByText('request-id', { exact: true }).count());
    if (output) await page.screenshot({ path: path.join(output, 'audit-detail-desktop.png') });
    await page.keyboard.press('Escape');
    await dialog.waitFor({ state: 'hidden' });
    const darkToggle = page.getByRole('button', { name: 'فعال‌سازی حالت تاریک' });
    if (await darkToggle.isVisible()) await darkToggle.click();
    await page.getByRole('button', { name: 'فعال‌سازی حالت روشن' }).waitFor();
    await page.waitForTimeout(900);
    await page.setViewportSize({ width: 375, height: 812 });
    await show.waitFor();
    assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), 'Mobile audit page overflows');
    await show.click();
    await dialog.getByText('نام جدید', { exact: true }).waitFor();
    await page.waitForTimeout(400);
    const bounds = await dialog.evaluate(el => { const r = el.getBoundingClientRect(); return { left:r.left, right:r.right, top:r.top, bottom:r.bottom, width:innerWidth, height:innerHeight }; });
    assert(bounds.left >= -1 && bounds.right <= bounds.width + 1 && bounds.top >= -1 && bounds.bottom <= bounds.height + 1, 'Mobile dialog overflows: ' + JSON.stringify(bounds));
    if (output) await page.screenshot({ path: path.join(output, 'audit-detail-mobile.png') });
    await dialog.getByRole('button', { name: 'بستن', exact: true }).last().click();
    await dialog.waitFor({ state: 'hidden' });
    assert(requests >= 3);
    console.log('Audit browser checks passed: paging/filter, on-demand detail, retry, native modal, Escape, responsive overflow.');
} finally { await browser.close(); }
