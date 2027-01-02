import assert from 'node:assert/strict';
import fs from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const require = createRequire(import.meta.url);
const { JSDOM, VirtualConsole } = require('jsdom');

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const jsPath = process.env.PD_CHART_JS || path.join(root, 'SPCStandard/wwwroot/js/product-day-chart.js');
const cssPath = path.join(root, 'SPCStandard/wwwroot/css/product-day-chart.css');

const html = `<!doctype html>
<html lang="en-US"><head></head><body><div id="pd-board">
 <form id="pd-query" data-report-api="/api/spc/product-day/report" data-test="/Test" data-page-size="2000" data-max-points="20000">
  <select name="tester"><option value="" data-zone="UTC">All</option><option value="Tester A" data-zone="UTC">Tester A</option></select>
  <input name="month" type="month" value="2026-12" required>
  <select name="timeZoneId" required><option value="UTC" data-iana="UTC" data-today="2026-12-30" selected>UTC</option></select>
  <fieldset class="pd-parameters">
    <input id="pd-all" type="radio" name="item" value="" checked><label for="pd-all">All</label>
    <input id="pd-PCE" type="radio" name="item" value="PCE"><label for="pd-PCE">PCE</label>
  </fieldset>
  <select id="pd-product"><option value="">All</option><option value="P">P</option><option value="Q">Q</option></select>
  <input id="pd-product-input" name="productName" value="">
  <select name="temperature" disabled><option value="">All</option></select>
  <select name="testNest" disabled><option value="">All</option></select>
  <button type="submit" disabled>Show charts</button><button type="reset">Reset</button><button id="pd-print-report" type="button" disabled>Print full report</button>
  <details class="pd-guide"><summary>Rules and time axis</summary></details>
</form>
<div id="pd-message">Choose filters</div><a id="pd-login" hidden></a><div id="pd-warning" hidden></div>
<section id="pd-report-summary" hidden><h2 id="pd-report-summary-title">Full report summary</h2><p class="pd-report-adapter-note"></p><dl class="pd-report-context">
  <div><dt>Month</dt><dd data-report-field="period"></dd></div><div><dt>Zone</dt><dd data-report-field="zone"></dd></div>
  <div><dt>Tester</dt><dd data-report-field="tester"></dd></div><div><dt>Product</dt><dd data-report-field="product"></dd></div>
  <div><dt>Parameter</dt><dd data-report-field="parameter"></dd></div><div><dt>Unit</dt><dd data-report-field="unit"></dd></div>
  <div><dt>Temperature</dt><dd data-report-field="temperature"></dd></div>
  <div><dt>Nest</dt><dd data-report-field="nest"></dd></div><div><dt>Series</dt><dd data-report-field="series"></dd></div>
  <div><dt>Total</dt><dd data-report-field="total"></dd></div><div><dt>Loaded</dt><dd data-report-field="loaded"></dd></div>
  <div><dt>Truncated</dt><dd data-report-field="truncated"></dd></div></dl><p class="pd-report-truncation" hidden></p>
  <div class="pd-print-only pd-report-rule-explanation"><h3>Common rule explanation</h3><p>Server results remain authoritative.</p></div>
</section>
<div id="pd-results" aria-busy="false"></div>
 <template id="pd-panel"><article class="pd-card pd-panel">
    <header><h2></h2><div class="pd-card-actions"><a class="pd-card-detail-link" hidden>Open read-only details</a><button type="button" class="pd-review">Review points</button></div></header>
    <table class="pd-spec-limits"><caption>Measurement specifications</caption><thead><tr><th>#</th><th>Lower</th><th>Target</th><th>Upper</th></tr></thead><tbody></tbody></table>
   <table class="pd-limits"><thead><tr><th>Parameter</th><th>UCL X</th><th>CL X</th><th>LCL X</th><th>σ X</th><th>Upper 1σ X</th><th>Lower 1σ X</th></tr></thead>
     <tbody><tr><th></th><td></td><td></td><td></td><td></td><td></td><td></td></tr></tbody></table>
   <div class="pd-legend"></div><div class="pd-plot"></div>
   <div class="pd-inspect"><button type="button" class="pd-back">‹</button><output></output><button type="button" class="pd-forward">›</button></div>
   <a class="pd-point-details" hidden>Open selected point's test details</a>
   <dl class="pd-rules">
     <div data-rule="rule1"><dt>Rule 1</dt><dd class="pd-rule-status"></dd></div>
     <div data-rule="rule3"><dt>Rule 3</dt><dd class="pd-rule-status"></dd></div>
     <div data-rule="rule8"><dt>Rule 8</dt><dd class="pd-rule-status"></dd></div>
     <div data-rule="status"><dt>Overall status</dt><dd class="pd-rule-status"></dd></div>
     <div data-rule="pts"><dt>PTS</dt><dd class="pd-rule-status"></dd></div>
     <div><dt>Valid day points</dt><dd data-field="validPointCount"></dd></div>
   </dl>
   <details class="pd-card-details"><summary>Control limits and rule details</summary>
     <p class="pd-baseline"></p>
     <dl class="pd-control-meta"><div><dt>Version</dt><dd data-field="version"></dd></div><div><dt>Effective</dt><dd data-field="effective"></dd></div><div><dt>Source</dt><dd data-field="source"></dd></div><div><dt>matchKey</dt><dd data-field="matchKey"></dd></div></dl>
     <ol class="pd-segments"></ol><dl class="pd-card-rules"></dl><p class="pd-rule-overall"></p>
     <dl class="pd-pts-info"><div><dt>PTS source</dt><dd data-field="source"></dd></div><div><dt>Last valid point</dt><dd data-field="lastPoint"></dd></div><div><dt>Placeholder</dt><dd data-field="placeholder"></dd></div></dl>
     <p class="pd-note" hidden></p>
   </details>
 </article></template>
  <dialog id="pd-details"><button type="button">Close</button><p id="pd-detail-title"></p><p id="pd-detail-info"></p><section class="pd-detail-rule-overview"><h3>Detail rule status</h3><dl class="pd-detail-rules"></dl><p class="pd-detail-overall"></p></section><div class="pd-scroll"><table><tbody></tbody></table></div></dialog>
 </div></body></html>`;

const point = (resultId, value, second) => ({
    resultId, testId: resultId, testNo: `T-${resultId}`,
    curveTime: `2026-12-30T0${second}:00:00Z`, receivedAt: `2026-12-30T0${second}:00:01Z`,
    testedAt: `2026-12-30T0${second}:00:00Z`, timeSource: 'TestedAt',
    machineName: 'Tester A', siteName: 'Site A', testNest: 'Nest A', temperature: 25,
    parameter: 'PCE', unit: '%', value, target: 5, lower: 2, upper: 8,
    result: 'Pass', partName: 'Part A', serialNumberStatus: 'Present', productSerialNumber: 'SN-A'
});

const rules = {
    rule1: 'Calculated', rule3: 'NotConfigured', rule8: 'NotConfigured', overallStatus: 'Pass',
    pts: 'Calculated', status: 'Calculated', message: null,
    rule1HitEnd: { resultId: 102, sequence: 2, curveTime: '2026-12-30T01:00:00Z', baselineVersion: 'v1' },
    rule1Hits: [{ resultId: 102, sequence: 2, curveTime: '2026-12-30T01:00:00Z', baselineVersion: 'v1' }],
    rule3HitEnd: null, rule3Hits: [], rule8HitEnd: null, rule8Hits: [],
    ptsInfo: { sequence: 2, validPointCount: 2, source: 'LastValidMeasurementOrdinal', status: 'Calculated', resultId: 102, curveTime: '2026-12-30T01:00:00Z', isPlaceholder: false },
    validPointCount: 2
};

const response = ({ status = 'Ready', sigma = true } = {}) => {
    const controlLine = {
        status, lower: 2, upper: 8, target: 5, cl: 5, sigma: 1, ucl: 8, lcl: 2,
        source: 'synthetic-baseline', message: null, version: 'v1',
        effectiveFromUtc: '2026-12-30T00:00:00Z', effectiveToUtc: null,
        matchKey: 'P|Tester A|Site A|Nest A|25|PCE|%'
    };
    if (sigma) {
        controlLine.lower1Sigma = 4;
        controlLine.upper1Sigma = 6.1254;
        controlLine.lower2Sigma = -10000;
        controlLine.upper2Sigma = 10000;
    }
    return {
        year: 2026, month: 12, date: '2026-12-01', timeZoneId: 'UTC',
        fromUtc: '2026-12-01T00:00:00Z', toUtcExclusive: '2027-01-01T00:00:00Z',
        productSerialNumber: null,
        paging: { page: 1, pageSize: 2000, totalPoints: 2, returnedPoints: 2, hasNextPage: false, truncated: false, nextPage: null },
        groups: [{ machineName: 'Tester A', siteName: 'Site A', testNest: 'Nest A', temperature: 25,
            parameter: 'PCE', unit: '%', points: [point(101, 0, 0), point(102, 5, 1)], controlLine, rules,
            productName: null, controlLineSegments: [{ fromUtc: '2026-12-01T00:00:00Z', toUtcExclusive: null, controlLine }],
            pts: rules.ptsInfo, validPointCount: 2 }]
    };
};

const productResponse = productName => {
    const body = response();
    body.productName = productName;
    body.productSerialNumber = 'SN-A';
    body.paging = { page: 1, pageSize: 2000, totalPoints: 1, returnedPoints: 1, hasNextPage: false, truncated: false, nextPage: null };
    body.groups[0].points = [Object.assign(point(productName === 'P' ? 201 : 202, 5, 1), { partName: productName })];
    return body;
};

// The browser test fixtures begin as chart-shaped data for readability. This
// converter mirrors the public ProductDayReportSnapshot v1 DTO exactly so the
// test exercises the same route adapter as the page.
const toReportSnapshot = body => {
    const cards = body.groups.map(group => {
        const first = group.points[0] || {};
        const line = group.controlLine || { status: 'NotConfigured' };
        const sourceRules = group.rules || {};
        const rules = {
            ...sourceRules,
            ptsInfo: group.pts ?? sourceRules.ptsInfo ?? null,
            rule1Hits: sourceRules.rule1Hits || [], rule3Hits: sourceRules.rule3Hits || [], rule8Hits: sourceRules.rule8Hits || [],
            coverage: {
                contextPointCount: sourceRules.contextPointCount || 0,
                calculatedPointCount: (sourceRules.contextPointCount || 0) + group.points.length,
                validPointCount: group.validPointCount ?? sourceRules.validPointCount ?? 0,
                visiblePointCount: group.points.length,
                calculatedFromUtc: body.fromUtc, calculatedToUtcExclusive: body.toUtcExclusive,
                visibleFromUtc: group.points[0]?.curveTime || null,
                visibleToUtcExclusive: group.points.at(-1)?.curveTime || null,
                truncated: !!body.paging.truncated
            },
            validPointCount: group.validPointCount ?? sourceRules.validPointCount ?? 0
        };
        const key = {
            product: group.productName ?? body.productName ?? '', testerMachine: group.machineName,
            site: group.siteName, testNest: group.testNest, temperature: group.temperature,
            parameter: group.parameter, unit: group.unit
        };
        const controlLine = {
            status: line.status, lcl: line.lcl ?? null, cl: line.cl ?? null, ucl: line.ucl ?? null,
            sigma: line.sigma ?? null, upper1Sigma: line.upper1Sigma ?? null, lower1Sigma: line.lower1Sigma ?? null,
            upper2Sigma: line.upper2Sigma ?? null, lower2Sigma: line.lower2Sigma ?? null,
            source: line.source ?? null, version: line.version ?? null,
            effectiveFromUtc: line.effectiveFromUtc ?? null, effectiveToUtc: line.effectiveToUtc ?? null,
            matchKey: line.matchKey ?? null, message: line.message ?? null
        };
        return {
            key,
            specification: { lower: line.lower ?? first.lower ?? null, target: line.target ?? first.target ?? null,
                upper: line.upper ?? first.upper ?? null, status: line.status, message: line.message ?? null },
            controlLine,
            controlSegments: (group.controlLineSegments || []).map(segment => ({
                fromUtc: segment.fromUtc ?? null, toUtcExclusive: segment.toUtcExclusive ?? null,
                controlLine: segment.controlLine
            })),
            rules,
            points: group.points
        };
    });
    const month = body.month ?? null;
    const year = body.year ?? null;
    const date = year !== null && month !== null ? null : body.date;
    const visiblePoints = cards.reduce((sum, card) => sum + card.points.length, 0);
    return {
        schemaVersion: 'product-day-report.v1',
        query: {
            date, year, month, requestTimeZone: body.timeZoneId, displayTimeZone: body.timeZoneId,
            siteTimeZone: body.timeZoneId, fromUtc: body.fromUtc, toUtcExclusive: body.toUtcExclusive,
            generatedAtUtc: '2027-01-01T00:00:00Z',
            filters: {
                date, year, month, productSerialNumber: body.productSerialNumber ?? null,
                productName: body.productName ?? null, machineName: null, timeZoneId: body.timeZoneId,
                page: 1, pageSize: body.paging.pageSize, maxPoints: 20000
            }
        },
        summary: {
            totalPoints: body.paging.totalPoints, exportedPoints: body.paging.returnedPoints,
            visiblePoints, truncated: !!body.paging.truncated, cardCount: cards.length, groupCount: cards.length,
            parameterCount: new Set(cards.map(card => card.key.parameter)).size,
            products: [...new Set(cards.map(card => card.key.product))], testers: [...new Set(cards.map(card => card.key.testerMachine))],
            sites: [...new Set(cards.map(card => card.key.site))], testNests: [...new Set(cards.map(card => card.key.testNest))],
            parameters: [...new Set(cards.map(card => card.key.parameter))], units: [...new Set(cards.map(card => card.key.unit))],
            status: body.paging.totalPoints === 0 ? 'NoData' : body.paging.truncated ? 'Truncated' : 'Ready',
            noDataReason: body.paging.totalPoints === 0 ? 'NoMatchingPoints' : null
        },
        cards
    };
};

const waitForLoad = async () => {
    for (let i = 0; i < 5; i++) await new Promise(resolve => setImmediate(resolve));
};

async function render(body, { expectedRequests = 1, setupBefore = null, setupAfter = null, maxPoints: configuredMaxPoints = null, responseStatus = 200, plotWidth = 640 } = {}) {
    const virtualConsole = new VirtualConsole();
    const errors = [];
    virtualConsole.on('jsdomError', error => errors.push(error));
    const dom = new JSDOM(html, { url: 'https://isolated.invalid/ProductDayChart', runScripts: 'outside-only', virtualConsole });
    const { window } = dom;
    const style = window.document.createElement('style');
    style.textContent = fs.readFileSync(cssPath, 'utf8');
    window.document.head.append(style);
    window.HTMLElement.prototype.scrollTo = () => {};
    window.HTMLDialogElement.prototype.showModal = function () { this.open = true; };
    window.HTMLDialogElement.prototype.close = function () {
        if (this.open) { this.open = false; this.dispatchEvent(new window.Event('close')); }
    };
    window.ResizeObserver = class {
        constructor(callback) { this.callback = callback; }
        observe(element) { this.callback([{ target: element, contentRect: { width: plotWidth, height: 208 } }]); }
        disconnect() {}
    };
    const form = window.document.querySelector('#pd-query');
    if (configuredMaxPoints !== null) form.dataset.maxPoints = String(configuredMaxPoints);
    setupBefore?.(window);
    const requests = [];
    window.fetch = async (url, options) => {
        requests.push({ url: String(url), options });
        const search = new URL(String(url), window.location.href).searchParams;
        const chartPayload = typeof body === 'function' ? body(search) : body;
        const payload = String(url).includes('/report') ? toReportSnapshot(chartPayload) : chartPayload;
        return { ok: responseStatus >= 200 && responseStatus < 300, status: responseStatus, redirected: false, json: async () => structuredClone(payload) };
    };
    window.eval(fs.readFileSync(jsPath, 'utf8'));
    setupAfter?.(window);
    form.dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    for (let i = 0; i < 100 && requests.length < expectedRequests; i++) await new Promise(resolve => setImmediate(resolve));
    await waitForLoad();
    assert.equal(requests.length, expectedRequests, `expected ${expectedRequests} groups request(s), got ${requests.length}: ${requests.map(x => x.url).join(' | ')}`);
    assert.equal(window.document.querySelector('#pd-results').getAttribute('aria-busy'), 'false');
    assert.equal(errors.length, 0, errors.map(error => error.message).join('\n'));
    return { dom, document: window.document, requests };
}

const colors = {
    value: '#105bc4', cl: '#218136', ucl: '#ce263a', lcl: '#ce263a',
    upper1Sigma: '#c05a03', lower1Sigma: '#c05a03'
};
const labels = ['Value', 'CL', 'UCL', 'LCL', 'Upper 1σ', 'Lower 1σ'];
const values = { cl: '5', ucl: '8', lcl: '2', upper1Sigma: '6.125', lower1Sigma: '4.000' };

const configured = await render(response());
const configuredPanel = configured.document.querySelector('.pd-panel');
assert.ok(configuredPanel, 'configured groups response should render a panel');
const configuredRequest = new URL(configured.requests[0].url, 'https://isolated.invalid');
assert.equal(configuredRequest.searchParams.get('year'), '2026');
assert.equal(configuredRequest.searchParams.get('month'), '12');
assert.equal(configuredRequest.searchParams.has('date'), false);
assert.equal(configuredRequest.searchParams.has('sn'), false);
assert.deepEqual([...configuredPanel.querySelectorAll('.pd-limits tbody tr > *')].map(cell => cell.textContent),
    ['PCE %', '8', '5', '2', '1.000', '6.125', '4.000']);
assert.equal(configuredPanel.querySelectorAll('.pd-limits thead th').length, 7);
assert.doesNotMatch(configuredPanel.outerHTML, /2σ|[Ll]ower2Sigma|[Uu]pper2Sigma|10000/);
assert.match(configuredPanel.querySelector('h2').textContent, /PCE %$/);
assert.equal(configuredPanel.getAttribute('aria-label'), configuredPanel.querySelector('h2').textContent);
assert.deepEqual([...configuredPanel.querySelectorAll('.pd-spec-limits tbody tr')].map(row =>
    [...row.cells].map(cell => cell.textContent)), [['PCE', '2', '5', '8']],
    'specification snapshots remain separate from control-line values');
assert.equal(configuredPanel.querySelector('.pd-card-detail-link').getAttribute('href'), '/Test?id=101&resultId=101#result-101');
assert.equal(configured.document.querySelector('#pd-report-summary').hidden, false);
assert.match(configured.document.querySelector('.pd-report-adapter-note').textContent, /product-day-report\.v1/);
assert.deepEqual([...configured.document.querySelectorAll('[data-report-field]')].map(node => node.textContent),
    ['2026-12', 'UTC', 'Tester A', 'All', 'PCE', '%', 'Not supplied by contract', 'All', '1', '2', '2', 'No'],
    'report summary uses the loaded query and response counts');
let printCalls = 0;
configured.dom.window.print = () => { printCalls++; };
const requestsBeforePrint = configured.requests.length;
assert.equal(configured.document.querySelector('#pd-print-report').disabled, false, 'print entry is enabled after a response loads');
configured.document.querySelector('#pd-print-report').click();
assert.equal(printCalls, 1, 'print entry invokes the browser print operation');
assert.equal(configured.requests.length, requestsBeforePrint, 'printing does not issue another request');
assert.equal(configuredPanel.querySelector('.pd-card-details').open, true, 'print mode expands card details');
configured.dom.window.dispatchEvent(new configured.dom.window.Event('afterprint'));
assert.equal(configuredPanel.querySelector('.pd-card-details').open, false, 'afterprint restores collapsed details');
assert.deepEqual([...configuredPanel.querySelectorAll('.pd-legend span')].map(entry => entry.textContent), labels);
const configuredSvg = configuredPanel.querySelector('.pd-plot svg');
assert.equal(configuredSvg.querySelectorAll('.pd-line').length, 6, 'Value plus five configured lines should render');
for (const [index, key] of Object.keys(colors).entries()) {
    const chartLine = configuredSvg.querySelector(`.pd-${key}`);
    const legendLine = [...configuredPanel.querySelectorAll('.pd-legend span')]
        .find(entry => entry.textContent === labels[index])?.querySelector('line');
    assert.ok(chartLine, `SVG should contain ${key}`);
    assert.ok(legendLine, `legend should contain ${key}`);
    assert.equal(chartLine.getAttribute('stroke'), colors[key], `${key} SVG color`);
    assert.equal(legendLine.getAttribute('stroke'), colors[key], `${key} legend color`);
    if (key !== 'value') assert.equal(chartLine.querySelector('title').textContent, `${labels[index]}: ${values[key]}`, `${key} SVG tooltip`);
    const computed = configured.dom.window.getComputedStyle(chartLine).stroke;
    assert.ok(computed === colors[key] || computed.includes(colors[key]), `${key} stylesheet color: ${computed}`);
}
assert.equal(configuredSvg.querySelectorAll('.pd-dot').length, 2, 'zero remains a plotted value');
assert.match(configuredSvg.querySelector('.pd-dot title').textContent, /0 %/, 'zero remains Value semantics');
const upperBandY = Number(configuredSvg.querySelector('.pd-upper1Sigma').getAttribute('y1'));
assert.ok(Math.abs(upperBandY - (10 + (8 + .96 - 6.1254) / 9.92 * 173)) < 1e-8, 'range uses only visible values and line geometry uses unrounded 1σ');

const threeSeries = response();
const originalGroup = threeSeries.groups[0];
for (const [machineName, testNest] of [['Tester A', 'Nest B'], ['Tester B', 'Nest A']]) {
    const group = structuredClone(originalGroup);
    group.machineName = machineName;
    group.testNest = testNest;
    group.points.forEach((measurement, index) => Object.assign(measurement, {
        machineName, testNest, resultId: threeSeries.groups.length * 1000 + index
    }));
    threeSeries.groups.push(group);
}
threeSeries.paging.totalPoints = threeSeries.paging.returnedPoints = 6;
for (const [plotWidth, tickCount] of [[390, 5], [300, 5], [240, 3]]) {
    const { document, dom } = await render(threeSeries, { plotWidth });
    assert.equal(document.querySelectorAll('.pd-row').length, 1);
    assert.equal(document.querySelectorAll('.pd-row > .pd-panel').length, 3);
    const cardTitles = [...document.querySelectorAll('.pd-panel h2')].map(node => node.textContent);
    assert.equal(new Set(cardTitles).size, 3, 'each product/tester/site/nest/temperature/parameter/unit card has a unique title');
    assert.equal(new Set([...document.querySelectorAll('.pd-panel[aria-label]')].map(node => node.getAttribute('aria-label'))).size, 3,
        'each card has a unique accessible title');
    assert.equal(document.querySelectorAll('select[name=testNest] option').length, 4, 'Tester and nest identities remain separate');
    assert.equal(document.querySelectorAll('.pd-guide').length, 1);
    assert.equal(document.querySelectorAll('.pd-card-details:not([open])').length, 3);
    assert.equal(document.querySelectorAll('.pd-panel svg text[text-anchor="middle"]').length, 3 * tickCount);
    const cssRules = [...document.styleSheets[0].cssRules];
    const columns = rules => [...rules].find(rule => rule.selectorText === '.pd-row')?.style.getPropertyValue('grid-template-columns');
    const atWidth = media => cssRules.find(rule => rule.conditionText === media).cssRules;
    assert.equal(columns(cssRules), 'minmax(0, 1fr)');
    assert.equal(columns(atWidth('(min-width: 48rem)')), 'repeat(2, minmax(0, 1fr))');
    assert.equal(columns(atWidth('(min-width: 75rem)')), 'repeat(3, minmax(0, 1fr))');
    dom.window.close();
}

const multipleParameters = response();
const secondParameter = structuredClone(multipleParameters.groups[0]);
secondParameter.parameter = 'Ith';
secondParameter.unit = 'mA';
secondParameter.points.forEach((measurement, index) => Object.assign(measurement, {
    resultId: 1201 + index, parameter: 'Ith', unit: 'mA'
}));
multipleParameters.groups.push(secondParameter);
multipleParameters.paging.totalPoints = multipleParameters.paging.returnedPoints = 4;
const multipleParameterRendered = await render(multipleParameters);
assert.equal(multipleParameterRendered.document.querySelectorAll('.pd-panel').length, 2,
    'one report snapshot renders one card for each parameter');
assert.deepEqual([...multipleParameterRendered.document.querySelectorAll('.pd-panel h2')].map(node => node.textContent).sort(),
    ['Ith mA', 'PCE %'].map(value => `25 °C · Nest A · Tester A · Site A · ${value}`).sort());

// Build a fully synthetic response so this regression has no dependency on
// captured data or a checked-in sample.
const hitPoint = (resultId, value, index) => ({
    ...point(resultId, value, index), testId: resultId - 1000,
    testNo: `synthetic-${index + 1}`, machineName: 'Tester-Hit', siteName: 'Hit Site',
    testNest: 'Nest-Hit', parameter: 'PCE', unit: 'u', target: null, lower: 1, upper: 30,
    partName: 'P-HIT', productSerialNumber: 'SN-HIT'
});
const hitPoints = [10, 10.1, 10.2, 10.3, 10.4, 10.5, null, 20.2]
    .map((value, index) => hitPoint(31001 + index, value, index));
const hitLine = (version, source, cl, sigma, fromUtc, toUtcExclusive = null) => ({
    status: 'Ready', lower: cl - 3 * sigma, upper: cl + 3 * sigma, target: null,
    source, message: null, cl, sigma, ucl: cl + 3 * sigma, lcl: cl - 3 * sigma,
    upper1Sigma: cl + sigma, lower1Sigma: cl - sigma, version, effectiveFromUtc: fromUtc,
    effectiveToUtc: toUtcExclusive, matchKey: 'P-HIT|Tester-Hit|Hit Site|Nest-Hit|25|PCE|u'
});
const hitRules = {
    rule1: 'Calculated', rule3: 'Calculated', rule8: 'NotEnoughData', pts: 'Calculated',
    status: 'NotEnoughData', overallStatus: 'NotEnoughData', message: '部分规则缺少连续的有效日内点位。未显示为通过。',
    rule1HitEnd: null, rule3HitEnd: { resultId: 31006, sequence: 6,
        curveTime: '2026-12-30T05:00:00Z', baselineVersion: 'hit-v1' }, rule8HitEnd: null,
    rule1Hits: [], rule3Hits: [{ resultId: 31006, sequence: 6,
        curveTime: '2026-12-30T05:00:00Z', baselineVersion: 'hit-v1' }], rule8Hits: [],
    ptsInfo: { sequence: 8, validPointCount: 7, source: 'LastValidMeasurementOrdinal',
        status: 'Calculated', resultId: 31008, curveTime: '2026-12-30T07:00:00Z', isPlaceholder: false },
    validPointCount: 7
};
const hitV1 = hitLine('hit-v1', 'synthetic-baseline-a', 10, 0.5,
    '2026-12-30T00:00:00Z', '2026-12-30T06:00:00Z');
const hitV2 = hitLine('hit-v2', 'synthetic-baseline-b', 20, 0.25, '2026-12-30T06:00:00Z');
const ruleHitResponse = response();
ruleHitResponse.productSerialNumber = 'SN-HIT';
ruleHitResponse.productName = 'P-HIT';
ruleHitResponse.paging = { page: 1, pageSize: 2000, totalPoints: 8, returnedPoints: 8,
    hasNextPage: false, truncated: false, nextPage: null };
ruleHitResponse.groups[0] = {
    ...ruleHitResponse.groups[0], machineName: 'Tester-Hit', siteName: 'Hit Site', testNest: 'Nest-Hit',
    parameter: 'PCE', unit: 'u', points: hitPoints, controlLine: hitV2, rules: hitRules,
    productName: 'P-HIT', controlLineSegments: [
        { fromUtc: hitV1.effectiveFromUtc, toUtcExclusive: hitV1.effectiveToUtc, controlLine: hitV1 },
        { fromUtc: hitV2.effectiveFromUtc, toUtcExclusive: null, controlLine: hitV2 }
    ], pts: hitRules.ptsInfo, validPointCount: 7
};
const ruleHit = await render(ruleHitResponse, {
    setupBefore: window => {
        window.document.querySelector('#pd-product-input').value = 'P-HIT';
    }
});
const ruleHitPanel = ruleHit.document.querySelector('.pd-panel');
assert.ok(ruleHitPanel, 'Rule 3 synthetic response should render a panel');
const compactRule3 = ruleHitPanel.querySelector('.pd-rules [data-rule="rule3"] dd');
assert.equal(compactRule3.textContent, 'Hit');
assert.ok(compactRule3.classList.contains('pd-rule-hit'));
const compactRule8 = ruleHitPanel.querySelector('.pd-rules [data-rule="rule8"] dd');
assert.equal(compactRule8.textContent, 'Not enough data');
assert.equal(compactRule8.dataset.status, 'NotEnoughData');
assert.equal(ruleHitPanel.querySelector('[data-rule="status"] .pd-rule-status').textContent, 'Not enough data');
assert.equal(ruleHitPanel.querySelector('[data-rule="status"] dd').title, 'NotEnoughData');
const cardDetails = ruleHitPanel.querySelector('.pd-card-details');
assert.equal(cardDetails.open, false);
for (const selector of ['.pd-control-meta', '.pd-segments', '.pd-card-rules', '.pd-pts-info', '.pd-note']) {
    assert.equal(ruleHitPanel.querySelector(selector).closest('details'), cardDetails);
}
cardDetails.querySelector('summary').click();
assert.equal(cardDetails.open, true);
assert.match(cardDetails.querySelector('[data-rule="rule3"] .pd-rule-hits').textContent, /Result 31006 · #6/);
assert.match(cardDetails.querySelector('[data-rule="rule8"]').textContent, /Insufficient samples/);
const englishReason = 'Overall status: Not enough data · Rule status: Not enough data · Some rules lack consecutive valid points for the selected month. No pass is reported.';
assert.equal(ruleHitPanel.querySelector('.pd-rule-overall').textContent, englishReason);
assert.doesNotMatch(ruleHitPanel.querySelector('.pd-note').textContent, /\p{Script=Han}/u);
const pointDetails = ruleHitPanel.querySelector('.pd-point-details');
const openUrls = [];
pointDetails.addEventListener('click', event => {
    event.preventDefault();
    openUrls.push(pointDetails.getAttribute('href'));
});
ruleHitPanel.querySelector('.pd-dot[data-index="5"]').dispatchEvent(new ruleHit.dom.window.MouseEvent('click', { bubbles: true }));
assert.deepEqual(openUrls, ['/Test?id=30006&resultId=31006#result-31006']);
assert.match(ruleHitPanel.querySelector('output').textContent, /^6 \/ 8/);
const nextPoint = ruleHitPanel.querySelector('.pd-forward');
nextPoint.focus();
nextPoint.dispatchEvent(new ruleHit.dom.window.KeyboardEvent('keydown', { key: 'ArrowLeft', bubbles: true, cancelable: true }));
assert.match(ruleHitPanel.querySelector('output').textContent, /^5 \/ 8/);
pointDetails.focus();
assert.equal(ruleHit.document.activeElement, pointDetails);
assert.equal(pointDetails.getAttribute('href'), '/Test?id=30005&resultId=31005#result-31005');
ruleHitPanel.querySelector('.pd-review').click();
assert.match(ruleHit.document.querySelector('.pd-detail-rules')?.textContent || '', /Rule 3.*Result 31006.*#6/s);
assert.match(ruleHit.document.querySelector('.pd-detail-rules')?.textContent || '', /Rule 8.*Not enough data.*Insufficient samples/s);
assert.equal(ruleHit.document.querySelector('.pd-detail-overall').textContent, englishReason);
assert.equal(ruleHit.document.querySelector('.pd-scroll tbody tr:nth-child(6) a').getAttribute('href'), openUrls[0]);
const ruleHitZh = await render(ruleHitResponse, {
    setupBefore: window => {
        window.document.documentElement.lang = 'zh-CN';
        window.document.querySelector('#pd-product-input').value = 'P-HIT';
    }
});
const ruleHitZhPanel = ruleHitZh.document.querySelector('.pd-panel');
assert.equal(ruleHitZhPanel.querySelector('.pd-rules [data-rule="rule3"] dd').textContent, '命中');
assert.equal(ruleHitZhPanel.querySelector('.pd-rules [data-rule="rule8"] dd').textContent, '数据不足');
ruleHitZhPanel.querySelector('.pd-review').click();
assert.match(ruleHitZh.document.querySelector('.pd-detail-rules').textContent, /结果 31006 · #6.*样本不足/s);
assert.match(ruleHitZh.document.querySelector('.pd-detail-overall').textContent, /总体状态: 数据不足.*部分规则缺少连续的有效日内点位/);
console.log('PASS synthetic DTO: EN/ZH compact rules and reasons, Rule 3 #6, mouse link and keyboard point selection');

const missingIdentifiers = response();
missingIdentifiers.groups[0].points[0].testId = 'https://untrusted.invalid/';
missingIdentifiers.groups[0].points[1].resultId = null;
const invalidLink = await render(missingIdentifiers);
const invalidLinkPanel = invalidLink.document.querySelector('.pd-panel');
const invalidLinkNode = invalidLinkPanel.querySelector('.pd-point-details');
assert.equal(invalidLinkNode.hidden, true);
assert.equal(invalidLinkNode.getAttribute('href'), null);
invalidLinkPanel.querySelector('.pd-forward').click();
assert.equal(invalidLinkNode.getAttribute('href'), '/Test?id=102');

const configuredWithoutSigma = await render(response({ sigma: false }));
const noSigmaPanel = configuredWithoutSigma.document.querySelector('.pd-panel');
assert.deepEqual([...noSigmaPanel.querySelectorAll('.pd-limits tbody tr > *')].map(cell => cell.textContent),
    ['PCE %', '8', '5', '2', '1.000', '—', '—'], 'missing sigma bands remain unavailable');
assert.deepEqual([...noSigmaPanel.querySelectorAll('.pd-legend span')].map(entry => entry.textContent), ['Value', 'CL', 'UCL', 'LCL']);
assert.equal(noSigmaPanel.querySelectorAll('.pd-plot .pd-upper1Sigma, .pd-plot .pd-lower1Sigma').length, 0);
assert.match(noSigmaPanel.querySelector('.pd-note').textContent, /response does not provide complete/);
const sigmaPlaceholders = response();
Object.assign(sigmaPlaceholders.groups[0].controlLine, { sigma: null, upper1Sigma: 0, lower1Sigma: '4.0' });
const placeholderPanel = (await render(sigmaPlaceholders)).document.querySelector('.pd-panel');
assert.deepEqual([...placeholderPanel.querySelectorAll('.pd-limits td')].slice(-3).map(cell => cell.textContent),
    ['—', '0.000', '—'], 'null or non-numeric sigma values keep the dash; a supplied numeric zero is formatted');

const unconfigured = await render(response({ status: 'NotConfigured', sigma: true }));
const unconfiguredPanel = unconfigured.document.querySelector('.pd-panel');
assert.equal(unconfiguredPanel.querySelector('.pd-baseline').title, 'NotConfigured');
assert.deepEqual([...unconfiguredPanel.querySelectorAll('.pd-limits tbody tr > *')].map(cell => cell.textContent),
    ['PCE %', '—', '—', '—', '—', '—', '—'], 'unconfigured status cannot expose supplied numbers');
assert.deepEqual([...unconfiguredPanel.querySelectorAll('.pd-legend span')].map(entry => entry.textContent), ['Value']);
assert.equal(unconfiguredPanel.querySelectorAll('.pd-plot .pd-line').length, 1, 'unconfigured chart has only Value');
assert.deepEqual([...unconfiguredPanel.querySelectorAll('.pd-rules [data-rule] dd')].map(cell => cell.title),
    ['Calculated', 'NotConfigured', 'NotConfigured', 'Pass', 'Calculated']);
assert.match(unconfiguredPanel.querySelector('.pd-rule-overall').textContent, /Overall status: Pass.*Rule status: Calculated/);
assert.match(unconfiguredPanel.querySelector('.pd-card-rules [data-rule="rule3"]').textContent, /Not configured; cannot calculate/);
const segmented = response();
const firstLine = structuredClone(segmented.groups[0].controlLine);
const secondLine = { ...firstLine, version: 'v2', cl: 10, sigma: 1, ucl: 13, lcl: 7,
    upper1Sigma: 11, lower1Sigma: 9, matchKey: 'P|Tester A|Site A|Nest A|25|PCE|%',
    effectiveFromUtc: '2026-12-30T01:00:00Z' };
segmented.groups[0].controlLine = secondLine;
segmented.groups[0].points = [point(501, 8, 0), point(502, null, 1), point(503, 12, 2)];
segmented.groups[0].controlLineSegments = [
    { fromUtc: '2026-12-30T00:00:00Z', toUtcExclusive: null, controlLine: firstLine },
    { fromUtc: '2026-12-30T01:00:00Z', toUtcExclusive: null, controlLine: secondLine }
];
segmented.groups[0].rules = { ...rules, rule1Hits: [
    { resultId: 503, sequence: 3, curveTime: '2026-12-30T02:00:00Z', baselineVersion: 'v2' }
] };
segmented.groups[0].pts = { sequence: 3, validPointCount: 2, source: 'LastValidMeasurementOrdinal', status: 'Calculated', resultId: 503, curveTime: '2026-12-30T02:00:00Z', isPlaceholder: false };
segmented.groups[0].validPointCount = 2;
segmented.paging.totalPoints = segmented.paging.returnedPoints = 3;
const split = await render(segmented);
const splitPanel = split.document.querySelector('.pd-panel');
const splitSvg = splitPanel.querySelector('.pd-plot svg');
assert.equal(splitPanel.querySelectorAll('.pd-segments li').length, 2, 'each control-line segment is listed');
assert.equal(splitSvg.querySelectorAll('.pd-cl[data-segment-index]').length, 2, 'each segment gets its own CL line');
assert.equal(splitSvg.querySelectorAll('.pd-value[data-segment-index]').length, 2, 'value paths are independent per segment');
assert.ok([...splitSvg.querySelectorAll('.pd-value')].every(path => path.getAttribute('d').startsWith('M') && !path.getAttribute('d').includes('L')),
    'null point and segment changes prevent cross-segment value joins');
assert.equal(splitPanel.querySelector('[data-field="version"]').textContent, 'v2');
assert.equal(splitPanel.querySelectorAll('.pd-rule-hits li').length, 1, 'rule hit details are rendered');
assert.equal(splitPanel.querySelector('.pd-rules [data-rule="pts"] dd').textContent, '3');
assert.equal(splitPanel.querySelector('.pd-rules [data-field="validPointCount"]').textContent, '2');
const ruleSample = (values, rule1Hits, rule8Hit) => {
    const sample = response();
    sample.groups[0].points = values.map((value, index) => Object.assign(point(700 + index, value, index), { curveTime: `2026-12-30T0${index}:00:00Z` }));
    sample.groups[0].rules = { ...rules,
        rule1: 'Calculated', rule8: 'Calculated',
        rule1Hits: rule1Hits.map(index => ({ resultId: 700 + index, sequence: index + 1, curveTime: `2026-12-30T0${index}:00:00Z`, baselineVersion: 'v1' })),
        rule1HitEnd: rule1Hits.length ? { resultId: 700 + rule1Hits.at(-1), sequence: rule1Hits.at(-1) + 1, curveTime: `2026-12-30T0${rule1Hits.at(-1)}:00:00Z`, baselineVersion: 'v1' } : null,
        rule8Hits: rule8Hit === null ? [] : [{ resultId: 700 + rule8Hit, sequence: rule8Hit + 1, curveTime: `2026-12-30T0${rule8Hit}:00:00Z`, baselineVersion: 'v1' }],
        rule8HitEnd: rule8Hit === null ? null : { resultId: 700 + rule8Hit, sequence: rule8Hit + 1, curveTime: `2026-12-30T0${rule8Hit}:00:00Z`, baselineVersion: 'v1' },
        validPointCount: values.length
    };
    sample.groups[0].validPointCount = values.length;
    sample.groups[0].pts = { ...rules.ptsInfo, sequence: values.length, validPointCount: values.length, resultId: 700 + values.length - 1, curveTime: `2026-12-30T0${values.length - 1}:00:00Z` };
    sample.paging.totalPoints = sample.paging.returnedPoints = values.length;
    return sample;
};
const eightTwelve = await render(ruleSample([8, 8, 8, 8, 12, 12, 12, 12], [], 7));
assert.equal(eightTwelve.document.querySelectorAll('[data-rule="rule1"] .pd-rule-hits li').length, 0, '8x8/12x4 has no Rule 1 hits');
assert.equal(eightTwelve.document.querySelectorAll('[data-rule="rule8"] .pd-rule-hits li').length, 1, '8x8/12x4 has one Rule 8 hit');
assert.equal(eightTwelve.document.querySelector('.pd-rules [data-rule="rule1"] dd').textContent, 'No hits');
const sixFourteen = await render(ruleSample([6, 6, 6, 6, 14, 14, 14, 14], [0, 1, 2, 3, 4, 5, 6, 7], 7));
assert.equal(sixFourteen.document.querySelectorAll('[data-rule="rule1"] .pd-rule-hits li').length, 8, '6x4/14x4 has eight Rule 1 hits');
assert.equal(sixFourteen.document.querySelectorAll('[data-rule="rule8"] .pd-rule-hits li').length, 1, '6x4/14x4 has one Rule 8 hit');

const unknown = response();
unknown.groups[0].controlLine.status = 'FutureStatus';
unknown.groups[0].controlLineSegments[0].controlLine.status = 'FutureStatus';
unknown.groups[0].rules = { ...rules, rule1: 'FutureStatus', rule3: 'FutureStatus', rule8: 'FutureStatus', pts: 'FutureStatus', status: 'FutureStatus', overallStatus: null };
unknown.groups[0].pts = { ...rules.ptsInfo, source: 'FuturePtsSource' };
unknown.groups[0].points[0].result = 'FuturePointResult';
const unknownRendered = await render(unknown);
const unknownPanel = unknownRendered.document.querySelector('.pd-panel');
assert.equal(unknownPanel.querySelector('.pd-baseline').textContent.includes('Unknown'), true, 'unknown control status is conservative');
assert.equal(unknownPanel.querySelectorAll('.pd-plot .pd-line').length, 1, 'unknown control status cannot draw control lines');
assert.ok([...unknownPanel.querySelectorAll('.pd-rules [data-rule] dd')].every(cell => cell.textContent.includes('Unknown')), 'unknown rule enums never become pass');
assert.match(unknownPanel.querySelector('.pd-pts-info [data-field="source"]').textContent, /Unknown/);
assert.match(unknownPanel.querySelector('.pd-card-rules [data-rule="rule3"]').textContent, /Unknown.*Status unknown/);
unknownPanel.querySelector('.pd-review').click();
assert.equal(unknownRendered.document.querySelector('.pd-scroll tbody tr td:nth-child(10)').textContent, 'Unknown', 'unknown point result is conservative');
for (const status of ['NotEnoughData', 'InvalidLimits', 'NotCalculated']) {
    const state = response({ status });
    const rendered = await render(state);
    const panel = rendered.document.querySelector('.pd-panel');
    assert.equal(panel.querySelector('.pd-baseline').title, status, `${status} remains visible`);
    assert.equal(panel.querySelectorAll('.pd-plot .pd-line').length, 1, `${status} never draws control lines`);
    if (status === 'InvalidLimits') {
        const overall = panel.querySelector('.pd-rules [data-rule="status"] dd');
        assert.equal(overall.dataset.status, 'InvalidLimits');
        assert.match(overall.textContent, /Invalid control limits/);
    }
}

const empty = response();
empty.groups[0].points = [point(601, null, 0), point(602, null, 1)];
empty.groups[0].validPointCount = 0;
empty.groups[0].pts = { sequence: null, validPointCount: 0, source: 'LastValidMeasurementOrdinal', status: 'NotEnoughData', resultId: null, curveTime: null, isPlaceholder: true };
empty.groups[0].rules = { ...rules, rule1: 'Calculated', rule3: 'Calculated', rule8: 'Calculated', pts: 'Calculated', status: 'Calculated' };
empty.paging.totalPoints = empty.paging.returnedPoints = 2;
const emptyRendered = await render(empty);
const emptyPanel = emptyRendered.document.querySelector('.pd-panel');
assert.equal(emptyPanel.querySelector('.pd-baseline').title, 'Ready', 'snapshot baseline status is preserved for null values');
assert.ok([...emptyPanel.querySelectorAll('.pd-rules [data-rule] dd')].some(cell => cell.title === 'Pass'), 'snapshot rule status is preserved for null values');
assert.equal(emptyPanel.querySelectorAll('.pd-plot .pd-line').length, 6, 'snapshot control lines are preserved for null values');
assert.equal(emptyPanel.querySelector('.pd-pts-info [data-field="placeholder"]').textContent, 'Yes');
const noData = response();
noData.groups = [];
noData.paging = { page: 1, pageSize: 2000, totalPoints: 0, returnedPoints: 0, hasNextPage: false, truncated: false, nextPage: null };
const noDataRendered = await render(noData);
assert.equal(noDataRendered.document.querySelectorAll('.pd-panel').length, 0, 'empty response has no synthetic chart panel');
assert.equal(noDataRendered.document.querySelectorAll('.pd-empty-month').length, 1, 'empty response has one date-axis shell');
assert.deepEqual([...noDataRendered.document.querySelectorAll('.pd-empty-month svg text')].map(node => node.textContent).filter(Boolean).slice(0, 2),
    ['01', '06'], 'empty December axis starts with the first day');
assert.equal([...noDataRendered.document.querySelectorAll('.pd-empty-month svg text')].at(-1).textContent, '31',
    'empty December axis ends at the real month end');
assert.equal(noDataRendered.document.querySelectorAll('.pd-empty-month .pd-dot').length, 0);
assert.equal(noDataRendered.document.querySelectorAll('.pd-empty-month .pd-rules, .pd-empty-month .pd-pts-info, .pd-empty-month .pd-limits').length, 0);
assert.match(noDataRendered.document.querySelector('#pd-message').textContent, /No matching records/);
assert.equal(noDataRendered.document.querySelector('#pd-report-summary').hidden, false, 'empty response still has a printable query summary');
assert.equal(noDataRendered.document.querySelector('#pd-print-report').disabled, false, 'empty month remains printable');
assert.equal(noDataRendered.document.querySelectorAll('.pd-empty-month .pd-dot').length, 0, 'empty month has no fabricated points');

const emptyMonth = (year, month) => {
    const body = response();
    const key = `${year}-${String(month).padStart(2, '0')}`;
    const next = new Date(Date.UTC(year, month, 1)).toISOString().slice(0, 10);
    body.year = year;
    body.month = month;
    body.date = `${key}-01`;
    body.fromUtc = `${key}-01T00:00:00Z`;
    body.toUtcExclusive = `${next}T00:00:00Z`;
    body.groups = [];
    body.paging = { page: 1, pageSize: 2000, totalPoints: 0, returnedPoints: 0, hasNextPage: false, truncated: false, nextPage: null };
    return body;
};
for (const [year, month, last] of [[2026, 2, '28'], [2028, 2, '29'], [2026, 4, '30'], [2026, 12, '31']]) {
    const key = `${year}-${String(month).padStart(2, '0')}`;
    const rendered = await render(emptyMonth(year, month), {
        setupBefore: window => { window.document.querySelector('[name="month"]').value = key; }
    });
    const labels = [...rendered.document.querySelectorAll('.pd-empty-month svg text')].map(node => node.textContent).filter(Boolean);
    assert.equal(labels[0], '01', `${key} axis starts at 01`);
    assert.equal(labels.at(-1), last, `${key} axis ends at ${last}`);
    assert.equal(rendered.document.querySelectorAll('.pd-empty-month .pd-dot').length, 0, `${key} has no fabricated points`);
}

const siteMonth = response();
siteMonth.timeZoneId = 'Asia/Shanghai';
siteMonth.fromUtc = '2026-11-30T16:00:00Z';
siteMonth.toUtcExclusive = '2026-12-31T16:00:00Z';
siteMonth.groups[0].points[0].curveTime = siteMonth.fromUtc;
siteMonth.groups[0].points[1].curveTime = siteMonth.toUtcExclusive;
const siteRendered = await render(siteMonth, { setupBefore: window => {
    const select = window.document.querySelector('[name="timeZoneId"]');
    select.add(new window.Option('Asia/Shanghai', 'Asia/Shanghai', true, true));
} });
assert.equal(new URL(siteRendered.requests[0].url, 'https://isolated.invalid').searchParams.get('timeZoneId'), 'Asia/Shanghai');
assert.equal(siteRendered.document.querySelectorAll('.pd-dot').length, 1, 'next month starts at site midnight and its point stays off the chart');
assert.match(siteRendered.document.querySelector('.pd-dot title').textContent, /01\/12\/2026.*00:00:00/);
assert.match(siteRendered.document.querySelector('.pd-plot svg').getAttribute('aria-label'), /Asia\/Shanghai/);

const unauthorized = await render(response(), { responseStatus: 401 });
assert.equal(unauthorized.document.querySelector('#pd-login').hidden, false, '401 response exposes sign-in action');
assert.match(unauthorized.document.querySelector('#pd-message').textContent, /Session expired/);

const dropdown = await render(search => productResponse(search.get('productName')), {
    setupBefore: window => {
        window.document.querySelector('#pd-product').value = 'P';
    }
});
const dropdownRequest = new URL(dropdown.requests[0].url, 'https://isolated.invalid');
assert.equal(dropdownRequest.searchParams.get('productName'), 'P', 'dropdown selection is sent to the server');
assert.equal(dropdownRequest.searchParams.has('sn'), false, 'dropdown query omits the SN filter');
assert.equal(dropdown.document.querySelectorAll('.pd-dot').length, 1);
assert.match(dropdown.document.querySelector('.pd-panel h2').textContent, /^P · /);
assert.match(dropdown.document.querySelector('.pd-dot title').textContent, /· P ·/);

const manual = await render(search => productResponse(search.get('productName')), {
    setupBefore: window => {
        window.document.querySelector('#pd-product').value = 'P';
        window.document.querySelector('#pd-product-input').value = 'Q';
    }
});
const manualRequest = new URL(manual.requests[0].url, 'https://isolated.invalid');
assert.equal(manualRequest.searchParams.get('productName'), 'Q', 'manual input takes precedence without changing the dropdown');
assert.equal(manualRequest.searchParams.has('sn'), false, 'manual query omits the SN filter');
assert.equal(manual.document.querySelector('#pd-product').value, 'P');
assert.equal(manual.document.querySelector('#pd-product-input').value, 'Q');
assert.match(manual.document.querySelector('.pd-panel h2').textContent, /^Q · /);
assert.match(manual.document.querySelector('.pd-dot title').textContent, /· Q ·/);

const switched = await render(search => productResponse(search.get('productName')), {
    setupAfter: window => {
        const input = window.document.querySelector('#pd-product-input');
        input.value = 'Q';
        input.dispatchEvent(new window.Event('input', { bubbles: true }));
        const select = window.document.querySelector('#pd-product');
        select.value = 'P';
        select.dispatchEvent(new window.Event('change', { bubbles: true }));
    }
});
const switchedRequest = new URL(switched.requests[0].url, 'https://isolated.invalid');
assert.equal(switchedRequest.searchParams.get('productName'), 'P', 'selecting the dropdown after manual input changes the active source');
assert.equal(switched.document.querySelector('#pd-product-input').value, 'Q', 'changing source retains the manual value');

const capPage = () => {
    const body = productResponse('P');
    body.paging = { page: 1, pageSize: 20000, totalPoints: 20001, returnedPoints: 2, hasNextPage: false, truncated: true, nextPage: null };
    body.groups[0].points = [Object.assign(point(301, 1, 1), { partName: 'P' }), Object.assign(point(302, 2, 2), { partName: 'P' })];
    return body;
};
const capped = await render(search => capPage(Number(search.get('page'))), {
    maxPoints: 3,
    setupBefore: window => {
        window.document.querySelector('#pd-product').value = 'P';
    },
    expectedRequests: 1
});
assert.equal(capped.document.querySelector('#pd-warning').hidden, false, 'page reports the capped result as truncated');
assert.match(capped.document.querySelector('#pd-message').textContent, /2 \/ 20001 points/);

console.log(`PASS ProductDayChart DOM/SVG regression: configured=${configuredPanel.querySelectorAll('.pd-dot').length} points, ` +
    `configured-lines=${configuredSvg.querySelectorAll('.pd-line').length}, no-sigma-lines=${noSigmaPanel.querySelectorAll('.pd-plot .pd-line').length}, ` +
    `unconfigured-lines=${unconfiguredPanel.querySelectorAll('.pd-plot .pd-line').length}, js=${jsPath}`);
