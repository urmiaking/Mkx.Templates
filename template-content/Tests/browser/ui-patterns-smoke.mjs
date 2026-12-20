import assert from 'node:assert/strict';
import { mkdir } from 'node:fs/promises';
import { join } from 'node:path';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const { chromium } = require(process.env.UI_PLAYWRIGHT_MODULE || 'playwright');
const base = process.env.UI_BASE_URL || 'http://127.0.0.1:7007';
const artifacts = process.env.UI_PATTERN_ARTIFACTS;
const browser = await chromium.launch({ headless: true,
    ...(process.env.UI_BROWSER_EXECUTABLE ? { executablePath: process.env.UI_BROWSER_EXECUTABLE } :
        process.env.UI_BROWSER_CHANNEL ? { channel: process.env.UI_BROWSER_CHANNEL } : {}) });
const desktop = await browser.newContext({ viewport: { width: 1280, height: 900 }, serviceWorkers: 'block' });
const page = await desktop.newPage();
const failures = [];
const log = p => {
    p.on('pageerror', e => failures.push(e.message));
    p.on('console', event => {
        if (event.type() === 'error' && event.text().includes('Unhandled exception rendering component'))
            failures.push(event.text().split('\n')[0]);
    });
};
log(page);
page.setDefaultTimeout(14_000);
const urls = [];
page.on('request', request => urls.push(request.url()));
const show = x => x.waitFor({ state: 'visible' });
const hide = x => x.waitFor({ state: 'hidden' });
const visiblePanel = p => p.locator('[role="tabpanel"]:not([hidden])');
const activate = async (p, name) => {
    const t = p.getByRole('tab', { name, exact: true });
    await t.click();
    await p.locator('[role="tab"][aria-selected="true"]').getByText(name, { exact: true }).waitFor();
    return visiblePanel(p);
};
const dialog = p => p.locator('dialog[open]').last();
const screenshot = async (p, file) => {
    if (artifacts) { await mkdir(artifacts, { recursive: true }); await p.screenshot({ path: join(artifacts, file) }); }
};
const hasWidePage = p => p.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 2);
const ok = [];
const entryMotion = locator => locator.evaluate(el => {
    const { animationName, animationDuration, animationTimingFunction, animationDelay, animationFillMode } = getComputedStyle(el);
    return [animationName, animationDuration, animationTimingFunction, animationDelay, animationFillMode];
});

try {
    await page.goto(base + '/');
    const homeHeaderMotion = await entryMotion(page.locator('.home-intro'));
    const homeBodyMotion = await entryMotion(page.locator('.home-layout'));
    assert.notEqual(homeBodyMotion[0], 'none');

    await page.goto(base + '/dev/components/patterns');
    assert.deepEqual(await entryMotion(page.locator('.ops-page-head')), homeHeaderMotion);
    assert.deepEqual(await entryMotion(visiblePanel(page)), homeBodyMotion);
    await show(page.getByRole('heading', { name: 'میز عملیات تأمین' }));
    const rows = page.getByTestId('ops-order-row');
    await show(rows.first());
    const filter = page.getByRole('searchbox', { name: 'جست‌وجوی درخواست' });
    await filter.fill('RQ-1426');
    await page.waitForFunction(() => document.querySelectorAll('[data-testid="ops-order-row"]').length === 1 &&
        document.querySelector('[data-testid="ops-order-row"]').innerText.includes('RQ-1426'));
    await page.evaluate(() => {
        window.enteredPatternPanels = new Set();
        document.addEventListener('animationstart', e => {
            if (e.target.matches('.ops-work-panel')) window.enteredPatternPanels.add(e.target.id);
        });
    });
    const first = page.getByRole('tab', { name: 'درخواست‌ها' });
    await first.focus();
    await page.keyboard.press('ArrowLeft');
    await show(page.getByRole('tab', { name: 'ساختار', selected: true }));
    await page.waitForFunction(() => window.enteredPatternPanels.has('ops-panel-locations'));
    assert.deepEqual(await entryMotion(visiblePanel(page)), homeBodyMotion);
    assert.ok(await page.locator('.ui-tabs-indicator').evaluate(el => getComputedStyle(el).transitionDuration !== '0s'));
    await activate(page, 'درخواست‌ها');
    await page.waitForFunction(() => window.enteredPatternPanels.has('ops-panel-orders'));
    assert.equal(await filter.inputValue(), 'RQ-1426');
    assert.deepEqual(await entryMotion(visiblePanel(page)), homeBodyMotion);
    assert.equal(await hasWidePage(page), false);
    ok.push('moving tabs, keyboard and retained list state');

    let pane = await activate(page, 'ساختار');
    await pane.getByRole('button', { name: 'باز کردن شاخهٔ مدیریت انبارها', exact: true }).click();
    await pane.getByRole('button', { name: /^انبار مرکزی محل تحویل/ }).click();
    await show(pane.getByRole('heading', { name: 'انبار مرکزی', exact: true }));
    await pane.getByRole('button', { name: /شهر محل فعالیت.*جست‌وجو و انتخاب شهر/ }).click();
    const cityRows = page.getByTestId('city-picker-row');
    await show(cityRows.first());
    const initialRows = await cityRows.count();
    assert.ok(initialRows > 0 && initialRows < 24, 'city viewport should not render the full result');
    const nextWindow = page.waitForResponse(r => {
        const u = new URL(r.url());
        return u.pathname === '/api/dev/operations/cities' && Number(u.searchParams.get('offset')) > 0 && r.ok();
    });
    await page.getByTestId('city-picker-scroll').evaluate(el => el.scrollTop = 58 * 49);
    const slice = await (await nextWindow).json();
    assert.ok(slice.total > 300 && slice.items.length > 0 && slice.items.length <= 24);
    await page.getByRole('searchbox', { name: 'جست‌وجوی شهر' }).fill('بهاران');
    const repeated = cityRows.filter({ hasText: 'بهاران' });
    await show(repeated.filter({ hasText: 'آذربایجان غربی' }).first());
    await repeated.filter({ hasText: 'آذربایجان غربی' }).first().click();
    await hide(dialog(page));
    await show(pane.getByRole('button', { name: /شهر محل فعالیت.*بهاران/ }));
    await screenshot(page, 'operations-tree-desktop.png');
    ok.push('branch drill-down and bounded server city windows');

    pane = await activate(page, 'ثبت درخواست');
    await pane.getByRole('button', { name: 'ادامه', exact: true }).click();
    await show(pane.getByRole('alert').getByText('واحد درخواست‌کننده و محل تحویل را انتخاب کنید.'));
    await show(pane.getByText('واحد درخواست‌کننده را انتخاب کنید.', { exact: true }));
    await pane.getByLabel('واحد درخواست‌کننده').selectOption({ label: 'شعبه غرب' });
    await pane.getByRole('combobox', { name: 'محل تحویل', exact: true }).selectOption({ label: 'انبار مرکزی' });
    await pane.getByLabel('عنوان درخواست').fill('تأمین مصرفی شیفت صبح');
    await pane.getByRole('button', { name: 'ادامه', exact: true }).click();
    const firstStep = pane.locator('.adaptive-steps li.reached').first();
    assert.equal(await firstStep.locator('.adaptive-steps__marker').innerText(), '✓');
    assert.equal(await firstStep.evaluate(step => getComputedStyle(step, '::after').transitionDuration), '0.22s');
    assert.equal(await firstStep.evaluate(step => getComputedStyle(step, '::after').transformOrigin.split(' ')[0]),
        await firstStep.evaluate(step => getComputedStyle(step, '::after').width));
    await pane.getByTestId('request-line').first().getByRole('combobox', { name: 'کالا', exact: true }).selectOption({ label: 'دستکش ایمنی' });
    const firstLine = pane.getByTestId('request-line').first();
    const quantity = firstLine.getByLabel('تعداد', { exact: true });
    const quantityError = firstLine.locator('.validation-message').filter({ hasText: 'تعداد باید بین ۱ تا ۵۰۰ باشد.' });
    await quantity.fill('0');
    await pane.getByRole('button', { name: 'ادامه', exact: true }).click();
    await show(quantityError);
    assert.equal(await quantity.getAttribute('aria-invalid'), 'true');
    assert.ok(await quantity.evaluate(el => Boolean(document.getElementById(el.getAttribute('aria-describedby'))?.querySelector('.validation-message'))));
    await quantity.fill('7');
    const addLine = pane.getByRole('button', { name: 'افزودن قلم' });
    await addLine.scrollIntoViewIfNeeded();
    const beforeBlur = await addLine.boundingBox();
    await page.mouse.move(beforeBlur.x + beforeBlur.width / 2, beforeBlur.y + beforeBlur.height / 2);
    await page.mouse.down(); // Commit the native number between pointer down and up, not beforehand.
    await hide(quantityError);
    assert.notEqual(await quantity.getAttribute('aria-invalid'), 'true');
    const afterBlur = await addLine.boundingBox();
    assert.ok(Math.abs(beforeBlur.y - afterBlur.y) < 1.5, 'validation dismissal must not move the pressed action');
    await page.mouse.up();
    await show(pane.getByTestId('request-line').nth(1));
    await pane.getByTestId('request-line').nth(1).getByRole('combobox', { name: 'کالا', exact: true }).selectOption({ label: 'بست فلزی' });
    await activate(page, 'گزارش‌ها');
    pane = await activate(page, 'ثبت درخواست');
    assert.equal(await pane.getByTestId('request-line').first().getByLabel('تعداد', { exact: true }).inputValue(), '7');
    await pane.getByRole('button', { name: 'ادامه', exact: true }).click();
    for (const label of ['از تاریخ', 'تا تاریخ']) {
        await pane.getByLabel(label, { exact: true }).click();
        await page.getByRole('dialog', { name: 'انتخاب تاریخ شمسی' }).getByRole('button', { name: 'امروز', exact: true }).click();
    }
    await pane.getByLabel('یادداشت برای مسئول تأمین (اختیاری)').fill('تحویل در ابتدای شیفت');
    const urgent = pane.getByRole('switch', { name: 'درخواست فوری' });
    await urgent.press('Space');
    assert.equal(await urgent.isChecked(), true);
    await pane.getByRole('button', { name: 'ادامه', exact: true }).click();
    await show(pane.getByRole('heading', { name: 'بازبینی', exact: true }));
    await show(pane.getByText('دستکش ایمنی', { exact: true }));
    await show(pane.getByText('تحویل در ابتدای شیفت', { exact: true }));
    await show(pane.getByText('فوری', { exact: true }));
    await screenshot(page, 'operations-wizard-desktop.png');
    await pane.getByRole('button', { name: 'ثبت درخواست نمونه' }).click();
    await show(pane.getByRole('heading', { name: 'درخواست به صف تأیید رسید' }));
    ok.push('validated wizard, pointer add after validation, Jalali dates and receipt');

    pane = await activate(page, 'گزارش‌ها');
    await pane.getByRole('button', { name: '۳۰ روز', exact: true }).click();
    await pane.getByRole('combobox', { name: 'محل تحویل', exact: true }).selectOption({ label: 'شعبه غرب' });
    await pane.locator('.ops-plot-column').last().click();
    await show(pane.getByRole('heading', { name: /درخواست‌های [۰-۹]/ }));
    assert.equal(await hasWidePage(page), false);
    await screenshot(page, 'operations-report-desktop.png');
    await pane.getByRole('button', { name: 'پیش‌نمایش چاپ', exact: true }).click();
    await show(dialog(page).getByRole('heading', { name: 'گزارش عملکرد تأمین' }).first());
    await page.evaluate(() => {
        window.print = () => { window.__opsPrinted = true; window.dispatchEvent(new Event('afterprint')); };
    });
    await dialog(page).getByRole('button', { name: 'چاپ', exact: true }).click();
    await page.waitForFunction(() => window.__opsPrinted === true && document.activeElement?.matches('.adaptive-print-paper'));
    await page.keyboard.press('Escape');
    await hide(dialog(page));
    ok.push('scoped charts, drill-down and safe print');

    pane = await activate(page, 'تنظیمات');
    const limit = pane.getByLabel('سقف درخواست روزانه');
    await limit.fill('0');
    await pane.getByRole('button', { name: 'ذخیره تنظیمات' }).click();
    await show(pane.getByText('سقف درخواست باید بین ۱ تا ۱۰۰۰ باشد.', { exact: true }));
    await limit.fill('130');
    const cutoff = pane.getByLabel('ساعت پایان ثبت');
    await cutoff.fill('16:30');
    await pane.getByRole('button', { name: /تأیید و اطلاع‌رسانی/ }).click();
    await show(dialog(page).getByRole('heading', { name: 'تغییرات ذخیره‌نشده' }));
    await dialog(page).getByRole('button', { name: 'ادامه ویرایش' }).click();
    assert.equal(await limit.inputValue(), '130');
    assert.ok((await cutoff.inputValue()).startsWith('16:30'));
    await pane.getByText('حالت‌های آزمایشی', { exact: true }).click();
    const simulate = pane.getByLabel('شبیه‌سازی خطای ذخیره');
    await simulate.check();
    await pane.getByRole('button', { name: 'ذخیره تنظیمات' }).click();
    await show(pane.getByRole('alert').getByText(/ذخیره نشد/));
    assert.equal(await limit.inputValue(), '130');
    await simulate.uncheck();
    await pane.getByRole('button', { name: 'ذخیره تنظیمات' }).click();
    await show(pane.getByText('تنظیمات ذخیره شد.', { exact: true }));
    await screenshot(page, 'operations-settings-desktop.png');
    await pane.getByRole('button', { name: /نگهداری و بایگانی/ }).click();
    await pane.getByRole('button', { name: 'مدیریت حذف سیاست' }).click();
    await show(dialog(page).getByText('تا زمانی که این سیاست تخصیص دارد، حذف کامل مجاز نیست.'));
    await dialog(page).getByRole('button', { name: 'انصراف', exact: true }).click();
    ok.push('settings confirmation, failed-save recovery and deletion guard');

    const mobile = await browser.newContext({ viewport: { width: 390, height: 844 }, reducedMotion: 'reduce', serviceWorkers: 'block' });
    try {
        const phone = await mobile.newPage();
        log(phone);
        await phone.goto(base + '/dev/components/patterns');
        await show(phone.getByTestId('ops-order-row').first());
        const light = await phone.locator('.ops-order-row').first().evaluate(el => getComputedStyle(el.closest('.ui-record-card')).backgroundColor);
        await phone.evaluate(() => { document.documentElement.dataset.theme = 'dark'; });
        const dark = await phone.locator('.ops-order-row').first().evaluate(el => getComputedStyle(el.closest('.ui-record-card')).backgroundColor);
        assert.notEqual(light, dark);
        await screenshot(phone, 'operations-mobile-dark.png');
        const settings = await activate(phone, 'تنظیمات');
        assert.equal((await entryMotion(phone.locator('.ops-page-head')))[0], 'none');
        assert.equal((await entryMotion(settings))[0], 'none');
        assert.equal(await phone.locator('.ui-tabs-indicator').evaluate(el => getComputedStyle(el).transitionDuration), '0s');
        await hide(settings.getByLabel('سقف درخواست روزانه'));
        await settings.getByRole('button', { name: /ثبت و ظرفیت/ }).click();
        await show(settings.getByLabel('سقف درخواست روزانه'));
        assert.equal(await hasWidePage(phone), false);
        await screenshot(phone, 'operations-settings-mobile-dark.png');
        await settings.getByRole('button', { name: 'بازگشت به فهرست' }).click();
        await hide(settings.getByLabel('سقف درخواست روزانه'));
        const mobileWizard = await activate(phone, 'ثبت درخواست');
        await mobileWizard.getByLabel('واحد درخواست‌کننده').selectOption({ label: 'شعبه غرب' });
        await mobileWizard.getByRole('combobox', { name: 'محل تحویل', exact: true }).selectOption({ label: 'انبار مرکزی' });
        await mobileWizard.getByLabel('عنوان درخواست').fill('درخواست نمونه با کیبورد');
        const mobileContinue = mobileWizard.getByRole('button', { name: 'ادامه', exact: true });
        await mobileContinue.press('Enter');
        const mobileStep = mobileWizard.locator('.adaptive-steps li.reached').first();
        assert.equal(await mobileStep.evaluate(step => getComputedStyle(step.parentElement).gridAutoFlow), 'row');
        assert.equal(await mobileStep.evaluate(step => getComputedStyle(step, '::after').transitionDuration), '0s');
        const mobileLine = mobileWizard.getByTestId('request-line').first();
        await mobileLine.getByRole('combobox', { name: 'کالا', exact: true }).selectOption({ label: 'دستکش ایمنی' });
        const mobileQuantity = mobileLine.getByLabel('تعداد', { exact: true });
        await mobileQuantity.fill('0');
        await mobileContinue.press('Enter');
        await show(mobileLine.locator('.validation-message'));
        await mobileQuantity.fill('7');
        await mobileQuantity.press('Tab');
        const mobileAdd = mobileWizard.getByRole('button', { name: 'افزودن قلم' });
        assert.ok(await mobileAdd.evaluate(el => document.activeElement === el));
        await hide(mobileLine.locator('.validation-message'));
        await phone.keyboard.press('Space');
        await show(mobileWizard.getByTestId('request-line').nth(1));
        assert.equal(await mobileQuantity.inputValue(), '7');
        assert.equal(await hasWidePage(phone), false);
        await phone.emulateMedia({ reducedMotion: 'no-preference' });
        assert.deepEqual(await entryMotion(phone.locator('.ops-page-head')), homeHeaderMotion);
        assert.deepEqual(await entryMotion(await activate(phone, 'درخواست‌ها')), homeBodyMotion);
    } finally {
        await mobile.close();
    }
    ok.push('direct mobile, dark/reduced motion, settings back and keyboard add after validation');

    assert.deepEqual(failures, []);
    console.log(JSON.stringify({ status: 'passed', accepted: ok, browser: browser.version(), initialCityRows: initialRows,
        cityWindowSize: slice.items.length, cityCount: slice.total }));
} finally {
    await browser.close();
}
