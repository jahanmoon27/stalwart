'use strict';

const $ = (s) => document.querySelector(s);
const $$ = (s) => [...document.querySelectorAll(s)];
const host = window.chrome && window.chrome.webview;
const send = (msg) => host && host.postMessage(msg);

const STATUS_TEXT = { running: 'Running', stopped: 'Stopped', starting: 'Starting…', stopping: 'Stopping…', missing: 'Service missing' };
const history = { cpu: [], ram: [] };
const MAX_POINTS = 60; // 2 minutes at 2 s
let state = null;
const busy = new Set();

// ---------------------------------------------------------------- helpers
function toast(text, kind = 'ok') {
  const el = document.createElement('div');
  el.className = 'toast' + (kind === 'error' ? ' error' : '');
  el.textContent = text;
  $('#toasts').appendChild(el);
  setTimeout(() => el.remove(), kind === 'error' ? 8000 : 4000);
}

function fmtMb(mb) {
  if (mb == null) return '–';
  if (mb >= 1024) return `${(mb / 1024).toFixed(1)}<small>GB</small>`;
  return `${mb.toFixed(mb < 10 ? 1 : 0)}<small>MB</small>`;
}

function fmtUptime(s) {
  if (!s) return '–';
  const d = Math.floor(s / 86400), h = Math.floor((s % 86400) / 3600), m = Math.floor((s % 3600) / 60);
  if (d) return `${d}<small>d</small> ${h}<small>h</small>`;
  if (h) return `${h}<small>h</small> ${m}<small>m</small>`;
  return `${m}<small>m</small>`;
}

function setSeg(id, value) {
  $$(`#${id} button`).forEach((b) => b.classList.toggle('on', b.dataset.v === value));
}

function setStatus(status) {
  const pill = $('#status');
  pill.className = 'pill ' + status;
  pill.textContent = STATUS_TEXT[status] || status;
  const sw = $('#t-server');
  if (!busy.has('server')) {
    sw.checked = status === 'running' || status === 'starting';
    sw.disabled = status === 'missing' || status === 'starting' || status === 'stopping';
  }
}

function setBusy(name, on) {
  on ? busy.add(name) : busy.delete(name);
  const map = { backup: '#backupNow', ddns: '#ddnsSave', restore: '#restoreFile' };
  const btn = map[name] && $(map[name]);
  if (btn) {
    btn.disabled = on;
    if (on) { btn.dataset.label = btn.textContent; btn.innerHTML = '<span class="spin"></span> Working…'; }
    else if (btn.dataset.label) btn.textContent = btn.dataset.label;
  }
  if (name === 'server') $('#t-server').disabled = on;
}

// ---------------------------------------------------------------- render
function renderState(s) {
  state = s;
  const st = s.settings;
  $('#version').textContent = s.version ? `Stalwart ${s.version} for Windows` : 'Mail server for Windows';
  setStatus(s.status);

  for (const input of $$('input[data-set]')) {
    const key = input.dataset.set;
    if (key !== 'server' && key in st) input.checked = !!st[key];
  }
  setSeg('schedule', st.backupSchedule);
  setSeg('localHost', st.localHost);
  if (document.activeElement !== $('#keep')) $('#keep').value = st.backupKeep;
  if (document.activeElement !== $('#port')) $('#port').value = st.adminPort;
  if (document.activeElement !== $('#ddnsHost')) $('#ddnsHost').value = st.ddnsHost || '';
  if (document.activeElement !== $('#ddnsUser')) $('#ddnsUser').value = st.ddnsUser || '';
  $('#ddnsPass').placeholder = st.ddnsHasPassword ? '•••••••• (saved, type to change)' : 'Saved in Windows Credential Manager';

  $('#dataDir').textContent = s.dataDir;
  $('#backupDir').textContent = s.backupDir;
  $('#adminUrl').textContent = s.adminUrl;
  $('#adminBtn').title = s.adminUrl;

  const d = s.ddns;
  const ds = $('#ddnsStatus');
  ds.hidden = !d.lastResult;
  ds.className = 'note ' + (d.lastResult && d.lastResult.startsWith('OK') ? 'ok' : 'info');
  ds.textContent = d.lastResult ? `${d.lastResult}${d.lastUpdate ? ' · ' + d.lastUpdate : ''}` : '';

  $('#setup').hidden = !s.bootstrap;
  $('#bootstrap').textContent = s.bootstrap || '';
  $('#dbDir').textContent = s.dbDir;

  const list = $('#backups');
  list.innerHTML = '';
  if (!s.backups.length) {
    list.innerHTML = '<li class="empty">No backups yet.</li>';
  } else {
    for (const b of s.backups.slice(0, 20)) {
      const li = document.createElement('li');
      li.innerHTML = `<span></span><em></em><button class="btn small ghost">Restore</button>`;
      li.querySelector('span').textContent = b.date;
      li.querySelector('em').textContent = `${b.sizeMb} MB`;
      li.querySelector('button').onclick = () => send({ cmd: 'restore', path: b.path });
      list.appendChild(li);
    }
  }
  renderPower(s.onBattery);
}

function renderPower(onBattery) {
  const p = $('#power');
  p.className = 'note ' + (onBattery ? 'warn' : 'ok');
  p.textContent = onBattery ? 'On battery: plug in to keep the server running reliably.' : 'Plugged in.';
}

function renderStats(s) {
  setStatus(s.status);
  const running = s.status === 'running';
  $('#cpu').innerHTML = running ? `${s.cpu.toFixed(1)}<small>%</small>` : '–';
  $('#ram').innerHTML = running ? fmtMb(s.ram) : '–';
  $('#uptime').innerHTML = running ? fmtUptime(s.uptime) : '–';
  history.cpu.push(running ? s.cpu : 0);
  history.ram.push(running ? s.ram : 0);
  if (history.cpu.length > MAX_POINTS) { history.cpu.shift(); history.ram.shift(); }
  drawChart();
  renderPower(s.onBattery);
}

function drawChart() {
  const c = $('#chart');
  const dpr = window.devicePixelRatio || 1;
  const w = c.clientWidth, h = c.clientHeight;
  if (c.width !== w * dpr) { c.width = w * dpr; c.height = h * dpr; }
  const ctx = c.getContext('2d');
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);
  const css = getComputedStyle(document.documentElement);

  ctx.strokeStyle = css.getPropertyValue('--border');
  ctx.lineWidth = 1;
  for (let i = 1; i < 4; i++) {
    const y = Math.round((h / 4) * i) + 0.5;
    ctx.beginPath(); ctx.moveTo(0, y); ctx.lineTo(w, y); ctx.stroke();
  }

  const cpuMax = Math.max(5, ...history.cpu) * 1.2;
  const ramMax = Math.max(50, ...history.ram) * 1.2;
  const line = (data, max, color) => {
    if (data.length < 2) return;
    const step = w / (MAX_POINTS - 1);
    const x0 = w - (data.length - 1) * step;
    ctx.beginPath();
    data.forEach((v, i) => {
      const x = x0 + i * step, y = h - 4 - (v / max) * (h - 8);
      i ? ctx.lineTo(x, y) : ctx.moveTo(x, y);
    });
    ctx.strokeStyle = color; ctx.lineWidth = 2; ctx.lineJoin = 'round'; ctx.stroke();
  };
  line(history.ram, ramMax, css.getPropertyValue('--info').trim());
  line(history.cpu, cpuMax, css.getPropertyValue('--primary').trim());
}

// ---------------------------------------------------------------- events
for (const input of $$('input[data-set]')) {
  input.addEventListener('change', () => {
    if (input.dataset.set === 'server') setBusy('server', true);
    send({ cmd: 'set', key: input.dataset.set, value: input.checked });
  });
}
$$('#schedule button').forEach((b) => b.onclick = () => { setSeg('schedule', b.dataset.v); send({ cmd: 'set', key: 'backupSchedule', value: b.dataset.v }); });
$$('#localHost button').forEach((b) => b.onclick = () => { setSeg('localHost', b.dataset.v); send({ cmd: 'set', key: 'localHost', value: b.dataset.v }); });
$('#keep').addEventListener('change', (e) => send({ cmd: 'set', key: 'backupKeep', value: e.target.value }));
$('#port').addEventListener('change', (e) => send({ cmd: 'set', key: 'adminPort', value: e.target.value }));
$$('[data-open]').forEach((b) => b.onclick = () => send({ cmd: 'open', what: b.dataset.open }));
$$('[data-change]').forEach((b) => b.onclick = () => send({ cmd: 'changeFolder', which: b.dataset.change }));
$('#backupNow').onclick = () => send({ cmd: 'backupNow' });
$('#restoreFile').onclick = () => send({ cmd: 'restoreFile' });
$('#copyBootstrap').onclick = () => send({ cmd: 'copy', text: $('#bootstrap').textContent });
$('#copyDb').onclick = () => send({ cmd: 'copy', text: $('#dbDir').textContent });
$('#ddnsSave').onclick = () => {
  send({ cmd: 'ddnsSave', host: $('#ddnsHost').value, user: $('#ddnsUser').value, password: $('#ddnsPass').value });
  $('#ddnsPass').value = '';
};
window.addEventListener('resize', drawChart);
window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', drawChart);

if (host) {
  host.addEventListener('message', (e) => {
    const m = e.data;
    switch (m.type) {
      case 'state': renderState(m); break;
      case 'stats': renderStats(m); break;
      case 'disk':
        $('#dataSize').innerHTML = fmtMb(m.dataMb);
        $('#backupSize').innerHTML = fmtMb(m.backupMb);
        break;
      case 'toast': toast(m.text, m.kind); break;
      case 'busy': setBusy(m.name, m.on); break;
    }
  });
  send({ cmd: 'ready' });
} else {
  // Opened outside the app (design preview): show sample data.
  renderState({
    status: 'running', version: '1.2.4', adminUrl: 'http://mail.local:8080/admin',
    dataDir: 'C:\\ProgramData\\Stalwart\\data', dbDir: 'C:\\ProgramData\\Stalwart\\data\\db',
    backupDir: 'D:\\Backups\\Stalwart', bootstrap: null, onBattery: false,
    settings: { runInBackground: true, startWithWindows: true, showTray: true, efficient: false, keepAwake: true,
      batteryNotify: true, backupSchedule: 'daily', backupKeep: 7, ddnsEnabled: true, ddnsHost: 'utopial.dynu.net',
      ddnsUser: 'utopial', ddnsHasPassword: true, localHost: 'mail.local', adminPort: 8080 },
    ddns: { lastIp: '203.0.113.7', lastResult: 'OK: utopial.dynu.net → 203.0.113.7', lastUpdate: '2026-12-14 10:05' },
    backups: [{ date: '2026-12-14 03:00', sizeMb: 42.1, path: '' }, { date: '2026-12-13 03:00', sizeMb: 41.8, path: '' }],
  });
  $('#dataSize').innerHTML = fmtMb(412.6); $('#backupSize').innerHTML = fmtMb(294.3);
  let t = 0;
  setInterval(() => renderStats({ status: 'running', cpu: Math.max(0, 0.6 + Math.sin(t++ / 3) * 0.5 + Math.random() * 0.4), ram: 96 + Math.random() * 6, uptime: 93784 + t * 2, onBattery: false }), 500);
}
