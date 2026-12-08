(() => {
    const table = document.querySelector('[data-status-table]');
    if (!table) return;
    const english = document.documentElement.lang === 'en-US';
    const text = (zh, en) => english ? en : zh;
    const banner = document.getElementById('connection-status');
    const filter = document.getElementById('status-filter');
    let rows = [], received = 0, online = false;
    const applyFilter = () => table.querySelectorAll('tr[data-machine]').forEach(r => r.hidden = !!filter.value && r.dataset.status !== filter.value);
    filter.addEventListener('change', applyFilter);
    async function refresh() {
        try {
            const response = await fetch('/api/machines/spc-status', { cache: 'no-store', headers: { Accept: 'application/json' } });
            if (!response.ok) throw new Error();
            rows = await response.json(); received = performance.now(); online = true;
            banner.textContent = text('已同步服务器状态；时间按浏览器本地时区显示。', 'Status synchronized. Times are shown in your browser’s time zone.'); banner.className = 'alert alert-info';
            const counts = {};
            rows.forEach(r => {
                counts[r.status] = (counts[r.status] || 0) + 1;
                const tr = table.querySelector(`[data-machine="${r.machineId}"]`);
                if (!tr) return;
                tr.dataset.status = r.status;
                tr.cells[0].textContent = r.name;
                tr.cells[1].textContent = r.line;
                const cell = tr.querySelector('[data-field="status"]'); cell.textContent = r.status === 'Exempt' ? text('免检', 'Exempt') : r.status; cell.className = `status-${r.status}`;
                tr.cells[2].textContent = r.isActive ? text('启用', 'Enabled') : text('停用', 'Disabled');
                const temperatures = tr.querySelector('[data-field="temperatures"]'); temperatures.replaceChildren();
                (r.temperatures || []).filter(t => t.isEnabled).forEach(t => {
                    const span = document.createElement('span');
                    span.className = `temperature-status status-${t.status}`;
                    span.textContent = `${t.testNest} / ${t.temperature}℃: ${t.status}`;
                    temperatures.append(span);
                });
                tr.querySelector('[data-field="expiry"]').textContent = r.expireAt ? new Date(r.expireAt).toLocaleString() : '—';
                const detail = tr.querySelector('[data-field="test"]'); detail.replaceChildren();
                if (r.lastTestId) { const a = document.createElement('a'); a.href = `/Test?id=${r.lastTestId}`; a.textContent = text('详情', 'Details'); detail.append(a); }
            });
            document.getElementById('status-counts').textContent = `${text('总机台', 'Total machines')} ${rows.length} · PASS ${counts.Pass || 0} · FAIL ${counts.Fail || 0} · EXPIRED ${counts.Expired || 0} · NOT TESTED ${counts.NotTested || 0} · ${text('免检', 'Exempt')} ${counts.Exempt || 0}`;
            applyFilter(); tick();
        } catch {
            online = false; banner.textContent = text('无法同步服务器，以下仅为旧数据，不能作为当前生产许可。请检查连接或重新登录。', 'Could not refresh status. The data below is stale and cannot be used for production approval. Check the connection or sign in again.'); banner.className = 'alert alert-danger';
        }
    }
    function tick() {
        rows.forEach(r => {
            const tr = table.querySelector(`[data-machine="${r.machineId}"]`); if (!tr) return;
            const seconds = Math.max(0, r.remainingSeconds - Math.floor((performance.now() - received) / 1000));
            const hours = Math.floor(seconds / 3600), minutes = Math.floor(seconds % 3600 / 60), remainder = seconds % 60;
            tr.querySelector('[data-field="remaining"]').textContent = online && r.status === 'Pass' ? text(`${hours}时${minutes}分${remainder}秒`, `${hours}h ${minutes}m ${remainder}s`) : '—';
            if (r.status === 'Pass' && seconds === 0) tr.querySelector('[data-field="status"]').textContent = text('已到期，待服务器同步', 'Expired; waiting for refresh');
        });
    }
    refresh(); setInterval(refresh, 15000); setInterval(tick, 1000);
})();
