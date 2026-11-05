// 旅行规划 · 网页版. Mirrors the Windows app (src/Trip.WinUI, src/Trip.App/ViewModels): the same sidebar,
// tabs, module cards, dialogs and menus, minus the features the web edition leaves out. Projects live in
// IndexedDB (TripStore) and travel as .trip v5 files.
(() => {
'use strict';
const M = TripModel, Cal = TripCalendar, S = TripStore;
const $ = (s, r = document) => r.querySelector(s), $$ = (s, r = document) => [...r.querySelectorAll(s)];
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const dlg = $('#dialog'), fileInput = $('#file-input');

const ICONS = {
  add: '<path d="M8 3v10M3 8h10"/>',
  open: '<path d="M2 12.5V4.5A1.5 1.5 0 0 1 3.5 3h2.6l1.4 1.5h4.5A1.5 1.5 0 0 1 13.5 6v1"/><path d="M2 12.5 3.8 8a1.5 1.5 0 0 1 1.4-1h8.6l-1.6 5a1.5 1.5 0 0 1-1.4 1H3.4"/>',
  doc: '<path d="M4 2h5l3 3v9H4z"/><path d="M9 2v3h3"/>',
  gear: '<circle cx="8" cy="8" r="2.3"/><path d="M8 1.5v1.7M8 12.8v1.7M1.5 8h1.7M12.8 8h1.7M3.4 3.4l1.2 1.2M11.4 11.4l1.2 1.2M3.4 12.6l1.2-1.2M11.4 4.6l1.2-1.2"/>',
  more: '<circle cx="3.5" cy="8" r=".9" fill="currentColor"/><circle cx="8" cy="8" r=".9" fill="currentColor"/><circle cx="12.5" cy="8" r=".9" fill="currentColor"/>',
  undo: '<path d="M5.5 9 2.5 6l3-3"/><path d="M2.5 6h7a3.8 3.8 0 0 1 0 7.6H7"/>',
  redo: '<path d="m10.5 9 3-3-3-3"/><path d="M13.5 6h-7a3.8 3.8 0 0 0 0 7.6H9"/>',
  chev: '<path d="m4 6 4 4 4-4"/>',
  close: '<path d="m4 4 8 8M12 4l-8 8"/>',
  menu: '<path d="M2.5 4h11M2.5 8h11M2.5 12h11"/>',
  back: '<path d="M7 3.5 2.5 8 7 12.5M2.5 8h11"/>',
  system: '<rect x="2" y="2.5" width="12" height="8.5" rx="1.3"/><path d="M6 14h4M8 11v3"/>',
  sun: '<circle cx="8" cy="8" r="2.8"/><path d="M8 1.5v1.4M8 13.1v1.4M1.5 8h1.4M13.1 8h1.4M3.4 3.4l1 1M11.6 11.6l1 1M3.4 12.6l1-1M11.6 4.4l1-1"/>',
  moon: '<path d="M13.5 9.6A5.8 5.8 0 1 1 6.4 2.5a4.6 4.6 0 0 0 7.1 7.1z"/>',
};
const icon = n => `<svg class="i" viewBox="0 0 16 16" aria-hidden="true">${ICONS[n]}</svg>`;
const PICK = { activity: ['🏞️', '游览、拍摄、预约'], transport: ['🚆', '航班、铁路、换乘'], stay: ['🏨', '入住、退房、回酒店'], meal: ['🍽️', '餐厅与用餐安排'], note: ['📝', '备注、资料、安排'], checklist: ['✅', '准备、携带、核对'] };
const TYPE_KEYS = Object.keys(M.types);

const state = { records: [], project: null, view: 'itinerary', dayId: null, page: null, filterType: '', filterStatus: '', status: '' };
const sessions = new Map(); // project id → { undo, redo }, kept in memory like the Windows edit sessions
let form = null;

// ---------- Motion (WinUI theme animations: PopIn, Reposition + Fade, ContentDialog scale) ----------
const EASE = 'cubic-bezier(.1,.9,.2,1)', EASE_IN = 'cubic-bezier(.7,0,1,.5)';
const Motion = {
  get on() { return !matchMedia('(prefers-reduced-motion: reduce)').matches; },
  play(el, frames, o = {}) {
    if (!el?.animate || !Motion.on) return Promise.resolve();
    return el.animate(frames, { duration: 260, easing: EASE, ...o }).finished.catch(() => {});
  },
  enter: (el, delay = 0, y = 10, from = .75) => Motion.play(el, [{ opacity: from, transform: `translateY(${y}px)` }, { opacity: 1, transform: 'none' }], { delay, fill: 'backwards' }),
  pop: (el, delay = 0) => Motion.play(el, [{ opacity: 0, transform: 'translateY(12px)' }, { opacity: 1, transform: 'none' }], { duration: 320, delay, fill: 'backwards' }),
  exit: el => Motion.play(el, [{ opacity: 1, transform: 'none' }, { opacity: 0, transform: 'scale(.96)' }], { duration: 170, easing: EASE_IN, fill: 'forwards' }),
  collapse(el) {
    if (!el || !Motion.on) return Promise.resolve();
    const h = el.getBoundingClientRect().height;
    return Motion.play(el, [{ height: h + 'px', opacity: 1, overflow: 'hidden' }, { height: '0px', opacity: 0, marginTop: '0px', marginBottom: '0px', paddingTop: '0px', paddingBottom: '0px', overflow: 'hidden' }], { duration: 200, easing: EASE_IN, fill: 'forwards' });
  },
  stagger: (els, step = 24, max = 10) => els.forEach((el, i) => Motion.enter(el, Math.min(i, max) * step)),
};
const rects = sel => new Map($$(sel).map(el => [el.dataset.id, el.getBoundingClientRect()]));
// FLIP: elements that moved slide from their old position; new ones pop in.
function flip(sel, before, popNew = true) {
  for (const el of $$(sel)) {
    const r0 = before.get(el.dataset.id);
    if (!r0) { if (popNew) Motion.pop(el); continue; }
    const r1 = el.getBoundingClientRect(), dx = r0.left - r1.left, dy = r0.top - r1.top;
    if (Math.abs(dx) > 1 || Math.abs(dy) > 1) Motion.play(el, [{ transform: `translate(${dx}px,${dy}px)` }, { transform: 'none' }]);
  }
}

// ---------- Formatting ----------
const pad = n => String(n).padStart(2, '0');
const today = () => { const d = new Date(); return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`; };
const n2 = n => Number(n).toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const rmb = n => n === null || n === undefined ? '汇率待填写' : 'RMB ' + n2(n);
const fileName = s => s.replace(/[\\/:*?"<>|\u0000-\u001f]/g, '_').trim().slice(0, 120) || '旅行';
const narrow = () => matchMedia('(max-width: 899px)').matches;

// ---------- Toast (Notice) ----------
let toastTimer;
function toast(msg, action) {
  const t = $('#toast');
  t.innerHTML = `<span>${esc(msg)}</span>` + (action ? `<button type="button">${esc(action.label)}</button>` : '');
  if (action) t.querySelector('button').onclick = () => { t.classList.remove('show'); action.run(); };
  t.classList.remove('show'); void t.offsetWidth; t.classList.add('show');
  clearTimeout(toastTimer); toastTimer = setTimeout(() => t.classList.remove('show'), action ? 6000 : 3200);
}

// ---------- Dialogs (PlannerDialog / FormEditor) ----------
const getPath = (o, path) => path.split('.').reduce((x, k) => x?.[k], o);
function setPath(o, path, v) { const ks = path.split('.'); let x = o; for (const k of ks.slice(0, -1)) x = x[k] ??= {}; x[ks.at(-1)] = v; }
function sync() { if (!form) return; for (const el of $$('input[data-k],select[data-k],textarea[data-k]', dlg)) setPath(form.data, el.dataset.k, el.dataset.t === 'bool' ? el.checked : el.value); }
const fld = (label, inner, hint = '') => `<label class="field"><span>${esc(label)}</span>${inner}${hint ? `<small>${esc(hint)}</small>` : ''}</label>`;
const txt = (k, v, a = '') => `<input data-k="${k}" value="${esc(v ?? '')}" ${a}>`;
const sel = (k, v, opts, a = '') => `<select data-k="${k}" ${a}>${opts.map(([val, l]) => `<option value="${esc(val)}"${String(val) === String(v) ? ' selected' : ''}>${esc(l)}</option>`).join('')}</select>`;
const area = (k, v, a = '') => `<textarea data-k="${k}" rows="3" ${a}>${esc(v ?? '')}</textarea>`;
const tog = (k, v, label) => `<label class="toggle"><input type="checkbox" data-k="${k}" data-t="bool" data-re ${v ? 'checked' : ''}><span>${esc(label)}</span></label>`;
const row = (cls, ...cells) => `<div class="frow ${cls}">${cells.join('')}</div>`;
const sec = (key, title, body, actions = '') => `<section class="section" data-sec="${esc(key)}">${title ? `<h4>${esc(title)}</h4>` : ''}${body}${actions ? `<div class="sec-actions">${actions}</div>` : ''}</section>`;
const act = (a, label, extra = '') => `<button type="button" class="btn" data-act="${a}" ${extra}>${esc(label)}</button>`;

function renderForm(first = false) {
  if (!form) return;
  const content = $('.d-content', dlg), top = content?.scrollTop ?? 0;
  const oldSecs = new Set($$('[data-sec]', dlg).map(e => e.dataset.sec)), oldKeys = new Set($$('[data-k]', dlg).map(e => e.dataset.k));
  const r = form.render();
  dlg.className = form.narrow ? 'narrow' : '';
  dlg.innerHTML = `<div class="d-content"><div class="d-title"><h2>${esc(r.title)}</h2>${r.closeX ? `<button class="btn subtle icon" data-act="dlg-close" aria-label="关闭">${icon('close')}</button>` : ''}</div><div class="d-body">${r.body}</div></div>
    <div class="d-error" role="alert">${esc(form.error || '')}</div>${r.foot ? `<div class="d-foot">${r.foot}</div>` : ''}`;
  $('.d-content', dlg).scrollTop = top;
  if (first) return;
  // Sections and fields that appeared because of a choice slide in, like WinUI's RepositionThemeTransition.
  for (const el of $$('[data-sec]', dlg)) if (!oldSecs.has(el.dataset.sec)) Motion.enter(el, 0, 8, 0);
  for (const el of $$('[data-k]', dlg)) if (!oldKeys.has(el.dataset.k) && oldSecs.has(el.closest('[data-sec]')?.dataset.sec)) Motion.enter(el.closest('.field, .toggle, .check') || el, 0, 6, 0);
}
function formError(msg) {
  if (!form) return toast(msg);
  form.error = msg; const el = $('.d-error', dlg); if (el) { el.textContent = msg; Motion.play(el, [{ transform: 'translateX(-6px)' }, { transform: 'translateX(5px)' }, { transform: 'none' }], { duration: 260 }); }
}
let dialogAnims = [];
function animateDialog(frames, backdrop, o) {
  dialogAnims.forEach(a => a.cancel()); dialogAnims = [];
  if (!Motion.on || !dlg.animate) return Promise.resolve();
  const a = dlg.animate(frames, { easing: EASE, ...o }); dialogAnims.push(a);
  try { dialogAnims.push(dlg.animate(backdrop, { ...o, pseudoElement: '::backdrop' })); } catch { /* pseudo-element animation unsupported */ }
  return a.finished.catch(() => {});
}
const isSheet = () => matchMedia('(max-width: 640px)').matches;
function openDialog(f) {
  const wasOpen = dlg.open; form = f; renderForm(true);
  if (!wasOpen) {
    dlg.showModal();
    animateDialog(isSheet() ? [{ transform: 'translateY(48px)', opacity: .4 }, { transform: 'none', opacity: 1 }] : [{ transform: 'scale(1.05)', opacity: 0 }, { transform: 'none', opacity: 1 }], [{ opacity: 0 }, { opacity: 1 }], { duration: isSheet() ? 300 : 250 });
  } else { dialogAnims.forEach(a => a.cancel()); dialogAnims = []; Motion.enter($('.d-content', dlg), 0, 8, .4); }
  setTimeout(() => { const el = $('[autofocus]', dlg); if (el && !narrow()) el.focus(); }, 40);
}
async function closeDialog() {
  if (!dlg.open) { form = null; return; }
  form = null;
  await animateDialog(isSheet() ? [{ transform: 'none' }, { transform: 'translateY(60px)', opacity: 0 }] : [{ transform: 'none', opacity: 1 }, { transform: 'scale(1.05)', opacity: 0 }], [{ opacity: 1 }, { opacity: 0 }], { duration: 150, easing: EASE_IN, fill: 'forwards' });
  // A dialog opened while this one was leaving keeps the element (openDialog cancelled the exit).
  if (!form) { dlg.close(); dialogAnims.forEach(a => a.cancel()); dialogAnims = []; }
}
dlg.addEventListener('cancel', e => { e.preventDefault(); if (form?.resolve) form.resolve(null); closeDialog(); });
dlg.addEventListener('close', () => { if (!dlg.open) form = null; });
// Confirm dialogs put the confirming button on the right (PlannerDialog.ConfirmOnRight).
function confirmBox(title, text, primary = '确定', extra = null) {
  return new Promise(resolve => {
    openDialog({ narrow: true, resolve, render: () => ({
      title, body: `<p class="d-text">${esc(text)}</p>`,
      foot: `<button class="btn" data-act="confirm" data-v="">取消</button>${extra ? `<button class="btn" data-act="confirm" data-v="${extra.value}">${esc(extra.label)}</button>` : ''}<button class="btn accent" data-act="confirm" data-v="yes" autofocus>${esc(primary)}</button>`,
    }) });
  });
}
const formFoot = (label = '保存') => `<button class="btn accent" data-act="form-save">${esc(label)}</button><button class="btn" data-act="dlg-close">取消</button>`;

// ---------- Theme ----------
function applyTheme() {
  const t = S.pref.get('theme', 'System');
  if (t === 'System') delete document.documentElement.dataset.theme; else document.documentElement.dataset.theme = t.toLowerCase();
  const dark = t === 'Dark' || (t === 'System' && matchMedia('(prefers-color-scheme: dark)').matches);
  $('meta[name="theme-color"]').content = dark ? '#1d1f23' : '#e7edf4';
}
function setTheme(t) {
  S.pref.set('theme', t);
  if (document.startViewTransition && Motion.on) document.startViewTransition(applyTheme); else applyTheme();
}

// ---------- Projects & persistence ----------
const session = () => { const id = state.project?.id; if (!sessions.has(id)) sessions.set(id, { undo: [], redo: [] }); return sessions.get(id); };
let settingsReturn = '#/';
async function persist(p = state.project, quiet = false) {
  try {
    const rec = await S.put(M.clone(p));
    state.records = [...state.records.filter(r => r.id !== rec.id), rec];
    state.status = '';
  } catch (e) { state.status = '保存失败：' + (e.message || e); }
  if (!quiet) { const el = $('#save-status'); if (el) el.textContent = statusText(); }
}
const statusText = () => state.status || (S.persistent ? '自动保存已开启' : '浏览器存储不可用，关闭页面前请导出 .trip');
// Every edit: change a copy, validate against the .trip contract, then commit with undo (EditSession.Apply).
function apply(change, { mode = 'flip', silent = false } = {}) {
  const next = M.clone(state.project); change(next); M.sortDays(next); M.validate(next);
  const before = JSON.stringify(state.project);
  if (before === JSON.stringify(next)) return false;
  const s = session(); s.undo.push(before); if (s.undo.length > 40) s.undo.shift(); s.redo = [];
  state.project = next; persist();
  if (silent) updateHistory(); else refresh(mode);
  return true;
}
function tryApply(change, opts) { try { apply(change, opts); return true; } catch (e) { formError(e.message || '操作失败'); return false; } }
function history(back) {
  const s = session(), from = back ? s.undo : s.redo, to = back ? s.redo : s.undo;
  if (!from.length) return;
  to.push(JSON.stringify(state.project)); state.project = JSON.parse(from.pop());
  persist(); refresh('flip');
}

// ---------- Navigation ----------
function go(hash, replace = false) {
  if (location.hash === hash) return route();
  if (replace) { history_.replaceState(null, '', hash); route(); } else location.hash = hash;
}
const history_ = window.history;
const pid = () => encodeURIComponent(state.project.id);
function route() {
  closeMenu(); if (form && !form.keep) closeDialog();
  const h = location.hash;
  if (h === '#/settings') { state.page = 'settings'; renderAll(); return; }
  const prevPage = state.page; state.page = null;
  const m = h.match(/^#\/p\/([^/]+)(?:\/(\w+))?/);
  const id = m ? decodeURIComponent(m[1]) : null;
  const switched = (state.project?.id ?? null) !== id;
  if (switched) {
    const rec = id && state.records.find(r => r.id === id);
    state.project = rec ? M.clone(rec.project) : null;
    state.dayId = rec ? S.pref.get('day.' + id) : null;
    if (!rec && id) history_.replaceState(null, '', '#/');
  }
  const view = ['itinerary', 'budget', 'bookings'].includes(m?.[2]) ? m[2] : 'itinerary';
  const viewChanged = state.view !== view; state.view = view;
  if (state.view === 'budget' && state.project && !state.project.settings.features.budget) state.view = 'itinerary';
  if (switched || prevPage) {
    renderAll();
    if (state.project) { Motion.enter($('.editor-head'), 0, 6, .5); Motion.stagger($$('#view > *, #view .modules > *').slice(0, 14), 18); }
  } else if (viewChanged) { updateTabs(); renderView('enter'); }
  else renderAll();
}

// ---------- Shell: a home page (new / open / recent projects) and the itinerary editor ----------
const app = $('#app');
function shell() {
  app.innerHTML = `<div class="app" id="shell">
    <header class="titlebar"><button class="brand" data-act="home" title="返回首页"><img src="assets/icon.svg" alt=""><span>旅行规划</span></button><span class="grow"></span>
      <button class="btn subtle icon" data-act="app-settings" title="设置" aria-label="设置">${icon('gear')}</button></header>
    <main class="main" id="main"></main></div>
    <div class="drop-veil"><div>松开以打开 .trip 项目</div></div>`;
}
const main = () => $('#main');
function renderAll() {
  const m = main();
  if (state.page === 'settings') { m.innerHTML = `<section class="utility">${settingsPage()}</section>`; Motion.pop($('.utility')); document.title = '设置 · 旅行规划'; return; }
  if (!state.project) { m.innerHTML = homePage(); Motion.stagger($$('.home-hero > *, .home-actions > *, .recent > *, .p-card')); document.title = '旅行规划'; return; }
  m.innerHTML = `<div class="editor"><div class="editor-head" id="head"></div><div class="page-host" id="host"></div></div>`;
  renderHead();
  const host = $('#host'), p = state.project;
  host.innerHTML = `<div class="tabs-row"><div class="tabs" role="tablist">
      <button class="tab" role="tab" data-act="tab" data-v="itinerary">每日行程</button>
      ${p.settings.features.budget ? '<button class="tab" role="tab" data-act="tab" data-v="budget">预算</button>' : ''}
      <button class="tab" role="tab" data-act="tab" data-v="bookings">预订</button></div>
    <div class="history"><button class="btn icon" data-act="undo" title="撤销 Ctrl+Z" aria-label="撤销">${icon('undo')}</button><button class="btn icon" data-act="redo" title="重做 Ctrl+Y" aria-label="重做">${icon('redo')}</button></div></div>
    <div class="view" id="view"></div>`;
  updateTabs(); updateHistory(); renderView('none');
  document.title = p.name + ' · 旅行规划';
}
function refresh(mode) {
  if (!state.project) return renderAll();
  renderHead(); updateHistory();
  // The budget tab may have been switched off in project settings.
  if (!!$('.tab[data-v="budget"]') !== state.project.settings.features.budget) { if (state.view === 'budget') state.view = 'itinerary'; renderAll(); return; }
  renderView(mode);
}
function dateRange(p) {
  if (!p.days.length) return '尚未添加行程日';
  const a = p.days[0].date, b = p.days.at(-1).date;
  return (a === b ? a : `${a} – ${a.slice(0, 4) === b.slice(0, 4) ? b.slice(5) : b}`) + ` · ${p.days.length} 天`;
}
function ago(ms) {
  const s = (Date.now() - ms) / 1000;
  if (s < 60) return '刚刚'; if (s < 3600) return `${Math.floor(s / 60)} 分钟前`; if (s < 86400) return `${Math.floor(s / 3600)} 小时前`;
  const d = new Date(ms); return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}
function projectCard(r) {
  const p = r.project, cities = p.days.map(d => d.city).filter((c, i, a) => c !== a[i - 1]);
  return `<div class="p-card" data-id="${esc(r.id)}" data-ctx="project"><button class="p-open" data-act="project" data-id="${esc(r.id)}">
      <span class="p-icon">${icon('doc')}</span><span class="p-text"><b>${esc(p.name)}</b><span class="caption">${esc(dateRange(p))}</span>
      ${cities.length ? `<span class="p-route">${esc(cities.slice(0, 5).join(' → '))}${cities.length > 5 ? ' …' : ''}</span>` : ''}
      <span class="caption">${M.entries(p).length} 个模块 · ${ago(r.updated)}更新</span></span></button>
    <button class="btn subtle icon p-more" data-act="project-menu" data-id="${esc(r.id)}" aria-label="更多操作">${icon('more')}</button></div>`;
}
function homePage() {
  const recs = [...state.records].sort((a, b) => b.updated - a.updated);
  return `<section class="home"><div class="home-hero"><img class="mark" src="assets/icon.svg" alt=""><h1>旅行规划</h1><p>按天安排景点、交通与住宿，记录预订信息，掌握预算。</p></div>
    <div class="home-actions"><button class="tile accent" data-act="new"><span class="tile-icon">${icon('add')}</span><span><b>新建项目</b><small>从空白项目开始规划旅程</small></span></button>
      <button class="tile" data-act="open"><span class="tile-icon">${icon('open')}</span><span><b>打开文件</b><small>打开 .trip 文件，也可以直接拖入窗口</small></span></button></div>
    ${S.persistent ? '' : '<p class="storage-note">此浏览器无法使用本地存储，关闭页面后数据会丢失，请及时导出 .trip 文件。</p>'}
    ${recs.length ? `<div class="recent"><h2>最近项目</h2><div class="p-grid">${recs.map(projectCard).join('')}</div></div>` : ''}</section>`;
}
function renderHead() {
  const p = state.project;
  $('#head').innerHTML = `<button class="btn subtle icon tall" data-act="home" title="返回首页" aria-label="返回首页">${icon('back')}</button>
    <div class="titles"><h1>${esc(p.name)}</h1><div class="caption" id="save-status">${esc(statusText())}</div></div>
    <div class="head-actions"><button class="btn tall wide" data-act="settings">项目设置</button><button class="btn tall" data-act="more" aria-haspopup="menu">更多 ${icon('chev').replace('class="i"', 'class="i chev"')}</button></div>`;
}
function updateTabs() { for (const t of $$('.tab')) t.setAttribute('aria-selected', String(t.dataset.v === state.view)); }
function updateHistory() {
  const s = session(), u = $('[data-act="undo"]'), r = $('[data-act="redo"]');
  if (u) u.disabled = !s.undo.length; if (r) r.disabled = !s.redo.length;
}

// ---------- Views ----------
function renderView(mode = 'flip') {
  const view = $('#view'); if (!view || !state.project) return;
  const top = view.scrollTop, left = $('.days', view)?.scrollLeft ?? 0;
  const mods = rects('.module'), days = rects('.day-btn');
  const kept = state.view === 'itinerary' && $('.day-strip', view);
  if (kept && kept.dataset.sig === stripSig(state.project)) {
    // Keep the day strip so the selected day's highlight animates instead of being rebuilt.
    const html = itineraryView();
    while (kept.nextElementSibling) kept.parentNode.removeChild(kept.nextElementSibling);
    kept.insertAdjacentHTML('afterend', html);
    for (const b of $$('.day-btn', kept)) b.classList.toggle('active', b.dataset.id === state.dayId);
  } else if (state.view === 'itinerary') { const rest = itineraryView(); view.innerHTML = stripView() + rest; }
  else view.innerHTML = state.view === 'budget' ? budgetView() : bookingsView();
  const strip = $('.days', view); if (strip) { strip.style.scrollBehavior = 'auto'; strip.scrollLeft = left; strip.style.scrollBehavior = ''; }
  if (mode === 'flip' || mode === 'none') view.scrollTop = top; else view.scrollTop = 0;
  if (mode === 'flip') { flip('.module', mods); flip('.day-btn', days); }
  if (mode === 'day') { flip('.day-btn', days); Motion.stagger([...$$('.day-head, .day-divider', view), ...$$('.module, .no-modules', view), $('.modules-foot', view)].filter(Boolean)); }
  if (mode === 'enter') Motion.stagger([...view.children].flatMap(c => c.classList.contains('modules') ? [...c.children] : [c]).slice(0, 14), 18);
  if (state.view === 'budget') drawBars(mode === 'enter' || mode === 'day');
  const active = $('.day-btn.active', view);
  if (active && mode !== 'flip' && strip) { const r = active.getBoundingClientRect(), s = strip.getBoundingClientRect(); if (r.left < s.left || r.right > s.right) strip.scrollTo({ left: active.offsetLeft - 8, behavior: Motion.on ? 'smooth' : 'auto' }); }
}
const currentDay = () => { const p = state.project; return p.days.find(d => d.id === state.dayId) || p.days[0] || null; };
function selectDay(id) {
  if (id === state.dayId && currentDay()?.id === id) return;
  state.dayId = id; S.pref.set('day.' + state.project.id, id); renderView('day');
}

// ---------- Itinerary ----------
function bookingSummary(b) {
  if (!M.hasBooking(b)) return '';
  const i = b.bookingInfo, parts = [];
  if (i.confirmation) parts.push('确认号 ' + esc(i.confirmation));
  if (i.provider) parts.push(esc(i.provider));
  if (i.deadline) { const late = b.booking === 'pending' && i.deadline < today(); parts.push(`截止 ${i.deadline.slice(5)}` + (late ? '<span class="late">（已过期）</span>' : '')); }
  return parts.join('  ·  ');
}
function facts(b) {
  const out = [];
  if (b.type === 'stay') out.push(['行动', esc(b.action)]); else if (b.location) out.push(['地点', esc(b.location)]);
  if (b.reservation) out.push(['预约', esc(b.reservation)]);
  const booking = bookingSummary(b); if (booking) out.push(['预订', booking]);
  if (b.cost) out.push(['金额', esc(M.costText(b.cost))]);
  if (b.notes) out.push(['备注', esc(b.notes)]);
  return out;
}
function legRows(p, b) {
  return b.legs.map((l, i) => {
    const t = l.timing; let time = '';
    if (t.mode === 'duration') time = '时长 ' + M.duration(t.minutes);
    else if (t.mode === 'period') time = t.label;
    else if (t.mode === 'time') {
      const pt = x => M.dayById(p, x.dayId).date.slice(5) + ' ' + x.time;
      time = pt(l.departure) + ' → ' + pt(l.arrival);
      try { const a = M.pointUtc(p, l.departure), z = M.pointUtc(p, l.arrival); if (a !== null && z !== null) time += '  ·  ' + M.duration(Math.round((z - a) / 60000)); } catch { /* shown without duration */ }
    }
    const info = [l.mode, l.service, l.seat].filter(Boolean).join(' · ');
    return `<div class="leg-row"><span class="no">第 ${i + 1} 程</span><div><div class="route">${esc(l.from)} → ${esc(l.to)}</div>${info ? `<div class="info">${esc(info)}</div>` : ''}${time ? `<div class="when">${esc(time)}</div>` : ''}${l.cost ? `<div class="amount">金额：${esc(M.costText(l.cost))}</div>` : ''}</div></div>`;
  }).join('');
}
function moduleCard(p, d, b, i, count) {
  const badge = M.hasBooking(b) && (b.booking === 'booked' || b.booking === 'pending') ? `<span class="badge ${b.booking}">${M.bookings[b.booking]}</span>` : '';
  const fs = facts(b);
  return `<div class="module" data-id="${b.id}" data-type="${b.type}">
    <div class="time">${esc(M.schedule(b).replace(' — ', '\n'))}</div>
    <div class="card" data-ctx="module" data-id="${b.id}"><div class="card-body">
      <div class="card-top"><span class="type">${M.types[b.type]}</span><h3>${esc(M.title(b))}</h3>${badge}</div>
      ${b.type === 'transport' ? `<div class="legs">${legRows(p, b)}</div>` : ''}
      ${fs.length ? `<div class="facts">${fs.map(([l, t]) => `<div class="fact"><span>${l}</span><p>${t}</p></div>`).join('')}</div>` : ''}
      ${b.type === 'checklist' && b.checks.length ? `<div class="checks">${b.checks.map((c, k) => `<label class="check"><input type="checkbox" data-act="check" data-id="${b.id}" data-i="${k}" ${c.done ? 'checked' : ''}><span>${esc(c.text)}</span></label>`).join('')}</div>` : ''}
    </div><div class="card-actions">
      <button class="text-action" data-act="item-edit" data-id="${b.id}">编辑</button>
      <button class="text-action" data-act="up" data-id="${b.id}" ${i > 0 ? '' : 'disabled'}>上移</button>
      <button class="text-action" data-act="down" data-id="${b.id}" ${i < count - 1 ? '' : 'disabled'}>下移</button>
      <button class="text-action" data-act="item-menu" data-id="${b.id}">更多</button></div></div></div>`;
}
const stripSig = p => p.settings.dayStart + p.days.map(x => x.id + x.date + x.city).join('|');
function stripView() {
  const p = state.project, d = currentDay();
  return `<div class="day-strip" data-sig="${esc(stripSig(p))}"><div class="days">${p.days.map(x => `<button class="day-btn${x.id === d?.id ? ' active' : ''}" data-act="day" data-id="${x.id}"><span class="caption">DAY ${M.dayNumber(p, x)} · ${x.date.slice(5)}</span><strong>${esc(x.city)}</strong></button>`).join('')}</div>
      <button class="btn tint add-day" data-act="day-new" title="添加行程日" aria-label="添加行程日">＋</button></div>`;
}
function itineraryView() {
  const p = state.project, d = currentDay(); state.dayId = d?.id ?? null;
  const idx = d ? p.days.indexOf(d) : -1;
  return `<div class="day-head"><div><div class="cap">${d ? `DAY ${M.dayNumber(p, d)} · ${d.date}` : '先添加行程日，再安排活动与交通'}</div><h2>${esc(d ? d.city : '开始规划行程')}</h2>${d?.notes ? `<div class="notes">${esc(d.notes)}</div>` : ''}</div>
      ${d ? `<div class="acts"><button class="btn" data-act="day-edit">编辑当天</button><button class="btn" data-act="item-new">添加模块</button><button class="btn danger" data-act="day-delete">删除行程日</button></div>` : ''}</div>
    <div class="day-divider"></div>
    <div class="modules" data-ctx="blank">${d && d.items.length ? d.items.map((b, i) => moduleCard(p, d, b, i, d.items.length)).join('') : `<div class="no-modules">${d ? '这一天还没有安排。' : '点击右上角 ＋ 添加第一个行程日。'}</div>`}</div>
    <div class="modules-foot"><button class="btn add-module" data-act="item-new">＋ 添加行程模块</button>
      <div class="prev-next"><button class="btn" data-act="previous" ${idx > 0 ? '' : 'disabled'}>上一天</button><button class="btn" data-act="next" ${idx >= 0 && idx < p.days.length - 1 ? '' : 'disabled'}>下一天</button></div></div>`;
}
const findItem = (p, id) => { for (const d of p.days) { const i = d.items.findIndex(b => b.id === id); if (i >= 0) return { day: d, index: i, item: d.items[i] }; } return null; };
const moduleEl = id => $(`.module[data-id="${CSS.escape(id)}"]`);
function pulse(id) { const card = moduleEl(id)?.querySelector('.card'); if (!card) return; card.classList.remove('pulse'); void card.offsetWidth; card.classList.add('pulse'); const r = card.getBoundingClientRect(), v = $('#view').getBoundingClientRect(); if (r.top < v.top || r.bottom > v.bottom) card.scrollIntoView({ block: 'nearest', behavior: Motion.on ? 'smooth' : 'auto' }); }

// ---------- Bookings ----------
function bookingsView() {
  const p = state.project;
  const rows = M.entries(p).filter(({ item: b }) => (b.booking === 'pending' || b.booking === 'booked') && (!state.filterType || b.type === state.filterType) && (!state.filterStatus || b.booking === state.filterStatus));
  return `<div class="page-title"><h2>预订</h2></div>
    <div class="filters">${fld('', sel('', state.filterType, [['', '全部类别'], ...Object.entries(M.types)], 'data-filter="type" aria-label="类别"')).replace('<span></span>', '')}${fld('', sel('', state.filterStatus, [['', '全部状态'], ['pending', '待预订'], ['booked', '已预订']], 'data-filter="status" aria-label="状态"')).replace('<span></span>', '')}</div>
    <div class="book-head"><span>日期</span><span>类别</span><span>事项</span><span>状态</span><span>操作</span></div>
    <div class="book-list">${rows.length ? rows.map(({ day, item: b }) => bookRow(day, b)).join('') : '<div class="book-empty">没有符合条件的预订。在模块中将预订状态设为“待预订”或“已预订”后会显示在这里。</div>'}</div>`;
}
function bookRow(day, b) {
  const summary = bookingSummary(b);
  return `<div class="book-row" data-id="${b.id}"><span class="date">${day.date}</span><span class="type">${M.types[b.type]}</span>
    <div class="main"><div class="name">${esc(M.title(b))}</div>${b.reservation ? `<div class="res">${esc(b.reservation)}</div>` : ''}${summary ? `<div class="det">${summary}</div>` : ''}</div>
    <span class="st"><button class="btn" data-act="booking-toggle" data-id="${b.id}"><span class="status ${b.booking}">${M.bookings[b.booking]}</span></button></span>
    <span class="ed"><button class="btn" data-act="goto" data-day="${day.id}" data-id="${b.id}">编辑</button></span></div>`;
}

// ---------- Budget ----------
function budgetData() {
  const p = state.project, rows = M.rows(p), total = M.sum(p, rows), rates = p.settings.money.rates;
  const toRmb = r => r.currency === 'CNY' ? r.amount : Object.hasOwn(rates, r.currency) ? M.round(r.amount * rates[r.currency]) : null;
  const original = s => Object.entries(s.currencies).map(([c, v]) => `${c} ${n2(v)}`).join('\n');
  const cats = TYPE_KEYS.map(t => { const s = M.sum(p, rows.filter(r => r.type === t)); return { t, label: M.types[t], total: s.total, original: original(s), items: rows.filter(r => r.type === t) }; });
  const days = p.days.map(d => { const s = M.sum(p, rows.filter(r => r.date === d.date)); return { label: d.date + ' · ' + d.city, date: d.date, total: s.total, original: original(s) }; });
  return { p, rows, total, cats, days, toRmb, original };
}
function budgetView() {
  const { p, total, cats, days, toRmb } = budgetData(), limit = p.settings.money.budget;
  const left = limit !== null && total.total !== null ? M.round(limit - total.total) : null;
  const sum = cats.reduce((s, c) => s + (c.total || 0), 0);
  let ring;
  if (!M.rows(p).length) ring = '<div class="chart-msg">暂无费用</div>';
  else if (total.total === null) ring = '<div class="chart-msg">补全汇率后显示图表</div>';
  else if (sum <= 0) ring = '<div class="chart-msg">添加行程金额后显示费用占比</div>';
  else {
    const R = 70, W = 25, C = 2 * Math.PI * R, size = 2 * R + W + 8; let off = 0;
    const segs = cats.filter(c => c.total > 0).map(c => { const len = c.total / sum * C, s = off; off += len; return `<circle class="seg" cx="${size / 2}" cy="${size / 2}" r="${R}" fill="none" stroke="var(--c-${c.t})" stroke-width="${W}" stroke-dasharray="${len} ${C - len}" stroke-dashoffset="${-s}" data-len="${len}" data-c="${C}" transform="rotate(-90 ${size / 2} ${size / 2})"><title>${esc(c.label + '\n' + c.original)}</title></circle>`; }).join('');
    ring = `<svg class="ring" width="${size}" height="${size}" viewBox="0 0 ${size} ${size}" role="img" aria-label="费用分类">${segs}<text x="${size / 2}" y="${size / 2 - 6}" text-anchor="middle" font-size="10">合计 · 人民币</text><text x="${size / 2}" y="${size / 2 + 14}" text-anchor="middle" font-size="14" font-weight="600">¥ ${Math.round(sum).toLocaleString('en-US')}</text></svg>`;
  }
  const legend = cats.map(c => `<div class="legend-row" title="${esc(c.label + '\n' + (c.original || '暂无费用'))}"><i style="background:var(--c-${c.t})"></i><span>${c.label}</span><span>${rmb(c.total ?? (c.items.length ? null : 0))}</span></div>`).join('');
  const groups = cats.filter(c => c.items.length).map(c => `<div class="detail-group"><div class="detail-head" title="${esc(c.original)}"><strong>${c.label}</strong><strong>${rmb(c.total)}</strong></div>
      <div class="detail-head caption"><span>费用明细</span><span>合计（人民币）</span></div>
      ${c.items.map(r => `<div class="detail-item" title="${esc(r.currency + ' ' + n2(r.amount))}"><span class="d">${r.date}</span><span>${esc(r.name || M.types[r.type])}</span><span>${rmb(toRmb(r))}</span></div>`).join('')}</div>`).join('');
  const cur = Object.entries(total.currencies);
  return `<div class="page-title"><h2>预算</h2><button class="btn" data-act="settings">预算及汇率设置</button></div>
    <div class="panel metrics"><div><span class="caption">预算上限 · 人民币</span><strong>${limit === null ? '未设置' : rmb(limit)}</strong></div>
      <div><span class="caption">计划费用 · 人民币</span><strong>${rmb(total.total)}</strong></div>
      <div><span class="caption">剩余预算 · 人民币</span><strong class="${left !== null && left < 0 ? 'over' : ''}">${left === null ? '—' : rmb(left)}</strong></div></div>
    <p class="note-line">${cur.length ? '原币合计：' + esc(cur.map(([c, v]) => `${c} ${n2(v)}`).join('  ·  ')) : '暂无费用'}</p>
    <p class="note-line muted">将鼠标移至图表或金额，查看原币明细。</p>
    ${total.missing.length ? `<p class="note-line warn">缺少 ${esc(total.missing.join('、'))} 兑人民币汇率，请在“预算及汇率设置”中填写。</p>` : ''}
    <div class="charts"><div class="panel chart-card"><h3>费用分类</h3><div class="chart-body">${ring}<div style="margin-top:20px">${legend}</div></div></div>
      <div class="panel chart-card"><h3>每日费用</h3><div class="caption">合计（人民币）</div><div class="chart-body">${!M.rows(p).length ? '<div class="chart-msg">暂无费用</div>' : total.total === null ? '<div class="chart-msg">补全汇率后显示图表</div>' : '<svg class="bars" id="bars"></svg>'}
        <div class="day-list">${days.map(x => `<div title="${esc(x.original || '暂无费用')}"><span>${esc(x.label)}</span><span>${rmb(x.total)}</span></div>`).join('')}</div></div></div></div>
    <div class="panel detail-card"><h3>详细明细</h3>${groups || '<div class="caption">暂无费用</div>'}</div>`;
}
// Daily bar chart (BudgetChart "Days" mode), drawn at the measured width; bars grow in on first show.
function drawBars(animate) {
  const svg = $('#bars'); if (!svg) return;
  const { days } = budgetData(), w = Math.max(200, svg.clientWidth), h = 230, plotW = w - 65, plotH = h - 45;
  const max = Math.max(1, ...days.map(d => d.total || 0)), step = plotW / Math.max(1, days.length), bw = Math.max(.5, Math.min(34, step * .65));
  let out = '';
  for (let i = 0; i <= 4; i++) { const y = 8 + plotH * i / 4; out += `<line x1="53" x2="${w - 6}" y1="${y}" y2="${y}"/><text x="0" y="${y + 4}">${Math.round(max * (4 - i) / 4).toLocaleString('en-US')}</text>`; }
  const every = Math.max(1, Math.ceil(days.length / 12));
  days.forEach((d, i) => {
    const bh = (d.total || 0) / max * plotH, x = 59 + step * i;
    out += `<rect class="hit" x="${x}" y="8" width="${Math.max(1, step)}" height="${plotH}" rx="4"><title>${esc(d.label + '\n' + (d.original || '暂无费用'))}</title></rect>`;
    out += `<rect class="bar" x="${x + (step - bw) / 2}" y="${8 + plotH - Math.max(1, bh)}" width="${bw}" height="${Math.max(1, bh)}" rx="${Math.min(3, bw / 3)}" style="pointer-events:none"/>`;
    if (i % every === 0) out += `<text x="${x - 5}" y="${plotH + 26}">${d.date.slice(5)}</text>`;
  });
  svg.setAttribute('viewBox', `0 0 ${w} ${h}`); svg.innerHTML = out;
  if (!animate) return;
  $$('rect.bar', svg).forEach((b, i) => Motion.play(b, [{ transform: 'scaleY(0)' }, { transform: 'scaleY(1)' }], { duration: 420, delay: Math.min(i, 20) * 22, fill: 'backwards' }));
  $$('.ring circle.seg').forEach((c, i) => { const len = +c.dataset.len, C = +c.dataset.c; Motion.play(c, [{ strokeDasharray: `0 ${C}` }, { strokeDasharray: `${len} ${C - len}` }], { duration: 520, delay: i * 70, fill: 'backwards' }); });
}
let resizeTimer;
addEventListener('resize', () => { closeMenu(); clearTimeout(resizeTimer); resizeTimer = setTimeout(() => drawBars(false), 120); });

// ---------- Settings page (utility) ----------
function settingsPage() {
  const t = S.pref.get('theme', 'System');
  return `<button class="btn" data-act="back">${icon('back')} 返回</button><h1>设置</h1><div class="body">
    <h3>外观</h3><div class="glass radios">${[['System', '跟随系统', 'system'], ['Light', '浅色', 'sun'], ['Dark', '深色', 'moon']].map(([v, l, ic]) => `<label class="radio"><input type="radio" name="theme" value="${v}" data-theme-pick ${t === v ? 'checked' : ''}>${icon(ic)}<span>${l}</span></label>`).join('')}</div>
    <h3>数据</h3><div class="glass about"><div><b>保存位置</b><span>${S.persistent ? '当前浏览器（IndexedDB）。清除网站数据会删除项目，请定期导出 .trip 备份。' : '浏览器存储不可用，关闭页面后数据会丢失。'}</span></div><div><b>项目数量</b><span>${state.records.length}</span></div></div>
    <h3>关于</h3><div class="glass about"><div><b>软件名称</b><span>旅行规划</span></div><div><b>软件版本</b><span>1.0.0 · 网页版</span></div><div><b>项目格式</b><span>.trip v5（与 Windows 版通用）</span></div></div></div>`;
}

// ---------- Module forms (Forms.Item) ----------
const SERVICE_LABEL = m => ({ 飞机: '航班号 / 机型', 铁路: '班次', 轮船: '班次', 公交: '线路', 地铁: '线路' })[m] || '线路 / 航班 / 车次';
function uiCost(p, owner) {
  const c = owner.cost;
  owner.$cost = c ? { amount: String(c.amount), currency: c.currency, basis: c.basis, count: String(c.count ?? p.settings.participants.length) }
    : { amount: '', currency: p.settings.money.currency, basis: 'person', count: String(p.settings.participants.length) };
}
function costFields(p, k, c) {
  const multi = p.settings.features.multiCurrency || c.currency !== p.settings.money.currency;
  return row('', fld('金额', txt(k + '.amount', c.amount, 'inputmode="decimal" placeholder="留空表示无金额"')),
    multi ? fld('币种', sel(k + '.currency', c.currency, Object.entries(M.currencyMap(p)))) : '',
    fld('计价方式', sel(k + '.basis', c.basis, [['person', '每人'], ['total', '合计']], 'data-re')),
    c.basis === 'person' ? fld('计价人数（1–100）', txt(k + '.count', c.count, 'inputmode="numeric"')) : '');
}
function openItem(dayId, item, isNew, error = '') {
  const p = state.project, d = M.clone(item);
  d.$day = dayId;
  if (d.type === 'transport') {
    if (d.cost) { d.legs[0].cost = d.cost; d.cost = null; } // like Forms.Item: transport fares live on legs
    for (const l of d.legs) { uiCost(p, l); const m = l.timing.minutes ?? 90; l.timing.$h = String(Math.floor(m / 60)); l.timing.$m = String(m % 60); l.timing.label ??= '上午'; }
  } else {
    d.schedule = { start: '', end: '', endDayOffset: 0, label: '上午', ...d.schedule };
    d.booking ??= 'unknown'; d.reservation ??= ''; d.bookingInfo ??= M.emptyInfo();
    uiCost(p, d);
  }
  if (d.type === 'transport') { d.booking ??= 'unknown'; d.reservation ??= ''; d.bookingInfo ??= M.emptyInfo(); }
  openDialog({ data: d, isNew, error, origDay: dayId, render: itemForm, save: saveItem });
}
function itemForm() {
  const p = state.project, b = form.data, type = b.type;
  const days = p.days.map(x => [x.id, `DAY ${M.dayNumber(p, x)} · ${x.date} · ${x.city}`]);
  let body = '';
  if (type === 'transport') {
    body += b.legs.map((l, i) => {
      const t = l.timing, k = `legs.${i}`, zones = M.zones.map(z => [z, z]);
      const point = (key, label) => {
        const pt = l[key], zone = p.settings.features.multiTimezone || pt.zone !== p.settings.timeZone;
        return row(t.mode === 'time' ? (zone ? 'c3' : 'c2') : '', fld(label + '行程日', sel(`${k}.${key}.dayId`, pt.dayId, days)),
          t.mode === 'time' ? fld(label + '时间', `<input type="time" data-k="${k}.${key}.time" value="${esc(pt.time)}">`, '可留空') : '',
          t.mode === 'time' && zone ? fld(label + '时区', sel(`${k}.${key}.zone`, pt.zone, zones)) : '');
      };
      const noSvc = M.noService.includes(l.mode);
      return sec(`leg-${i}`, `第 ${i + 1} 程`,
        `<h5>交通信息</h5>` + row('c2', fld('交通方式', sel(`${k}.mode`, l.mode, M.modes.map(m => [m, m]), 'data-re')), fld(SERVICE_LABEL(l.mode), txt(`${k}.service`, noSvc ? '' : l.service, `maxlength="300" ${noSvc ? 'readonly placeholder="当前方式无需填写"' : ''}`))) +
        row('c2', fld('出发地点', txt(`${k}.from`, l.from, `maxlength="200" ${i === 0 ? 'autofocus' : ''}`)), fld('到达地点', txt(`${k}.to`, l.to, 'maxlength="200"'))) +
        row('', fld('舱位 / 车厢 / 座位', txt(`${k}.seat`, l.seat, 'maxlength="300"'))) +
        `<h5>时间</h5>` + row('', fld('时间安排', sel(`${k}.timing.mode`, t.mode, [['none', '未安排'], ['time', '具体时间'], ['duration', '时长'], ['period', '时间段']], 'data-re'))) +
        (t.mode === 'duration' ? row('c2', fld('小时', txt(`${k}.timing.$h`, t.$h, 'inputmode="numeric"')), fld('分钟', txt(`${k}.timing.$m`, t.$m, 'inputmode="numeric"'))) : '') +
        (t.mode === 'period' ? row('', fld('时间段', txt(`${k}.timing.label`, t.label, 'maxlength="200"'))) : '') +
        point('departure', '出发') + point('arrival', '到达') +
        `<h5>金额</h5>` + costFields(p, `${k}.$cost`, l.$cost),
        (i > 0 ? act('leg-up', '此程上移', `data-i="${i}"`) : '') + (i < b.legs.length - 1 ? act('leg-down', '此程下移', `data-i="${i}"`) : '') + (b.legs.length > 1 ? act('leg-del', '删除此程', `data-i="${i}"`) : ''));
    }).join('') + sec('legs-add', '', '', act('leg-add', '添加下一程'));
  } else {
    let main;
    if (type === 'stay') {
      main = row('inline', fld('住宿地点', txt('place', b.place, 'maxlength="200" autofocus')), `<button type="button" class="btn tall" data-act="recall" ${M.rememberedStays(p, b.$day).length ? '' : 'disabled'}>已用地点</button>`) +
        row('', fld('行动', sel('action', b.action, M.stayActions.map(a => [a, a]), 'data-re')));
    } else {
      main = row('', fld(type === 'meal' ? '餐厅 / 用餐安排' : type === 'activity' ? '景点 / 活动名称' : '名称', txt('name', b.name, 'maxlength="200" autofocus'))) + row('', fld('地点', txt('location', b.location, 'maxlength="500"')));
    }
    body += sec('main', M.types[type], main);
    if (type === 'checklist') body += sec('checks', '清单事项', b.checks.map((c, i) => `<div class="frow check-row" data-row="${i}"><label class="check"><input type="checkbox" data-k="checks.${i}.done" data-t="bool" ${c.done ? 'checked' : ''} aria-label="已完成"></label>${txt(`checks.${i}.text`, c.text, 'class="input" maxlength="200" placeholder="事项" aria-label="事项"')}<button type="button" class="text-action" data-act="check-del" data-i="${i}">删除事项</button></div>`).join('') || '<span class="caption">还没有事项。</span>', act('check-add', '添加事项'));
    const s = b.schedule;
    body += sec('time', '时间', row('c2', fld('行程日', sel('$day', b.$day, days, 'data-re')), fld('时间安排', sel('schedule.mode', s.mode, [['none', '未安排'], ['period', '时间段'], ['time', '具体时间']], 'data-re'))) +
      (s.mode === 'period' ? row('', fld('时间段', txt('schedule.label', s.label, 'maxlength="200"'))) : '') +
      (s.mode === 'time' ? row('c3', fld('开始', `<input type="time" data-k="schedule.start" value="${esc(s.start)}">`, '可留空'), fld('结束', `<input type="time" data-k="schedule.end" value="${esc(s.end)}">`, '可留空'), fld('结束日期', sel('schedule.endDayOffset', s.endDayOffset, [[0, '当天'], [1, '次日'], [2, '第 3 天']]))) : ''));
    if (M.hasCost(b)) body += sec('cost', '金额', costFields(p, '$cost', b.$cost));
  }
  if (M.hasBooking(b)) {
    const i = b.bookingInfo;
    body += sec('booking', '预订与预约', row('c2', fld('预订状态', sel('booking', b.booking, Object.entries(M.bookings))), fld('预订平台 / 商家', txt('bookingInfo.provider', i.provider, 'maxlength="200"'), '如 携程、酒店官网')) +
      row('c2', fld('确认号 / 订单号', txt('bookingInfo.confirmation', i.confirmation, 'maxlength="100"')), fld('联系方式', txt('bookingInfo.contact', i.contact, 'maxlength="200"'), '电话或邮箱')) +
      row('c2', fld('取消 / 付款截止', `<input type="date" data-k="bookingInfo.deadline" value="${esc(i.deadline)}">`, '可留空'), fld('预订链接', txt('bookingInfo.link', i.link, 'maxlength="1000" inputmode="url" placeholder="https://…"'))) +
      row('', fld('预约说明', area('reservation', b.reservation, 'maxlength="1000"'))));
  }
  body += sec('notes', '备注', row('', fld('备注', area('notes', b.notes))));
  return { title: '编辑' + M.types[type], body: `<div class="sections">${body}</div>`, foot: formFoot() };
}
// Turns the editor draft back into an exact .trip module (Forms.Item Normalize + field writers).
function buildItem(d) {
  const trim = v => (v ?? '').trim(), type = d.type;
  const cost = (c, label) => {
    if (!c || trim(c.amount) === '') return null;
    const amount = Number(trim(c.amount));
    M.check(/^\d+(\.\d+)?$/.test(trim(c.amount)) && amount <= 999999999, `${label}金额须为 0–999999999 的数字。`);
    if (c.basis === 'total') return { amount, currency: c.currency, basis: 'total' };
    const count = Number(trim(c.count)); M.check(Number.isInteger(count) && count >= 1 && count <= 100, `${label}计价人数须为 1–100 的整数。`);
    return { amount, currency: c.currency, basis: 'person', count };
  };
  const out = { id: d.id, type, notes: trim(d.notes) };
  if (type === 'transport') {
    out.legs = d.legs.map((l, i) => {
      const t = l.timing, label = d.legs.length > 1 ? `第 ${i + 1} 程` : '';
      M.check(trim(l.from) && trim(l.to), `请填写${label}出发地点和到达地点。`);
      let timing = { mode: t.mode };
      if (t.mode === 'duration') {
        const h = Number(trim(t.$h) || 0), m = Number(trim(t.$m) || 0);
        M.check(Number.isInteger(h) && h >= 0 && h <= 168, '小时须为 0–168 的整数。'); M.check(Number.isInteger(m) && m >= 0 && m <= 59, '分钟须为 0–59 的整数。');
        M.check(h * 60 + m >= 1, '时长至少 1 分钟。'); timing = { mode: 'duration', minutes: h * 60 + m };
      }
      if (t.mode === 'period') { M.check(trim(t.label), '请填写时间段。'); timing = { mode: 'period', label: trim(t.label) }; }
      const pt = x => ({ dayId: x.dayId, time: t.mode === 'time' ? x.time || '' : '', zone: x.zone });
      const leg = { mode: l.mode, service: M.noService.includes(l.mode) ? '' : trim(l.service), from: trim(l.from), to: trim(l.to), seat: trim(l.seat), timing, departure: pt(l.departure), arrival: pt(l.arrival) };
      const c = cost(l.$cost, label); if (c) leg.cost = c;
      return leg;
    });
  } else {
    const s = d.schedule;
    if (s.mode === 'period') M.check(trim(s.label), '请填写时间段。');
    out.schedule = s.mode === 'period' ? { mode: 'period', label: trim(s.label) } : s.mode === 'time' ? { mode: 'time', start: s.start || '', end: s.end || '', endDayOffset: Number(s.endDayOffset) || 0 } : { mode: 'none' };
    if (type === 'stay') { M.check(trim(d.place), '请填写住宿地点。'); out.place = trim(d.place); out.action = d.action; }
    else { M.check(trim(d.name), '请填写名称。'); out.name = trim(d.name); out.location = trim(d.location); if (type === 'checklist') out.checks = d.checks.map(c => ({ text: trim(c.text), done: !!c.done })).filter(c => c.text); }
  }
  if (M.hasBooking(out)) {
    const i = d.bookingInfo;
    out.booking = d.booking; out.reservation = trim(d.reservation);
    out.bookingInfo = { provider: trim(i.provider), confirmation: trim(i.confirmation), contact: trim(i.contact), link: M.checkLink(i.link || ''), deadline: i.deadline || '' };
  }
  if (M.hasCost(out)) out.cost = type === 'transport' ? null : cost(d.$cost, '');
  return out;
}
function saveItem() {
  sync(); const f = form;
  let b; try { b = buildItem(f.data); } catch (e) { return formError(e.message); }
  const target = b.type === 'transport' ? b.legs[0].departure.dayId : f.data.$day;
  const ok = tryApply(p => {
    let index = -1;
    if (!f.isNew) { const od = M.dayById(p, f.origDay); index = od.items.findIndex(x => x.id === b.id); if (index >= 0) od.items.splice(index, 1); if (f.origDay !== target) index = -1; }
    const td = M.dayById(p, target); if (index < 0) td.items.push(b); else td.items.splice(index, 0, b);
    if (b.type === 'stay') M.rememberStay(p, b.place);
  }, target !== state.dayId ? { silent: true } : {});
  if (!ok) return;
  closeDialog();
  if (target !== state.dayId) selectDay(target);
  setTimeout(() => pulse(b.id), 60);
}
// "添加行程模块" / "转换模块类型": the two-column picker with emoji, as in Dialogs.ShowModulePicker.
function openPicker(title, current, choose) {
  openDialog({ narrow: true, render: () => ({ title, closeX: true,
    body: `<div class="picker">${TYPE_KEYS.map(t => `<button class="pick${t === current ? ' current' : ''}" data-act="pick" data-v="${t}"><span class="emo">${PICK[t][0]}</span><span><b>${M.types[t]}</b><small>${PICK[t][1]}</small></span></button>`).join('')}</div>` }), choose });
  Motion.stagger($$('.pick', dlg), 22);
}
function newModule() {
  if (!state.project) return;
  const d = currentDay(); if (!d) return openDay(null);
  openPicker('添加行程模块', '', async type => { await closeDialog(); openItem(d.id, M.newItem(type, state.project, d.id), true); });
}
function convertModule(id) {
  const p = state.project, f = findItem(p, id); if (!f) return;
  const original = f.item;
  openPicker('转换模块类型', original.type, async type => {
    let b;
    if (type === original.type) b = M.clone(original);
    else {
      b = M.newItem(type, p, f.day.id); b.id = original.id; b.notes = original.notes;
      if (type !== 'transport') b[type === 'stay' ? 'place' : 'name'] = M.title(original);
      for (const k of ['schedule', 'cost', 'booking', 'reservation', 'bookingInfo', 'location']) if (Object.hasOwn(b, k) && Object.hasOwn(original, k)) b[k] = M.clone(original[k]);
      if (original.type === 'transport' && type !== 'transport') {
        const cs = M.costs(original), byCur = {}; for (const c of cs) byCur[c.currency] = (byCur[c.currency] || 0) + M.costTotal(c);
        const curs = Object.keys(byCur);
        if (curs.length === 1) b.cost = { amount: M.round(byCur[curs[0]]), currency: curs[0], basis: 'total' };
        else if (curs.length > 1) { const s = M.sum(p, cs.map(c => ({ currency: c.currency, amount: M.costTotal(c) }))); if (s.total === null) { formError('请先补全汇率，再将多币种交通转换为其他模块。'); return; } b.cost = { amount: s.total, currency: 'CNY', basis: 'total' }; }
      }
    }
    await closeDialog(); openItem(f.day.id, b, false);
  });
}
function moveModule(id) {
  const p = state.project, f = findItem(p, id); if (!f) return;
  openDialog({ narrow: true, data: { target: f.day.id }, render: () => ({ title: '移动模块', body: row('', fld('目标行程日', sel('target', form.data.target, p.days.map(d => [d.id, d.date + ' · ' + d.city]), 'autofocus'))), foot: formFoot() }),
    save: () => {
      sync(); const target = form.data.target;
      if (target === f.day.id) return closeDialog();
      const ok = tryApply(q => { const e = findItem(q, id), d = M.dayById(q, target); M.reanchor(q, e.item, e.day, d); e.day.items.splice(e.index, 1); d.items.push(e.item); }, { silent: true });
      if (ok) { closeDialog(); selectDay(target); setTimeout(() => pulse(id), 80); }
    } });
}
async function deleteModule(id) {
  const el = moduleEl(id);
  if (el) { await Motion.exit(el); await Motion.collapse(el); }
  if (tryApply(p => { const f = findItem(p, id); f.day.items.splice(f.index, 1); })) toast('模块已删除，可按 Ctrl+Z 撤销', { label: '撤销', run: () => history(true) });
  else renderView('none');
}

// ---------- Day forms ----------
function openDay(day) {
  const p = state.project; if (!p) return;
  const last = p.days.at(-1);
  const data = day ? { date: day.date, city: day.city, notes: day.notes } : { date: last ? M.addDays(last.date, 1) : today(), city: '', notes: '' };
  openDialog({ narrow: true, data, id: day?.id ?? null, render: () => ({ title: day ? '编辑行程日' : '新增行程日',
    body: sec('day', '行程日', row('', fld('日期', `<input type="date" data-k="date" value="${esc(form.data.date)}">`)) + row('', fld('当天城市', txt('city', form.data.city, 'maxlength="200" autofocus'))) + row('', fld('备注', area('notes', form.data.notes)))),
    foot: formFoot() }), save: saveDay });
}
function saveDay() {
  sync(); const f = form, d = f.data, city = d.city.trim();
  if (!M.isDate(d.date)) return formError('日期：请选择有效日期。');
  if (!city) return formError('当天城市：请填写城市。');
  if (state.project.days.some(x => x.date === d.date && x.id !== f.id)) return formError('该日期已经有行程日。');
  let id = f.id;
  const ok = tryApply(p => {
    if (id) Object.assign(M.dayById(p, id), { date: d.date, city, notes: d.notes.trim() });
    else { const day = M.newDay(d.date, city); day.notes = d.notes.trim(); id = day.id; p.days.push(day); }
  }, f.id ? {} : { silent: true });
  if (!ok) return;
  closeDialog();
  if (!f.id) { state.dayId = null; selectDay(id); }
}
async function deleteDay() {
  const d = currentDay(); if (!d) return;
  if (await confirmBox('删除行程日', `删除 ${d.date} · ${d.city} 及当天全部安排？有关联交通时将拒绝删除。`) !== 'yes') return;
  const p = state.project, i = p.days.indexOf(d), next = p.days[i + 1] || p.days[i - 1];
  const strip = $(`.day-btn[data-id="${d.id}"]`);
  try { M.validate((() => { const q = M.clone(p); q.days.splice(i, 1); return q; })()); } catch (e) { return toast(e.message); }
  await Promise.all([Motion.exit(strip), ...$$('.module, .day-head', $('#view')).map(el => Motion.play(el, [{ opacity: 1 }, { opacity: 0 }], { duration: 150, fill: 'forwards' }))]);
  state.dayId = next?.id ?? null;
  if (tryApply(q => { q.days = q.days.filter(x => x.id !== d.id); }, { silent: true })) { renderView('day'); toast('行程日已删除，可按 Ctrl+Z 撤销', { label: '撤销', run: () => history(true) }); }
}

// ---------- Project form (Forms.Project: new project and 项目设置) ----------
function openProject(create) {
  const p = create ? M.create('') : M.clone(state.project);
  const data = { p, rates: Object.fromEntries(Object.entries(p.settings.money.rates).map(([k, v]) => [k, String(v)])), budget: p.settings.money.budget === null ? '' : String(p.settings.money.budget), code: '', cname: '' };
  openDialog({ data, create, render: projectForm, save: saveProject });
}
function projectForm() {
  const d = form.data, p = d.p, s = p.settings, m = s.money, f = s.features, cs = M.currencyMap(p);
  const used = new Set(M.entries(p).flatMap(e => M.costs(e.item).map(c => c.currency)));
  const shown = Object.entries(cs).filter(([c]) => c !== 'CNY' && (f.multiCurrency || d.rates[c] || used.has(c)));
  const body = sec('basic', '基本信息', row('', fld('项目名称', txt('p.name', p.name, 'maxlength="200" autofocus'))) + row('', fld('简介', txt('p.description', p.description, 'maxlength="500"'))) +
      row('c2', fld('起始编号', sel('p.settings.dayStart', s.dayStart, [[1, 'Day 1'], [0, 'Day 0']])), fld('默认时区', sel('p.settings.timeZone', s.timeZone, M.zones.map(z => [z, z])))) + row('', fld('项目备注', area('p.notes', p.notes))))
    + sec('people', '同行人员', s.participants.map((x, i) => row('inline', fld('姓名', txt(`p.settings.participants.${i}.name`, x.name, 'maxlength="200"')), `<button type="button" class="btn tall" data-act="person-del" data-i="${i}">移除此人</button>`)).join(''), act('person-add', '增加一人'))
    + sec('features', '规划选项', `<div class="toggles">${[['multiCurrency', '多货币'], ['multiTimezone', '多时区'], ['multiPeople', '多人同行'], ['budget', '启用预算']].map(([k, l]) => tog(`p.settings.features.${k}`, f[k], l)).join('')}</div>`)
    + sec('money', '预算及汇率', (f.budget ? row('', fld('预算上限（人民币）', txt('budget', d.budget, 'inputmode="decimal"'), '留空表示未设置')) : '') +
      row('', fld('默认币种', sel('p.settings.money.currency', m.currency, Object.entries(cs)))) +
      (shown.length ? row('c2', ...shown.map(([c, n]) => fld(`1 ${n} ${c} = 人民币`, txt(`rates.${c}`, d.rates[c] ?? '', 'inputmode="decimal"'), '未使用币种可以留空'))) : ''))
    + sec('custom', '添加自定义币种', row('c2', fld('代码', txt('code', d.code, 'maxlength="8" style="text-transform:uppercase"')), fld('名称', txt('cname', d.cname, 'maxlength="200"'))), act('cur-add', '添加币种'));
  return { title: form.create ? '新建旅行项目' : '项目设置', body: `<div class="sections">${body}</div>`, foot: formFoot() };
}
// Writes rates and budget (kept as text while editing) back into the draft project.
function projectFromForm() {
  const d = form.data, p = M.clone(d.p), money = p.settings.money, cs = M.currencyMap(p);
  p.name = p.name.trim(); p.description = p.description.trim(); p.notes = p.notes.trim();
  p.settings.dayStart = Number(p.settings.dayStart);
  for (const x of p.settings.participants) x.name = x.name.trim();
  M.check(p.name, '项目名称：请填写项目名称。');
  M.check(p.settings.participants.every(x => x.name), '同行人员：请填写姓名或移除空行。');
  const b = d.budget.trim();
  if (!p.settings.features.budget || b === '') money.budget = p.settings.features.budget ? null : money.budget;
  else { const n = Number(b); M.check(/^\d+(\.\d+)?$/.test(b) && n <= 999999999, '预算上限：请输入有效数字。'); money.budget = n; }
  const rates = {};
  for (const [c, v] of Object.entries(d.rates)) {
    if (!cs[c] || c === 'CNY' || !String(v).trim()) continue;
    const n = Number(String(v).trim()); M.check(Number.isFinite(n) && n > 0 && n <= 1e9, `1 ${cs[c]} ${c}：汇率必须大于 0 且不超过 1e9。`); rates[c] = n;
  }
  money.rates = rates;
  return p;
}
async function saveProject() {
  sync(); let p;
  try { p = projectFromForm(); M.validate(p); } catch (e) { return formError(e.message); }
  if (form.create) { await closeDialog(); await persist(p); go('#/p/' + encodeURIComponent(p.id)); toast('已创建项目'); return; }
  const ok = tryApply(q => { Object.assign(q, { name: p.name, description: p.description, notes: p.notes, settings: p.settings }); });
  if (ok) closeDialog();
}

// ---------- Calendar export ----------
async function exportCalendar() {
  const p = state.project; if (!p) return;
  const untimed = Cal.untimed(p);
  if (untimed.length) {
    const { day, item } = untimed[0];
    if (await confirmBox('还有模块没有填写时间', `导出日历需要每个模块都有具体时间，还有 ${untimed.length} 个模块未填写（首个：${day.date} · ${M.title(item) || M.types[item.type]}）。交通需要每一程都填写出发时间。`, '填写时间') === 'yes') goToModule(day.id, item.id, '导出日历需要填写具体时间。');
    return;
  }
  const o = S.pref.get('calendar', { dayOverview: true, costs: false, reminderMinutes: 0 });
  openDialog({ data: { ...o, reminderMinutes: String(o.reminderMinutes) }, render: () => ({ title: '导出日历',
    body: sec('cal', '日历内容', `<div class="toggles" style="grid-template-columns:1fr">${tog('dayOverview', form.data.dayOverview, '每日概览（全天事件）')}${tog('costs', form.data.costs, '在描述中包含金额')}</div>` +
      row('', fld('提前提醒', sel('reminderMinutes', form.data.reminderMinutes, [[0, '不提醒'], [15, '15 分钟'], [30, '30 分钟'], [60, '1 小时'], [120, '2 小时'], [1440, '1 天']])))),
    foot: formFoot('导出 .ics') }), save: () => {
      sync(); const opts = { dayOverview: form.data.dayOverview, costs: form.data.costs, reminderMinutes: Number(form.data.reminderMinutes) };
      S.pref.set('calendar', opts);
      try { const r = Cal.write(state.project, opts); download(fileName(state.project.name) + '.ics', r.text, 'text/calendar;charset=utf-8'); closeDialog(); toast(`已导出 ${r.events} 个日历事件`); } catch (e) { formError(e.message); }
    } });
}
function goToModule(dayId, id, error = '') {
  closeDialog();
  if (state.view !== 'itinerary') { state.view = 'itinerary'; history_.replaceState(null, '', `#/p/${pid()}/itinerary`); updateTabs(); }
  state.dayId = dayId; S.pref.set('day.' + state.project.id, dayId); renderView('day');
  const f = findItem(state.project, id); if (!f) return;
  setTimeout(() => { pulse(id); openItem(f.day.id, f.item, false, error); }, Motion.on ? 160 : 0);
}

// ---------- Files ----------
function download(name, text, type) {
  const url = URL.createObjectURL(new Blob([text], { type }));
  const a = Object.assign(document.createElement('a'), { href: url, download: name });
  document.body.append(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(url), 1000);
}
function exportTrip(p) { try { download(fileName(p.name) + '.trip', M.write(p), 'application/json'); toast('已导出 .trip 文件'); } catch (e) { toast(e.message); } }
async function openFiles(files) {
  let last = null;
  for (const file of files) {
    try {
      M.check(file.size <= 10 * 1024 * 1024, '项目文件超过 10 MiB。');
      let p = M.read(await file.text());
      const existing = state.records.find(r => r.id === p.id);
      if (existing) {
        const v = await confirmBox('项目已打开', `「${existing.project.name}」已在列表中。用文件内容替换它，还是作为副本打开？`, '替换', { value: 'copy', label: '作为副本' });
        if (!v) continue;
        if (v === 'copy') p = M.duplicate(p);
        else { sessions.delete(p.id); if (state.project?.id === p.id) state.project = null; }
      }
      await persist(p, true); last = p;
    } catch (e) { toast(`${file.name}：${e.message || '无法读取'}`); }
  }
  if (last) go('#/p/' + encodeURIComponent(last.id));
}
fileInput.addEventListener('change', () => { const files = [...fileInput.files]; fileInput.value = ''; if (files.length) openFiles(files); });
let dragDepth = 0;
const hasFiles = e => [...(e.dataTransfer?.types || [])].includes('Files');
addEventListener('dragenter', e => { if (!hasFiles(e)) return; e.preventDefault(); dragDepth++; document.body.classList.add('dragging'); });
addEventListener('dragleave', e => { if (!hasFiles(e)) return; if (--dragDepth <= 0) { dragDepth = 0; document.body.classList.remove('dragging'); } });
addEventListener('dragover', e => { if (hasFiles(e)) e.preventDefault(); });
addEventListener('drop', e => {
  if (!hasFiles(e)) return; e.preventDefault(); dragDepth = 0; document.body.classList.remove('dragging');
  const files = [...e.dataTransfer.files].filter(f => /\.(trip|json)$/i.test(f.name));
  if (files.length) openFiles(files); else toast('请拖入 .trip 项目文件');
});

// ---------- Menus (MenuFlyout) ----------
let menuAnchor = null;
function menu(anchor, items, point) {
  closeMenu(true); menuAnchor = anchor; anchor?.setAttribute('aria-expanded', 'true');
  const m = document.createElement('div'); m.className = 'menu'; m.setAttribute('role', 'menu');
  m.innerHTML = items.map((x, i) => x === '-' ? '<hr>' : `<button role="menuitem" data-i="${i}" class="${x.danger ? 'danger' : ''}" ${x.disabled ? 'disabled' : ''}>${esc(x.label)}</button>`).join('');
  document.body.append(m);
  const w = m.offsetWidth, h = m.offsetHeight, r = point ? { left: point.x, right: point.x, top: point.y, bottom: point.y } : anchor.getBoundingClientRect();
  const up = r.bottom + h + 8 > innerHeight && r.top - h - 4 > 0;
  m.style.left = Math.max(8, Math.min(innerWidth - w - 8, point ? r.left : r.right - w)) + 'px';
  m.style.top = (up ? r.top - h - 4 : r.bottom + 4) + 'px';
  Motion.play(m, [{ opacity: 0, transform: `translateY(${up ? 8 : -8}px)` }, { opacity: 1, transform: 'none' }], { duration: 200 });
  m.addEventListener('click', e => { const b = e.target.closest('[data-i]'); if (!b) return; closeMenu(); items[+b.dataset.i].run(); });
  if (!point) setTimeout(() => m.querySelector('button:not(:disabled)')?.focus({ preventScroll: true }), 0);
}
function closeMenu(instant) {
  menuAnchor?.setAttribute('aria-expanded', 'false'); menuAnchor = null;
  for (const m of $$('.menu')) { if (instant || !Motion.on) m.remove(); else { m.style.pointerEvents = 'none'; Motion.play(m, [{ opacity: 1 }, { opacity: 0 }], { duration: 100, fill: 'forwards' }).then(() => m.remove()); } }
}
function moreMenu(anchor) {
  menu(anchor, [...(narrow() ? [{ label: '项目设置', run: () => openProject(false) }, '-'] : []),
    { label: '导出日历 (.ics)', run: exportCalendar }, '-', { label: '导出 .trip 文件（Windows 版可打开）', run: () => exportTrip(state.project) }]);
}
function projectMenu(anchor, id, point) {
  const rec = state.records.find(r => r.id === id); if (!rec) return;
  const p = () => state.project?.id === id ? state.project : rec.project;
  menu(anchor, [
    { label: '打开', run: () => go('#/p/' + encodeURIComponent(id)) },
    { label: '复制项目', run: async () => { const c = M.duplicate(p()); await persist(c, true); if (!state.project) { renderHome(); Motion.pop(cardEl(c.id)); } toast('已复制项目「' + c.name + '」'); } },
    { label: '导出 .trip 文件', run: () => exportTrip(p()) },
    { label: '删除项目', danger: true, run: () => deleteProject(id) },
  ], point);
}
async function deleteProject(id) {
  if (await confirmBox('删除项目', '项目将从此浏览器中删除，删除后只能通过导出的 .trip 文件恢复。是否继续？') !== 'yes') return;
  const card = cardEl(id);
  if (card) await Motion.exit(card);
  const rec = state.records.find(r => r.id === id);
  await S.remove(id); state.records = state.records.filter(r => r.id !== id); sessions.delete(id);
  if (state.project?.id === id) go('#/'); else renderHome();
  toast('项目已删除', { label: '撤销', run: async () => { await persist(rec.project, true); if (!state.project && !state.page) { renderHome(); Motion.pop(cardEl(id)); } } });
}
const cardEl = id => $(`.p-card[data-id="${CSS.escape(id)}"]`);
// Re-renders the home page in place; remaining project cards slide to their new places.
function renderHome() {
  if (state.project || state.page) return;
  const before = rects('.p-card');
  main().innerHTML = homePage();
  flip('.p-card', before, false);
}
function moduleMenu(anchor, id, point) {
  menu(anchor, [
    { label: '复制', run: () => { const nid = M.uid(); tryApply(p => { const e = findItem(p, id), c = M.clone(e.item); c.id = nid; e.day.items.splice(e.index + 1, 0, c); }); } },
    { label: '转换类型', run: () => convertModule(id) },
    { label: '移动到其他日期', run: () => moveModule(id) },
    { label: '删除', danger: true, run: () => deleteModule(id) },
  ], point);
}
function blankMenu(point) {
  menu(null, [{ label: '添加模块', run: newModule }, { label: '撤销', disabled: !session().undo.length, run: () => history(true) }], point);
}

// ---------- Events ----------
const ACTIONS = {
  new: () => openProject(true),
  open: () => fileInput.click(),
  project: el => go('#/p/' + encodeURIComponent(el.dataset.id)),
  'project-menu': el => projectMenu(el, el.dataset.id),
  home: () => { if (state.project || state.page) go('#/'); },
  'app-settings': () => { if (state.page !== 'settings') { settingsReturn = location.hash || '#/'; go('#/settings'); } },
  back: () => go(settingsReturn),
  settings: () => openProject(false),
  more: el => moreMenu(el),
  tab: el => { if (el.dataset.v !== state.view) go(`#/p/${pid()}/${el.dataset.v}`); },
  undo: () => history(true),
  redo: () => history(false),
  day: el => selectDay(el.dataset.id),
  'day-new': () => openDay(null),
  'day-edit': () => openDay(currentDay()),
  'day-delete': deleteDay,
  previous: () => { const p = state.project, i = p.days.indexOf(currentDay()); if (i > 0) selectDay(p.days[i - 1].id); },
  next: () => { const p = state.project, i = p.days.indexOf(currentDay()); if (i < p.days.length - 1) selectDay(p.days[i + 1].id); },
  'item-new': newModule,
  'item-edit': el => { const f = findItem(state.project, el.dataset.id); if (f) openItem(f.day.id, f.item, false); },
  'item-menu': el => moduleMenu(el, el.dataset.id),
  up: el => tryApply(p => { const f = findItem(p, el.dataset.id); if (f.index > 0) { f.day.items.splice(f.index, 1); f.day.items.splice(f.index - 1, 0, f.item); } }),
  down: el => tryApply(p => { const f = findItem(p, el.dataset.id); if (f.index < f.day.items.length - 1) { f.day.items.splice(f.index, 1); f.day.items.splice(f.index + 1, 0, f.item); } }),
  goto: el => goToModule(el.dataset.day, el.dataset.id),
  'booking-toggle': el => {
    const id = el.dataset.id;
    if (!tryApply(p => { const b = findItem(p, id).item; b.booking = b.booking === 'booked' ? 'pending' : 'booked'; }, { silent: true })) return;
    const b = findItem(state.project, id).item;
    if (state.filterStatus && b.booking !== state.filterStatus) { const r = el.closest('.book-row'); Motion.exit(r).then(() => Motion.collapse(r)).then(() => renderView('none')); return; }
    const s = el.querySelector('.status'); s.className = `status ${b.booking} pop`; s.textContent = M.bookings[b.booking];
  },
  check: el => {
    const id = el.dataset.id, i = +el.dataset.i, done = el.checked;
    tryApply(p => { findItem(p, id).item.checks[i].done = done; }, { silent: true });
  },
  'dlg-close': () => { form?.resolve?.(null); closeDialog(); },
  confirm: el => { const r = form?.resolve; closeDialog(); r?.(el.dataset.v || null); },
  'form-save': () => form?.save?.(),
  pick: el => form?.choose?.(el.dataset.v),
  recall: el => { sync(); menu(el, M.rememberedStays(state.project, form.data.$day).map(x => ({ label: x, run: () => { form.data.place = x; renderForm(); const i = $('[data-k="place"]', dlg); Motion.play(i, [{ backgroundColor: 'var(--tint-3)' }, { backgroundColor: 'var(--input)' }], { duration: 500 }); } }))); },
  'leg-add': () => { sync(); const legs = form.data.legs; M.check(legs.length < 30, '最多 30 程。'); const l = M.newLeg(state.project, form.data.$day, legs.at(-1)); uiCost(state.project, l); l.timing = { mode: 'none', $h: '1', $m: '30', label: '上午' }; legs.push(l); renderForm(); const last = $$('[data-sec^="leg-"]', dlg).at(-1); last?.scrollIntoView({ block: 'start', behavior: Motion.on ? 'smooth' : 'auto' }); },
  'leg-del': async el => { sync(); const i = +el.dataset.i; await Motion.collapse(el.closest('[data-sec]')); form.data.legs.splice(i, 1); renderForm(); },
  'leg-up': el => moveLeg(+el.dataset.i, -1),
  'leg-down': el => moveLeg(+el.dataset.i, 1),
  'check-add': () => { sync(); M.check(form.data.checks.length < 1000, '最多 1000 项。'); form.data.checks.push({ text: '', done: false }); renderForm(); $$('[data-k$=".text"]', dlg).at(-1)?.focus(); },
  'check-del': async el => { sync(); const i = +el.dataset.i; await Motion.collapse(el.closest('.frow')); form.data.checks.splice(i, 1); renderForm(); },
  'person-add': () => { sync(); const ps = form.data.p.settings.participants; if (ps.length >= 100) return formError('最多 100 人。'); ps.push({ id: M.uid(), name: '' }); form.data.p.settings.features.multiPeople = true; renderForm(); $$('[data-k^="p.settings.participants."]', dlg).at(-1)?.focus(); },
  'person-del': async el => { sync(); const ps = form.data.p.settings.participants; if (ps.length <= 1) return formError('至少保留一位同行人员。'); await Motion.collapse(el.closest('.frow')); ps.splice(+el.dataset.i, 1); renderForm(); },
  'cur-add': () => {
    sync(); const d = form.data, code = d.code.trim().toUpperCase(), name = d.cname.trim(), m = d.p.settings.money;
    if (!/^[A-Z]{3,8}$/.test(code) || M.currencyMap(d.p)[code] || !name || Object.keys(m.customCurrencies).length >= 50) return formError('请填写未使用的 3–8 位大写字母代码和名称，最多 50 种。');
    m.customCurrencies[code] = name; d.code = ''; d.cname = ''; form.error = ''; renderForm(); toast(`已添加币种 ${code}`);
  },
};
function moveLeg(i, delta) {
  sync(); const legs = form.data.legs, before = new Map($$('[data-sec^="leg-"]', dlg).map((el, k) => [k, el.getBoundingClientRect()]));
  const [l] = legs.splice(i, 1); legs.splice(i + delta, 0, l); renderForm();
  // The two swapped legs trade places with a slide.
  const secs = $$('[data-sec^="leg-"]', dlg), a = secs[i + delta], b = secs[i];
  if (a && before.get(i)) Motion.play(a, [{ transform: `translateY(${before.get(i).top - a.getBoundingClientRect().top}px)` }, { transform: 'none' }]);
  if (b && before.get(i + delta)) Motion.play(b, [{ transform: `translateY(${before.get(i + delta).top - b.getBoundingClientRect().top}px)` }, { transform: 'none' }]);
}
let suppressClick = false;
document.addEventListener('click', e => {
  if (suppressClick) { suppressClick = false; e.preventDefault(); return; }
  if (!e.target.closest('.menu') && !e.target.closest('[data-act="more"],[data-act="item-menu"],[data-act="recall"],[data-act="project-menu"]')) closeMenu();
  const el = e.target.closest('[data-act]'); if (!el || el.disabled) return;
  if (el.dataset.act === 'check') { ACTIONS.check(el); return; }
  e.preventDefault();
  try { ACTIONS[el.dataset.act]?.(el, e); } catch (err) { formError(err.message || '操作失败'); }
});
// Right-click (and long-press on touch) opens the same context menus as the Windows app.
function contextAt(target, point) {
  const t = target.closest('[data-ctx]'); if (!t) return false;
  if (t.dataset.ctx === 'project') projectMenu(t, t.dataset.id, point);
  else if (t.dataset.ctx === 'module') moduleMenu(t, t.dataset.id, point);
  else if (t.dataset.ctx === 'blank' && state.project) { if (target.closest('button,input,label,a')) return false; blankMenu(point); }
  else return false;
  return true;
}
document.addEventListener('contextmenu', e => { if (e.target.closest('input,textarea,select')) return; if (contextAt(e.target, { x: e.clientX, y: e.clientY })) e.preventDefault(); });
let pressTimer;
document.addEventListener('pointerdown', e => {
  if (e.pointerType !== 'touch') return;
  clearTimeout(pressTimer);
  pressTimer = setTimeout(() => { if (contextAt(e.target, { x: e.clientX, y: e.clientY })) { suppressClick = true; navigator.vibrate?.(8); } }, 520);
}, { passive: true });
for (const ev of ['pointerup', 'pointercancel', 'pointermove']) document.addEventListener(ev, e => { if (ev !== 'pointermove' || Math.abs(e.movementX) + Math.abs(e.movementY) > 6) clearTimeout(pressTimer); }, { passive: true });
document.addEventListener('change', e => {
  const el = e.target;
  if (el.dataset.themePick !== undefined) return setTheme(el.value);
  if (el.dataset.filter) { state[el.dataset.filter === 'type' ? 'filterType' : 'filterStatus'] = el.value; renderView('none'); Motion.stagger($$('.book-row, .book-empty'), 18); return; }
  if (dlg.contains(el) && el.hasAttribute('data-re')) { sync(); form.error = ''; renderForm(); }
});
document.addEventListener('keydown', e => {
  if (e.key === 'Escape') closeMenu();
  if (dlg.open && e.key === 'Enter' && e.target.matches('input:not([type="checkbox"])') && form?.save) { e.preventDefault(); form.save(); return; }
  const typing = /^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement?.tagName);
  if (!state.project || dlg.open || typing) return;
  const k = e.key.toLowerCase(), mod = e.ctrlKey || e.metaKey;
  if (mod && k === 'z' && !e.shiftKey) { e.preventDefault(); history(true); }
  else if (mod && (k === 'y' || (k === 'z' && e.shiftKey))) { e.preventDefault(); history(false); }
});
addEventListener('hashchange', route);
document.addEventListener('scroll', e => { if (!e.target.closest?.('.menu')) closeMenu(); }, true);
matchMedia('(prefers-color-scheme: dark)').addEventListener?.('change', applyTheme);

(async () => {
  applyTheme(); shell();
  await S.open();
  navigator.storage?.persist?.().catch(() => {});
  try { state.records = await S.all(); } catch { state.records = []; }
  route();
})();
})();
