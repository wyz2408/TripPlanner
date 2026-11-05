// 旅行规划 · 网页版 user interface. State lives in IndexedDB (TripStore); projects travel as .trip v5 files.
(() => {
'use strict';
const M = TripModel, Cal = TripCalendar, S = TripStore;
const $ = (s, r = document) => r.querySelector(s), $$ = (s, r = document) => [...r.querySelectorAll(s)];
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const app = $('#app'), dlg = $('#dialog'), fileInput = $('#file-input');

const ICONS = {
  plus: '<path d="M12 5v14M5 12h14"/>',
  import: '<path d="M12 15V3M7 8l5-5 5 5"/><path d="M5 15v4a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-4"/>',
  download: '<path d="M12 3v12M7 10l5 5 5-5"/><path d="M5 15v4a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-4"/>',
  back: '<path d="M15 18l-6-6 6-6"/>',
  more: '<circle cx="5" cy="12" r="1.2"/><circle cx="12" cy="12" r="1.2"/><circle cx="19" cy="12" r="1.2"/>',
  undo: '<path d="M9 14 4 9l5-5"/><path d="M4 9h10.5a5.5 5.5 0 0 1 0 11H11"/>',
  redo: '<path d="m15 14 5-5-5-5"/><path d="M20 9H9.5a5.5 5.5 0 0 0 0 11H13"/>',
  calendar: '<rect x="3" y="4.5" width="18" height="16" rx="3"/><path d="M8 2.5v4M16 2.5v4M3 10h18"/>',
  settings: '<path d="M4 6h9M17 6h3M4 12h3M11 12h9M4 18h11M19 18h1"/><circle cx="15" cy="6" r="2"/><circle cx="9" cy="12" r="2"/><circle cx="17" cy="18" r="2"/>',
  trash: '<path d="M4 7h16M10 11v6M14 11v6M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12M9 7V4h6v3"/>',
  copy: '<rect x="8" y="8" width="13" height="13" rx="2.5"/><path d="M16 8V5.5A2.5 2.5 0 0 0 13.5 3h-8A2.5 2.5 0 0 0 3 5.5v8A2.5 2.5 0 0 0 5.5 16H8"/>',
  edit: '<path d="M4 20h4L19 9a2.8 2.8 0 0 0-4-4L4 16z"/><path d="m13.5 6.5 4 4"/>',
  x: '<path d="M18 6 6 18M6 6l12 12"/>',
  up: '<path d="m18 15-6-6-6 6"/>',
  down: '<path d="m6 9 6 6 6-6"/>',
  moon: '<path d="M20 14.5A8 8 0 1 1 9.5 4a6.5 6.5 0 0 0 10.5 10.5z"/>',
  sun: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"/>',
  auto: '<circle cx="12" cy="12" r="9"/><path d="M12 3a9 9 0 0 0 0 18z" fill="currentColor"/>',
  map: '<path d="M9 4 3 6.5v13.5l6-2.5 6 2.5 6-2.5V4l-6 2.5z"/><path d="M9 4v13.5M15 6.5V20"/>',
  ticket: '<path d="M3 8.5a2.5 2.5 0 0 0 0 5V17a1 1 0 0 0 1 1h16a1 1 0 0 0 1-1v-3.5a2.5 2.5 0 0 1 0-5V6a1 1 0 0 0-1-1H4a1 1 0 0 0-1 1z"/><path d="M14 5v13" stroke-dasharray="2 2.5"/>',
  wallet: '<path d="M4 7.5V18a2 2 0 0 0 2 2h14V9H6a2 2 0 0 1-2-2 2 2 0 0 1 2-2h12v4"/><circle cx="16" cy="14.5" r="1.2"/>',
  activity: '<path d="M5 21V4M5 4h12l-2.5 4.5L17 13H5"/>',
  transport: '<rect x="5" y="3" width="14" height="14" rx="3.5"/><path d="M5 10.5h14M8.5 21l1.5-4M15.5 21 14 17"/><circle cx="9" cy="13.8" r=".5"/><circle cx="15" cy="13.8" r=".5"/>',
  stay: '<path d="M3 19V6M3 15h18v4M21 15v-2.5a3.5 3.5 0 0 0-3.5-3.5H11v6"/><circle cx="6.8" cy="11.5" r="1.8"/>',
  meal: '<path d="M7 3v8M4.5 3v5a2.5 2.5 0 0 0 5 0V3M7 11v10M17 21V3c-2 1-3.5 3.5-3.5 7.5H17"/>',
  note: '<path d="M6 3h9l4 4v14H6z"/><path d="M14 3v5h5M9 13h7M9 17h5"/>',
  checklist: '<path d="m4 7 2 2 4-4M4 17l2 2 4-4M13 7h7M13 17h7"/>',
};
const icon = (n, cls = 'i') => `<svg class="${cls}" viewBox="0 0 24 24" aria-hidden="true">${ICONS[n]}</svg>`;
const TYPE_ORDER = ['activity', 'transport', 'stay', 'meal', 'note', 'checklist'];
const SHORT = { activity: '景点活动', transport: '交通', stay: '住宿', meal: '餐饮', note: '备注', checklist: '清单' };
const WEEK = ['周日', '周一', '周二', '周三', '周四', '周五', '周六'];

const state = { records: [], project: null, dayId: null, tab: 'itinerary', undo: [], redo: [], status: '' };
let form = null;

// ---------- Formatting ----------
const pad = n => String(n).padStart(2, '0');
const today = () => { const d = new Date(); return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`; };
const week = d => WEEK[new Date(d + 'T00:00:00Z').getUTCDay()];
const md = d => `${+d.slice(5, 7)}月${+d.slice(8, 10)}日`;
const num = n => Number(n).toLocaleString('zh-CN', { maximumFractionDigits: 2 });
const rmb = n => '¥' + num(n);
const orig = (c, n) => `${c} ${num(n)}`;
const fileName = s => s.replace(/[\\/:*?"<>|\u0000-\u001f]/g, '_').trim().slice(0, 120) || '旅行';
function range(p) {
  if (!p.days.length) return '尚未安排日期';
  const a = p.days[0].date, b = p.days.at(-1).date;
  if (a === b) return `${a.slice(0, 4)}年${md(a)}`;
  return `${md(a)} – ${a.slice(0, 4) === b.slice(0, 4) ? md(b) : b.slice(0, 4) + '年' + md(b)}`;
}
const cities = p => p.days.map(d => d.city).filter((c, i, a) => c !== a[i - 1]);
function ago(ms) {
  const s = (Date.now() - ms) / 1000;
  if (s < 60) return '刚刚'; if (s < 3600) return `${Math.floor(s / 60)} 分钟前`; if (s < 86400) return `${Math.floor(s / 3600)} 小时前`;
  const d = new Date(ms); return `${d.getMonth() + 1}月${d.getDate()}日`;
}
function hue(id) { let h = 0; for (const c of id) h = (h * 31 + c.charCodeAt(0)) % 360; return h; }
const cover = id => { const h = hue(id); return `background:linear-gradient(135deg,hsl(${h} 72% 58%),hsl(${(h + 38) % 360} 68% 44%))`; };

// ---------- Toast & dialogs ----------
let toastTimer;
function toast(msg, action) {
  const t = $('#toast'); t.innerHTML = `<span>${esc(msg)}</span>` + (action ? `<button type="button">${esc(action.label)}</button>` : '');
  if (action) t.querySelector('button').onclick = () => { t.classList.remove('show'); action.run(); };
  t.classList.add('show'); clearTimeout(toastTimer); toastTimer = setTimeout(() => t.classList.remove('show'), action ? 6000 : 3200);
}
// A small confirm dialog stacked above the main dialog. Resolves with the chosen button value (null on cancel).
function ask(title, body, buttons) {
  return new Promise(resolve => {
    const d = document.createElement('dialog'); d.className = 'narrow';
    d.innerHTML = `<div class="d-head"><h2>${esc(title)}</h2></div><div class="d-body"><p style="margin:0 0 12px;color:var(--text-2)">${body}</p></div><div class="d-foot"><span class="spacer"></span>${buttons.map((b, i) => `<button class="btn ${b.cls || ''}" data-i="${i}">${esc(b.label)}</button>`).join('')}</div>`;
    document.body.append(d);
    const done = v => { d.close(); d.remove(); resolve(v); };
    d.addEventListener('click', e => { const b = e.target.closest('[data-i]'); if (b) done(buttons[+b.dataset.i].value); });
    d.addEventListener('cancel', e => { e.preventDefault(); done(null); });
    d.showModal();
  });
}
function openDialog(f) {
  form = f; dlg.className = f.narrow ? 'narrow' : ''; renderForm();
  if (!dlg.open) dlg.showModal();
  setTimeout(() => { const first = dlg.querySelector('[autofocus]'); if (first && matchMedia('(min-width: 641px)').matches) first.focus(); }, 30);
}
function closeDialog() { if (dlg.open) dlg.close(); form = null; }
// The close event is queued; a dialog reopened in the meantime (e.g. calendar → editor) keeps its form.
dlg.addEventListener('close', () => { if (!dlg.open) form = null; });
function renderForm() {
  if (!form) return;
  const body = dlg.querySelector('.d-body'), top = body ? body.scrollTop : 0;
  const { head, content, foot } = form.render();
  dlg.innerHTML = `<div class="d-head">${head}<button class="icon-btn" data-act="dlg-close" aria-label="关闭">${icon('x')}</button></div><div class="d-body">${content}</div><div class="d-foot">${foot}<div class="d-error" role="alert">${esc(form.error || '')}</div></div>`;
  dlg.querySelector('.d-body').scrollTop = top;
}
function formError(msg) { if (!form) return toast(msg); form.error = msg; const el = dlg.querySelector('.d-error'); if (el) el.textContent = msg; }

// Generic two-way binding: inputs carry data-k (dotted path into form.data) and data-t (value type).
const getPath = (o, path) => path.split('.').reduce((x, k) => x?.[k], o);
function setPath(o, path, v) { const ks = path.split('.'); let x = o; for (const k of ks.slice(0, -1)) x = x[k] ??= {}; x[ks.at(-1)] = v; }
function coerce(el, raw) {
  const t = el.dataset.t;
  if (t === 'bool') return el.checked;
  if (t === 'num') return raw === '' || raw == null ? null : Number(raw);
  if (t === 'int') return parseInt(raw, 10) || 0;
  return raw;
}
function sync() { if (!form) return; for (const el of $$('input[data-k],select[data-k],textarea[data-k]', dlg)) setPath(form.data, el.dataset.k, coerce(el, el.value)); }

const opt = (v, cur, label) => `<option value="${esc(v)}" ${String(v) === String(cur) ? 'selected' : ''}>${esc(label)}</option>`;
const field = (label, inner, extra = '') => `<label class="field" ${extra}><span>${label}</span>${inner}</label>`;
const inp = (k, v, attrs = '') => `<input data-k="${k}" value="${esc(v ?? '')}" ${attrs}>`;
const numInp = (k, v, attrs = '') => `<input data-k="${k}" data-t="num" type="number" inputmode="decimal" step="any" min="0" value="${v ?? ''}" ${attrs}>`;
const sel = (k, v, opts, attrs = '') => `<select data-k="${k}" ${attrs}>${opts.map(([val, label]) => opt(val, v, label)).join('')}</select>`;
const area = (k, v, attrs = '') => `<textarea data-k="${k}" ${attrs}>${esc(v ?? '')}</textarea>`;
const seg = (k, v, opts, t = '') => `<div class="seg" role="group">${opts.map(([val, label]) => `<button type="button" data-act="set" data-k="${k}" data-v="${esc(val)}" ${t ? `data-t="${t}"` : ''} aria-pressed="${String(val) === String(v)}">${esc(label)}</button>`).join('')}</div>`;
const sw = (k, v, label, hint = '') => `<label class="switch"><span>${label}${hint ? `<small>${hint}</small>` : ''}</span><input type="checkbox" data-k="${k}" data-t="bool" ${v ? 'checked' : ''}></label>`;

// ---------- Theme ----------
const THEMES = ['auto', 'light', 'dark'], THEME_LABEL = { auto: '跟随系统', light: '浅色', dark: '深色' };
function applyTheme() {
  const t = S.pref.get('theme', 'auto');
  if (t === 'auto') delete document.documentElement.dataset.theme; else document.documentElement.dataset.theme = t;
  const dark = t === 'dark' || (t === 'auto' && matchMedia('(prefers-color-scheme: dark)').matches);
  $('meta[name="theme-color"]').content = dark ? '#141413' : '#f6f5f2';
}
function cycleTheme() { const t = THEMES[(THEMES.indexOf(S.pref.get('theme', 'auto')) + 1) % 3]; S.pref.set('theme', t); applyTheme(); render(); toast('外观：' + THEME_LABEL[t]); }
const themeIcon = () => ({ auto: 'auto', light: 'sun', dark: 'moon' })[S.pref.get('theme', 'auto')];

// ---------- Routing & persistence ----------
function go(hash) { if (location.hash !== hash) location.hash = hash; else route(); }
function route() {
  const m = location.hash.match(/^#\/p\/([^/]+)(?:\/(\w+))?/);
  closeDialog();
  if (!m) { state.project = null; render(); return; }
  const id = decodeURIComponent(m[1]);
  if (!state.project || state.project.id !== id) {
    const rec = state.records.find(r => r.id === id);
    if (!rec) { history.replaceState(null, '', '#/'); state.project = null; render(); return; }
    state.project = M.clone(rec.project); state.undo = []; state.redo = []; state.status = '';
    state.dayId = S.pref.get('day.' + id);
  }
  state.tab = ['itinerary', 'bookings', 'budget'].includes(m[2]) ? m[2] : 'itinerary';
  if (state.tab === 'budget' && !state.project.settings.features.budget) state.tab = 'itinerary';
  render(); window.scrollTo(0, 0);
}
async function persist(p = state.project) {
  try {
    const rec = await S.put(M.clone(p));
    state.records = [rec, ...state.records.filter(r => r.id !== rec.id)];
    if (state.project?.id === p.id) { state.status = S.persistent ? '已保存到本机' : '仅保存在本次会话'; const el = $('#save-status'); if (el) el.textContent = state.status; }
  } catch (e) { toast('保存失败：' + (e.message || e)); }
}
// Every edit goes through apply: change a copy, validate against the .trip contract, then commit with undo.
function apply(change) {
  const next = M.clone(state.project);
  change(next); M.sortDays(next); M.validate(next);
  const before = JSON.stringify(state.project);
  if (before === JSON.stringify(next)) return false;
  state.undo.push(before); if (state.undo.length > 40) state.undo.shift(); state.redo = [];
  state.project = next; persist(); render(); return true;
}
function undoRedo(back) {
  const from = back ? state.undo : state.redo, to = back ? state.redo : state.undo;
  if (!from.length) return;
  to.push(JSON.stringify(state.project)); state.project = JSON.parse(from.pop());
  persist(); render(); toast(back ? '已撤销' : '已重做');
}
function tryApply(change, ok) { try { if (apply(change) !== null) ok?.(); return true; } catch (e) { formError(e.message || '操作失败'); return false; } }

// ---------- Files ----------
function download(name, text, type) {
  const url = URL.createObjectURL(new Blob([text], { type }));
  const a = Object.assign(document.createElement('a'), { href: url, download: name });
  document.body.append(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(url), 1000);
}
function exportTrip(p) {
  try { download(fileName(p.name) + '.trip', M.write(p), 'application/json'); toast('已导出 .trip 文件'); }
  catch (e) { toast(e.message); }
}
async function importFiles(files) {
  let last = null, count = 0;
  for (const file of files) {
    try {
      M.check(file.size <= 10 * 1024 * 1024, '项目文件超过 10 MiB。');
      let p = M.read(await file.text());
      if (state.records.some(r => r.id === p.id)) {
        const old = state.records.find(r => r.id === p.id).project;
        const choice = await ask('项目已存在', `本机已有「${esc(old.name)}」。要用文件内容替换它，还是作为副本导入？`, [{ label: '取消', value: null }, { label: '作为副本', value: 'copy' }, { label: '替换', value: 'replace', cls: 'primary' }]);
        if (!choice) continue;
        if (choice === 'copy') p = M.duplicate(p);
        if (state.project?.id === p.id) state.project = null;
      }
      await persist(p); last = p; count++;
    } catch (e) { toast(`${file.name}：${e.message || '无法读取'}`); }
  }
  if (count === 1) { go('#/p/' + encodeURIComponent(last.id)); toast('已导入「' + last.name + '」'); }
  else if (count > 1) { render(); toast(`已导入 ${count} 个项目`); }
}
fileInput.addEventListener('change', () => { const files = [...fileInput.files]; fileInput.value = ''; if (files.length) importFiles(files); });
let dragDepth = 0;
const hasFiles = e => [...(e.dataTransfer?.types || [])].includes('Files');
addEventListener('dragenter', e => { if (!hasFiles(e)) return; e.preventDefault(); dragDepth++; document.body.classList.add('dragging'); });
addEventListener('dragleave', e => { if (!hasFiles(e)) return; if (--dragDepth <= 0) { dragDepth = 0; document.body.classList.remove('dragging'); } });
addEventListener('dragover', e => { if (hasFiles(e)) e.preventDefault(); });
addEventListener('drop', e => {
  if (!hasFiles(e)) return; e.preventDefault(); dragDepth = 0; document.body.classList.remove('dragging');
  const files = [...e.dataTransfer.files].filter(f => /\.(trip|json)$/i.test(f.name));
  if (files.length) importFiles(files); else toast('请拖入 .trip 项目文件');
});

// ---------- Home ----------
function renderHome() {
  const list = state.records;
  const card = r => {
    const p = r.project, n = M.entries(p).length, cs = cities(p);
    return `<article class="card"><button class="p-card" data-act="open" data-id="${esc(p.id)}">
      <div class="cover" style="${cover(p.id)}"><span class="days-badge">${p.days.length ? p.days.length + ' 天' : '未安排'}</span></div>
      <div class="p-body"><h3>${esc(p.name)}</h3><div class="p-meta">${esc(range(p))}${cs.length ? ' · ' + esc(cs.slice(0, 4).join(' → ')) + (cs.length > 4 ? ' …' : '') : ''}</div>
      <div class="p-foot"><span>${n} 个安排</span><span>${ago(r.updated)}更新</span></div></div></button>
      <button class="icon-btn sm card-menu" data-act="project-menu" data-id="${esc(p.id)}" aria-label="更多操作">${icon('more')}</button></article>`;
  };
  app.innerHTML = `<div class="home">
    <header class="home-top"><div class="brand"><img src="assets/icon.svg" alt="">旅行规划</div>
      <button class="icon-btn" data-act="theme" title="外观：${THEME_LABEL[S.pref.get('theme', 'auto')]}" aria-label="切换外观">${icon(themeIcon())}</button></header>
    <section class="hero"><div><h1>${list.length ? '我的旅行' : '开始规划下一段旅程'}</h1><p>${list.length ? `共 ${list.length} 个项目，数据保存在这台设备的浏览器中。` : '按天安排行程、交通与住宿，记录预订信息，掌握预算。'}</p></div>
      <div class="hero-actions"><button class="btn" data-act="import">${icon('import')}导入 .trip</button><button class="btn primary" data-act="new-project">${icon('plus')}新建项目</button></div></section>
    ${S.persistent ? '' : '<p class="notice">此浏览器无法使用本地存储，关闭页面后数据会丢失。请在离开前导出 .trip 文件。</p>'}
    ${list.length ? `<div class="grid">${list.map(card).join('')}<button class="card new-card" data-act="new-project"><div><div class="plus">${icon('plus')}</div>新建项目</div></button></div>`
      : `<div class="empty-home"><img src="assets/icon.svg" width="72" height="72" alt=""><h2>还没有旅行项目</h2><p>新建一个项目，或把 Windows 版导出的 .trip 文件拖到这里。</p><div class="hero-actions"><button class="btn" data-act="import">${icon('import')}导入 .trip</button><button class="btn primary" data-act="new-project">${icon('plus')}新建项目</button></div></div>`}
  </div><div class="drop-veil"><div>松开以导入 .trip 项目</div></div>`;
  document.title = '旅行规划';
}

// ---------- Project shell ----------
const currentDay = () => { const p = state.project; return p.days.find(d => d.id === state.dayId) || p.days[0] || null; };
function renderProject() {
  const p = state.project, d = currentDay(); state.dayId = d?.id ?? null;
  const tabs = [['itinerary', '行程'], ['bookings', '预订'], ...(p.settings.features.budget ? [['budget', '预算']] : [])];
  const pid = encodeURIComponent(p.id);
  app.innerHTML = `<header class="topbar"><div class="topbar-in">
      <button class="icon-btn" data-act="home" aria-label="返回项目列表">${icon('back')}</button>
      <div class="title-block"><h1>${esc(p.name)}</h1><div class="sub">${esc(range(p))}${p.days.length ? ' · ' + p.days.length + ' 天' : ''} · <span id="save-status">${esc(state.status || (S.persistent ? '已保存到本机' : '仅保存在本次会话'))}</span></div></div>
      <div class="top-actions">
        <button class="icon-btn" data-act="undo" aria-label="撤销" title="撤销 (Ctrl+Z)" ${state.undo.length ? '' : 'disabled'}>${icon('undo')}</button>
        <button class="icon-btn" data-act="redo" aria-label="重做" title="重做 (Ctrl+Y)" ${state.redo.length ? '' : 'disabled'}>${icon('redo')}</button>
        <button class="btn sm ghost wide" data-act="calendar">${icon('calendar')}导出日历</button>
        <button class="btn sm wide" data-act="export">${icon('download')}导出 .trip</button>
        <button class="icon-btn" data-act="settings" aria-label="项目设置" title="项目设置">${icon('settings')}</button>
        <button class="icon-btn" data-act="project-menu" data-id="${esc(p.id)}" aria-label="更多">${icon('more')}</button>
      </div></div>
    <nav class="tabs" role="tablist">${tabs.map(([k, l]) => `<button class="tab" role="tab" aria-selected="${state.tab === k}" data-act="tab" data-href="#/p/${pid}/${k}">${l}</button>`).join('')}</nav></header>
    <main class="page">${state.tab === 'budget' ? renderBudget(p) : state.tab === 'bookings' ? renderBookings(p) : renderItinerary(p, d)}</main>
    <div class="drop-veil"><div>松开以导入 .trip 项目</div></div>`;
  document.title = p.name + ' · 旅行规划';
}

// ---------- Itinerary ----------
function renderItinerary(p, d) {
  if (!d) return `<div class="blank"><div class="big">${icon('calendar')}</div><h3>先添加行程日</h3><p>每个行程日对应一个日期和所在城市，之后就可以安排景点、交通和住宿。</p><button class="btn primary" data-act="day-new">${icon('plus')}添加行程日</button></div>`;
  const rail = p.days.map(x => `<button class="day-chip" data-act="day" data-id="${x.id}" aria-current="${x.id === d.id}">
      <span class="dn">DAY<b>${M.dayNumber(p, x)}</b></span><span class="dc"><strong>${esc(x.city)}</strong><span>${md(x.date)} ${week(x.date)}</span></span><span class="cnt">${x.items.length || ''}</span></button>`).join('');
  return `<div class="itin"><nav class="rail" aria-label="行程日">${rail}<button class="btn add-day" data-act="day-new">${icon('plus')}添加行程日</button></nav>
    <section><div class="day-head"><div><div class="eyebrow">DAY ${M.dayNumber(p, d)} · ${week(d.date)}</div><h2>${esc(d.city)}</h2><div class="date">${d.date.slice(0, 4)}年${md(d.date)}</div></div>
      <button class="btn sm" data-act="day-edit" data-id="${d.id}">${icon('edit')}编辑这一天</button></div>
      ${d.notes ? `<div class="day-notes">${esc(d.notes)}</div>` : ''}
      ${d.items.length ? `<div class="timeline">${d.items.map(b => itemCard(p, d, b)).join('')}</div>` : `<div class="blank" style="padding:36px 20px"><p style="margin:0">这一天还没有安排，从下方选择类型添加。</p></div>`}
      <div class="adder">${TYPE_ORDER.map(t => `<button class="btn" data-act="item-new" data-type="${t}" style="--tc:var(--t-${t})"><span class="dot">${icon(t)}</span>${SHORT[t]}</button>`).join('')}</div>
    </section></div>`;
}
function bookingTags(b) {
  const tags = [];
  if (!M.hasBooking(b)) return tags;
  if (b.booking === 'booked') tags.push(`<span class="tag ok">已预订</span>`);
  if (b.booking === 'pending') tags.push(`<span class="tag warn">待预订</span>`);
  const i = b.bookingInfo;
  if (b.booking !== 'none') {
    if (i.confirmation) tags.push(`<span class="tag" title="确认号">${icon('ticket')}<span>${esc(i.confirmation)}</span></span>`);
    if (i.provider) tags.push(`<span class="tag"><span>${esc(i.provider)}</span></span>`);
    if (i.deadline) { const late = b.booking === 'pending' && i.deadline < today(); tags.push(`<span class="tag ${late ? 'bad' : ''}">截止 ${i.deadline.slice(5)}${late ? '（已过期）' : ''}</span>`); }
  }
  return tags;
}
function legTime(p, l) {
  const t = l.timing;
  if (t.mode === 'duration') return M.duration(t.minutes);
  if (t.mode === 'period') return t.label;
  if (t.mode === 'time') {
    const dep = l.departure.time, arr = l.arrival.time, extra = l.arrival.dayId !== l.departure.dayId ? ` (+${M.dayNum(M.dayById(p, l.arrival.dayId).date) - M.dayNum(M.dayById(p, l.departure.dayId).date)}天)` : '';
    return [dep, arr].filter(Boolean).join(' → ') + (arr ? extra : '');
  }
  return '';
}
function itemCard(p, d, b) {
  const when = M.schedule(b), t = M.title(b);
  const kind = b.type === 'stay' ? b.action : SHORT[b.type];
  let desc = '';
  if (['activity', 'meal', 'note', 'checklist'].includes(b.type) && b.location) desc = `<div class="desc">${esc(b.location)}</div>`;
  if (b.notes) desc += `<div class="desc" style="color:var(--text-3)">${esc(b.notes.length > 140 ? b.notes.slice(0, 140) + '…' : b.notes)}</div>`;
  const legs = b.type === 'transport' ? `<ul class="legs">${b.legs.map(l => `<li><span class="lm">${esc([l.mode, l.service].filter(Boolean).join(' '))}</span>${b.legs.length > 1 ? `<span>${esc(l.from)} → ${esc(l.to)}</span>` : ''}${legTime(p, l) ? `<span>${esc(legTime(p, l))}</span>` : ''}${l.seat ? `<span>${esc(l.seat)}</span>` : ''}</li>`).join('')}</ul>` : '';
  const checks = b.type === 'checklist' && b.checks.length ? `<ul class="checks">${b.checks.map((c, i) => `<li><label><input type="checkbox" data-act="check" data-id="${b.id}" data-i="${i}" ${c.done ? 'checked' : ''}><span class="${c.done ? 'done' : ''}">${esc(c.text)}</span></label></li>`).join('')}</ul>` : '';
  const tags = bookingTags(b), amount = M.amountSummary(b);
  if (amount) tags.push(`<span class="tag money">${esc(amount)}</span>`);
  if (b.type === 'checklist' && b.checks.length) tags.push(`<span class="tag">${b.checks.filter(c => c.done).length}/${b.checks.length} 完成</span>`);
  return `<article class="item" data-type="${b.type}" data-id="${b.id}" data-act="item-edit" tabindex="0">
    <div class="when ${when ? '' : 'none'}">${esc(when || '未定时间')}</div>
    <div class="main"><span class="kind"><span class="dot">${icon(b.type)}</span>${esc(kind)}</span><h3>${esc(t || SHORT[b.type])}</h3>${legs}${desc}${checks}${tags.length ? `<div class="tags">${tags.join('')}</div>` : ''}</div>
    <div class="acts"><button class="icon-btn sm" data-act="item-menu" data-id="${b.id}" aria-label="更多操作">${icon('more')}</button></div></article>`;
}
const findItem = (p, id) => { for (const d of p.days) { const i = d.items.findIndex(b => b.id === id); if (i >= 0) return { day: d, index: i, item: d.items[i] }; } return null; };

// ---------- Bookings ----------
function renderBookings(p) {
  const all = M.entries(p).filter(e => M.hasBooking(e.item));
  const filter = S.pref.get('bookingFilter', 'all');
  const shown = all.filter(e => filter === 'all' || e.item.booking === filter);
  const t = today(), soon = M.addDays(t, 7);
  const count = s => all.filter(e => e.item.booking === s).length;
  const due = all.filter(e => e.item.booking === 'pending' && e.item.bookingInfo.deadline && e.item.bookingInfo.deadline <= soon).length;
  if (!all.length) return `<div class="blank"><div class="big">${icon('ticket')}</div><h3>还没有需要预订的安排</h3><p>景点、交通、住宿和餐饮都可以记录预订状态、确认号与截止日期。</p><button class="btn" data-act="tab" data-href="#/p/${encodeURIComponent(p.id)}/itinerary">去安排行程</button></div>`;
  const status = b => b.booking === 'booked' ? '<span class="tag ok">已预订</span>' : b.booking === 'pending' ? '<span class="tag warn">待预订</span>' : `<span class="tag">${M.bookings[b.booking]}</span>`;
  const rows = shown.map(({ day, item: b }) => {
    const i = b.bookingInfo, late = b.booking === 'pending' && i.deadline && i.deadline < t;
    return `<tr class="click" data-act="goto-item" data-day="${day.id}" data-id="${b.id}">
      <td class="hide-sm" style="white-space:nowrap">DAY ${M.dayNumber(p, day)}<br><span style="color:var(--text-3)">${md(day.date)}</span></td>
      <td><strong>${esc(M.title(b) || SHORT[b.type])}</strong><br><span style="color:var(--text-3)">${esc(b.type === 'stay' ? '住宿' : SHORT[b.type])}${i.provider ? ' · ' + esc(i.provider) : ''}</span>${b.reservation ? `<div style="color:var(--text-2);margin-top:2px">${esc(b.reservation)}</div>` : ''}</td>
      <td>${status(b)}</td>
      <td>${i.confirmation ? esc(i.confirmation) : '<span style="color:var(--text-3)">—</span>'}${i.contact ? `<br><span style="color:var(--text-3)">${esc(i.contact)}</span>` : ''}${i.link ? `<br><a href="${esc(i.link)}" target="_blank" rel="noopener noreferrer" data-stop>打开链接</a>` : ''}</td>
      <td class="hide-sm" style="white-space:nowrap;${late ? 'color:var(--danger)' : ''}">${i.deadline ? esc(i.deadline) + (late ? '<br>已过期' : '') : '—'}</td>
      <td class="num hide-sm">${esc(M.amountSummary(b)) || '—'}</td></tr>`;
  }).join('');
  return `<div class="stats">
      <div class="stat"><small>可预订的安排</small><strong>${all.length}</strong></div>
      <div class="stat"><small>已预订</small><strong>${count('booked')}</strong><div class="bar"><i style="width:${all.length ? count('booked') / all.length * 100 : 0}%"></i></div></div>
      <div class="stat"><small>待预订</small><strong>${count('pending')}</strong></div>
      <div class="stat"><small>7 天内截止或已过期</small><strong class="${due ? 'bad' : ''}">${due}</strong></div></div>
    ${seg('', filter, [['all', '全部'], ['pending', '待预订'], ['booked', '已预订'], ['unknown', '未设置'], ['none', '无需预订']]).replace(/data-act="set"/g, 'data-act="booking-filter"')}
    <div class="panel">${shown.length ? `<table class="table"><thead><tr><th class="hide-sm">日期</th><th>安排</th><th>状态</th><th>确认号 / 联系</th><th class="hide-sm">截止</th><th class="num hide-sm">金额</th></tr></thead><tbody>${rows}</tbody></table>` : '<div class="chart-empty">没有符合条件的安排</div>'}</div>`;
}

// ---------- Budget ----------
function renderBudget(p) {
  const rows = M.rows(p), sum = M.sum(p, rows), money = p.settings.money, limit = money.budget, rates = money.rates;
  const toRmb = r => r.currency === 'CNY' ? r.amount : r.amount * (rates[r.currency] || 0);
  const left = limit !== null && sum.total !== null ? limit - sum.total : null;
  const pct = limit && sum.total !== null ? Math.min(100, sum.total / limit * 100) : 0;
  const stats = `<div class="stats">
    <div class="stat"><small>计划费用 · RMB</small><strong>${sum.total === null ? '汇率待填写' : rmb(sum.total)}</strong>${limit ? `<div class="bar"><i class="${left < 0 ? 'bad' : ''}" style="width:${pct}%"></i></div>` : ''}</div>
    <div class="stat"><small>总预算 · RMB</small><strong>${limit === null ? '未设置' : rmb(limit)}</strong></div>
    <div class="stat"><small>剩余预算 · RMB</small><strong class="${left !== null && left < 0 ? 'bad' : ''}">${left === null ? '—' : rmb(left)}</strong></div>
    <div class="stat"><small>原币合计</small><strong style="font-size:17px;line-height:1.5">${Object.entries(sum.currencies).map(([c, n]) => orig(c, n)).join('<br>') || '暂无费用'}</strong></div></div>`;
  const warn = sum.missing.length ? `<div class="warning"><span>缺少 ${esc(sum.missing.join('、'))} 兑人民币汇率，暂时无法汇总。</span><button class="btn sm" data-act="settings" data-section="rates">填写汇率</button></div>` : '';
  if (!rows.length) return stats + `<div class="blank"><div class="big">${icon('wallet')}</div><h3>还没有费用</h3><p>在安排中填写金额后，这里会按类别和日期汇总。</p>${limit === null ? '<button class="btn" data-act="settings" data-section="rates">设置预算</button>' : ''}</div>`;
  let charts = '';
  if (sum.total !== null) {
    const byType = TYPE_ORDER.map(t => ({ t, v: rows.filter(r => r.type === t).reduce((s, r) => s + toRmb(r), 0) })).filter(x => x.v > 0);
    let off = 0;
    const arcs = sum.total > 0 ? byType.map(x => { const share = x.v / sum.total * 100, s = off; off += share; return `<circle cx="90" cy="90" r="66" fill="none" style="stroke:var(--t-${x.t})" stroke-width="26" pathLength="100" stroke-dasharray="${share} ${100 - share}" stroke-dashoffset="${-s}" transform="rotate(-90 90 90)"><title>${SHORT[x.t]} ${rmb(x.v)}</title></circle>`; }).join('') : '';
    const donut = `<div class="donut-wrap"><svg class="donut" viewBox="0 0 180 180" role="img" aria-label="费用分类占比">${arcs || '<circle cx="90" cy="90" r="66" fill="none" stroke="var(--surface-3)" stroke-width="26"/>'}<text x="90" y="84" text-anchor="middle" font-size="12" style="fill:var(--text-3)">计划费用</text><text x="90" y="106" text-anchor="middle" font-size="19" font-weight="700">${rmb(Math.round(sum.total))}</text></svg>
      <ul class="legend">${byType.map(x => `<li><i style="background:var(--t-${x.t})"></i><span>${SHORT[x.t]}<span class="pct">${(x.v / sum.total * 100).toFixed(1)}%</span></span><b>${rmb(x.v)}</b></li>`).join('')}</ul></div>`;
    const days = p.days.map(d => { const rs = rows.filter(r => r.date === d.date); return { d, parts: TYPE_ORDER.map(t => ({ t, v: rs.filter(r => r.type === t).reduce((s, r) => s + toRmb(r), 0) })).filter(x => x.v > 0) }; });
    const max = Math.max(1, ...days.map(x => x.parts.reduce((s, y) => s + y.v, 0)));
    const bars = `<div class="bars">${days.map(({ d, parts }) => { const total = parts.reduce((s, y) => s + y.v, 0); return `<div class="bar-row"><span class="lbl" title="${esc(d.city)}">D${M.dayNumber(p, d)} · ${esc(d.city)}</span><span class="track">${parts.map(x => `<i style="width:${x.v / max * 100}%;background:var(--t-${x.t})" title="${SHORT[x.t]} ${rmb(x.v)}"></i>`).join('')}</span><b>${total ? rmb(total) : '—'}</b></div>`; }).join('')}</div>`;
    charts = `<div class="panels"><div class="panel"><h3>按类别</h3>${donut}</div><div class="panel"><h3>按日期</h3>${bars}</div></div>`;
  }
  const table = `<div class="panel full" style="margin-top:20px"><h3>费用明细</h3><table class="table"><thead><tr><th class="hide-sm">日期</th><th>项目</th><th class="hide-sm">类别</th><th class="num">原币金额</th><th class="num hide-sm">折合 RMB</th></tr></thead><tbody>
    ${rows.map(r => `<tr><td class="hide-sm" style="white-space:nowrap">${md(r.date)}</td><td>${esc(r.name || SHORT[r.type])}</td><td class="hide-sm">${SHORT[r.type]}</td><td class="num">${orig(r.currency, r.amount)}</td><td class="num hide-sm">${r.currency === 'CNY' || rates[r.currency] ? rmb(M.round(toRmb(r))) : '—'}</td></tr>`).join('')}</tbody></table></div>`;
  return stats + warn + charts + table;
}

// ---------- Item editor ----------
const blankCost = p => ({ amount: null, currency: p.settings.money.currency, basis: 'total', count: Math.max(1, p.settings.participants.length) });
function openItem(dayId, item, isNew, error = '') {
  const p = state.project, data = M.clone(item);
  data.booking ??= 'unknown'; data.reservation ??= ''; data.bookingInfo ??= M.emptyInfo();
  if (data.type !== 'transport') data.schedule = { start: '', end: '', endDayOffset: 0, label: '', ...data.schedule };
  data.cost = data.cost ? { ...blankCost(p), ...data.cost } : blankCost(p);
  let costMode = 'total';
  if (data.type === 'transport') {
    // A single leg has no separate leg fare in the editor: show its fare as the module's amount.
    if (data.legs.length === 1 && data.legs[0].cost && !item.cost) data.cost = { ...blankCost(p), ...data.legs[0].cost };
    else if (item.legs.some(l => l.cost)) costMode = 'legs';
    for (const l of data.legs) { l.cost = l.cost ? { ...blankCost(p), ...l.cost } : blankCost(p); l.timing = { minutes: 60, label: '', ...l.timing }; }
  }
  openDialog({ kind: 'item', data, dayId, origDayId: dayId, isNew, error, costMode, render: itemForm });
}
function costRow(p, k, c) {
  const f = p.settings.features, multi = f.multiCurrency || c.currency !== p.settings.money.currency, people = f.multiPeople || c.basis === 'person';
  const cs = M.currencyMap(p);
  return `<div class="row">${field('金额', numInp(k + '.amount', c.amount, 'placeholder="0.00"'))}
    ${multi ? field('币种', sel(k + '.currency', c.currency, Object.entries(cs).map(([code, n]) => [code, `${code} · ${n}`]))) : ''}
    ${people ? field('计价方式', sel(k + '.basis', c.basis, [['total', '总价'], ['person', '按人计价']], 'data-re')) : ''}
    ${c.basis === 'person' ? field('人数', `<input data-k="${k}.count" data-t="int" type="number" min="1" max="100" value="${c.count}">`) : ''}</div>`;
}
function dayOptions(p) { return p.days.map(d => [d.id, `DAY ${M.dayNumber(p, d)} · ${md(d.date)} · ${d.city}`]); }
function scheduleBlock(s) {
  return `<div class="section"><h4>时间</h4>${seg('schedule.mode', s.mode, [['none', '不设时间'], ['period', '时段'], ['time', '具体时间']])}
    ${s.mode === 'period' ? `<div class="row">${field('时段', inp('schedule.label', s.label, 'list="periods" placeholder="例如：上午"'))}</div><datalist id="periods"><option value="上午"><option value="中午"><option value="下午"><option value="傍晚"><option value="晚上"><option value="全天"></datalist>` : ''}
    ${s.mode === 'time' ? `<div class="row">${field('开始', `<input type="time" data-k="schedule.start" value="${esc(s.start)}">`)}${field('结束', `<input type="time" data-k="schedule.end" value="${esc(s.end)}">`)}${field('结束日', sel('schedule.endDayOffset', s.endDayOffset, [[0, '当天'], [1, '次日 (+1)'], [2, '第三天 (+2)']], 'data-t="int"'))}</div>` : ''}</div>`;
}
function legBlock(p, l, i, count, costMode) {
  const multiZone = p.settings.features.multiTimezone || l.departure.zone !== p.settings.timeZone || l.arrival.zone !== p.settings.timeZone;
  const days = dayOptions(p), zones = M.zones.map(z => [z, `${M.zoneNames[z]} (${z})`]);
  const point = (key, label) => {
    const pt = l[key], dayLocked = key === 'departure' && i === 0;
    return `<div class="point ${multiZone ? 'zone' : ''}">${field(label + '日期', sel(`legs.${i}.${key}.dayId`, pt.dayId, days, dayLocked ? 'data-re' : ''))}${l.timing.mode === 'time' ? field(label + '时间', `<input type="time" data-k="legs.${i}.${key}.time" value="${esc(pt.time)}">`) : '<span></span>'}${multiZone ? field('时区', sel(`legs.${i}.${key}.zone`, pt.zone, zones)) : ''}</div>`;
  };
  return `<div class="leg"><div class="leg-head"><span>${count > 1 ? `第 ${i + 1} 程` : '行程'}</span>${count > 1 ? `<button class="btn sm ghost danger" data-act="leg-del" data-i="${i}">${icon('trash')}删除</button>` : ''}</div>
    <div class="row">${field('出发地', inp(`legs.${i}.from`, l.from, `placeholder="例如：杭州东站" ${i === 0 ? 'autofocus' : ''}`))}${field('目的地', inp(`legs.${i}.to`, l.to, 'placeholder="例如：上海虹桥"'))}</div>
    <div class="row">${field('方式', sel(`legs.${i}.mode`, l.mode, M.modes.map(m => [m, m]), 'data-re'))}${M.noService.includes(l.mode) ? '' : field('班次 / 航班 / 线路', inp(`legs.${i}.service`, l.service, 'placeholder="例如：G7301"'))}${field('座位 / 舱位', inp(`legs.${i}.seat`, l.seat, 'placeholder="可选"'))}</div>
    ${seg(`legs.${i}.timing.mode`, l.timing.mode, [['none', '不设时间'], ['time', '具体时间'], ['duration', '时长'], ['period', '时段']])}
    ${l.timing.mode === 'duration' ? `<div class="row">${field('时长（分钟）', `<input type="number" data-k="legs.${i}.timing.minutes" data-t="int" min="1" max="10080" value="${l.timing.minutes}">`)}</div>` : ''}
    ${l.timing.mode === 'period' ? `<div class="row">${field('时段', inp(`legs.${i}.timing.label`, l.timing.label, 'placeholder="例如：上午"'))}</div>` : ''}
    ${point('departure', '出发')}${point('arrival', '到达')}
    ${costMode === 'legs' ? `<div style="margin-top:4px">${costRow(p, `legs.${i}.cost`, l.cost)}</div>` : ''}</div>`;
}
function itemForm() {
  const p = state.project, f = form, b = f.data, type = b.type;
  const head = `<span class="dot" style="--tc:var(--t-${type})">${icon(type)}</span><h2>${f.isNew ? '添加' : '编辑'}${type === 'stay' ? '住宿' : SHORT[type]}</h2>`;
  let content = '';
  if (type === 'transport') {
    content += `<div class="section"><h4>${b.legs.length > 1 ? '分程' : '交通'}</h4>${b.legs.map((l, i) => legBlock(p, l, i, b.legs.length, f.costMode)).join('')}
      ${b.legs.length < 30 ? `<button class="btn sm" data-act="leg-add">${icon('plus')}添加下一程（换乘）</button>` : ''}</div>`;
  } else if (type === 'stay') {
    const places = M.rememberedStays(p, f.dayId);
    content += `<div class="section"><h4>住宿</h4>${seg('action', b.action, M.stayActions.map(a => [a, a]))}
      <div class="row">${field('酒店 / 住处', inp('place', b.place, 'list="stay-places" autofocus placeholder="例如：西湖国宾馆"'))}</div>
      <datalist id="stay-places">${places.map(x => `<option value="${esc(x)}">`).join('')}</datalist>
      ${places.length ? `<p class="hint">可从之前住过的地方中选择。</p>` : ''}</div>` + scheduleBlock(b.schedule);
  } else {
    const nameLabel = { activity: '景点 / 活动', meal: '餐厅 / 用餐', note: '标题', checklist: '清单名称' }[type];
    content += `<div class="section"><h4>基本信息</h4><div class="row">${field(nameLabel, inp('name', b.name, 'autofocus'))}</div>
      ${type === 'note' ? '' : `<div class="row">${field('地点', inp('location', b.location, 'placeholder="可选"'))}</div>`}</div>` + scheduleBlock(b.schedule);
    if (type === 'checklist') content += `<div class="section"><h4>事项 <button class="btn sm ghost" data-act="check-add">${icon('plus')}添加</button></h4><div class="list-edit">${b.checks.map((c, i) => `<div class="li"><input type="checkbox" data-k="checks.${i}.done" data-t="bool" ${c.done ? 'checked' : ''} aria-label="完成"><input type="text" data-k="checks.${i}.text" value="${esc(c.text)}" placeholder="事项内容"><button class="icon-btn sm" data-act="check-del" data-i="${i}" aria-label="删除">${icon('x')}</button></div>`).join('') || '<p class="hint" style="margin:0">还没有事项。</p>'}</div></div>`;
  }
  if (type !== 'transport' && p.days.length > 1) content += `<div class="section"><h4>所在行程日</h4><div class="row">${field('日期', sel('__day', f.dayId, dayOptions(p)))}</div></div>`;
  if (M.hasBooking(b)) {
    const i = b.bookingInfo;
    content += `<div class="section"><h4>预订与预约</h4>${seg('booking', b.booking, Object.entries(M.bookings))}
      ${b.booking === 'none' ? '' : `<div class="row two">${field('预订平台', inp('bookingInfo.provider', i.provider, 'maxlength="200" placeholder="例如：携程、官网"'))}${field('确认号', inp('bookingInfo.confirmation', i.confirmation, 'maxlength="100" placeholder="订单号 / 确认码"'))}</div>
      <div class="row two">${field('联系方式', inp('bookingInfo.contact', i.contact, 'maxlength="200" placeholder="电话或邮箱"'))}${field('截止日期', `<input type="date" data-k="bookingInfo.deadline" value="${esc(i.deadline)}">`)}</div>
      <div class="row">${field('预订链接', inp('bookingInfo.link', i.link, 'type="url" inputmode="url" placeholder="https://"'))}</div>
      <div class="row">${field('预约说明', area('reservation', b.reservation, 'maxlength="1000" rows="2" placeholder="入场时段、取票方式等"'))}</div>`}</div>`;
  }
  if (M.hasCost(b)) {
    content += `<div class="section"><h4>费用</h4>`;
    if (type === 'transport' && b.legs.length > 1) content += seg('__costMode', f.costMode, [['total', '整体金额'], ['legs', '按分程填写']]);
    if (type !== 'transport' || f.costMode === 'total' || b.legs.length === 1) content += costRow(p, 'cost', b.cost);
    else content += '<p class="hint">在上方每一程中分别填写金额。</p>';
    content += '</div>';
  }
  content += `<div class="section"><h4>备注</h4>${field('', area('notes', b.notes, 'rows="3" placeholder="可选"')).replace('<span></span>', '')}</div>`;
  const foot = `${f.isNew ? '' : `<button class="btn ghost danger" data-act="item-del">${icon('trash')}删除</button>`}<span class="spacer"></span><button class="btn" data-act="dlg-close">取消</button><button class="btn primary" data-act="item-save">保存</button>`;
  return { head, content, foot };
}
const blankCostOut = c => c && c.amount !== null && c.amount !== '' && Number.isFinite(c.amount)
  ? (c.basis === 'person' ? { amount: c.amount, currency: c.currency, basis: 'person', count: c.count || 1 } : { amount: c.amount, currency: c.currency, basis: 'total' }) : null;
// Turns the loose editor draft back into an exact .trip module.
function buildItem(f) {
  const d = M.clone(f.data), type = d.type, trim = v => (v ?? '').trim();
  const out = { id: d.id, type, notes: trim(d.notes) };
  if (type === 'transport') {
    out.legs = d.legs.map(l => {
      const t = l.timing, timing = t.mode === 'duration' ? { mode: 'duration', minutes: t.minutes } : t.mode === 'period' ? { mode: 'period', label: trim(t.label) } : { mode: t.mode };
      const pt = x => ({ dayId: x.dayId, time: t.mode === 'time' ? x.time || '' : '', zone: x.zone });
      const leg = { mode: l.mode, service: M.noService.includes(l.mode) ? '' : trim(l.service), from: trim(l.from), to: trim(l.to), seat: trim(l.seat), timing, departure: pt(l.departure), arrival: pt(l.arrival) };
      const c = f.costMode === 'legs' && d.legs.length > 1 ? blankCostOut(l.cost) : null; if (c) leg.cost = c;
      return leg;
    });
  } else {
    const s = d.schedule;
    out.schedule = s.mode === 'period' ? { mode: 'period', label: trim(s.label) } : s.mode === 'time' ? { mode: 'time', start: s.start || '', end: s.end || '', endDayOffset: s.endDayOffset || 0 } : { mode: 'none' };
    if (type === 'stay') { out.place = trim(d.place); out.action = d.action; }
    else { out.name = trim(d.name); out.location = type === 'note' ? trim(d.location) : trim(d.location); if (type === 'checklist') out.checks = d.checks.map(c => ({ text: trim(c.text), done: !!c.done })).filter(c => c.text); }
  }
  if (M.hasBooking(out)) {
    const i = d.bookingInfo;
    out.booking = d.booking; out.reservation = trim(d.reservation);
    out.bookingInfo = { provider: trim(i.provider), confirmation: trim(i.confirmation), contact: trim(i.contact), link: M.checkLink(i.link || ''), deadline: i.deadline || '' };
  }
  if (M.hasCost(out)) out.cost = type === 'transport' && f.costMode === 'legs' && d.legs.length > 1 ? null : blankCostOut(d.cost);
  return out;
}
function saveItem() {
  sync(); const f = form;
  let b;
  try {
    if (f.data.type === 'stay') M.check(f.data.place.trim(), '请填写酒店或住处名称。');
    else if (f.data.type === 'transport') f.data.legs.forEach((l, i) => M.check(l.from.trim() && l.to.trim(), `请填写${f.data.legs.length > 1 ? `第 ${i + 1} 程的` : ''}出发地和目的地。`));
    else M.check(f.data.name.trim(), '请填写名称。');
    b = buildItem(f);
  } catch (e) { return formError(e.message); }
  const target = b.type === 'transport' ? b.legs[0].departure.dayId : f.dayId;
  const ok = tryApply(p => {
    let index = -1;
    if (!f.isNew) { const od = M.dayById(p, f.origDayId); index = od.items.findIndex(x => x.id === b.id); if (index >= 0) od.items.splice(index, 1); if (f.origDayId !== target) index = -1; }
    const td = M.dayById(p, target); if (index < 0) td.items.push(b); else td.items.splice(index, 0, b);
    if (b.type === 'stay') M.rememberStay(p, b.place);
  });
  if (ok) { closeDialog(); if (target !== state.dayId) { state.dayId = target; render(); } }
}

// ---------- Day editor ----------
function openDay(day) {
  const p = state.project, last = p.days.at(-1);
  const data = day ? { date: day.date, city: day.city, notes: day.notes } : { date: last ? M.addDays(last.date, 1) : today(), city: last?.city ?? '', notes: '' };
  openDialog({ kind: 'day', narrow: true, data, id: day?.id ?? null, render: dayForm });
}
function dayForm() {
  const p = state.project, f = form, d = f.data, known = [...new Set(p.days.map(x => x.city))];
  return {
    head: `<h2>${f.id ? '编辑行程日' : '添加行程日'}</h2>`,
    content: `<div class="row">${field('日期', `<input type="date" data-k="date" value="${esc(d.date)}" required>`)}</div>
      <div class="row">${field('城市', inp('city', d.city, 'list="cities" maxlength="200" autofocus placeholder="例如：杭州"'))}</div><datalist id="cities">${known.map(c => `<option value="${esc(c)}">`).join('')}</datalist>
      <div class="row">${field('当日备注', area('notes', d.notes, 'rows="3" placeholder="可选"'))}</div>`,
    foot: `${f.id ? `<button class="btn ghost danger" data-act="day-del">${icon('trash')}删除</button>` : ''}<span class="spacer"></span><button class="btn" data-act="dlg-close">取消</button><button class="btn primary" data-act="day-save">保存</button>`,
  };
}
function saveDay() {
  sync(); const f = form, d = f.data, city = d.city.trim();
  if (!M.isDate(d.date)) return formError('请选择有效日期。');
  if (!city) return formError('请填写城市。');
  if (state.project.days.some(x => x.date === d.date && x.id !== f.id)) return formError('该日期已经有行程日了。');
  let id = f.id;
  const ok = tryApply(p => {
    if (id) Object.assign(M.dayById(p, id), { date: d.date, city, notes: d.notes.trim() });
    else { const day = M.newDay(d.date, city); day.notes = d.notes.trim(); id = day.id; p.days.push(day); }
  });
  if (ok) { closeDialog(); state.dayId = id; render(); }
}
async function deleteDay() {
  const p = state.project, day = M.dayById(p, form.id);
  if (day.items.length && !await ask('删除行程日', `「${esc(day.city)}」这一天有 ${day.items.length} 个安排，会一并删除。`, [{ label: '取消', value: false }, { label: '删除', value: true, cls: 'primary' }])) return;
  if (tryApply(q => { q.days = q.days.filter(x => x.id !== day.id); })) { closeDialog(); toast('已删除行程日', { label: '撤销', run: () => undoRedo(true) }); }
}

// ---------- New project ----------
function openNewProject() {
  openDialog({ kind: 'new', narrow: true, data: { name: '', start: '', days: 3, city: '' }, render: () => ({
    head: '<h2>新建旅行项目</h2>',
    content: `<div class="row">${field('项目名称', inp('name', form.data.name, 'maxlength="200" autofocus placeholder="例如：杭州三日游"'))}</div>
      <div class="row">${field('出发日期', `<input type="date" data-k="start" value="${esc(form.data.start)}">`)}${field('天数', `<input type="number" data-k="days" data-t="int" min="1" max="60" value="${form.data.days}">`)}</div>
      <div class="row">${field('目的地城市', inp('city', form.data.city, 'maxlength="200" placeholder="例如：杭州"'))}</div>
      <p class="hint">填写出发日期后会自动建好每一天，之后可以逐日修改城市。也可以留空稍后再添加。</p>`,
    foot: `<span class="spacer"></span><button class="btn" data-act="dlg-close">取消</button><button class="btn primary" data-act="new-save">创建</button>`,
  }) });
}
async function createProject() {
  sync(); const d = form.data, name = d.name.trim();
  if (!name) return formError('请填写项目名称。');
  const p = M.create(name);
  if (d.start) {
    if (!M.isDate(d.start)) return formError('出发日期无效。');
    const n = Math.min(60, Math.max(1, d.days || 1)), city = d.city.trim() || '待定';
    for (let i = 0; i < n; i++) p.days.push(M.newDay(M.addDays(d.start, i), city));
  }
  try { M.validate(p); } catch (e) { return formError(e.message); }
  closeDialog(); await persist(p); go('#/p/' + encodeURIComponent(p.id));
}

// ---------- Settings ----------
function openSettings(section) {
  const p = state.project, s = p.settings, m = s.money, cs = M.currencyMap(p);
  const data = {
    name: p.name, description: p.description, notes: p.notes, dayStart: s.dayStart, timeZone: s.timeZone, features: { ...s.features },
    currency: m.currency, budget: m.budget, rates: Object.fromEntries(Object.keys(cs).filter(c => c !== 'CNY').map(c => [c, m.rates[c] ?? null])),
    custom: Object.entries(m.customCurrencies).map(([code, name]) => ({ code, name })), participants: s.participants.map(x => ({ ...x })),
  };
  openDialog({ kind: 'settings', data, section, render: settingsForm });
  if (section) setTimeout(() => dlg.querySelector(`[data-section="${section}"]`)?.scrollIntoView({ block: 'start' }), 60);
}
function settingsForm() {
  const d = form.data, cs = { ...M.currencies, ...Object.fromEntries(d.custom.filter(c => c.code).map(c => [c.code, c.name || c.code])) };
  const rateCodes = Object.keys(cs).filter(c => c !== 'CNY');
  return {
    head: '<h2>项目设置</h2>',
    content: `<div class="section"><h4>基本信息</h4><div class="row">${field('项目名称', inp('name', d.name, 'maxlength="200"'))}</div>
        <div class="row">${field('简介', inp('description', d.description, 'maxlength="500" placeholder="可选"'))}</div>
        <div class="row">${field('行程日编号', sel('dayStart', d.dayStart, [[1, '从 DAY 1 开始'], [0, '从 DAY 0 开始']], 'data-t="int"'))}${field('行程时区', sel('timeZone', d.timeZone, M.zones.map(z => [z, `${M.zoneNames[z]} (${z})`])))}</div></div>
      <div class="section"><h4>功能</h4>
        ${sw('features.budget', d.features.budget, '预算', '显示预算页与总预算')}
        ${sw('features.multiCurrency', d.features.multiCurrency, '多币种', '每笔费用可选择币种')}
        ${sw('features.multiTimezone', d.features.multiTimezone, '多时区', '交通的出发与到达可分别设置时区')}
        ${sw('features.multiPeople', d.features.multiPeople, '多人出行', '费用可按人计价')}</div>
      <div class="section" data-section="rates"><h4>预算及汇率</h4>
        <div class="row">${field('默认币种', sel('currency', d.currency, Object.entries(cs).map(([c, n]) => [c, `${c} · ${n}`])))}${field('总预算 (RMB)', numInp('budget', d.budget, 'placeholder="不设置"'))}</div>
        <p class="hint">汇率表示 1 单位外币可兑换多少人民币，用于汇总预算。留空表示未设置。</p>
        ${rateCodes.map(c => `<div class="rate-row"><span>1 ${c} <span style="color:var(--text-3)">${esc(cs[c])}</span> =</span><span style="display:flex;gap:8px;align-items:center"><input data-k="rates.${c}" data-t="num" type="number" step="any" min="0" inputmode="decimal" value="${d.rates[c] ?? ''}" placeholder="未设置"><span style="color:var(--text-3)">RMB</span></span></div>`).join('')}</div>
      <div class="section"><h4>自定义币种 <button class="btn sm ghost" data-act="cur-add">${icon('plus')}添加</button></h4>
        <div class="list-edit">${d.custom.map((c, i) => `<div class="li"><input type="text" data-k="custom.${i}.code" value="${esc(c.code)}" placeholder="代码，如 THB" maxlength="8" style="max-width:130px;text-transform:uppercase"><input type="text" data-k="custom.${i}.name" value="${esc(c.name)}" placeholder="名称，如 泰铢"><button class="icon-btn sm" data-act="cur-del" data-i="${i}" aria-label="删除">${icon('x')}</button></div>`).join('') || '<p class="hint" style="margin:0">除内置的 7 种货币外，可添加其他币种。</p>'}</div></div>
      <div class="section"><h4>同行人员 <button class="btn sm ghost" data-act="person-add">${icon('plus')}添加</button></h4>
        <div class="list-edit">${d.participants.map((x, i) => `<div class="li"><input type="text" data-k="participants.${i}.name" value="${esc(x.name)}" maxlength="200" placeholder="姓名">${d.participants.length > 1 ? `<button class="icon-btn sm" data-act="person-del" data-i="${i}" aria-label="删除">${icon('x')}</button>` : ''}</div>`).join('')}</div></div>
      <div class="section"><h4>项目备注</h4>${area('notes', d.notes, 'rows="4" placeholder="签证、行李、注意事项……" style="width:100%;border-radius:12px;border:1px solid var(--line);background:var(--surface);padding:10px 12px"')}</div>`,
    foot: `<span class="spacer"></span><button class="btn" data-act="dlg-close">取消</button><button class="btn primary" data-act="settings-save">保存</button>`,
  };
}
function saveSettings() {
  sync(); const d = form.data;
  const custom = {};
  for (const c of d.custom) {
    const code = (c.code || '').trim().toUpperCase(), name = (c.name || '').trim();
    if (!code && !name) continue;
    if (!/^[A-Z]{3,8}$/.test(code)) return formError('自定义币种代码应为 3 至 8 个英文字母。');
    if (M.currencies[code] || custom[code]) return formError(`币种 ${code} 重复。`);
    if (!name) return formError(`请填写币种 ${code} 的名称。`);
    custom[code] = name;
  }
  if (!d.name.trim()) return formError('请填写项目名称。');
  if (d.participants.some(x => !x.name.trim())) return formError('请填写同行人员姓名，或删除空行。');
  const rates = {};
  for (const [c, v] of Object.entries(d.rates)) if (v !== null && (M.currencies[c] || custom[c])) { if (!(v > 0)) return formError(`${c} 汇率应大于 0。`); rates[c] = v; }
  if (d.budget !== null && !(d.budget >= 0)) return formError('预算金额无效。');
  const ok = tryApply(p => {
    Object.assign(p, { name: d.name.trim(), description: d.description.trim(), notes: d.notes.trim() });
    const s = p.settings; s.dayStart = d.dayStart; s.timeZone = d.timeZone; s.features = { ...d.features };
    s.participants = d.participants.map(x => ({ id: x.id, name: x.name.trim() }));
    s.money = { currency: custom[d.currency] || M.currencies[d.currency] ? d.currency : 'CNY', customCurrencies: custom, rates, budget: d.budget };
  });
  if (ok) { closeDialog(); if (state.tab === 'budget' && !state.project.settings.features.budget) go('#/p/' + encodeURIComponent(state.project.id)); toast('设置已保存'); }
}

// ---------- Calendar export ----------
function openCalendar() {
  const p = state.project;
  if (!p.days.length) return toast('请先添加行程日');
  const missing = Cal.untimed(p);
  if (missing.length) {
    openDialog({ kind: 'cal-missing', narrow: true, data: {}, render: () => ({
      head: `<span class="dot" style="--tc:var(--warn)">${icon('calendar')}</span><h2>还有安排没有具体时间</h2>`,
      content: `<p style="margin:0 0 12px;color:var(--text-2)">导出日历要求每个安排都有具体时间（交通需要每一程都有出发时间）。共有 ${missing.length} 个安排未填写：</p>
        <ul style="margin:0 0 8px;padding-left:20px;color:var(--text-2)">${missing.slice(0, 6).map(e => `<li>DAY ${M.dayNumber(p, e.day)} · ${esc(M.title(e.item) || SHORT[e.item.type])}</li>`).join('')}${missing.length > 6 ? `<li>还有 ${missing.length - 6} 个……</li>` : ''}</ul>`,
      foot: `<span class="spacer"></span><button class="btn" data-act="dlg-close">稍后</button><button class="btn primary" data-act="cal-fix">填写时间</button>`,
    }) });
    return;
  }
  const saved = S.pref.get('calendar', { dayOverview: true, reminderMinutes: 0, costs: false });
  openDialog({ kind: 'calendar', narrow: true, data: saved, render: () => ({
    head: `<span class="dot" style="--tc:var(--accent)">${icon('calendar')}</span><h2>导出日历</h2>`,
    content: `<p class="hint" style="margin:0 0 12px">生成 .ics 文件，可导入苹果日历、Outlook、Google 日历等。每个安排都是独立事件；再次导出后导入会更新原有事件，不会重复。</p>
      ${sw('dayOverview', form.data.dayOverview, '每日全天概览', '每天一个全天事件，列出当天安排')}
      ${sw('costs', form.data.costs, '包含金额', '在事件说明中写入费用')}
      <div class="row" style="margin-top:14px">${field('提前提醒', sel('reminderMinutes', form.data.reminderMinutes, [[0, '不提醒'], [15, '提前 15 分钟'], [30, '提前 30 分钟'], [60, '提前 1 小时'], [120, '提前 2 小时'], [1440, '提前 1 天']], 'data-t="int"'))}</div>`,
    foot: `<span class="spacer"></span><button class="btn" data-act="dlg-close">取消</button><button class="btn primary" data-act="cal-export">${icon('download')}导出 .ics</button>`,
  }) });
}
function exportCalendar() {
  sync(); const opts = form.data; S.pref.set('calendar', opts);
  try { const r = Cal.write(state.project, opts); download(fileName(state.project.name) + '.ics', r.text, 'text/calendar;charset=utf-8'); closeDialog(); toast(`已导出 ${r.events} 个日历事件`); }
  catch (e) { formError(e.message); }
}
// Switches to the itinerary day holding a module and opens its editor. Uses replaceState so no
// hashchange (which closes dialogs) fires.
function showItem(dayId, id, error = '') {
  const p = state.project; closeDialog();
  state.tab = 'itinerary'; state.dayId = dayId;
  history.replaceState(null, '', '#/p/' + encodeURIComponent(p.id) + '/itinerary');
  render();
  const f = findItem(p, id); if (!f) return;
  app.querySelector(`.item[data-id="${id}"]`)?.scrollIntoView({ block: 'center' });
  openItem(f.day.id, f.item, false, error);
}
function fixCalendar() { const first = Cal.untimed(state.project)[0]; showItem(first.day.id, first.item.id, '导出日历需要填写具体时间。'); }

// ---------- Menus ----------
function menu(anchor, items) {
  closeMenu();
  const m = document.createElement('div'); m.className = 'menu'; m.setAttribute('role', 'menu');
  m.innerHTML = items.map((x, i) => x === '-' ? '<hr>' : `<button role="menuitem" data-i="${i}" class="${x.danger ? 'danger' : ''}">${icon(x.icon)}${esc(x.label)}</button>`).join('');
  document.body.append(m);
  const r = anchor.getBoundingClientRect(), w = m.offsetWidth, h = m.offsetHeight;
  m.style.left = Math.max(8, Math.min(innerWidth - w - 8, r.right - w)) + 'px';
  m.style.top = (r.bottom + h + 8 > innerHeight ? Math.max(8, r.top - h - 6) : r.bottom + 6) + 'px';
  m.addEventListener('click', e => { const b = e.target.closest('[data-i]'); if (!b) return; closeMenu(); items[+b.dataset.i].run(); });
  setTimeout(() => m.querySelector('button')?.focus(), 0);
}
function closeMenu() { $$('.menu').forEach(m => m.remove()); }
function projectMenu(anchor, id) {
  const rec = state.records.find(r => r.id === id); if (!rec) return;
  const inside = state.project?.id === id, p = inside ? state.project : rec.project;
  const items = [];
  if (inside) items.push({ icon: 'calendar', label: '导出日历 (.ics)', run: openCalendar }, { icon: 'settings', label: '项目设置', run: () => openSettings() });
  items.push({ icon: 'download', label: '导出 .trip 文件', run: () => exportTrip(p) });
  items.push({ icon: 'copy', label: '创建副本', run: async () => { const c = M.duplicate(p); await persist(c); toast('已创建副本「' + c.name + '」', { label: '打开', run: () => go('#/p/' + encodeURIComponent(c.id)) }); if (!inside) render(); } });
  if (inside) items.push('-', { icon: themeIcon(), label: '外观：' + THEME_LABEL[S.pref.get('theme', 'auto')], run: cycleTheme });
  items.push('-', { icon: 'trash', label: '删除项目', danger: true, run: () => deleteProject(rec) });
  menu(anchor, items);
}
async function deleteProject(rec) {
  const p = state.project?.id === rec.id ? state.project : rec.project;
  if (!await ask('删除项目', `确定删除「${esc(p.name)}」吗？删除后只能通过之前导出的 .trip 文件恢复。`, [{ label: '取消', value: false }, { label: '删除', value: true, cls: 'primary' }])) return;
  await S.remove(rec.id); state.records = state.records.filter(r => r.id !== rec.id);
  if (state.project?.id === rec.id) { state.project = null; go('#/'); } else render();
  toast('已删除「' + p.name + '」', { label: '撤销', run: async () => { await persist(p); render(); } });
}
function itemMenu(anchor, id) {
  const p = state.project, f = findItem(p, id); if (!f) return;
  const { day, index, item } = f;
  menu(anchor, [
    { icon: 'edit', label: '编辑', run: () => openItem(day.id, item, false) },
    ...(index > 0 ? [{ icon: 'up', label: '上移', run: () => move(id, -1) }] : []),
    ...(index < day.items.length - 1 ? [{ icon: 'down', label: '下移', run: () => move(id, 1) }] : []),
    { icon: 'copy', label: '复制一份', run: () => tryApply(q => { const d = M.dayById(q, day.id); const c = M.clone(item); c.id = M.uid(); d.items.splice(index + 1, 0, c); }) },
    '-', { icon: 'trash', label: '删除', danger: true, run: () => deleteItem(id) },
  ]);
}
function move(id, delta) {
  tryApply(p => { const f = findItem(p, id), items = f.day.items; items.splice(f.index, 1); items.splice(f.index + delta, 0, f.item); });
}
function deleteItem(id) {
  if (tryApply(p => { const f = findItem(p, id); f.day.items.splice(f.index, 1); })) { closeDialog(); toast('已删除', { label: '撤销', run: () => undoRedo(true) }); }
}

// ---------- Events ----------
const ACTIONS = {
  'theme': cycleTheme,
  'import': () => fileInput.click(),
  'new-project': openNewProject,
  'new-save': createProject,
  'open': el => go('#/p/' + encodeURIComponent(el.dataset.id)),
  'project-menu': el => projectMenu(el, el.dataset.id),
  'home': () => go('#/'),
  'tab': el => go(el.dataset.href),
  'undo': () => undoRedo(true),
  'redo': () => undoRedo(false),
  'export': () => exportTrip(state.project),
  'settings': el => openSettings(el.dataset.section),
  'settings-save': saveSettings,
  'calendar': openCalendar,
  'cal-export': exportCalendar,
  'cal-fix': fixCalendar,
  'day': el => { state.dayId = el.dataset.id; S.pref.set('day.' + state.project.id, state.dayId); render(); if (matchMedia('(min-width: 961px)').matches) window.scrollTo({ top: 0, behavior: 'smooth' }); else app.querySelector('.day-chip[aria-current="true"]')?.scrollIntoView({ inline: 'center', block: 'nearest', behavior: 'smooth' }); },
  'day-new': () => openDay(null),
  'day-edit': el => openDay(M.dayById(state.project, el.dataset.id)),
  'day-save': saveDay,
  'day-del': deleteDay,
  'item-new': el => { const d = currentDay(); openItem(d.id, M.newItem(el.dataset.type, state.project, d.id), true); },
  'item-edit': el => { const f = findItem(state.project, el.dataset.id); if (f) openItem(f.day.id, f.item, false); },
  'item-menu': el => itemMenu(el, el.dataset.id),
  'item-save': saveItem,
  'item-del': () => deleteItem(form.data.id),
  'goto-item': el => showItem(el.dataset.day, el.dataset.id),
  'booking-filter': el => { S.pref.set('bookingFilter', el.dataset.v); render(); },
  'dlg-close': closeDialog,
  'set': el => {
    sync(); const k = el.dataset.k, v = el.dataset.t === 'int' ? +el.dataset.v : el.dataset.v;
    if (k === '__costMode') form.costMode = v; else setPath(form.data, k, v);
    form.error = ''; renderForm();
  },
  'leg-add': () => { sync(); const legs = form.data.legs, prev = legs.at(-1), l = M.newLeg(state.project, form.dayId, prev); l.cost = blankCost(state.project); l.timing = { minutes: 60, label: '', ...l.timing, mode: prev.timing.mode }; legs.push(l); renderForm(); dlg.querySelector('.d-body').scrollTop += 400; },
  'leg-del': el => {
    sync(); const legs = form.data.legs; legs.splice(+el.dataset.i, 1);
    if (legs.length === 1 && form.costMode === 'legs') { if (legs[0].cost.amount !== null) form.data.cost = { ...legs[0].cost }; form.costMode = 'total'; }
    renderForm();
  },
  'check-add': () => { sync(); form.data.checks.push({ text: '', done: false }); renderForm(); const all = $$('[data-k^="checks."][type="text"]', dlg); all.at(-1)?.focus(); },
  'check-del': el => { sync(); form.data.checks.splice(+el.dataset.i, 1); renderForm(); },
  'cur-add': () => { sync(); form.data.custom.push({ code: '', name: '' }); renderForm(); },
  'cur-del': el => { sync(); form.data.custom.splice(+el.dataset.i, 1); renderForm(); },
  'person-add': () => { sync(); form.data.participants.push({ id: M.uid(), name: '' }); renderForm(); $$('[data-k^="participants."]', dlg).at(-1)?.focus(); },
  'person-del': el => { sync(); form.data.participants.splice(+el.dataset.i, 1); renderForm(); },
  'check': el => { const f = findItem(state.project, el.dataset.id), i = +el.dataset.i; tryApply(p => { const x = findItem(p, f.item.id).item; x.checks[i].done = el.checked; }); },
};
document.addEventListener('click', e => {
  if (!e.target.closest('.menu')) closeMenu();
  if (e.target.closest('[data-stop]')) return;
  const el = e.target.closest('[data-act]'); if (!el) return;
  // Checkbox toggles inside a card must not also open the card's editor.
  if (el.dataset.act === 'check') { e.stopPropagation(); ACTIONS.check(el); return; }
  if (el.dataset.act === 'item-edit' && e.target.closest('button,input,label,a')) return;
  e.preventDefault(); ACTIONS[el.dataset.act]?.(el, e);
});
dlg.addEventListener('change', e => {
  const el = e.target;
  if (form?.kind === 'item' && el.dataset.k === '__day') { form.dayId = el.value; return; }
  if (el.hasAttribute('data-re')) { sync(); renderForm(); }
});
dlg.addEventListener('submit', e => e.preventDefault());
document.addEventListener('keydown', e => {
  const typing = /^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement?.tagName);
  if (e.key === 'Escape') closeMenu();
  if (e.key === 'Enter' && e.target.classList?.contains('item') && !dlg.open) { e.preventDefault(); ACTIONS['item-edit'](e.target); }
  if (dlg.open && (e.ctrlKey || e.metaKey) && e.key === 'Enter') { const save = dlg.querySelector('.d-foot .btn.primary'); save?.click(); return; }
  if (!state.project || dlg.open || typing) return;
  const k = e.key.toLowerCase();
  if ((e.ctrlKey || e.metaKey) && k === 'z' && !e.shiftKey) { e.preventDefault(); undoRedo(true); }
  else if ((e.ctrlKey || e.metaKey) && (k === 'y' || (k === 'z' && e.shiftKey))) { e.preventDefault(); undoRedo(false); }
});
addEventListener('hashchange', route);
addEventListener('resize', closeMenu);
addEventListener('scroll', closeMenu, { passive: true });
matchMedia('(prefers-color-scheme: dark)').addEventListener?.('change', applyTheme);

function render() { closeMenu(); if (state.project) renderProject(); else renderHome(); }

(async () => {
  applyTheme();
  await S.open();
  navigator.storage?.persist?.().catch(() => {});
  try { state.records = await S.all(); } catch { state.records = []; }
  route();
})();
})();
