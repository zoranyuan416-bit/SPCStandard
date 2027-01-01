import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { createInterface } from 'node:readline';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';
import { JSDOM, VirtualConsole } from 'jsdom';

const root = fileURLToPath(new URL('../', import.meta.url));
const js = fs.readFileSync(path.join(root, 'SPCStandard/wwwroot/js/product-day-chart.js'), 'utf8');
const pageUrl = '/ProductDayChart?culture=en-US';
const tester = 'Tester-A', month = '2026-12';
const host = spawn('dotnet', ['run', '--project', 'tests/ProductDayChart.TestServer', '--no-launch-profile'], {
    cwd: root, stdio: ['pipe', 'pipe', 'inherit'], signal: AbortSignal.timeout(180_000)
});
const exit = new Promise(resolve => host.once('close', (code, signal) => resolve({ code, signal })));
const lines = createInterface({ input: host.stdout })[Symbol.asyncIterator]();
let hostError;
host.on('error', error => { hostError = error; });

async function receive() {
    for (;;) {
        const { value, done } = await lines.next();
        if (done) throw hostError ?? new Error('TestServer exited before replying');
        if (value.startsWith('TESTSERVER ')) return JSON.parse(value.slice('TESTSERVER '.length));
        console.log(value);
    }
}

async function get(url, expectedStatus = 200) {
    host.stdin.write(`${url}\n`);
    const response = await receive();
    assert.equal(response.url, url);
    assert.equal(response.status, expectedStatus, `${url}: ${response.status}`);
    return response;
}

async function openPage() {
    const { body: html, status } = await get(pageUrl);
    const virtualConsole = new VirtualConsole();
    const errors = [];
    virtualConsole.on('jsdomError', error => errors.push(error));
    const dom = new JSDOM(html, { url: `https://test.invalid${pageUrl}`, runScripts: 'outside-only', virtualConsole });
    const { window } = dom;
    window.HTMLElement.prototype.scrollTo = () => {};
    window.HTMLDialogElement.prototype.showModal = function () { this.open = true; };
    const closedDialogs = [];
    window.HTMLDialogElement.prototype.close = function () {
        if (!this.open) return;
        this.open = false;
        closedDialogs.push(this);
    };
    // Deliver the queued native close event after any immediate reopen.
    function flushDialogCloseEvents() {
        for (const dialog of closedDialogs.splice(0)) dialog.dispatchEvent(new window.Event('close'));
    }
    window.ResizeObserver = class {
        constructor(callback) { this.callback = callback; }
        observe(target) { this.callback([{ target, contentRect: { width: 640, height: 208 } }]); }
        disconnect() {}
    };
    const requests = [];
    window.fetch = async (url, options) => {
        try {
            const absolute = new URL(url, window.location.href);
            assert.equal(absolute.origin, window.location.origin);
            assert.equal(absolute.pathname, '/api/spc/product-day/report');
            assert.equal(options.credentials, 'same-origin');
            assert.equal(options.headers.Accept, 'application/json');
            const response = await get(absolute.pathname + absolute.search);
            const body = JSON.parse(response.body);
            assert.equal(body.schemaVersion, 'product-day-report.v1');
            assert.ok(body.query && body.summary && Array.isArray(body.cards));
            requests.push({ url: response.url, status: response.status, body: legacyChartBody(body) });
            return { ok: true, status: response.status, redirected: false, json: async () => body };
        } catch (error) {
            errors.push(error);
            throw error;
        }
    };
    window.eval(js);
    const { document } = window;
    const form = document.querySelector('#pd-query');
    const select = document.querySelector('#pd-product');
    const input = document.querySelector('#pd-product-input');
    const candidates = [...select.options].map(option => option.value);
    assert.deepEqual(candidates, ['', 'P', 'Q']);
    assert.equal(input.value, '');
    assert.equal(select.value, '');
    assert.equal(document.querySelectorAll('.pd-dot').length, 0);
    assert.equal(requests.length, 0);
    form.elements.tester.value = tester;
    form.elements.month.value = month;
    form.elements.timeZoneId.value = 'UTC';

    async function submit() {
        const before = requests.length;
        form.querySelector('button[type=submit]').click();
        const results = document.querySelector('#pd-results');
        const deadline = Date.now() + 35_000;
        while (results.getAttribute('aria-busy') === 'true' && Date.now() < deadline) await delay(10);
        assert.equal(results.getAttribute('aria-busy'), 'false');
        assert.deepEqual(errors, []);
        const message = document.querySelector('#pd-message');
        assert.notEqual(message.dataset.state, 'error', message.textContent);
        assert.ok(requests.length > before);
        return requests.slice(before);
    }

    return { dom, html, status, document, form, select, input, candidates, submit, flushDialogCloseEvents,
        change: (element, event) => element.dispatchEvent(new window.Event(event, { bubbles: true })) };
}

function legacyChartBody(report) {
    const query = report.query, summary = report.summary, filters = query.filters;
    const year = query.year ?? Number(query.date.slice(0, 4));
    const month = query.month ?? Number(query.date.slice(5, 7));
    const groups = report.cards.map(card => {
        const key = card.key, line = card.controlLine, spec = card.specification;
        return {
            machineName: key.testerMachine, siteName: key.site, testNest: key.testNest,
            temperature: key.temperature, parameter: key.parameter, unit: key.unit,
            points: card.points, controlLine: { ...line, lower: spec.lower, target: spec.target, upper: spec.upper },
            rules: card.rules, productName: key.product,
            controlLineSegments: card.controlSegments, pts: card.rules.ptsInfo,
            validPointCount: card.rules.validPointCount
        };
    });
    return {
        year, month, date: query.date ?? `${year}-${String(month).padStart(2, '0')}-01`,
        timeZoneId: query.displayTimeZone, fromUtc: query.fromUtc, toUtcExclusive: query.toUtcExclusive,
        productSerialNumber: filters.productSerialNumber, productName: filters.productName,
        paging: { page: filters.page, pageSize: filters.pageSize, totalPoints: summary.totalPoints,
            returnedPoints: summary.exportedPoints, hasNextPage: false, truncated: summary.truncated, nextPage: null }, groups
    };
}

function checkRequests(requests, product, pages, selectedMonth = month) {
    const [selectedYear, selectedMonthNumber] = selectedMonth.split('-');
    assert.equal(requests.length, pages);
    requests.forEach(({ url, status, body }, i) => {
        const query = new URL(url, 'https://test.invalid').searchParams;
        assert.equal(status, 200);
        assert.equal(query.has('sn'), false);
        assert.equal(query.get('tester'), tester);
        assert.equal(query.get('year'), selectedYear);
        assert.equal(query.get('month'), selectedMonthNumber);
        assert.equal(query.has('date'), false);
        assert.equal(query.get('timeZoneId'), 'UTC');
        assert.equal(query.get('productName'), product);
        assert.equal(query.get('page'), String(i + 1));
        assert.equal(body.paging.page, i + 1);
        assert.equal(body.productSerialNumber, null);
        assert.equal(body.year, Number(selectedYear));
        assert.equal(body.month, Number(selectedMonthNumber));
        assert.equal(body.date, `${selectedMonth}-01`);
        assert.equal(body.productName ?? null, product);
    });
}

const points = body => body.groups.flatMap(group => group.points);
const dimensions = ({ machineName, siteName, testNest, temperature, parameter, unit }) =>
    [machineName, siteName, testNest, temperature, parameter, unit];
const expectedQDimensions = [tester, 'Scenario Site', 'Nest-A', 30, 'Other value', 'u'];
function checkQ(page, requests) {
    checkRequests(requests, 'Q', 1);
    const { body } = requests[0];
    assert.deepEqual(body.paging, { page: 1, pageSize: 2000, totalPoints: 1, returnedPoints: 1,
        hasNextPage: false, truncated: false, nextPage: null });
    assert.deepEqual(body.groups.map(dimensions), [expectedQDimensions]);
    assert.deepEqual(points(body).map(({ testId, resultId, partName, productSerialNumber }) =>
        [testId, resultId, partName, productSerialNumber]), [[20001, 20002, 'Q', 'SN-DETAIL']]);
    const group = body.groups[0];
    if (Array.isArray(group.controlLineSegments)) {
        assert.equal(group.controlLineSegments.length, 1);
        assert.equal(group.controlLineSegments[0].controlLine.status, 'Ready');
        assert.equal(group.controlLineSegments[0].controlLine.source, 'RuleItem');
        assert.equal(group.controlLineSegments[0].controlLine.version, null);
        assert.equal(group.controlLineSegments[0].controlLine.effectiveFromUtc, null);
        assert.equal(group.pts.source, 'LastValidMeasurementOrdinal');
        assert.equal(group.pts.validPointCount, 1);
        assert.equal(group.pts.sequence, 1);
        assert.equal(group.validPointCount, 1);
        assert.deepEqual(group.rules.rule1Hits, []);
    }
    assert.equal(page.document.querySelectorAll('.pd-panel').length, 1);
    assert.equal(page.document.querySelectorAll('.pd-dot').length, 1);
    assert.match(page.document.querySelector('.pd-panel h2').textContent, /^Q · /);
    assert.match(page.document.querySelector('.pd-dot title').textContent, /· Q · SN: SN-DETAIL$/);
    assert.match(page.document.querySelector('#pd-message').textContent, /Loaded 1 \/ 1 points \(1 pages\)/);
    assert.equal(page.document.querySelector('#pd-warning').hidden, true);
    return requests[0];
}

try {
    const cookie = await receive();
    assert.equal(cookie.loginStatus, 302);
    assert.equal(cookie.anonymousApiStatus, 401);
    assert.equal(cookie.anonymousDetail.status, 302);
    assert.match(cookie.anonymousDetail.location, /\/Account\/Login\?/);
    assert.equal(cookie.anonymousDetail.body, '');
    assert.equal(cookie.operatorRules.status, 302);
    assert.match(cookie.operatorRules.location, /\/Account\/Denied/);

    const detailChecks = [];
    for (const [query, selectedId, selectedValue, culture] of [
        ['&resultId=20002', 20002, '2.5', 'en-US'],
        ['&resultId=20001', 20001, '缺失', 'zh-CN'],
        ['', null], ['&resultId=1', null], ['&resultId=99999', null], ['&resultId=bad', null], ['&resultId=-1', null]
    ]) {
        const response = await get(`/Test?id=20001${query}&culture=${culture ?? 'en-US'}`);
        const dom = new JSDOM(response.body);
        const { document } = dom.window;
        assert.equal(document.querySelectorAll('main tbody tr').length, 2);
        const targets = [...document.querySelectorAll('tr[id^="result-"]')];
        assert.equal(targets.length, selectedId ? 1 : 0);
        assert.equal(document.querySelectorAll('tr.table-warning[autofocus][tabindex="-1"]').length, targets.length);
        if (selectedId) {
            assert.equal(targets[0].id, `result-${selectedId}`);
            assert.equal(targets[0].cells[1].textContent, selectedValue);
            assert.match(targets[0].cells[0].textContent, culture === 'en-US' ? /Selected result/ : /所选结果/);
        }
        detailChecks.push({ url: response.url, status: response.status, selectedId, selectedValue });
        dom.window.close();
    }
    const missingTest = await get('/Test?id=99999&resultId=20002', 404);
    detailChecks.push({ url: missingTest.url, status: missingTest.status });
    console.log('PASS live Cookie TestServer details: two results, missing/malformed/unknown/cross-test IDs, anonymous login redirect, Operator read and Rules denied');

    // A fresh Razor page selects Q before any chart GET and without touching the manual input.
    const fresh = await openPage();
    fresh.select.value = 'Q';
    fresh.change(fresh.select, 'change');
    const dropdownQ = checkQ(fresh, await fresh.submit());
    assert.equal(fresh.select.value, 'Q');
    assert.equal(fresh.input.value, '');
    const dropdownState = { candidates: fresh.candidates, pageStatus: fresh.status,
        selected: fresh.select.value, manualInput: fresh.input.value, requests: 1 };
    fresh.dom.window.close();

    const page = await openPage();
    const unfiltered = await page.submit();
    checkRequests(unfiltered, null, 1);
    assert.deepEqual(unfiltered.flatMap(({ body }) => points(body)).map(point => point.resultId),
        [1, 4, 20_001, 20_002]);
    assert.deepEqual(points(unfiltered[0].body).map(point => point.partName), ['P', 'P', 'P', 'Q']);
    assert.equal(page.document.querySelectorAll('.pd-dot').length, 3);
    assert.equal(page.document.querySelector('#pd-warning').hidden, true);
    const monthMessage = page.document.querySelector('#pd-message').textContent;
    assert.match(monthMessage, /Loaded 4 \/ 4 points \(1 pages\)/);
    assert.match(page.document.querySelector('.pd-plot svg').textContent, /31/);

    const dialog = page.document.querySelector('#pd-details');
    const closeReview = dialog.querySelector('button[autofocus]');
    const reviewLinks = () => [...dialog.querySelectorAll('tbody a[href]')];
    const reviewState = () => ({ open: dialog.open, title: dialog.querySelector('#pd-detail-title').textContent,
        rows: dialog.querySelectorAll('tbody tr').length, links: reviewLinks().map(link => link.getAttribute('href')) });
    assert.equal(dialog.getAttribute('aria-labelledby'), 'pd-detail-title');
    const [firstReview, secondReview] = page.document.querySelectorAll('.pd-panel .pd-review');
    firstReview.click();
    closeReview.click();
    secondReview.click();
    const switchedBeforeEvent = reviewState();
    page.flushDialogCloseEvents();
    const switchedAfterEvent = reviewState();
    console.log('Review card switch:', JSON.stringify({ switchedBeforeEvent, switchedAfterEvent }));

    page.select.value = 'P';
    page.change(page.select, 'change');
    const dropdownP = await page.submit();
    checkRequests(dropdownP, 'P', 1);
    assert.deepEqual(dropdownP.at(-1).body.paging, { page: 1, pageSize: 2000, totalPoints: 3, returnedPoints: 3,
        hasNextPage: false, truncated: false, nextPage: null });
    assert.ok(dropdownP.every(({ body }) => body.paging.totalPoints === 3 &&
        points(body).every(point => point.partName === 'P')));
    const pGroup = dropdownP[0].body.groups[0];
    assert.deepEqual(dimensions(pGroup), [tester, 'Scenario Site', 'Nest-A', 25, 'Value', 'u']);
    assert.equal(pGroup.controlLine.source, 'RuleItem');
    assert.equal(pGroup.controlLine.version, null);
    assert.equal(pGroup.controlLine.effectiveFromUtc, null);
    assert.equal(pGroup.controlLine.ucl, 2);
    assert.equal(pGroup.controlLine.lcl, 1);
    assert.ok(pGroup.controlLine.upper2Sigma > pGroup.controlLine.upper1Sigma);
    assert.ok(pGroup.controlLine.lower2Sigma < pGroup.controlLine.lower1Sigma);
    assert.equal(pGroup.pts.sequence, 3);
    assert.equal(pGroup.pts.resultId, 4);
    assert.equal(pGroup.pts.localDate, '2026-12-30');
    assert.equal(pGroup.pts.validPointCount, 2);
    assert.equal(pGroup.validPointCount, 2);
    assert.equal(pGroup.rules.status, 'NotEnoughData');
    assert.equal(pGroup.rules.overallStatus, 'NotEnoughData');
    const panel = page.document.querySelector('.pd-panel');
    assert.match(panel.querySelector('h2').textContent, /^P · /);
    assert.equal(page.document.querySelector('#pd-warning').hidden, true);
    assert.equal(page.document.querySelectorAll('.pd-guide').length, 1);
    assert.match(page.document.querySelector('.pd-guide').textContent, /points on the same side also count/);
    assert.equal(panel.querySelector('.pd-card-details').open, false);
    assert.equal(panel.querySelectorAll('.pd-limits thead th').length, 7);
    assert.deepEqual([...panel.querySelectorAll('.pd-limits tbody tr > *')].map(cell => cell.textContent),
        ['Value u', '2', '1.5', '1', '0.167', '1.667', '1.333']);
    assert.equal(panel.querySelectorAll('.pd-legend span').length, 6);
    assert.equal(panel.querySelectorAll('.pd-plot .pd-line').length, 6);
    assert.doesNotMatch(page.document.querySelector('#pd-board').outerHTML, /2σ|upper2Sigma|lower2Sigma/);
    assert.doesNotMatch(panel.textContent, /points on the same side also count/);
    assert.equal(panel.querySelector('.pd-rules [data-rule="pts"] dd').textContent, '3');
    assert.equal(panel.querySelector('.pd-rules [data-field="validPointCount"]').textContent, '2');
    assert.match(page.document.querySelector('.pd-panel .pd-pts-info [data-field="lastPoint"]').textContent, /2026-12-30.*4/);
    assert.match(page.document.querySelector('.pd-panel .pd-rule-overall').textContent,
        /Overall status: Not enough data.*Rule status: Not enough data/);
    assert.equal(page.document.querySelectorAll('.pd-panel .pd-dot').length, 2);
    assert.equal(page.document.querySelectorAll('.pd-panel .pd-gap').length, 1);
    page.document.querySelectorAll('.pd-panel .pd-forward')[0].click();
    page.document.querySelectorAll('.pd-panel .pd-forward')[0].click();
    assert.match(page.document.querySelector('.pd-panel output').textContent, /3 \/ 3.*31\/12\/2026.*Missing/);
    assert.equal(panel.querySelector('.pd-point-details').getAttribute('href'), '/Test?id=20001&resultId=20001#result-20001');
    panel.querySelector('.pd-review').click();
    const populatedReview = reviewState();
    assert.equal(populatedReview.rows, 3);
    // Model the cancelable dialog event sent by native Escape.
    const cancel = new page.dom.window.Event('cancel', { cancelable: true });
    if (dialog.dispatchEvent(cancel)) dialog.close();
    const closedReview = reviewState();

    panel.querySelector('.pd-review').click();
    const oldLink = reviewLinks()[0];
    oldLink.focus();
    assert.equal(page.document.activeElement, oldLink);
    page.form.elements.month.value = '2026-01';
    page.change(page.form.elements.month, 'input');
    const emptyMonthRequests = await page.submit();
    checkRequests(emptyMonthRequests, 'P', 1, '2026-01');
    assert.equal(emptyMonthRequests[0].body.groups.length, 0);
    assert.equal(page.document.querySelectorAll('.pd-panel').length, 0);
    assert.equal(page.document.querySelectorAll('.pd-empty-month').length, 1);
    assert.deepEqual([...page.document.querySelectorAll('.pd-empty-month svg text')].map(node => node.textContent).filter(Boolean).slice(-1), ['31']);
    assert.equal(page.document.querySelectorAll('.pd-empty-month .pd-dot, .pd-empty-month .pd-rules, .pd-empty-month .pd-pts-info').length, 0);
    assert.match(page.document.querySelector('#pd-message').textContent, /No matching records for this month/);
    const emptyReview = reviewState();
    assert.equal(dialog.querySelector('#pd-detail-info').textContent, '');
    assert.equal(dialog.querySelector('.pd-detail-rules').childElementCount, 0);
    assert.equal(dialog.querySelector('.pd-detail-overall').textContent, '');
    oldLink.focus();
    const oldLinkConnected = oldLink.isConnected;
    const oldLinkFocused = page.document.activeElement === oldLink;
    console.log('Review close and empty month:', JSON.stringify({ populatedReview, closedReview, emptyReview,
        oldLinkConnected, oldLinkFocused, request: emptyMonthRequests[0].url, status: emptyMonthRequests[0].status,
        groups: emptyMonthRequests[0].body.groups }));

    page.form.elements.month.value = month;
    page.change(page.form.elements.month, 'input');
    const restoredRequests = await page.submit();
    checkRequests(restoredRequests, 'P', 1, month);
    assert.equal(page.document.querySelectorAll('.pd-empty-month').length, 0);
    assert.equal(page.document.querySelectorAll('.pd-panel').length, 1);
    assert.equal(page.document.querySelectorAll('.pd-panel .pd-dot').length, 2);
    page.document.querySelector('.pd-panel .pd-review').click();
    page.flushDialogCloseEvents();
    assert.deepEqual(reviewState(), populatedReview);

    const emptyDialog = { open: false, title: '', rows: 0, links: [] };
    assert.deepEqual(closedReview, emptyDialog);
    assert.deepEqual(emptyReview, emptyDialog);
    assert.equal(oldLinkConnected, false);
    assert.equal(oldLinkFocused, false);
    assert.match(switchedBeforeEvent.title, /Other value/);
    assert.ok(switchedBeforeEvent.links.includes('/Test?id=20001&resultId=20002#result-20002'));
    assert.deepEqual(switchedAfterEvent, switchedBeforeEvent);

    page.input.value = 'Q';
    page.change(page.input, 'input');
    const manualQ = checkQ(page, await page.submit());
    assert.equal(page.select.value, 'P');
    assert.equal(page.input.value, 'Q');
    page.dom.window.close();

    const summarize = ({ url, status, body }) => ({ url, status, paging: body.paging });
    const summary = { cookie, dropdownState, dropdownQ: summarize(dropdownQ), manualQ: summarize(manualQ),
        unfiltered: unfiltered.map(summarize), monthMessage, dropdownP: dropdownP.map(summarize) };
    console.log('PASS real API DTO from isolated Cookie TestServer + Razor DOM: 2σ present in DTO only; 7 columns, 6 legend/plot series, three decimals, PTS 3/valid 2, missing point, month axis and details');
} finally {
    host.stdin.end();
    const { code, signal } = await exit;
    assert.equal(code, 0, `TestServer exit: ${code} ${signal ?? ''}`);
}
