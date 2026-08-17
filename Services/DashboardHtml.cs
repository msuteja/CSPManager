namespace CspWebConfigService.Services;

internal static class DashboardHtml
{
    public const string IndexPage = """
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta http-equiv="refresh" content="0; url=health.html">
  <title>CSP Dashboard</title>
</head>
<body><a href="health.html">Open CSP Dashboard</a></body>
</html>
""";

    public static readonly string HealthPage = BuildPage(
        "Service Health",
        "health",
        """
<header class="page-header">
  <p class="eyebrow" id="site-name">CSP Manager</p>
  <h1>Service health</h1>
  <p class="subtitle">Live heartbeat for the Windows Service that processes CSP requests.</p>
</header>

<section class="health-grid">
  <article class="card status-card">
    <span class="label">Status</span>
    <div class="status-line"><span id="status-dot" class="status-dot"></span><strong id="status">Loading…</strong></div>
    <p id="message" class="muted">Reading health.json</p>
  </article>
  <article class="card metric-card">
    <span class="label">Last heartbeat</span>
    <strong id="heartbeat">—</strong>
    <p id="heartbeat-age" class="muted">—</p>
  </article>
  <article class="card metric-card">
    <span class="label">Configured sub-folders</span>
    <strong id="target-count">—</strong>
    <p class="muted">Named web.config targets</p>
  </article>
</section>

<section class="card information-card">
  <h2>How health is determined</h2>
  <p>The service rewrites this heartbeat during its polling loop. If it stops unexpectedly, the dashboard changes the state to <strong>Stale</strong> after the configured threshold.</p>
</section>
""",
        "health.js");

    public const string HealthScript = """
const statusElement = document.getElementById('status');
const dotElement = document.getElementById('status-dot');

function setStatus(status) {
  statusElement.textContent = status;
  dotElement.className = 'status-dot ' + status.toLowerCase();
}

async function refreshHealth() {
  try {
    const response = await fetch('health.json?t=' + Date.now(), { cache: 'no-store' });
    if (!response.ok) throw new Error('health.json returned HTTP ' + response.status);
    const data = await response.json();
    if (data.site) {
      document.getElementById('site-name').textContent = data.site;
      document.title = data.site + ' · Service Health · CSP Dashboard';
    }
    const heartbeat = new Date(data.lastHeartbeat);
    const ageSeconds = Math.max(0, Math.floor((Date.now() - heartbeat.getTime()) / 1000));
    let status = data.status || 'Unknown';
    if (status.toLowerCase() === 'running' && ageSeconds > data.staleAfterSeconds) status = 'Stale';

    setStatus(status);
    document.getElementById('message').textContent = data.message || '—';
    document.getElementById('heartbeat').textContent = heartbeat.toLocaleString();
    document.getElementById('heartbeat-age').textContent = ageSeconds + ' second(s) ago';
    document.getElementById('target-count').textContent = data.targetCount ?? '—';
  } catch (error) {
    setStatus('Unavailable');
    document.getElementById('message').textContent = error.message;
  }
}

refreshHealth();
setInterval(refreshHealth, 5000);
""";

    public static readonly string LogsPage = BuildPage(
        "Request Logs",
        "logs",
        """
<header class="page-header">
  <p class="eyebrow" id="site-name">Audit trail</p>
  <h1>Processed requests</h1>
  <p class="subtitle">Every successful and failed JSON request, with the failure cause shown directly in the table.</p>
</header>

<section class="filters card">
  <label>Sub-folder<select id="target-filter"><option value="">All sub-folders</option></select></label>
  <label>Action<select id="action-filter"><option value="">All actions</option></select></label>
  <label>Directive<select id="directive-filter"><option value="">All directives</option></select></label>
  <label>Status<select id="status-filter"><option value="">All statuses</option><option>Success</option><option>Partial Success</option><option>Failure</option></select></label>
  <label>Channel<select id="channel-filter"><option value="">All channels</option></select></label>
  <label class="search-field">Search<input id="search-filter" type="search" placeholder="Request ID, file, author, message…"></label>
</section>

<div class="table-meta"><span id="row-count">0 requests</span><span id="generated-at">—</span></div>
<section class="table-card">
  <div class="table-scroll">
    <table>
      <thead><tr>
        <th data-key="processedAt">Processed</th>
        <th data-key="requestId">Request ID</th>
        <th data-key="requestChannel">Channel</th>
        <th data-key="target">Sub-folder</th>
        <th data-key="sourceFileName">Request file</th>
        <th data-key="actions">Actions</th>
        <th data-key="directives">Directives</th>
        <th data-key="changedUrlCount">Sources changed</th>
        <th data-key="status">Status</th>
        <th data-key="outcome">Outcome / failure cause</th>
      </tr></thead>
      <tbody id="table-body"></tbody>
    </table>
  </div>
</section>
""",
        "logs.js");

    public const string LogsScript = """
let rows = [];
let sortKey = 'processedAt';
let sortDirection = -1;
const escapeHtml = value => String(value ?? '').replace(/[&<>"']/g, char => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[char]));
const textValue = (row, key) => Array.isArray(row[key]) ? row[key].join(', ') : (row[key] ?? '');

function fillSelect(id, values) {
  const select = document.getElementById(id);
  [...new Set(values.filter(Boolean))].sort((a,b) => a.localeCompare(b)).forEach(value => {
    const option = document.createElement('option'); option.value = value; option.textContent = value; select.appendChild(option);
  });
}

function filteredRows() {
  const target = document.getElementById('target-filter').value;
  const action = document.getElementById('action-filter').value;
  const directive = document.getElementById('directive-filter').value;
  const status = document.getElementById('status-filter').value;
  const channel = document.getElementById('channel-filter').value;
  const search = document.getElementById('search-filter').value.toLowerCase();

  return rows.filter(row =>
    (!target || row.target === target) &&
    (!action || row.actions.includes(action)) &&
    (!directive || row.directives.includes(directive)) &&
    (!status || row.status === status) &&
    (!channel || row.requestChannel === channel) &&
    (!search || JSON.stringify(row).toLowerCase().includes(search))
  );
}

function outcomeText(row) {
  if (row.operationDetails?.length) {
    return row.operationDetails.map(detail => detail.status + ': ' + detail.message).join(' ');
  }
  if (row.failureCause) return row.failureCause;
  return row.message || '—';
}

function outcomeHtml(row) {
  if (!row.operationDetails?.length) return escapeHtml(outcomeText(row));
  return '<ol class="outcome-list">' +
    row.operationDetails.map(detail => {
      const statusClass = detail.status.toLowerCase().replaceAll(' ', '-');
      return '<li><span class="operation-status ' + statusClass + '">' +
        escapeHtml(detail.status) + ':</span> ' + escapeHtml(detail.message) + '</li>';
    }).join('') +
    '</ol>';
}

function render() {
  const visible = filteredRows().sort((a, b) => {
    let left = sortKey === 'outcome' ? outcomeText(a) : textValue(a, sortKey);
    let right = sortKey === 'outcome' ? outcomeText(b) : textValue(b, sortKey);
    if (sortKey === 'processedAt') { left = new Date(left).getTime(); right = new Date(right).getTime(); }
    if (typeof left === 'number') return (left - right) * sortDirection;
    return String(left).localeCompare(String(right)) * sortDirection;
  });

  document.getElementById('row-count').textContent = visible.length + ' request(s)';
  document.getElementById('table-body').innerHTML = visible.length ? visible.map(row => `
    <tr>
      <td class="nowrap">${escapeHtml(new Date(row.processedAt).toLocaleString())}</td>
      <td><code class="request-id">${escapeHtml(row.requestId || '—')}</code></td>
      <td>${escapeHtml(row.requestChannel || 'User')}</td>
      <td><span class="target-chip">${escapeHtml(row.target || '—')}</span></td>
      <td>${escapeHtml(row.sourceFileName)}</td>
      <td>${escapeHtml(row.actions.join(', ') || '—')}</td>
      <td>${escapeHtml(row.directives.join(', ') || '—')}</td>
      <td class="number">${escapeHtml(row.changedUrlCount)}</td>
      <td><span class="badge ${row.status.toLowerCase().replaceAll(' ', '-')}">${escapeHtml(row.status)}</span></td>
      <td class="outcome ${row.status === 'Failure' ? 'failure-text' : ''}">${outcomeHtml(row)}</td>
    </tr>`).join('') : '<tr><td colspan="10" class="empty">No requests match the current filters.</td></tr>';

  document.querySelectorAll('th[data-key]').forEach(header => {
    header.classList.toggle('sorted', header.dataset.key === sortKey);
    header.dataset.direction = header.dataset.key === sortKey ? (sortDirection === 1 ? 'asc' : 'desc') : '';
  });
}

document.querySelectorAll('.filters select, .filters input').forEach(control => control.addEventListener('input', render));
document.querySelectorAll('th[data-key]').forEach(header => header.addEventListener('click', () => {
  const key = header.dataset.key;
  if (sortKey === key) sortDirection *= -1; else { sortKey = key; sortDirection = 1; }
  render();
}));

fetch('logs.json?t=' + Date.now(), { cache: 'no-store' }).then(response => response.json()).then(data => {
  rows = data.rows || [];
  if (data.site) {
    document.getElementById('site-name').textContent = data.site;
    document.title = data.site + ' · Request Logs · CSP Dashboard';
  }
  fillSelect('target-filter', rows.map(row => row.target));
  fillSelect('action-filter', rows.flatMap(row => row.actions));
  fillSelect('directive-filter', rows.flatMap(row => row.directives));
  fillSelect('channel-filter', rows.map(row => row.requestChannel));
  document.getElementById('generated-at').textContent = 'Updated ' + new Date(data.generatedAt).toLocaleString();
  render();
}).catch(error => {
  document.getElementById('table-body').innerHTML = '<tr><td colspan="10" class="empty failure-text">' + escapeHtml(error.message) + '</td></tr>';
});
""";

    public static readonly string PoliciesPage = BuildPage(
        "CSP Inventory",
        "policies",
        """
<header class="page-header">
  <p class="eyebrow" id="site-name">Policy inventory</p>
  <h1>All Content Security Policies</h1>
  <p class="subtitle">One filterable list across every configured sub-folder. Each row shows one directive source and its latest tracked update.</p>
</header>

<section class="filters card policies-filters">
  <label>Sub-folder<select id="target-filter"><option value="">All sub-folders</option></select></label>
  <label>Directive<select id="directive-filter"><option value="">All directives</option></select></label>
  <label>Status<select id="status-filter"><option value="">All statuses</option></select></label>
  <label class="search-field">Search<input id="search-filter" type="search" placeholder="Source, request ID, note…"></label>
</section>

<div class="table-meta"><span id="row-count">0 entries</span><span id="generated-at">—</span></div>
<section class="table-card">
  <div class="table-scroll">
    <table>
      <thead><tr>
        <th data-key="target">Sub-folder</th>
        <th data-key="directive">Directive</th>
        <th data-key="source">URL / source</th>
        <th data-key="requestId">Latest request ID</th>
        <th data-key="lastUpdated">Last updated</th>
        <th data-key="status">Status</th>
        <th data-key="note">Note</th>
      </tr></thead>
      <tbody id="table-body"></tbody>
    </table>
  </div>
</section>
""",
        "policies.js");

    public const string PoliciesScript = """
let rows = [];
let sortKey = 'target';
let sortDirection = 1;
const escapeHtml = value => String(value ?? '').replace(/[&<>"']/g, char => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[char]));

function fillSelect(id, values) {
  const select = document.getElementById(id);
  [...new Set(values.filter(value => value && value !== '—'))].sort((a,b) => a.localeCompare(b)).forEach(value => {
    const option = document.createElement('option'); option.value = value; option.textContent = value; select.appendChild(option);
  });
}

function render() {
  const target = document.getElementById('target-filter').value;
  const directive = document.getElementById('directive-filter').value;
  const status = document.getElementById('status-filter').value;
  const search = document.getElementById('search-filter').value.toLowerCase();
  const visible = rows.filter(row =>
    (!target || row.target === target) &&
    (!directive || row.directive === directive) &&
    (!status || row.status === status) &&
    (!search || (row.source + ' ' + row.requestId + ' ' + (row.lastUpdated || '') + ' ' + row.note).toLowerCase().includes(search))
  ).sort((a,b) => {
    if (sortKey === 'lastUpdated') {
      const left = a.lastUpdated ? new Date(a.lastUpdated).getTime() : 0;
      const right = b.lastUpdated ? new Date(b.lastUpdated).getTime() : 0;
      return (left - right) * sortDirection;
    }
    return String(a[sortKey] ?? '').localeCompare(String(b[sortKey] ?? '')) * sortDirection;
  });

  document.getElementById('row-count').textContent = visible.length + ' CSP entry/entries';
  document.getElementById('table-body').innerHTML = visible.length ? visible.map(row => `
    <tr>
      <td><span class="target-chip">${escapeHtml(row.target)}</span></td>
      <td><code>${escapeHtml(row.directive)}</code></td>
      <td class="source-value">${escapeHtml(row.source)}</td>
      <td><code class="request-id">${escapeHtml(row.requestId || '—')}</code></td>
      <td class="nowrap">${row.lastUpdated ? escapeHtml(new Date(row.lastUpdated).toLocaleString()) : '—'}</td>
      <td><span class="badge ${row.status.toLowerCase()}">${escapeHtml(row.status)}</span></td>
      <td>${escapeHtml(row.note || '—')}</td>
    </tr>`).join('') : '<tr><td colspan="7" class="empty">No policies match the current filters.</td></tr>';

  document.querySelectorAll('th[data-key]').forEach(header => {
    header.classList.toggle('sorted', header.dataset.key === sortKey);
    header.dataset.direction = header.dataset.key === sortKey ? (sortDirection === 1 ? 'asc' : 'desc') : '';
  });
}

document.querySelectorAll('.filters select, .filters input').forEach(control => control.addEventListener('input', render));
document.querySelectorAll('th[data-key]').forEach(header => header.addEventListener('click', () => {
  const key = header.dataset.key;
  if (sortKey === key) sortDirection *= -1; else { sortKey = key; sortDirection = 1; }
  render();
}));

fetch('policies.json?t=' + Date.now(), { cache: 'no-store' }).then(response => response.json()).then(data => {
  rows = data.rows || [];
  if (data.site) {
    document.getElementById('site-name').textContent = data.site;
    document.title = data.site + ' · CSP Inventory · CSP Dashboard';
  }
  fillSelect('target-filter', rows.map(row => row.target));
  fillSelect('directive-filter', rows.map(row => row.directive));
  fillSelect('status-filter', rows.map(row => row.status));
  document.getElementById('generated-at').textContent = 'Updated ' + new Date(data.generatedAt).toLocaleString();
  render();
}).catch(error => {
  document.getElementById('table-body').innerHTML = '<tr><td colspan="7" class="empty failure-text">' + escapeHtml(error.message) + '</td></tr>';
});
""";

    public const string Styles = """
:root {
  --background: #f5f7fa;
  --surface: #ffffff;
  --surface-soft: #f8fafc;
  --text: #172033;
  --muted: #667085;
  --border: #e4e7ec;
  --accent: #0f766e;
  --accent-soft: #e7f6f3;
  --success: #16794b;
  --success-soft: #e9f7ef;
  --failure: #b42318;
  --failure-soft: #fef0ee;
  --warning: #b54708;
  --warning-soft: #fff4e5;
  --shadow: 0 12px 32px rgba(16, 24, 40, .06);
}

* { box-sizing: border-box; }
body {
  margin: 0;
  color: var(--text);
  background: var(--background);
  font-family: Inter, ui-sans-serif, system-ui, -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif;
}
.top-nav {
  position: sticky; top: 0; z-index: 10;
  display: flex; align-items: center; justify-content: space-between; gap: 24px;
  min-height: 64px; padding: 12px max(24px, calc((100vw - 1440px) / 2));
  background: rgba(255,255,255,.94); border-bottom: 1px solid var(--border); backdrop-filter: blur(12px);
}
.brand { color: var(--text); text-decoration: none; font-weight: 750; letter-spacing: -.02em; white-space: nowrap; }
.tabs { display: flex; gap: 6px; flex-wrap: wrap; justify-content: flex-end; }
.tabs a { color: var(--muted); text-decoration: none; font-size: 14px; font-weight: 650; padding: 8px 12px; border-radius: 9px; }
.tabs a:hover { background: var(--surface-soft); color: var(--text); }
.tabs a.active { background: var(--text); color: #fff; }
main { width: min(1440px, calc(100% - 40px)); margin: 0 auto; padding: 38px 0 60px; }
.page-header { margin-bottom: 24px; }
.eyebrow { margin: 0 0 7px; color: var(--accent); font-weight: 750; font-size: 12px; letter-spacing: .1em; text-transform: uppercase; }
h1 { margin: 0 0 9px; font-size: clamp(30px, 4vw, 44px); line-height: 1.08; letter-spacing: -.045em; }
h2 { margin: 0 0 10px; font-size: 18px; }
.subtitle, .muted, .information-card p { color: var(--muted); line-height: 1.55; }
.subtitle { margin: 0; max-width: 780px; }
.card, .table-card { background: var(--surface); border: 1px solid var(--border); border-radius: 16px; box-shadow: var(--shadow); }
.health-grid { display: grid; grid-template-columns: repeat(3, 1fr); gap: 16px; margin-bottom: 16px; }
.health-grid .card { padding: 22px; min-height: 150px; }
.label { display: block; margin-bottom: 18px; color: var(--muted); font-size: 13px; font-weight: 650; }
.status-line { display: flex; align-items: center; gap: 10px; font-size: 26px; }
.status-dot { width: 12px; height: 12px; border-radius: 50%; background: #98a2b3; box-shadow: 0 0 0 5px #f2f4f7; }
.status-dot.running { background: var(--success); box-shadow: 0 0 0 5px var(--success-soft); }
.status-dot.stale, .status-dot.unhealthy { background: var(--warning); box-shadow: 0 0 0 5px var(--warning-soft); }
.status-dot.stopped, .status-dot.unavailable { background: var(--failure); box-shadow: 0 0 0 5px var(--failure-soft); }
.metric-card strong { display: block; font-size: 24px; letter-spacing: -.02em; }
.metric-card p, .status-card p { margin: 9px 0 0; }
.information-card { padding: 22px; }
.information-card p { margin: 0; max-width: 850px; }
.filters { display: grid; grid-template-columns: repeat(5, minmax(140px, 1fr)) minmax(220px, 1.5fr); gap: 12px; padding: 16px; margin-bottom: 18px; }
.policies-filters { grid-template-columns: repeat(3, minmax(170px, 1fr)) minmax(260px, 1.5fr); }
.filters label { display: grid; gap: 6px; color: var(--muted); font-size: 12px; font-weight: 700; }
select, input { width: 100%; min-height: 42px; border: 1px solid var(--border); border-radius: 9px; padding: 9px 11px; background: #fff; color: var(--text); font: inherit; outline: none; }
select:focus, input:focus { border-color: var(--accent); box-shadow: 0 0 0 3px var(--accent-soft); }
.table-meta { display: flex; justify-content: space-between; gap: 16px; margin: 0 3px 10px; color: var(--muted); font-size: 13px; }
.table-card { overflow: hidden; }
.table-scroll { overflow: auto; }
table { width: 100%; border-collapse: collapse; font-size: 14px; }
th, td { padding: 13px 14px; text-align: left; vertical-align: top; border-bottom: 1px solid var(--border); }
th { position: sticky; top: 0; background: var(--surface-soft); color: var(--muted); font-size: 12px; font-weight: 750; white-space: nowrap; cursor: pointer; user-select: none; }
th::after { content: ' ↕'; color: #b0b7c3; }
th.sorted[data-direction='asc']::after { content: ' ↑'; color: var(--accent); }
th.sorted[data-direction='desc']::after { content: ' ↓'; color: var(--accent); }
tbody tr:hover { background: #fbfcfd; }
tbody tr:last-child td { border-bottom: 0; }
.target-chip { display: inline-block; padding: 4px 8px; border-radius: 7px; background: var(--accent-soft); color: var(--accent); font-weight: 700; white-space: nowrap; }
.badge { display: inline-block; padding: 4px 8px; border-radius: 999px; font-size: 12px; font-weight: 750; }
.badge.success, .badge.configured { color: var(--success); background: var(--success-soft); }
.badge.partial-success { color: var(--warning); background: var(--warning-soft); }
.badge.failure, .badge.error { color: var(--failure); background: var(--failure-soft); }
.badge.missing { color: var(--warning); background: var(--warning-soft); }
.failure-text { color: var(--failure); }
.source-value, code { font-family: "Cascadia Code", "SFMono-Regular", Consolas, monospace; font-size: 13px; }
code { padding: 3px 6px; border-radius: 6px; background: #f2f4f7; }
.request-id { white-space: nowrap; font-size: 11px; }
.outcome { min-width: 240px; max-width: 440px; }
.outcome-list { margin: 0; padding-left: 20px; }
.outcome-list li + li { margin-top: 7px; }
.operation-status { font-weight: 750; }
.operation-status.success { color: var(--success); }
.operation-status.failure { color: var(--failure); }
.nowrap { white-space: nowrap; }
.number { text-align: right; font-variant-numeric: tabular-nums; }
.empty { padding: 38px; text-align: center; color: var(--muted); }

@media (max-width: 900px) {
  .health-grid { grid-template-columns: 1fr; }
  .filters, .policies-filters { grid-template-columns: repeat(2, 1fr); }
  .search-field { grid-column: 1 / -1; }
}
@media (max-width: 620px) {
  .top-nav { align-items: flex-start; flex-direction: column; }
  .tabs { justify-content: flex-start; }
  main { width: min(100% - 24px, 1440px); padding-top: 26px; }
  .filters, .policies-filters { grid-template-columns: 1fr; }
  .search-field { grid-column: auto; }
}
""";

    private static string BuildPage(string title, string active, string content, string scriptFile)
    {
        static string Active(string current, string page) => current == page ? "active" : string.Empty;

        return $$"""
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>{{title}} · CSP Dashboard</title>
  <link rel="stylesheet" href="dashboard.css">
</head>
<body>
  <nav class="top-nav">
    <a class="brand" href="health.html">CSP Dashboard</a>
    <div class="tabs">
      <a class="{{Active(active, "health")}}" href="health.html">Health</a>
      <a class="{{Active(active, "logs")}}" href="logs.html">Request logs</a>
      <a class="{{Active(active, "policies")}}" href="policies.html">CSP inventory</a>
    </div>
  </nav>
  <main>{{content}}</main>
  <script src="{{scriptFile}}" defer></script>
</body>
</html>
""";
    }
}
