(() => {
    'use strict';

    const byId = id => document.getElementById(id);
    const form = byId('pd-query');
    const product = byId('pd-product');
    const productInput = byId('pd-product-input');
    const fields = form.elements;
    const message = byId('pd-message');
    const initialMessage = message.textContent;
    const results = byId('pd-results');
    const warning = byId('pd-warning');
    const details = byId('pd-details');
    const maxPoints = Number(form.dataset.maxPoints);
    const text = (zh, en) => document.documentElement.lang === 'en-US' ? en : zh;
    const display = value => ['number', 'boolean', 'string'].includes(typeof value) && value !== '' ? String(value) : '—';
    const numeric = value => Number.isFinite(value) ? value : null;
    const validCount = value => Number.isSafeInteger(value) && value >= 0 ? value : null;
    const has = (object, name) => Object.prototype.hasOwnProperty.call(object || {}, name);
    const ownNumeric = (object, name) => has(object, name) ? numeric(object[name]) : null;
    // A UTC field can lose its suffix when read back from SQLite as an unspecified DateTime.
    const timestamp = value => typeof value === 'number' && Number.isFinite(value) ? value :
        typeof value === 'string' ? Date.parse(/(?:Z|[+-]\d\d:\d\d)$/i.test(value) ? value : `${value}Z`) : NaN;
    const statuses = new Map([
        ['NotConfigured', text('未配置', 'Not configured')],
        ['NotCalculated', text('未计算', 'Not calculated')],
        ['NotEnoughData', text('数据不足', 'Not enough data')],
        ['InvalidLimits', text('控制限无效', 'Invalid control limits')],
        ['Truncated', text('数据已截断', 'Truncated')],
        ['Ready', text('就绪', 'Ready')],
        ['Calculated', text('已计算', 'Calculated')],
        ['Triggered', text('已触发', 'Triggered')],
        ['Pass', text('通过', 'Pass')]
    ]);
    const statusText = status => statuses.get(status) || text('未知', 'Unknown');
    const statusTitle = status => statuses.has(status) ? status : (status === null || status === undefined || status === '' ? 'Unknown' : `${text('未知', 'Unknown')} (${display(status)})`);
    const knownStatus = status => statuses.has(status);
    const safeStatus = (status, fallback) => knownStatus(status) ? status : fallback;
    const ruleDefinitions = Object.freeze({
        rule1: Object.freeze({
            label: 'Rule 1', minimum: 1,
            condition: text('单点严格超出 ±3σ', 'A single point strictly beyond ±3σ')
        }),
        rule3: Object.freeze({
            label: 'Rule 3', minimum: 6,
            condition: text('连续 6 个有效点严格单调', 'Six consecutive valid points, strictly monotonic')
        }),
        rule8: Object.freeze({
            label: 'Rule 8', minimum: 8,
            condition: text('连续 8 个有效点严格位于 ±1σ 区间外，同侧点也计入',
                'Eight consecutive valid points strictly outside the ±1σ band; points on the same side also count')
        })
    });
    const ruleKeys = Object.freeze(Object.keys(ruleDefinitions));
    const overallStatuses = new Set(['Triggered', 'NotEnoughData', 'Pass']);
    const sourceText = source => source === 'LastValidMeasurementOrdinal'
        ? source : (source === null || source === undefined || source === '' ? text('未知', 'Unknown') : text('未知', 'Unknown'));
    const lines = [
        ['value', 'Value'], ['cl', 'CL'], ['ucl', 'UCL'], ['lcl', 'LCL'],
        ['upper1Sigma', 'Upper 1σ'], ['lower1Sigma', 'Lower 1σ'],
        ['upper2Sigma', 'Upper 2σ'], ['lower2Sigma', 'Lower 2σ']
    ];
    // Keep the visual contract in one place. The same attributes are applied to
    // legend swatches and chart lines, so a class/index change cannot recolor
    // only one of them. Sigma bands are accepted only when a response
    // explicitly supplies the corresponding values.
    const lineColors = Object.freeze({
        value: '#105bc4', cl: '#218136', ucl: '#ce263a', lcl: '#ce263a',
        upper1Sigma: '#c05a03', lower1Sigma: '#c05a03',
        upper2Sigma: '#7b4ab8', lower2Sigma: '#7b4ab8'
    });
    const lineAttributes = key => ({ class: `pd-line pd-${key}`, stroke: lineColors[key] });
    const pointResults = new Set(['NotTested', 'Pass', 'Fail', 'Expired', 'Exempt']);

    // Product snapshots are server-side filters. The remaining selectors apply
    // to the returned groups only. SN remains point/detail data and is never a
    // query field for the month board.
    const queryFields = ['timeZoneId', 'tester', 'productName'];
    const monthField = fields.month || null;
    const legacyDateField = fields.date || null;
    const validPeriod = (year, month) => {
        const y = Number(year), m = Number(month);
        return Number.isInteger(y) && y >= 1 && y <= 9999 && Number.isInteger(m) && m >= 1 && m <= 12
            ? { year: String(y).padStart(4, '0'), month: String(m).padStart(2, '0') } : null;
    };
    const periodFromValue = value => {
        const match = /^(\d{4})-(\d{2})(?:-(\d{2}))?$/.exec(String(value || '').trim());
        return match ? validPeriod(match[1], match[2]) : null;
    };
    const selectedPeriod = () => periodFromValue(monthField?.value) || periodFromValue(legacyDateField?.value);
    const periodFromBody = body => {
        const direct = validPeriod(body?.year, body?.month);
        return direct || periodFromValue(body?.date);
    };
    const periodKey = period => period ? `${period.year}-${period.month}` : '';
    let productSource = productInput?.value.trim() ? 'manual' : 'select';
    function productQueryValue() {
        const manual = productInput?.value.trim() || '';
        const selected = product?.value.trim() || '';
        if (productSource === 'manual' && manual) return manual;
        if (productSource === 'select' && selected) return selected;
        return manual || selected;
    }
    function queryString() {
        const query = new URLSearchParams({ pageSize: form.dataset.pageSize, maxPoints });
        for (const name of queryFields) {
            const control = fields[name];
            if (!control) continue;
            const value = control.value.trim();
            if (value) query.set(name, value);
        }
        const period = selectedPeriod();
        if (monthField) {
            if (period) {
                query.set('year', period.year);
                query.set('month', period.month);
            } else {
                query.delete('year');
                query.delete('month');
            }
        } else if (legacyDateField) {
            query.set('date', legacyDateField.value.trim());
            query.delete('year');
            query.delete('month');
        }
        const selectedProduct = productQueryValue();
        if (selectedProduct) query.set('productName', selectedProduct);
        else query.delete('productName');
        return query;
    }

    const positiveId = value => Number.isSafeInteger(value) && value > 0;
    function testDetailsUrl(testId, resultId) {
        if (!positiveId(testId) || !form.dataset.test) return null;
        const url = new URL(form.dataset.test, location.href);
        if (url.origin !== location.origin || !['http:', 'https:'].includes(url.protocol)) return null;
        url.search = new URLSearchParams({ id: testId });
        if (positiveId(resultId)) {
            url.searchParams.set('resultId', resultId);
            url.hash = `result-${resultId}`;
        }
        return url.pathname + url.search + url.hash;
    }

    function adaptPoint(p) {
        const sn = p.serialNumberStatus === 'Present' && p.productSerialNumber ? p.productSerialNumber : null;
        return {
            id: p.resultId, testId: p.testId, testNo: p.testNo, part: p.partName,
            sn, snStatus: p.serialNumberStatus,
            machine: p.machineName, site: p.siteName, nest: p.testNest,
            temperature: p.temperature, parameter: p.parameter, unit: p.unit,
            time: timestamp(p.curveTime), utc: p.curveTime, received: p.receivedAt, source: p.timeSource,
            value: numeric(p.value), target: numeric(p.target), lower: numeric(p.lower), upper: numeric(p.upper),
            result: pointResults.has(p.result) ? p.result : 'Unknown',
            review: testDetailsUrl(p.testId, p.resultId)
        };
    }

    const lineIdentity = line => JSON.stringify([
        line?.matchKey ?? null, line?.version ?? null,
        line?.effectiveFromUtc ?? null, line?.effectiveToUtc ?? null
    ]);
    const lineShape = line => line && typeof line === 'object' ? line : { status: 'NotConfigured' };
    const controlSegments = (group, body, points = []) => {
        const supplied = Array.isArray(group?.controlLineSegments)
            ? group.controlLineSegments.filter(segment => segment && typeof segment === 'object' && segment.controlLine)
            : [];
        if (supplied.length) return supplied.map(segment => ({
            fromUtc: segment.fromUtc ?? null,
            toUtcExclusive: segment.toUtcExclusive ?? null,
            controlLine: lineShape(segment.controlLine)
        }));
        const line = lineShape(group?.controlLine);
        const firstTime = points.map(point => timestamp(point?.curveTime)).find(Number.isFinite);
        return [{
            fromUtc: line.effectiveFromUtc ?? (Number.isFinite(firstTime) ? new Date(firstTime).toISOString() : body.fromUtc),
            toUtcExclusive: line.effectiveToUtc ?? null,
            controlLine: line
        }];
    };
    const mergeSegments = (current, incoming) => {
        const combined = [...(Array.isArray(current) ? current : [])];
        for (const segment of Array.isArray(incoming) ? incoming : []) {
            const duplicate = combined.some(item => item.fromUtc === segment.fromUtc &&
                item.toUtcExclusive === segment.toUtcExclusive && lineIdentity(item.controlLine) === lineIdentity(segment.controlLine) &&
                JSON.stringify(item.controlLine) === JSON.stringify(segment.controlLine));
            if (!duplicate) combined.push(segment);
        }
        return combined;
    };

    // Paging happens before grouping in ProductDayChartQuery. Append in server order, even at equal times.
    function appendPage(day, body, query) {
        const period = periodFromBody(body);
        const periodQuery = validPeriod(query.get('year'), query.get('month')) || periodFromValue(query.get('date'));
        const timeZoneId = body?.timeZoneId ?? body?.siteTimeZoneId ?? body?.siteTimeZone ?? '';
        const { fromUtc, toUtcExclusive, groups, paging } = body;
        const start = timestamp(fromUtc), end = timestamp(toUtcExclusive);
        if (!period || !periodQuery || periodKey(period) !== periodKey(periodQuery) || !Array.isArray(groups) ||
            !(end > start) || !timeZoneId || !paging || paging.page !== Number(query.get('page')) ||
            (body.productName ?? '') !== (query.get('productName') ?? '') ||
            !Number.isSafeInteger(paging.totalPoints) || paging.totalPoints < 0) throw new Error('Invalid chart page');
        if (!day) {
            day = { year: period.year, month: period.month, period: periodKey(period), date: periodKey(period),
                zone: timeZoneId, start, end, total: paging.totalPoints, loaded: 0, panels: new Map(), ids: new Set() };
        } else if (day.start !== start || day.end !== end || day.zone !== timeZoneId || day.total !== paging.totalPoints ||
            day.period !== periodKey(period)) {
            throw new Error('Chart changed between pages');
        }
        let count = 0;
        for (const group of groups) {
            const points = Array.isArray(group.points) ? group.points : [];
            const controlLine = lineShape(group.controlLine);
            const rules = group.rules && typeof group.rules === 'object' ? group.rules : {};
            const groupProduct = group.productName ?? body.productName ?? '';
            const segments = controlSegments(group, body, points);
            const pts = group.pts ?? rules.ptsInfo;
            const validPointCount = validCount(group.validPointCount) ?? validCount(pts?.validPointCount) ?? validCount(rules.validPointCount);
            const { machineName, siteName, testNest, temperature, parameter, unit } = group;
            // Product is part of the query identity even when the server has
            // already filtered the points. Keeping it in the key prevents a
            // stale response from ever being appended to another product.
            const key = JSON.stringify([groupProduct, machineName, siteName, testNest, temperature, parameter, unit]);
            let panel = day.panels.get(key);
            if (!panel) {
                panel = {
                    product: groupProduct, machineName, siteName, position: testNest || text('未记录载台', 'No nest recorded'),
                    nestKey: JSON.stringify([machineName, siteName, testNest]), temperature: display(temperature),
                    parameter, unit, baseline: controlLine, control: rules, segments, pts, validPointCount, points: []
                };
                day.panels.set(key, panel);
            } else {
                // Providers evaluate one page at a time. Do not pick a winner when summaries disagree.
                panel.paged = true;
                if (JSON.stringify(panel.baseline) !== JSON.stringify(controlLine)) panel.baseline = null;
                if (JSON.stringify(panel.control) !== JSON.stringify(rules)) panel.control = null;
                panel.segments = mergeSegments(panel.segments, segments);
                if (JSON.stringify(panel.pts) !== JSON.stringify(pts)) panel.pts = null;
                if (panel.validPointCount !== validPointCount) panel.validPointCount = null;
            }
            for (const point of points) {
                count++;
                if (day.loaded >= maxPoints) continue;
                if (day.ids.has(point.resultId)) throw new Error('Overlapping chart pages');
                day.ids.add(point.resultId);
                panel.points.push(adaptPoint(point));
                day.loaded++;
            }
        }
        if (count !== paging.returnedPoints || day.loaded > day.total) throw new Error('Inconsistent chart counts');
        day.pages = paging.page;
        // truncated is totalPoints > pageSize, so it can still be true on the last complete page.
        day.partial = day.loaded < day.total || paging.hasNextPage || (paging.truncated && day.pages === 1);
        day.next = paging.hasNextPage && paging.nextPage === paging.page + 1 && count > 0 && day.loaded < maxPoints
            ? paging.nextPage : null;
        return day;
    }

    const lineLimits = line => {
        const canonical = has(line, 'cl') || has(line, 'ucl') || has(line, 'lcl') || has(line, 'sigma');
        return {
            cl: canonical ? ownNumeric(line, 'cl') : ownNumeric(line, 'target'),
            ucl: canonical ? ownNumeric(line, 'ucl') : ownNumeric(line, 'upper'),
            lcl: canonical ? ownNumeric(line, 'lcl') : ownNumeric(line, 'lower'),
            sigma: ownNumeric(line, 'sigma'),
            upper1Sigma: ownNumeric(line, 'upper1Sigma'),
            lower1Sigma: ownNumeric(line, 'lower1Sigma'),
            upper2Sigma: ownNumeric(line, 'upper2Sigma'),
            lower2Sigma: ownNumeric(line, 'lower2Sigma')
        };
    };
    const normalizedLine = line => {
        const source = lineShape(line);
        return { ...source, status: safeStatus(source.status, 'Unknown'), limits: lineLimits(source) };
    };
    const hasRuleItemLimits = line => line?.source === 'RuleItem' &&
        ['cl', 'ucl', 'lcl', 'sigma', 'upper1Sigma', 'lower1Sigma', 'upper2Sigma', 'lower2Sigma']
            .some(key => numeric(line?.[key]) !== null);
    const isReadyLine = line => ['Ready', 'Calculated'].includes(line?.status) ||
        (hasRuleItemLimits(line) && !['NotConfigured', 'NotEnoughData', 'InvalidLimits', 'NotCalculated'].includes(line?.status));
    const traceableLine = line => hasRuleItemLimits(line) || (typeof line?.version === 'string' && line.version.length > 0 &&
        typeof line?.source === 'string' && line.source.length > 0 && !!line?.effectiveFromUtc);
    const noLineValues = line => ({ ...line, limits: {
        cl: null, ucl: null, lcl: null, sigma: null, upper1Sigma: null, lower1Sigma: null,
        upper2Sigma: null, lower2Sigma: null
    } });
    const ruleStatus = value => value && typeof value === 'object' ? value.status : value;
    const overallStatus = value => overallStatuses.has(value) ? value : null;
    const normalizedRules = rules => {
        const source = rules && typeof rules === 'object' ? rules : {};
        const result = { ...source };
        for (const key of ['rule1', 'rule3', 'rule8', 'pts', 'status']) result[key] = safeStatus(ruleStatus(source[key]), 'Unknown');
        result.overallStatus = overallStatus(source.overallStatus);
        return result;
    };
    const normalizedPts = pts => pts && typeof pts === 'object' ? {
        ...pts,
        status: safeStatus(pts.status, 'Unknown'),
        source: pts.source === 'LastValidMeasurementOrdinal' ? pts.source : 'Unknown'
    } : null;

    const inPeriod = (value, day) => {
        const source = value && typeof value === 'object' && has(value, 'time') ? value.time : value;
        const time = timestamp(source);
        return Number.isFinite(time) && time >= day.start && time < day.end;
    };
    const clipRule = (rules, day) => {
        const source = rules && typeof rules === 'object' ? rules : {};
        const result = { ...source };
        for (const key of ruleKeys) {
            const hitsKey = `${key}Hits`;
            if (Array.isArray(source[hitsKey])) result[hitsKey] = source[hitsKey].filter(hit => inPeriod(hit?.curveTime, day));
            const endKey = `${key}HitEnd`;
            if (source[endKey] && !inPeriod(source[endKey].curveTime, day)) result[endKey] = null;
        }
        return result;
    };

    function visiblePanel(group, day) {
        // A month response may carry context points for a cross-month rule
        // calculation. They belong to the service result but never to this
        // month's chart or read-only detail table.
        const points = (Array.isArray(group.points) ? group.points : []).filter(point => inPeriod(point, day))
            .map((point, index) => ({ point, index }))
            .sort((a, b) => (a.point.time - b.point.time) || (a.index - b.index))
            .map(({ point }) => point);
        if (!points.length) return null;
        let baseline = normalizedLine(group.baseline);
        let control = normalizedRules(clipRule(group.control, day));
        let segments = (Array.isArray(group.segments) ? group.segments : []).map(segment => ({
            ...segment, controlLine: normalizedLine(segment.controlLine)
        }));
        const suppliedValid = validCount(group.validPointCount);
        const allEmpty = points.length > 0 && points.every(point => point.value === null);
        const valid = suppliedValid;
        const traceable = traceableLine(baseline) || segments.some(segment => traceableLine(segment.controlLine));
        if (allEmpty && traceable) {
            baseline = noLineValues({ ...baseline, status: 'NotEnoughData', message: baseline.message || text('所有测量值均缺失，无法计算控制图。', 'All measurements are missing; the control chart cannot be calculated.') });
            segments = segments.map(segment => ({ ...segment, controlLine: noLineValues({
                ...segment.controlLine, status: 'NotEnoughData', message: segment.controlLine.message || baseline.message
            }) }));
            control = { ...control, rule1: 'NotEnoughData', rule3: 'NotEnoughData', rule8: 'NotEnoughData', pts: 'NotEnoughData', status: 'NotEnoughData', overallStatus: 'NotEnoughData' };
        }
        const pts = normalizedPts(group.pts || group.control?.ptsInfo);
        return {
            ...group, points, subset: false, baseline, control, segments, pts,
            limits: isReadyLine(baseline) ? baseline.limits : {
                cl: null, ucl: null, lcl: null, sigma: null, upper1Sigma: null, lower1Sigma: null,
                upper2Sigma: null, lower2Sigma: null
            },
            valid
        };
    }

    function siteClock(zone) {
        const option = [...fields.timeZoneId.options].find(o => o.value === zone);
        const format = { timeZone: option?.dataset.iana || zone, hour: '2-digit', minute: '2-digit', hourCycle: 'h23' };
        try {
            if (!zone) throw new RangeError();
            new Intl.DateTimeFormat('en-GB', format);
        } catch {
            // Some browsers cannot format Windows time zone IDs. Label the UTC fallback explicitly.
            format.timeZone = 'UTC';
        }
        const short = new Intl.DateTimeFormat('en-GB', { ...format, day: '2-digit' });
        const full = new Intl.DateTimeFormat('en-GB', {
            ...format, year: 'numeric', month: '2-digit', day: '2-digit', second: '2-digit'
        });
        return {
            zone: format.timeZone,
            tick: ms => short.format(ms),
            time: ms => Number.isFinite(ms) ? full.format(ms) : '—'
        };
    }

    const all = fields.temperature.options[0].text;
    function choices(select, entries, previous) {
        select.replaceChildren(new Option(all, ''));
        for (const [value, label] of entries) select.add(new Option(label, value, false, value === previous?.value));
        // A refresh of the same query must not silently broaden an active snapshot filter.
        if (previous?.value && !select.value) select.add(new Option(previous.text, previous.value, false, true));
        select.disabled = select.options.length === 1;
    }

    function refreshTemperatures(groups, previous) {
        const values = new Set(groups.filter(g => !fields.testNest.value || g.nestKey === fields.testNest.value).map(g => g.temperature));
        choices(fields.temperature, [...values].sort((a, b) => Number(a) - Number(b)).map(t => [t, `${t} °C`]), previous);
    }

    const parameters = form.querySelector('.pd-parameters');
    const defaults = new Set([...fields.namedItem('item')].map(input => input.value));
    function refreshChoices(groups, previous = {}) {
        choices(fields.testNest, new Map(groups.map(g => [g.nestKey, `${g.position} · ${g.machineName} · ${g.siteName}`])), previous.nest);
        refreshTemperatures(groups, previous.temperature);
        parameters.querySelectorAll('[data-extra]').forEach(node => node.remove());
        const items = new Set(groups.map(g => g.parameter));
        if (previous.item) items.add(previous.item);
        for (const item of items) {
            if (!item || defaults.has(item)) continue;
            const input = document.createElement('input'), label = document.createElement('label');
            input.type = 'radio'; input.name = 'item'; input.value = item; input.className = 'btn-check';
            input.id = label.htmlFor = `pd-extra-${parameters.childElementCount}`;
            label.className = 'btn'; label.textContent = item;
            input.dataset.extra = label.dataset.extra = '';
            parameters.append(input, label);
        }
        if (previous.item) fields.namedItem('item').value = previous.item;
        if (!parameters.querySelector(':checked')) byId('pd-all').checked = true;
    }

    function svgElement(tag, attributes = {}, label) {
        const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
        for (const [name, value] of Object.entries(attributes)) node.setAttribute(name, value);
        if (label !== undefined) node.textContent = label;
        return node;
    }

    function legendFor(host, visibleLines) {
        for (const [key, label] of visibleLines) {
            const entry = document.createElement('span');
            const swatch = svgElement('svg', { 'aria-hidden': true });
            swatch.append(svgElement('line', { ...lineAttributes(key), x1: 0, x2: 24, y1: 5, y2: 5 }));
            entry.append(swatch, label);
            host.append(entry);
        }
    }

    const serial = point => point.sn || (point.snStatus === 'Unavailable'
        ? text('旧记录未留存', 'Unavailable (legacy)') : text('缺失', 'Missing'));
    const sameSnapshot = (a, b) => a.part === b.part && a.sn === b.sn && a.snStatus === b.snStatus &&
        a.machine === b.machine && a.site === b.site && a.nest === b.nest &&
        a.temperature === b.temperature && a.parameter === b.parameter && a.unit === b.unit;
    const reading = (point, panel, clock) => [
        clock.time(point.time), point.value === null ? text('缺值', 'Missing') : `${point.value} ${panel.unit}`,
        display(point.part), `SN: ${serial(point)}`
    ].join(' · ');
    const daysInMonth = (year, month) => new Date(Date.UTC(Number(year), Number(month), 0)).getUTCDate();
    const monthTick = (day, index, steps) => {
        const count = daysInMonth(day.year, day.month);
        const value = index === steps ? count : 1 + Math.round((count - 1) * index / steps);
        return String(Math.max(1, Math.min(count, value))).padStart(2, '0');
    };
    function drawMonthAxis(svg, day, clock, left, right, top, bottom, height) {
        const steps = right - left < 220 ? 2 : right - left < 380 ? 4 : 6;
        for (let i = 0; i <= steps; i++) {
            const time = day.start + (day.end - day.start) * i / steps;
            const col = left + (time - day.start) / (day.end - day.start) * (right - left);
            const tick = monthTick(day, i, steps);
            svg.append(svgElement('line', { x1: col, x2: col, y1: top, y2: bottom, class: 'pd-grid' }),
                svgElement('text', { x: col, y: height - 5, 'text-anchor': 'middle' }, tick));
        }
    }

    function drawChart(card, panel, day, clock) {
        const { points } = panel;
        const plot = card.querySelector('.pd-plot');
        const back = card.querySelector('.pd-back'), forward = card.querySelector('.pd-forward');
        const pointDetails = card.querySelector('.pd-point-details');
        const rawSegments = Array.isArray(panel.segments) && panel.segments.length ? panel.segments : [{
            fromUtc: day.start, toUtcExclusive: day.end, controlLine: panel.baseline
        }];
        const parsedSegments = rawSegments.map((segment, index) => ({
            ...segment, index,
            from: typeof segment.fromUtc === 'number' ? segment.fromUtc : timestamp(segment.fromUtc),
            explicitTo: segment.toUtcExclusive === null || segment.toUtcExclusive === undefined
                ? null : (typeof segment.toUtcExclusive === 'number' ? segment.toUtcExclusive : timestamp(segment.toUtcExclusive))
        }));
        const segmentViews = parsedSegments.map((segment, index) => {
            const nextFrom = parsedSegments[index + 1]?.from;
            const to = Number.isFinite(segment.explicitTo) ? segment.explicitTo : Number.isFinite(nextFrom) ? nextFrom : day.end;
            return { ...segment, to, line: segment.controlLine || { status: 'Unknown' }, limits: segment.controlLine?.limits || lineLimits(segment.controlLine) };
        });
        const segmentFor = time => segmentViews.find(segment => Number.isFinite(segment.from) && Number.isFinite(segment.to) &&
            time >= segment.from && time < segment.to);
        const lineValue = (segment, key) => isReadyLine(segment.line) ? numeric(segment.limits[key]) : null;
        const visibleLines = lines.filter(([key]) => key === 'value' || segmentViews.some(segment => lineValue(segment, key) !== null));
        legendFor(card.querySelector('.pd-legend'), visibleLines);
        if (!points.length) {
            card.querySelector('.pd-inspect').hidden = true;
            plot.textContent = text('此序列没有测量记录。', 'No measurements for this series.');
            return;
        }
        let low = Infinity, high = -Infinity;
        function include(value) {
            if (value === null) return;
            low = Math.min(low, value);
            high = Math.max(high, value);
        }
        segmentViews.forEach(segment => Object.values(segment.limits).forEach(include));
        points.forEach(point => include(point.value));
        const hasValues = Number.isFinite(low);
        if (!hasValues) low = high = 0;
        const margin = (high - low) * .12 || Math.abs(low) * .05 || 1;
        const span = high - low + margin * 2;
        const decimals = Math.max(0, Math.min(12, 2 - Math.floor(Math.log10(span))));
        const ticks = Array.from({ length: 5 }, (_, i) => {
            const value = high + margin - span * i / 4;
            const label = value.toFixed(decimals);
            return label.length > 10 ? value.toExponential(3) : label;
        });
        const svg = svgElement('svg', { role: 'img', 'aria-label': `${panel.parameter} · ${panel.unit} · ${day.date} · ${clock.zone}` });
        const cursor = svgElement('circle', { class: 'pd-selected', r: 6, 'pointer-events': 'none' });
        const markers = [];
        let active = 0;
        function inspect(index) {
            active = Math.max(0, Math.min(points.length - 1, index));
            const marker = markers[active];
            cursor.setAttribute('visibility', marker ? 'visible' : 'hidden');
            if (marker) {
                cursor.setAttribute('cx', marker.x);
                cursor.setAttribute('cy', marker.y);
            }
            back.disabled = active === 0;
            forward.disabled = active === points.length - 1;
            card.querySelector('output').textContent = `${active + 1} / ${points.length} · ${reading(points[active], panel, clock)}`;
            const href = points[active].review;
            pointDetails.hidden = !href;
            if (href) pointDetails.href = href;
            else pointDetails.removeAttribute('href');
        }
        back.addEventListener('click', () => inspect(active - 1));
        forward.addEventListener('click', () => inspect(active + 1));
        card.querySelector('.pd-inspect').addEventListener('keydown', event => {
            if (!['ArrowLeft', 'ArrowRight'].includes(event.key)) return;
            event.preventDefault();
            const next = active + (event.key === 'ArrowLeft' ? -1 : 1);
            inspect(next);
            if (event.target.disabled) (active === 0 ? forward : back).focus();
        });
        svg.addEventListener('pointerover', event => {
            const index = event.target.closest('[data-index]')?.dataset.index;
            if (index !== undefined) inspect(Number(index));
        });
        svg.addEventListener('click', event => {
            const index = event.target.closest('[data-index]')?.dataset.index;
            if (index === undefined) return;
            inspect(Number(index));
            if (!pointDetails.hidden) pointDetails.click();
        });
        plot.append(svg);

        function render(width, height) {
            const left = Math.max(...ticks.map(label => label.length)) * 7 + 10;
            const right = width - 20, top = 10, bottom = height - 25;
            const x = time => left + (time - day.start) / (day.end - day.start) * (right - left);
            const y = value => top + (high + margin - value) / span * (bottom - top);
            svg.replaceChildren();
            ticks.forEach((tick, i) => {
                const row = top + (bottom - top) * i / 4;
                svg.append(svgElement('line', { x1: left, x2: right, y1: row, y2: row, class: 'pd-grid' }));
                if (hasValues) svg.append(svgElement('text', { x: left - 7, y: row + 4, 'text-anchor': 'end' }, tick));
            });
            drawMonthAxis(svg, day, clock, left, right, top, bottom, height);
            for (const segment of segmentViews) {
                const from = Math.max(day.start, segment.from), to = Math.min(day.end, segment.to);
                if (!(to > from)) continue;
                for (const [key, label] of visibleLines.slice(1)) {
                    const value = lineValue(segment, key);
                    if (value === null) continue;
                    const line = svgElement('line', { ...lineAttributes(key), 'data-segment-index': segment.index,
                        x1: x(from), x2: x(to), y1: y(value), y2: y(value) });
                    const source = segment.line;
                    const period = `${display(source.effectiveFromUtc)} → ${display(source.effectiveToUtc)}`;
                    line.append(svgElement('title', {}, `${label}: ${value} · ${text('版本', 'Version')}: ${display(source.version)} · ${text('生效期', 'Effective')}: ${period} · ${text('来源', 'Source')}: ${display(source.source)}`));
                    svg.append(line);
                }
            }
            const paths = segmentViews.map(segment => ({ segment, move: true, commands: [] }));
            const dots = document.createDocumentFragment();
            points.forEach((point, index) => {
                if (!(point.time >= day.start && point.time < day.end)) {
                    paths.forEach(path => path.move = true);
                    return;
                }
                const segment = segmentFor(point.time);
                const col = x(point.time), row = point.value === null ? bottom : y(point.value);
                markers[index] = { x: col, y: row };
                let dot;
                if (point.value === null) {
                    if (segment) paths[segment.index].move = true;
                    else paths.forEach(path => path.move = true);
                    dot = svgElement('line', { x1: col, x2: col, y1: bottom - 4, y2: bottom + 4, class: 'pd-gap' });
                } else {
                    const path = segment ? paths[segment.index] : null;
                    const previous = points[index - 1];
                    const previousSegment = previous && Number.isFinite(previous.time) ? segmentFor(previous.time) : null;
                    const joins = path && !path.move && previous && previous.value !== null && previousSegment?.index === segment.index && sameSnapshot(previous, point);
                    if (path) {
                        path.commands.push(`${joins ? 'L' : 'M'}${col},${row}`);
                        path.move = false;
                    }
                    dot = svgElement('circle', { cx: col, cy: row, r: 3.6, class: 'pd-dot' });
                }
                dot.dataset.index = index;
                if (point.review) dot.classList.add('pd-point-link');
                dot.append(svgElement('title', {}, reading(point, panel, clock)));
                dots.append(dot);
            });
            for (const path of paths) svg.append(svgElement('path', { ...lineAttributes('value'), 'data-segment-index': path.segment.index, d: path.commands.join(' ') }));
            svg.append(dots, cursor);
            inspect(active);
        }
        const observer = new ResizeObserver(([entry]) => render(entry.contentRect.width, entry.contentRect.height));
        observer.observe(plot);
        observers.push(observer);
    }

    function emptyMonthFor(day, clock) {
        const card = document.createElement('section');
        card.className = 'pd-card pd-empty-month';
        card.setAttribute('aria-label', text('所选月份无数据', 'No data for the selected month'));
        const title = document.createElement('h2');
        title.textContent = `${day.period} · ${clock.zone}`;
        const note = document.createElement('p');
        note.className = 'pd-empty-message';
        note.textContent = text('所选月份没有符合条件的记录。', 'No matching records for this month.');
        const plot = document.createElement('div');
        plot.className = 'pd-plot';
        const svg = svgElement('svg', {
            role: 'img', 'aria-label': `${day.period} · ${clock.zone} · ${text('无数据日期轴', 'No-data date axis')}`
        });
        plot.append(svg);
        card.append(title, note, plot);
        function render(width, height) {
            const left = 20, right = Math.max(left + 1, width - 20), top = 10, bottom = height - 25;
            svg.replaceChildren();
            svg.append(svgElement('line', { x1: left, x2: right, y1: bottom, y2: bottom, class: 'pd-grid' }));
            drawMonthAxis(svg, day, clock, left, right, top, bottom, height);
        }
        const observer = new ResizeObserver(([entry]) => {
            const width = entry.contentRect.width || 640;
            const height = entry.contentRect.height || 208;
            svg.setAttribute('viewBox', `0 0 ${width} ${height}`);
            render(width, height);
        });
        observer.observe(plot);
        observers.push(observer);
        return card;
    }

    const ruleHitText = hit => `${text('结果', 'Result')} ${display(hit?.resultId)} · #${display(hit?.sequence)} · ${display(hit?.curveTime)} · ${text('版本', 'Version')}: ${display(hit?.baselineVersion)}`;
    const ruleHits = (control, key) => {
        if (!control || !ruleDefinitions[key]) return [];
        const hits = Array.isArray(control[`${key}Hits`]) ? control[`${key}Hits`] : [];
        if (hits.length) return hits.map(hit => ({ hit, end: false }));
        const hitEnd = control[`${key}HitEnd`];
        return hitEnd ? [{ hit: hitEnd, end: true }] : [];
    };
    const ruleCoverage = (control, key) => {
        if (!control) return null;
        const title = key[0].toUpperCase() + key.slice(1);
        const map = control.coverage && typeof control.coverage === 'object' ? control.coverage :
            control.ruleCoverage && typeof control.ruleCoverage === 'object' ? control.ruleCoverage : null;
        const raw = control[`${key}Coverage`] ?? control[`${key}Covered`] ?? control[`${key}CoverageCount`] ??
            map?.[key] ?? map?.[title];
        if (raw === null || raw === undefined || raw === '') return null;
        if (typeof raw !== 'object') return display(raw);
        const covered = raw.covered ?? raw.valid ?? raw.evaluated ?? raw.count;
        const total = raw.total ?? raw.available ?? raw.points;
        if (covered !== undefined && total !== undefined) return `${display(covered)} / ${display(total)}`;
        return display(raw.value ?? raw.status);
    };
    const overallStatusFor = control => overallStatuses.has(control?.overallStatus)
        ? control.overallStatus : (control?.status && control.status !== 'Unknown' ? control.status : 'Unknown');
    const coverageText = (control, key) => `${text('覆盖', 'Coverage')}: ${ruleCoverage(control, key) ?? '—'}`;
    const ruleCondition = (key, status, panel) => {
        const definition = ruleDefinitions[key];
        if (!definition) return '';
        const condition = definition.condition;
        if (status === 'NotEnoughData') {
            const total = panel.validPointCount;
            return `${condition} · ${text('样本不足，无法计算。', 'Insufficient samples; cannot calculate.')}` +
                (total == null ? '' : ` ${text(`有效点总数：${total}。`, `Total valid points: ${total}.`)}`);
        }
        if (status === 'NotConfigured') return `${condition} · ${text('未配置，无法计算。', 'Not configured; cannot calculate.')}`;
        if (status === 'NotCalculated') return `${condition} · ${text('尚未计算，不能判定。', 'Not calculated; cannot determine.')}`;
        if (status === 'InvalidLimits') return `${condition} · ${text('控制限无效，无法计算。', 'Invalid control limits; cannot calculate.')}`;
        if (status === 'Unknown') return `${condition} · ${text('状态未知，不能判定。', 'Status unknown; cannot determine.')}`;
        return condition;
    };
    const ruleFinding = (key, status, panel) => {
        const definition = ruleDefinitions[key];
        const hits = ruleHits(panel.control, key);
        const condition = ruleCondition(key, status, panel);
        const coverage = coverageText(panel.control, key);
        if (hits.length) {
            const details = hits.map(({ hit, end }) => `${end ? text('命中结束', 'Hit end') + ': ' : ''}${ruleHitText(hit)}`).join('; ');
            return `${definition.label}: ${statusText(status)} · ${text('命中', 'Hit')}: ${details} · ${coverage} · ${condition}`;
        }
        if (status === 'Calculated') {
            return `${definition.label}: ${statusText(status)} · ${text('无命中', 'No hits')} · ${coverage} · ${condition}`;
        }
        return `${definition.label}: ${statusText(status)} · ${coverage} · ${condition}`;
    };
    const englishChartMessages = new Map([
        ['部分规则缺少连续的有效日内点位', 'Some rules lack consecutive valid points for the selected month.'],
        ['未显示为通过', 'No pass is reported.'],
        ['日内存在多个控制图基线版本', 'There are multiple baseline versions for the selected month.'],
        ['规则窗口已按版本切断', 'Rule windows break at baseline version changes.'],
        ['未配置可追溯控制图基线', 'No traceable control-chart baseline is configured.'],
        ['规则未计算', 'Rules were not calculated.'],
        ['控制图基线无效', 'The control-chart baseline is invalid.'],
        ['规则未判定', 'The rule outcome was not determined.'],
        ['控制图基线暂不可计算规则', 'The control-chart baseline cannot currently be used to calculate rules.'],
        ['规则服务尚未配置', 'The rule service is not configured.'],
        ['未计算', 'Calculation was not performed.'],
        ['日内至少一个控制图基线无效', 'At least one baseline for the selected month is invalid.'],
        ['不能显示正常控制线', 'Control lines cannot be shown as valid.'],
        ['日内至少一个控制图基线未配置', 'At least one baseline for the selected month is not configured.'],
        ['日内至少一个控制图基线样本不足', 'At least one baseline for the selected month has insufficient samples.'],
        ['未配置控制图基线', 'No control-chart baseline is configured.'],
        ['未找到与产品、Tester、载台、温度、参数、单位和生效范围完全匹配的控制图基线',
            'No baseline matches the product, tester, nest, temperature, parameter, unit and effective period.'],
        ['控制图基线存在生效范围冲突', 'Baseline effective periods overlap.'],
        ['无法选择唯一版本', 'A unique version cannot be selected.'],
        ['控制图基线缺少版本或来源', 'The baseline has no version or source.'],
        ['无法追溯', 'Traceability is unavailable.'],
        ['控制图基线的 sigma 和最小样本数必须为正数', 'Baseline sigma and minimum sample count must be positive.'],
        ['控制图基线生效范围无效', 'The baseline effective period is invalid.'],
        ['控制图基线计算控制线时发生数值溢出', 'A number overflowed while calculating control lines.'],
        ['没有可评估的日内点位', 'There are no points to evaluate for the selected month.'],
        ['规则匹配键不完整', 'The rule match key is incomplete.'],
        ['不能计算规则', 'Rules cannot be calculated.']
    ]);
    function localizedChartMessage(message) {
        if (typeof message !== 'string' || !message) return '';
        if (document.documentElement.lang !== 'en-US' || !/\p{Script=Han}/u.test(message)) return message;
        const translations = message.split(/[。，]/u).map(part => part.trim()).filter(Boolean).map(part => {
            const samples = /^有效样本数 (\d+) 小于基线要求的 (\d+)$/u.exec(part);
            if (samples) return `The baseline requires ${samples[2]} valid samples; the total is ${samples[1]}.`;
            return englishChartMessages.get(part) || 'Additional server detail is unavailable in English.';
        });
        return [...new Set(translations)].join(' ');
    }

    function overallRuleText(control) {
        const status = overallStatusFor(control);
        const calculation = control?.status || 'Unknown';
        const message = localizedChartMessage(control?.message);
        const reason = message ? ` · ${message}` : '';
        const coverage = ` · ${text('规则状态', 'Rule status')}: ${statusText(calculation)}`;
        return `${text('总体状态', 'Overall status')}: ${statusText(status)}${coverage}${reason}`;
    }
    function renderRuleOverview(host, panel) {
        if (!host) return;
        const control = panel.control;
        const list = host.querySelector('.pd-rule-overview-list');
        list.replaceChildren();
        for (const key of ruleKeys) {
            const status = control?.[key] || 'Unknown';
            const item = document.createElement('li');
            item.dataset.rule = key;
            item.className = status === 'NotEnoughData' ? 'pd-rule-insufficient' :
                ruleHits(control, key).length ? 'pd-rule-hit' : '';
            item.textContent = ruleFinding(key, status, panel);
            item.title = statusTitle(status);
            list.append(item);
        }
        const overall = host.querySelector('.pd-rule-overall');
        overall.textContent = overallRuleText(control);
        overall.title = statusTitle(overallStatusFor(control));
        host.hidden = false;
    }
    function renderDetailRuleOverview(panel) {
        const host = details.querySelector('.pd-detail-rules');
        host.replaceChildren();
        const control = panel.control;
        for (const key of ruleKeys) {
            const status = control?.[key] || 'Unknown';
            const item = document.createElement('div');
            item.dataset.rule = key;
            const term = document.createElement('dt');
            term.textContent = ruleDefinitions[key].label;
            const description = document.createElement('dd');
            const statusNode = document.createElement('span');
            statusNode.className = 'pd-detail-rule-status';
            statusNode.textContent = statusText(status);
            statusNode.title = statusTitle(status);
            const condition = document.createElement('span');
            condition.className = 'pd-detail-rule-condition';
            condition.textContent = ruleCondition(key, status, panel);
            const hits = document.createElement('ul');
            hits.className = 'pd-detail-rule-hits';
            for (const { hit, end } of ruleHits(control, key)) {
                const entry = document.createElement('li');
                entry.textContent = `${end ? text('命中结束', 'Hit end') + ': ' : ''}${ruleHitText(hit)}`;
                hits.append(entry);
            }
            description.append(statusNode, condition, hits);
            item.append(term, description);
            host.append(item);
        }
        const overall = details.querySelector('.pd-detail-overall');
        overall.textContent = overallRuleText(control);
        overall.title = statusTitle(overallStatusFor(control));
    }

    function review(panel, day, clock, title) {
        byId('pd-detail-title').textContent = `${title} · ${panel.parameter} ${panel.unit}`;
        byId('pd-detail-info').textContent = `${day.date} · ${clock.zone} · ${text('基线来源', 'Baseline source')}: ${display(panel.baseline?.source)} · ${text('版本', 'Version')}: ${display(panel.baseline?.version)} · ${text('有效日点数', 'Valid day points')}: ${display(panel.valid)} / ${panel.points.length}`;
        renderDetailRuleOverview(panel);
        const body = details.querySelector('tbody');
        body.replaceChildren();
        panel.points.forEach((point, i) => {
            const row = body.insertRow();
            const add = value => {
                const cell = row.insertCell();
                cell.textContent = display(value);
                return cell;
            };
            add(i + 1);
            add(clock.time(point.time)).title = display(point.utc);
            add(point.source === 'ReceivedAt' ? text('接收时间回退', 'Receipt fallback') : display(point.source)).title = display(point.received);
            add(serial(point)).title = display(point.snStatus);
            add(point.part);
            add(point.value ?? text('缺值', 'Missing'));
            add(point.lower);
            add(point.target);
            add(point.upper);
            const result = add(point.result);
            if (point.result === 'Fail') result.classList.add('pd-error');
            add(point.id);
            const test = add(point.testId);
            if (point.review) {
                const anchor = document.createElement('a');
                anchor.href = point.review;
                anchor.title = display(point.testNo);
                anchor.textContent = `${text('测试', 'Test')} ${display(point.testId)}`;
                test.replaceChildren(anchor);
            }
        });
        details.showModal();
        details.querySelector('.pd-scroll').scrollTo(0, 0);
    }

    function panelFor(panel, day, clock) {
        const card = byId('pd-panel').content.firstElementChild.cloneNode(true);
        const productTitle = panel.product ? `${panel.product} · ` : '';
        const title = `${productTitle}${panel.temperature} °C · ${panel.position} · ${panel.machineName} · ${panel.siteName}`;
        card.querySelector('h2').textContent = title;
        const button = card.querySelector('.pd-review');
        button.disabled = !panel.points.length;
        button.addEventListener('click', () => review(panel, day, clock, title));
        const { ucl, cl, lcl } = panel.limits;
        const row = [`${panel.parameter} ${panel.unit}`, ucl, cl, lcl, panel.limits.sigma,
            panel.limits.upper1Sigma, panel.limits.lower1Sigma, panel.limits.upper2Sigma, panel.limits.lower2Sigma];
        card.querySelectorAll('tbody tr > *').forEach((cell, i) => cell.textContent = display(row[i]));
        const { baseline, control } = panel;
        const rules = ['rule1', 'rule3', 'rule8', 'pts', 'status'];
        card.querySelectorAll('.pd-rules > div').forEach((item, i) => {
            const key = rules[i], cell = item.querySelector('dd'), statusNode = item.querySelector('.pd-rule-status');
            const status = control?.[key] || 'Unknown';
            cell.title = statusTitle(status);
            statusNode.textContent = statusText(status);
            statusNode.title = statusTitle(status);
            if (status === 'InvalidLimits' || status === 'Unknown') cell.classList.add('pd-error');
            if (ruleDefinitions[key]) {
                item.querySelector('.pd-rule-condition').textContent = ruleCondition(key, status, panel);
                const coverageNode = item.querySelector('.pd-rule-coverage');
                if (coverageNode) coverageNode.textContent = coverageText(control, key);
            }
            const hits = key.startsWith('rule') && Array.isArray(control?.[`${key}Hits`]) ? control[`${key}Hits`] : [];
            const hitEnd = key.startsWith('rule') ? control?.[`${key}HitEnd`] : null;
            const hitList = item.querySelector('.pd-rule-hits');
            if (hitList) {
                hitList.replaceChildren();
                for (const hit of hits) {
                    const entry = document.createElement('li');
                    entry.textContent = `${text('结果', 'Result')} ${display(hit?.resultId)} · #${display(hit?.sequence)} · ${display(hit?.curveTime)} · ${text('版本', 'Version')}: ${display(hit?.baselineVersion)}`;
                    hitList.append(entry);
                }
                if (!hits.length && hitEnd) {
                    const entry = document.createElement('li');
                    entry.textContent = `${text('命中结束', 'Hit end')}: ${display(hitEnd.resultId)} · #${display(hitEnd.sequence)} · ${display(hitEnd.curveTime)} · ${text('版本', 'Version')}: ${display(hitEnd.baselineVersion)}`;
                    hitList.append(entry);
                }
            }
        });
        renderRuleOverview(card.querySelector('.pd-rule-overview'), panel);
        const info = card.querySelector('.pd-baseline');
        info.textContent = `${text('基线', 'Baseline')}: ${statusText(baseline?.status)} · ${text('有效日点数', 'Valid day points')}: ${display(panel.valid)}`;
        info.title = statusTitle(baseline?.status);
        if (baseline?.status === 'InvalidLimits') info.classList.add('pd-error');
        const metadata = new Map([
            ['version', display(baseline?.version)],
            ['effective', `${display(baseline?.effectiveFromUtc)} → ${display(baseline?.effectiveToUtc)}`],
            ['source', display(baseline?.source)],
            ['matchKey', display(baseline?.matchKey)]
        ]);
        for (const [field, value] of metadata) card.querySelector(`[data-field="${field}"]`).textContent = value;
        const segmentList = card.querySelector('.pd-segments');
        segmentList.replaceChildren();
        panel.segments.forEach((segment, index) => {
            const item = document.createElement('li');
            const line = segment.controlLine;
            item.textContent = `${text('段', 'Segment')} ${index + 1}: ${display(segment.fromUtc)} → ${display(segment.toUtcExclusive)} · ${statusText(line?.status)} · ${text('版本', 'Version')}: ${display(line?.version)} · ${text('来源', 'Source')}: ${display(line?.source)} · ${text('matchKey', 'matchKey')}: ${display(line?.matchKey)}`;
            item.title = localizedChartMessage(line?.message);
            segmentList.append(item);
        });
        const pts = panel.pts;
        const ptsSequence = pts?.sequence ?? pts?.originalDailyOrdinal;
        const ptsResultId = pts?.resultId ?? pts?.lastValidResultId;
        const ptsCurveTime = pts?.curveTime ?? pts?.lastValidCurveTime;
        const ptsLocalDate = pts?.localDate ?? pts?.date;
        const ptsFields = new Map([
            ['sequence', pts && (ptsSequence === null || ptsSequence === undefined)
                ? text('未有有效点', 'No valid point') : display(ptsSequence)],
            ['validPointCount', display(pts?.validPointCount)],
            ['source', sourceText(pts?.source)],
            ['lastPoint', ptsResultId === null || ptsResultId === undefined
                ? (pts ? text('未有有效点', 'No valid point') : '—')
                : `${display(ptsLocalDate)} · ${display(ptsResultId)} · ${display(ptsCurveTime)}`],
            ['placeholder', pts?.isPlaceholder ? text('是', 'Yes') : pts ? text('否', 'No') : '—']
        ]);
        for (const [field, value] of ptsFields) card.querySelector(`.pd-pts-info [data-field="${field}"]`).textContent = value;
        const notices = [];
        if (panel.subset) notices.push(text('仅显示所选标准件，已隐藏原组控制线和规则。', 'Showing a subset by part. Group limits and rules are hidden.'));
        else if (panel.paged) notices.push(text('此组跨页，状态按页返回，不一致的结果显示为“—”。', 'This group spans pages. Inconsistent page summaries are shown as a dash.'));
        if (baseline?.message) notices.push(localizedChartMessage(baseline.message));
        if (control?.message) notices.push(localizedChartMessage(control.message));
        if (isReadyLine(baseline) &&
            (panel.limits.upper1Sigma === null || panel.limits.lower1Sigma === null)) {
            notices.push(text('响应未提供完整的 ±1σ，页面未从其他数值推导。',
                'The response does not provide complete ±1σ values; the page does not derive them.'));
        }
        if (panel.segments.length > 1) notices.push(text('此组包含多个控制线 segment，各段独立绘制并按版本/生效期断线。', 'This group contains multiple control-line segments; each segment is drawn independently and breaks at version/effective-period changes.'));
        if (panel.points.some(p => !sameSnapshot(p, panel.points[0]))) notices.push(text('此组包含不同标准件或 SN，切换处断线。', 'This group contains different parts or serial numbers. Changes break the line.'));
        if (panel.points.some(p => !p.sn)) notices.push(text('部分记录无 SN 快照，请查看明细。', 'Some records have no SN snapshot. See details.'));
        if (panel.points.length && panel.points.every(p => p.value === null)) notices.push(text('实测值均缺失。', 'All measurements are missing.'));
        const note = card.querySelector('.pd-note');
        note.hidden = !notices.length;
        note.textContent = notices.join(' ');
        drawChart(card, panel, day, clock);
        return card;
    }

    function showMessage(value, state = '') {
        message.dataset.state = state;
        message.textContent = value;
    }

    const observers = [];
    let request, loadedDay;
    function clearCharts() {
        for (const observer of observers) observer.disconnect();
        observers.length = 0;
        details.close();
        results.replaceChildren();
        warning.hidden = true;
    }

    function clearResults() {
        request?.abort();
        request = loadedDay = null;
        clearCharts();
        refreshChoices([]);
        results.setAttribute('aria-busy', 'false');
        byId('pd-login').hidden = true;
        showMessage(initialMessage);
    }

    function renderDay(day) {
        clearCharts();
        const clock = siteClock(day.zone);
        const rows = new Map();
        const parameter = fields.namedItem('item').value;
        let count = 0;
        for (const group of day.panels.values()) {
            if ((parameter && group.parameter !== parameter) ||
                (fields.temperature.value && group.temperature !== fields.temperature.value) ||
                (fields.testNest.value && group.nestKey !== fields.testNest.value)) continue;
            const panel = visiblePanel(group, day);
            if (!panel) continue;
            count++;
            if (!rows.has(panel.temperature)) {
                const row = document.createElement('section');
                row.className = 'pd-row';
                row.setAttribute('aria-label', `${panel.temperature} °C`);
                rows.set(panel.temperature, row);
            }
            rows.get(panel.temperature).append(panelFor(panel, day, clock));
        }
        const empty = count === 0 ? emptyMonthFor(day, clock) : null;
        results.replaceChildren(...(empty ? [empty] : rows.values()));
        const axis = clock.zone === day.zone || !day.zone ? clock.zone : `${day.zone} · ${text('横轴', 'Axis')}: ${clock.zone}`;
        const coverage = text(`已加载 ${day.loaded} / ${day.total} 点（${day.pages} 页）`, `Loaded ${day.loaded} / ${day.total} points (${day.pages} pages)`);
        const summary = count ? text(`${count} 个序列`, `${count} series`) : day.loaded
            ? text('已加载的记录不符合当前筛选条件。', 'No loaded records match the current filters.')
            : text('所选月份没有符合条件的记录，请调整查询条件。', 'No matching records for this month. Try a different query.');
        showMessage(`${day.date} · ${axis} · ${coverage} · ${summary}`);
        if (day.partial) {
            warning.hidden = false;
            warning.textContent = text(`数据已截断，曲线和筛选项可能不完整。最多加载 ${maxPoints} 点，请指定机台或产品缩小范围。`,
                `Results are truncated. Charts and filters may be incomplete. Limit: ${maxPoints} points. Narrow the query by tester or product.`);
        }
    }

    async function load() {
        const previous = {
            nest: fields.testNest.selectedOptions[0],
            temperature: fields.temperature.selectedOptions[0], item: fields.namedItem('item').value
        };
        clearResults();
        const query = queryString();
        const controller = new AbortController();
        request = controller;
        const timer = setTimeout(() => controller.abort(), 30000);
        results.setAttribute('aria-busy', 'true');
        showMessage(text('正在加载月曲线…', 'Loading monthly charts…'), 'loading');
        try {
            let day;
            do {
                query.set('page', day?.next ?? 1);
                const response = await fetch(`${form.dataset.api}?${query}`, {
                    cache: 'no-store', credentials: 'same-origin', headers: { Accept: 'application/json' }, signal: controller.signal
                });
                if (request !== controller) return;
                if (response.status === 401 || response.redirected) {
                    byId('pd-login').hidden = false;
                    showMessage(text('登录已失效，请重新登录。', 'Session expired. Sign in again.'), 'error');
                    return;
                }
                if (!response.ok) {
                    const errors = new Map([
                        [400, text('查询条件无效，请检查年月、时区及筛选条件。', 'Check the year, month, time zone and filters.')],
                        [403, text('当前账号没有查看权限。', 'You do not have permission to view these records.')],
                        [404, text('找不到指定机台或月曲线服务。', 'The tester or chart service was not found.')]
                    ]);
                    showMessage(errors.get(response.status) || text(`查询失败（${response.status}），请稍后重试。`, `Request failed (${response.status}). Try again later.`), 'error');
                    return;
                }
                const body = await response.json();
                if (request !== controller) return;
                day = appendPage(day, body, query);
                showMessage(text(`正在加载月曲线… ${day.loaded} / ${day.total}`, `Loading monthly charts… ${day.loaded} / ${day.total}`), 'loading');
            } while (day.next);
            refreshChoices([...day.panels.values()], previous);
            renderDay(day);
            loadedDay = day;
        } catch {
            if (request !== controller) return;
            showMessage(controller.signal.aborted ? text('查询超时，请重试。', 'Request timed out. Try again.') :
                text('无法读取曲线数据，请检查连接或稍后重试。', 'Could not load chart data. Check your connection or try again later.'), 'error');
        } finally {
            clearTimeout(timer);
            if (request === controller) results.setAttribute('aria-busy', 'false');
        }
    }

    let monthEdited = false;
    form.addEventListener('submit', event => { event.preventDefault(); load(); });
    form.addEventListener('input', event => {
        if (event.target === monthField || event.target === legacyDateField) monthEdited = true;
        if (event.target === productInput) productSource = 'manual';
        if (queryFields.includes(event.target.name)) clearResults();
    });
    form.addEventListener('change', event => {
        const name = event.target.name;
        if (event.target === product) productSource = 'select';
        if (queryFields.includes(name) || event.target === product) {
            clearResults();
            if (name === 'tester') fields.timeZoneId.value = fields.tester.selectedOptions[0].dataset.zone;
            if (!monthEdited && (name === 'tester' || name === 'timeZoneId')) {
                const option = fields.timeZoneId.selectedOptions[0];
                const month = option?.dataset.month || option?.dataset.today?.slice(0, 7) || '';
                if (monthField) monthField.value = month;
                else if (legacyDateField) legacyDateField.value = option?.dataset.today || `${month}-01`;
            }
        } else if (loadedDay) {
            if (name === 'testNest') refreshTemperatures([...loadedDay.panels.values()]);
            renderDay(loadedDay);
        }
    });
    form.addEventListener('reset', () => { monthEdited = false; productSource = 'select'; clearResults(); });
    details.querySelector('button').addEventListener('click', () => details.close());
    details.addEventListener('close', () => details.querySelector('tbody').replaceChildren());
    form.querySelector('[type=submit]').disabled = false;
})();
