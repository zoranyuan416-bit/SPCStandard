(() => {
  const board = document.getElementById('capability-board');
  const form = document.getElementById('capability-query');
  if (!board || !form) return;
  const results = document.getElementById('cap-results');
  const message = document.getElementById('cap-message');
  const summary = document.getElementById('cap-summary');
  const login = document.getElementById('cap-login');
  const api = board.dataset.api;
  const english = document.documentElement.lang === 'en-US';
  const text = (zh, en) => english ? en : zh;
  const esc = value => String(value ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const number = value => value === null || value === undefined ? '—' : Number(value).toLocaleString(undefined, { maximumFractionDigits: 8 });
  const percent = value => value === null || value === undefined ? '—' : `${(Number(value) * 100).toFixed(2)}%`;
  const finite = value => value !== null && value !== undefined && Number.isFinite(Number(value));
  const field = (root, name, value) => { const node = root.querySelector(`[data-field="${name}"]`); if (node) node.textContent = value; };

  function queryUrl() {
    const params = new URLSearchParams();
    const month = document.getElementById('cap-month').value;
    if (month) { const [year, value] = month.split('-'); params.set('year', year); params.set('month', value); }
    [['tester', 'cap-machine'], ['timeZoneId', 'cap-zone'], ['productName', 'cap-product'], ['testNest', 'cap-nest'], ['temperature', 'cap-temperature'], ['parameter', 'cap-parameter'], ['unit', 'cap-unit']].forEach(([key, id]) => { const value = document.getElementById(id).value; if (value) params.set(key, value); });
    return `${api}?${params}`;
  }

  function range(card) {
    const values = (card.trend || []).filter(x => finite(x.value)).map(x => Number(x.value));
    [card.lsl, card.usl, card.target].filter(finite).forEach(x => values.push(Number(x)));
    if (!values.length) return [0, 1];
    let min = Math.min(...values), max = Math.max(...values);
    if (min === max) { min -= 1; max += 1; }
    const pad = (max - min) * .12;
    return [min - pad, max + pad];
  }

  function trendSvg(card) {
    const points = card.trend || [], width = 760, height = 280, pad = { left: 48, right: 16, top: 16, bottom: 38 }, [min, max] = range(card);
    const x = i => pad.left + (points.length < 2 ? .5 : i / (points.length - 1)) * (width - pad.left - pad.right);
    const y = value => pad.top + (max - Number(value)) / (max - min) * (height - pad.top - pad.bottom);
    const line = key => points.map((p, i) => finite(p[key]) ? `${x(i)},${y(p[key])}` : '').filter(Boolean).join(' ');
    const horizontal = (key, klass) => finite(card[key]) ? `<line x1="${pad.left}" y1="${y(card[key])}" x2="${width-pad.right}" y2="${y(card[key])}" class="spec ${klass}" />` : '';
    const marks = points.map((p, i) => finite(p.value) ? `<circle cx="${x(i)}" cy="${y(p.value)}" r="4" class="point"><title>${esc(p.curveTime)}: ${esc(number(p.value))}</title></circle>` : `<circle cx="${x(i)}" cy="${height-pad.bottom}" r="3" class="point invalid"><title>${esc(p.curveTime)}: ${text('缺失值', 'missing value')}</title></circle>`).join('');
    const ticks = [0, .5, 1].map(r => `<line x1="${pad.left}" y1="${pad.top+r*(height-pad.top-pad.bottom)}" x2="${width-pad.right}" y2="${pad.top+r*(height-pad.top-pad.bottom)}" class="grid" /><text x="5" y="${pad.top+r*(height-pad.top-pad.bottom)+4}" class="tick">${number(max-r*(max-min))}</text>`).join('');
    return `<svg class="cap-svg" viewBox="0 0 ${width} ${height}" role="img" aria-label="${esc(text('制程趋势', 'Process trend'))}">${ticks}<line x1="${pad.left}" y1="${pad.top}" x2="${pad.left}" y2="${height-pad.bottom}" class="axis" /><line x1="${pad.left}" y1="${height-pad.bottom}" x2="${width-pad.right}" y2="${height-pad.bottom}" class="axis" />${horizontal('lsl', 'lsl')}${horizontal('usl', 'usl')}${horizontal('target', 'target')}<polyline points="${line('value')}" class="actual-line" />${marks}</svg>`;
  }

  function distributionSvg(card) {
    const bins = card.distribution || [], width = 500, height = 280, pad = { left: 38, right: 12, top: 16, bottom: 48 }, maxCount = Math.max(1, ...bins.map(x => x.count)), slot = bins.length ? (width-pad.left-pad.right) / bins.length : width-pad.left-pad.right;
    const bars = bins.map((bin, i) => { const h = Number(bin.count) / maxCount * (height-pad.top-pad.bottom); const x = pad.left+i*slot+2, y = height-pad.bottom-h; return `<rect x="${x}" y="${y}" width="${Math.max(1, slot-4)}" height="${h}" class="bar ${bin.count ? '' : 'zero'}"><title>${esc(number(bin.start))}–${esc(number(bin.end))}: ${bin.count}</title></rect><text x="${x+slot/2-2}" y="${height-25}" transform="rotate(35 ${x+slot/2-2} ${height-25})" class="bar-label">${esc(number(bin.start))}</text>`; }).join('');
    return `<svg class="cap-svg" viewBox="0 0 ${width} ${height}" role="img" aria-label="${esc(text('数值分布', 'Value distribution'))}"><line x1="${pad.left}" y1="${pad.top}" x2="${pad.left}" y2="${height-pad.bottom}" class="axis" /><line x1="${pad.left}" y1="${height-pad.bottom}" x2="${width-pad.right}" y2="${height-pad.bottom}" class="axis" />${bars}</svg>`;
  }

  function renderCard(card) {
    const root = document.getElementById('cap-card-template').content.firstElementChild.cloneNode(true);
    field(root, 'title', `${card.productName} · ${card.parameter}`);
    field(root, 'identity', `${card.machineName} / ${card.siteName} / ${card.testNest || text('未记录载台', 'no nest')} / ${number(card.temperature)} °C / ${card.unit}`);
    const status = root.querySelector('[data-field="status"]'); status.textContent = card.status; status.classList.add(String(card.status || '').toLowerCase());
    field(root, 'message', card.message || '');
    ['n', 'valid', 'invalid', 'mean', 'sigma', 'target', 'lsl', 'usl', 'cp', 'cpk', 'pp', 'ppk'].forEach(key => field(root, key, number(card[key])));
    field(root, 'method', card.sigmaMethod === 'MovingRange' ? 'Moving range (d2=1.128)' : card.sigmaMethod === 'WithinSubgroup' ? text('真实子组合并', 'Within subgroup') : '—');
    field(root, 'passRatio', percent(card.passRatio));
    root.querySelector('[data-field="trend"]').innerHTML = trendSvg(card);
    root.querySelector('[data-field="distribution"]').innerHTML = distributionSvg(card);
    return root;
  }

  function render(payload) {
    results.replaceChildren();
    const q = payload.query || {}, period = q.date || (q.year && q.month ? `${q.year}-${String(q.month).padStart(2, '0')}` : '—');
    summary.hidden = false; field(summary, 'period', period); field(summary, 'zone', q.timeZoneId || '—'); field(summary, 'rows', number(q.totalRows)); field(summary, 'returned', number(q.returnedRows)); field(summary, 'cards', number((payload.cards || []).length)); field(summary, 'truncated', q.truncated ? text('是', 'Yes') : text('否', 'No')); field(summary, 'message', q.message || '');
    (payload.cards || []).forEach(card => results.append(renderCard(card)));
    message.classList.remove('error'); message.textContent = payload.cards?.length ? text('分析完成。', 'Analysis complete.') : text('没有可显示的分析卡片。', 'No analysis cards are available.');
    document.getElementById('cap-print').disabled = !payload.cards?.length;
  }

  async function load(event) {
    event?.preventDefault(); message.textContent = text('正在查询…', 'Loading…'); message.classList.remove('error'); login.hidden = true;
    try { const response = await fetch(queryUrl(), { credentials: 'same-origin', headers: { Accept: 'application/json' } }); if (response.status === 401) { login.hidden = false; throw new Error(text('登录已失效。', 'Your session has expired.')); } if (!response.ok) throw new Error((await response.json().catch(() => null))?.detail || text('查询失败。', 'Query failed.')); render(await response.json()); }
    catch (error) { results.replaceChildren(); summary.hidden = true; message.textContent = error.message || text('查询失败。', 'Query failed.'); message.classList.add('error'); }
  }
  form.addEventListener('submit', load);
  form.addEventListener('reset', () => { setTimeout(() => { summary.hidden = true; results.replaceChildren(); message.classList.remove('error'); message.textContent = text('选择月份和筛选条件后点击分析。', 'Choose a month and filters, then select Analyze.'); document.getElementById('cap-print').disabled = true; }, 0); });
  document.getElementById('cap-print').addEventListener('click', () => window.print());
  document.getElementById('cap-machine').addEventListener('change', event => { const zone = event.target.selectedOptions[0]?.dataset.zone; if (zone && [...document.getElementById('cap-zone').options].some(x => x.value === zone)) document.getElementById('cap-zone').value = zone; const month = document.getElementById('cap-zone').selectedOptions[0]?.dataset.month; if (month) document.getElementById('cap-month').value = month; });
})();
