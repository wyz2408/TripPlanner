// 旅行规划 · 网页版. Follows the Windows app's workflow (src/Trip.App/ViewModels: module types, forms,
// menus, bookings, budget) with a web layout: a home page, then the itinerary editor. Projects live in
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
  gear: '<path d="M12.85 6.79L14.63 7.02L14.63 8.98L12.85 9.21L12.29 10.57L13.38 11.99L11.99 13.38L10.57 12.29L9.21 12.85L8.98 14.63L7.02 14.63L6.79 12.85L5.43 12.29L4.01 13.38L2.62 11.99L3.71 10.57L3.15 9.21L1.37 8.98L1.37 7.02L3.15 6.79L3.71 5.43L2.62 4.01L4.01 2.62L5.43 3.71L6.79 3.15L7.02 1.37L8.98 1.37L9.21 3.15L10.57 3.71L11.99 2.62L13.38 4.01L12.29 5.43Z"/><circle cx="8" cy="8" r="2.2"/>',
  grip: '<circle cx="6" cy="4" r=".9" fill="currentColor" stroke="none"/><circle cx="10" cy="4" r=".9" fill="currentColor" stroke="none"/><circle cx="6" cy="8" r=".9" fill="currentColor" stroke="none"/><circle cx="10" cy="8" r=".9" fill="currentColor" stroke="none"/><circle cx="6" cy="12" r=".9" fill="currentColor" stroke="none"/><circle cx="10" cy="12" r=".9" fill="currentColor" stroke="none"/>',
  more: '<circle cx="3.5" cy="8" r=".9" fill="currentColor"/><circle cx="8" cy="8" r=".9" fill="currentColor"/><circle cx="12.5" cy="8" r=".9" fill="currentColor"/>',
  undo: '<path d="M5.5 9 2.5 6l3-3"/><path d="M2.5 6h7a3.8 3.8 0 0 1 0 7.6H7"/>',
  redo: '<path d="m10.5 9 3-3-3-3"/><path d="M13.5 6h-7a3.8 3.8 0 0 0 0 7.6H9"/>',
  chev: '<path d="m4 6 4 4 4-4"/>',
  close: '<path d="m4 4 8 8M12 4l-8 8"/>',
  back: '<path d="M7 3.5 2.5 8 7 12.5M2.5 8h11"/>',
  download: '<path d="M8 2.5v8M4.5 7 8 10.5 11.5 7M3 13.5h10"/>',
  tick: '<path d="m3.5 8.5 3 3 6-7"/>',
  system: '<rect x="2" y="2.5" width="12" height="8.5" rx="1.3"/><path d="M6 14h4M8 11v3"/>',
  sun: '<circle cx="8" cy="8" r="2.8"/><path d="M8 1.5v1.4M8 13.1v1.4M1.5 8h1.4M13.1 8h1.4M3.4 3.4l1 1M11.6 11.6l1 1M3.4 12.6l1-1M11.6 4.4l1-1"/>',
  moon: '<path d="M13.5 9.6A5.8 5.8 0 1 1 6.4 2.5a4.6 4.6 0 0 0 7.1 7.1z"/>',
  edit: '<path d="M3 13h2.5L13 5.5a1.8 1.8 0 0 0-2.5-2.5L3 10.5z"/><path d="m9.5 4 2.5 2.5"/>',
  trash: '<path d="M2.5 4.5h11M6.5 7.5v4M9.5 7.5v4M3.8 4.5l.7 8.3a1.3 1.3 0 0 0 1.3 1.2h4.4a1.3 1.3 0 0 0 1.3-1.2l.7-8.3M6 4.5V2.8h4v1.7"/>',
  left: '<path d="M10 4 6 8l4 4"/>',
  right: '<path d="m6 4 4 4-4 4"/>',
  calendar: '<rect x="2" y="3" width="12" height="11" rx="2"/><path d="M5 1.5v3M11 1.5v3M2 7h12"/>',
  activity: '<path d="M4 14V2.5M4 2.5h7.5l-1.6 3 1.6 3H4"/>',
  transport: '<rect x="3.5" y="2" width="9" height="9.5" rx="2.2"/><path d="M3.5 7h9M5.5 14l1-2.5M10.5 14l-1-2.5"/><circle cx="6" cy="9.2" r=".4" fill="currentColor"/><circle cx="10" cy="9.2" r=".4" fill="currentColor"/>',
  stay: '<path d="M2 13V4M2 10.5h12V13M14 10.5V9a2.5 2.5 0 0 0-2.5-2.5H7v4"/><circle cx="4.6" cy="8" r="1.2"/>',
  meal: '<path d="M5 2v5.5M3.2 2v3.2a1.8 1.8 0 0 0 3.6 0V2M5 7.5V14M11.5 14V2c-1.5.8-2.5 2.6-2.5 5.4h2.5"/>',
  note: '<path d="M4 2h5.5L12 4.5V14H4z"/><path d="M9.5 2v2.5H12M6 8.5h4M6 11h3"/>',
  checklist: '<path d="m2.5 4.5 1.5 1.5 2.5-2.5M2.5 11l1.5 1.5L6.5 10M8.5 5h5M8.5 11.5h5"/>',
};
const icon = n => `<svg class="i" viewBox="0 0 16 16" aria-hidden="true">${ICONS[n]}</svg>`;
const PICK = { activity: ['🏞️', '游览、拍摄、预约'], transport: ['🚆', '航班、铁路、换乘'], stay: ['🏨', '入住、退房、回酒店'], meal: ['🍽️', '餐厅与用餐安排'], note: ['📝', '备注、资料、安排'], checklist: ['✅', '准备、携带、核对'] };
const TYPE_KEYS = Object.keys(M.types);

const state = { records: [], project: null, view: 'itinerary', dayId: null, page: null, filterType: '', filterStatus: '', status: '' };
const sessions = new Map(); // project id → { undo, redo }, kept in memory like the Windows edit sessions
let form = null;

// ---------- Motion ----------
// Only transform and opacity are animated, so every animation stays on the compositor: no layout or
// paint per frame. Layout changes (insert, delete, reorder) use FLIP: measure, change, slide from the
// old position. A single soft ease-out curve keeps everything feeling consistent.
const EASE = 'cubic-bezier(.22,1,.36,1)', EASE_IN = 'cubic-bezier(.4,0,1,1)';
// Resolves when an animation ends, or shortly after it should have: browsers pause animations in
// background tabs, and code awaiting an exit (closing a dialog, deleting a card) must not hang.
function settled(a) {
  const t = a.effect.getTiming(), limit = (t.delay || 0) + (+t.duration || 0) + 150;
  return Promise.race([a.finished.catch(() => {}), new Promise(r => setTimeout(r, limit))]);
}
// Media queries are created once; matchMedia() on every call allocates a new query object.
const reduceMQ = matchMedia('(prefers-reduced-motion: reduce)'), sheetMQ = matchMedia('(max-width: 640px)'), narrowMQ = matchMedia('(max-width: 720px)');
const Motion = {
  get on() { return !reduceMQ.matches; },
  play(el, frames, o = {}) {
    if (!el?.animate || !Motion.on) return Promise.resolve();
    return settled(el.animate(frames, { duration: 360, easing: EASE, ...o }));
  },
  enter: (el, delay = 0, y = 8) => Motion.play(el, [{ opacity: 0, transform: `translateY(${y}px)` }, { opacity: 1, transform: 'none' }], { duration: 420, delay, fill: 'backwards' }),
  pop: (el, delay = 0) => Motion.play(el, [{ opacity: 0, transform: 'translateY(6px) scale(.98)' }, { opacity: 1, transform: 'none' }], { duration: 420, delay, fill: 'backwards' }),
  exit: el => Motion.play(el, [{ opacity: 1, transform: 'none' }, { opacity: 0, transform: 'scale(.97)' }], { duration: 180, easing: EASE_IN, fill: 'forwards' }),
  stagger: (els, step = 35, max = 8) => els.forEach((el, i) => Motion.enter(el, Math.min(i, max) * step)),
};
const rects = (sel, root = document) => new Map($$(sel, root).map(el => [el.dataset.id, el.getBoundingClientRect()]));
// FLIP: read every new position first, then start the animations, so there is one layout pass.
function flip(sel, before, popNew = true, root = document) {
  const moves = $$(sel, root).map(el => [el, before.get(el.dataset.id), el.getBoundingClientRect()]);
  const moving = moves.some(([, r0, r1]) => r0 && Math.abs(r0.top - r1.top) + Math.abs(r0.left - r1.left) > 2);
  for (const [el, r0, r1] of moves) {
    // New items appear once their neighbours have mostly made room, so they never overlap mid-slide.
    if (!r0) { if (popNew) Motion.pop(el, moving ? 180 : 0); continue; }
    const dx = r0.left - r1.left, dy = r0.top - r1.top;
    if (Math.abs(dx) > 1 || Math.abs(dy) > 1) Motion.play(el, [{ transform: `translate(${dx}px,${dy}px)` }, { transform: 'none' }], { duration: 420 });
  }
}

// ---------- Formatting ----------
const pad = n => String(n).padStart(2, '0');
const ymd = d => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
const today = () => ymd(new Date());
const n2 = M.fmt;
const WEEK = ['周日', '周一', '周二', '周三', '周四', '周五', '周六'];
const week = d => WEEK[new Date(d + 'T00:00:00Z').getUTCDay()];
const md = d => `${+d.slice(5, 7)}月${+d.slice(8, 10)}日`;
const rmb = n => n === null || n === undefined ? '汇率待填写' : 'RMB ' + n2(n);
const fileName = s => s.replace(/[\\/:*?"<>|\u0000-\u001f]/g, '_').trim().slice(0, 120) || '旅行';
const narrow = () => narrowMQ.matches;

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
function setPath(o, path, v) { const ks = path.split('.'); let x = o; for (const k of ks.slice(0, -1)) x = x[k] ??= {}; x[ks.at(-1)] = v; }
function sync() { if (!form) return; for (const el of $$('input[data-k],select[data-k],textarea[data-k]', dlg)) setPath(form.data, el.dataset.k, el.dataset.t === 'bool' ? el.checked : el.value); }
const fld = (label, inner, hint = '') => `<label class="field"><span>${esc(label)}</span>${inner}${hint ? `<small>${esc(hint)}</small>` : ''}</label>`;
const txt = (k, v, a = '') => `<input data-k="${k}" value="${esc(v ?? '')}" ${a}>`;
const sel = (k, v, opts, a = '') => `<select data-k="${k}" ${a}>${opts.map(([val, l]) => `<option value="${esc(val)}"${String(val) === String(v) ? ' selected' : ''}>${esc(l)}</option>`).join('')}</select>`;
const area = (k, v, a = '') => `<textarea data-k="${k}" rows="3" ${a}>${esc(v ?? '')}</textarea>`;
const tog = (k, v, label) => `<label class="toggle"><input type="checkbox" data-k="${k}" data-t="bool" data-re ${v ? 'checked' : ''}><span>${esc(label)}</span></label>`;
const row = (cls, ...cells) => `<div class="frow ${cls}">${cells.join('')}</div>`;
const sec = (key, title, body, actions = '') => `<section class="section${key.startsWith('leg-') && key !== 'legs-add' ? ' leg-sec' : ''}" data-sec="${esc(key)}">${title ? `<h4>${esc(title)}</h4>` : ''}${body}${actions ? `<div class="sec-actions">${actions}</div>` : ''}</section>`;
const longDate = v => `${v.slice(0, 4)}年${md(v)} ${week(v)}`;
// A date field backed by a hidden input (so sync() reads it like any other field) and the calendar below.
const dateField = (k, v, clearable) => `<span class="dp"><input type="hidden" data-k="${k}" value="${esc(v || '')}"><button type="button" class="dp-btn${v ? '' : ' empty'}" ${clearable ? 'data-clear' : ''}>${icon('calendar')}<span>${v ? longDate(v) : '选择日期'}</span>${icon('chev')}</button></span>`;
const act = (a, label, extra = '') => `<button type="button" class="btn" data-act="${a}" ${extra}>${esc(label)}</button>`;

function renderForm(first = false) {
  if (!form) return;
  const content = $('.d-content', dlg), top = content?.scrollTop ?? 0;
  const oldSecs = new Map($$('[data-sec]', dlg).map(e => [e.dataset.sec, e.getBoundingClientRect()])), oldKeys = new Set($$('[data-k]', dlg).map(e => e.dataset.k));
  const r = form.render();
  dlg.className = form.narrow ? 'narrow' : '';
  dlg.innerHTML = `<div class="d-content"><div class="d-title"><h2>${esc(r.title)}</h2>${r.closeX ? `<button class="btn ghost icon" data-act="dlg-close" aria-label="关闭">${icon('close')}</button>` : ''}</div><div class="d-body">${r.body}</div></div>
    <div class="d-error" role="alert">${esc(form.error || '')}</div>${r.foot ? `<div class="d-foot">${r.foot}</div>` : ''}`;
  $('.d-content', dlg).scrollTop = top;
  if (first) return;
  // Existing sections slide to their new place; sections and fields that a choice revealed fade in.
  const secs = $$('[data-sec]', dlg).map(el => [el, oldSecs.get(el.dataset.sec), el.getBoundingClientRect()]);
  for (const [el, r0, r1] of secs) {
    if (!r0) { Motion.enter(el, 0, 6); continue; }
    if (Math.abs(r0.top - r1.top) > 1) Motion.play(el, [{ transform: `translateY(${r0.top - r1.top}px)` }, { transform: 'none' }]);
  }
  for (const el of $$('[data-k]', dlg)) if (!oldKeys.has(el.dataset.k) && oldSecs.has(el.closest('[data-sec]')?.dataset.sec)) Motion.enter(el.closest('.field, .toggle, .check, .frow') || el, 0, 4);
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
  return settled(a);
}
const isSheet = () => sheetMQ.matches;
let closing = null;
function openDialog(f) {
  const wasOpen = dlg.open; form = f; closing = null; renderForm(true);
  if (!wasOpen) {
    dlg.showModal();
    animateDialog(isSheet() ? [{ transform: 'translateY(100%)' }, { transform: 'none' }] : [{ transform: 'translateY(12px) scale(.97)', opacity: 0 }, { transform: 'none', opacity: 1 }], [{ opacity: 0 }, { opacity: 1 }], { duration: isSheet() ? 420 : 340 });
  } else {
    // Swapping content in an open dialog (e.g. type picker → module form): a short cross-fade hides
    // the size change instead of closing and reopening the whole dialog.
    dialogAnims.forEach(a => a.cancel()); dialogAnims = [];
    if (Motion.on) dialogAnims.push(dlg.animate([{ opacity: .3, transform: 'scale(.985)' }, { opacity: 1, transform: 'none' }], { duration: 260, easing: EASE }));
  }
  setTimeout(() => { const el = $('[autofocus]', dlg); if (el && !narrow()) el.focus(); }, 40);
}
function closeDialog() {
  closePicker(true); closeMenu(true);
  if (!dlg.open) { form = null; return Promise.resolve(); }
  // A second close (double Esc, Esc then 取消) joins the running exit instead of restarting it.
  if (closing) return closing;
  form = null;
  closing = animateDialog(isSheet() ? [{ transform: 'none' }, { transform: 'translateY(100%)' }] : [{ transform: 'none', opacity: 1 }, { transform: 'translateY(8px) scale(.98)', opacity: 0 }], [{ opacity: 1 }, { opacity: 0 }], { duration: isSheet() ? 260 : 180, easing: EASE_IN, fill: 'forwards' })
    .then(() => {
      // A dialog opened while this one was leaving keeps the element (openDialog cancelled the exit).
      if (!form) { dlg.close(); dialogAnims.forEach(a => a.cancel()); dialogAnims = []; }
      closing = null;
    });
  return closing;
}
dlg.addEventListener('cancel', e => { e.preventDefault(); if (form?.resolve) form.resolve(null); closeDialog(); });
dlg.addEventListener('close', () => { if (!dlg.open) form = null; });
function confirmBox(title, text, primary = '确定', extra = null) {
  return new Promise(resolve => {
    openDialog({ narrow: true, resolve, render: () => ({
      title, body: `<p class="d-msg">${esc(text)}</p>`,
      foot: `<button class="btn" data-act="confirm" data-v="">取消</button>${extra ? `<button class="btn" data-act="confirm" data-v="${extra.value}">${esc(extra.label)}</button>` : ''}<button class="btn accent" data-act="confirm" data-v="yes" autofocus>${esc(primary)}</button>`,
    }) });
  });
}
const formFoot = (label = '保存') => `<button class="btn" data-act="dlg-close">取消</button><button class="btn accent" data-act="form-save">${esc(label)}</button>`;

// ---------- Theme ----------
// The theme is always resolved to light or dark here (index.html does the same before first paint), so
// the stylesheet needs only one set of dark tokens. "System" follows the OS setting as it changes.
const darkMQ = matchMedia('(prefers-color-scheme: dark)');
function applyTheme() {
  const t = S.pref.get('theme', 'System'), dark = t === 'Dark' || (t === 'System' && darkMQ.matches);
  document.documentElement.dataset.theme = dark ? 'dark' : 'light';
  $('meta[name="theme-color"]').content = dark ? '#0f1215' : '#eceff4';
}
const THEMES = [['System', '跟随系统', 'system'], ['Light', '浅色', 'sun'], ['Dark', '深色', 'moon']];
function setTheme(t) {
  S.pref.set('theme', t);
  // Cross-fade the whole page. Switching again mid-fade skips the first transition, which rejects its
  // promises; those rejections are expected and must not surface as errors.
  if (document.startViewTransition && Motion.on && !document.hidden) { const vt = document.startViewTransition(applyTheme); vt.ready.catch(() => {}); vt.finished.catch(() => {}); }
  else applyTheme();
  // Keep the header's appearance button showing the current choice.
  const b = $('[data-act="theme"]'); if (b) b.innerHTML = icon(THEMES.find(x => x[0] === t)[2]);
}
function themeMenu(anchor) {
  const cur = S.pref.get('theme', 'System');
  menu(anchor, THEMES.map(([v, l, ic]) => ({ label: l, icon: ic, checked: v === cur, run: () => setTheme(v) })));
}

// ---------- Projects & persistence ----------
// The open project and its JSON text, kept together: an edit copies from the text and compares against
// it, so each change serialises the project once instead of twice plus a clone.
function setProject(p, json = p ? JSON.stringify(p) : null) { state.project = p; state.json = json; }
const session = () => { const id = state.project?.id; if (!sessions.has(id)) sessions.set(id, { undo: [], redo: [] }); return sessions.get(id); };
let settingsReturn = '#/';
async function persist(p = state.project, quiet = false) {
  try {
    const rec = await S.put(p); // IndexedDB stores its own structured copy
    state.records = [...state.records.filter(r => r.id !== rec.id), rec];
    state.status = '';
  } catch (e) { state.status = '保存失败：' + (e.message || e); }
  if (!quiet && state.project?.id === p.id) { const el = $('#save-status'); if (el) el.textContent = dateRange(state.project) + ' · ' + statusText(); }
}
const statusText = () => state.status || (S.persistent ? '自动保存已开启' : '浏览器存储不可用，关闭页面前请导出 .trip');
// Every edit: change a copy, validate against the .trip contract, then commit with undo (EditSession.Apply).
function apply(change, { mode = 'flip', silent = false } = {}) {
  const next = JSON.parse(state.json); change(next); M.sortDays(next); M.validate(next);
  const json = JSON.stringify(next);
  if (json === state.json) return false;
  const s = session(); s.undo.push(state.json); if (s.undo.length > 40) s.undo.shift(); s.redo = [];
  setProject(next, json); persist();
  if (silent) updateHistory(); else refresh(mode);
  return true;
}
function tryApply(change, opts) { try { apply(change, opts); return true; } catch (e) { formError(e.message || '操作失败'); return false; } }
function undoRedo(back) {
  const s = session(), from = back ? s.undo : s.redo, to = back ? s.redo : s.undo;
  if (!from.length) return;
  to.push(state.json); const json = from.pop(); setProject(JSON.parse(json), json);
  persist(); refresh('flip');
}

// ---------- Navigation ----------
function go(hash) { if (location.hash === hash) route(); else location.hash = hash; }
const pid = () => encodeURIComponent(state.project.id);
function route() {
  closeMenu(); if (form) closeDialog();
  const h = location.hash;
  if (h === '#/settings') { state.page = 'settings'; renderAll(); return; }
  const prevPage = state.page; state.page = null;
  const m = h.match(/^#\/p\/([^/]+)(?:\/(\w+))?/);
  const id = m ? decodeURIComponent(m[1]) : null;
  const switched = (state.project?.id ?? null) !== id;
  if (switched) {
    const rec = id && state.records.find(r => r.id === id);
    setProject(rec ? JSON.parse(JSON.stringify(rec.project)) : null);
    state.dayId = rec ? S.pref.get('day.' + id) : null;
    if (!rec && id) window.history.replaceState(null, '', '#/');
  }
  const view = ['itinerary', 'budget', 'bookings'].includes(m?.[2]) ? m[2] : 'itinerary';
  const viewChanged = state.view !== view; state.view = view;
  if (state.view === 'budget' && state.project && !state.project.settings.features.budget) state.view = 'itinerary';
  if (switched || prevPage) {
    renderAll();
    if (state.project) Motion.stagger($$(ENTER[state.view], $('#view')));
  } else if (viewChanged) { updateTabs(); main().scrollTop = 0; renderView('enter'); }
  else renderAll();
}

// ---------- Shell: a home page (new / open / recent projects) and the itinerary editor ----------
const app = $('#app');
function shell() {
  app.innerHTML = `<div class="app" id="shell">
    <header class="topbar"><button class="brand" data-act="home" title="返回首页"><img src="assets/icon.svg" alt=""><span>旅行规划</span></button><span class="grow"></span>
      <button class="btn ghost icon" data-act="app-settings" title="设置" aria-label="设置">${icon('gear')}</button></header>
    <main class="page" id="main"></main></div>
    <div class="drop-veil"><div>松开以打开 .trip 项目</div></div>`;
}
const main = () => $('#main');
function renderAll() {
  const m = main(); m.scrollTop = 0;
  // Inside a project the editor's own header replaces the app bar, so content starts near the top.
  $('#shell').classList.toggle('in-project', !!state.project && !state.page);
  document.body.classList.toggle('tabbar', !!state.project && !state.page);
  if (state.page === 'settings') { m.innerHTML = `<section class="utility">${settingsPage()}</section>`; Motion.stagger($$('.utility > *')); document.title = '设置 · 旅行规划'; return; }
  if (!state.project) { m.innerHTML = homePage(); Motion.stagger($$('.home-hero, .home-actions > *, .recent h2, .p-card')); document.title = '旅行规划'; return; }
  const p = state.project;
  m.innerHTML = `<div class="editor"><header class="bar" id="sticky"><div class="bar-left" id="head"></div>
      <nav class="seg" role="tablist"><span class="seg-thumb"></span>
        <button class="tab" role="tab" data-act="tab" data-v="itinerary">行程</button>
        ${p.settings.features.budget ? '<button class="tab" role="tab" data-act="tab" data-v="budget">预算</button>' : ''}
        <button class="tab" role="tab" data-act="tab" data-v="bookings">预订</button></nav>
      <div class="bar-actions" id="head-actions"></div></header>
    <div class="view" id="view"></div></div>`;
  renderHead(); measureSticky(); updateTabs(true); renderView('none');
  document.title = p.name + ' · 旅行规划';
}
function refresh(mode) {
  if (!state.project) return renderAll();
  renderHead();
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
  return ymd(new Date(ms));
}
function projectCard(r) {
  const p = r.project, cities = p.days.map(d => d.city).filter((c, i, a) => c !== a[i - 1]);
  return `<div class="p-card" data-id="${esc(r.id)}" data-ctx="project"><button class="p-open" data-act="project" data-id="${esc(r.id)}">
      <span class="p-icon">${icon('calendar')}</span><span class="p-text"><b>${esc(p.name)}</b><span class="caption">${esc(dateRange(p))}</span>
      ${cities.length ? `<span class="p-route">${esc(cities.slice(0, 5).join(' → '))}${cities.length > 5 ? ' …' : ''}</span>` : ''}
      <span class="caption">${M.entries(p).length} 个安排 · ${ago(r.updated)}更新</span></span></button>
    <button class="btn ghost sm icon p-more" data-act="project-menu" data-id="${esc(r.id)}" aria-label="更多操作">${icon('more')}</button></div>`;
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
  const p = state.project, s = session();
  $('#head').innerHTML = `<button class="btn ghost icon" data-act="home" title="返回首页" aria-label="返回首页">${icon('back')}</button>
    <div class="titles"><h1>${esc(p.name)}</h1><span class="caption" id="save-status">${esc(dateRange(p))} · ${esc(statusText())}</span></div>`;
  $('#head-actions').innerHTML = `<div class="history"><button class="btn ghost icon" data-act="undo" title="撤销 Ctrl+Z" aria-label="撤销" ${s.undo.length ? '' : 'disabled'}>${icon('undo')}</button><button class="btn ghost icon" data-act="redo" title="重做 Ctrl+Y" aria-label="重做" ${s.redo.length ? '' : 'disabled'}>${icon('redo')}</button></div>
    <button class="btn ghost icon" data-act="theme" title="外观：浅色 / 深色" aria-label="切换外观" aria-haspopup="menu">${icon(THEMES.find(x => x[0] === S.pref.get('theme', 'System'))[2])}</button>
    <button class="btn" data-act="settings" title="项目设置">${icon('gear')}<span class="lbl">项目设置</span></button><button class="btn accent" data-act="more" aria-haspopup="menu">${icon('download')}<span class="lbl">导出</span>${icon('chev').replace('class="i"', 'class="i chev"')}</button>`;
}
// Height of the sticky header, used by the sticky day rail and by drag auto-scroll. Measured on full
// renders and resizes only, not on every edit.
let stickyH = 64;
function measureSticky() { const s = $('#sticky'); if (s) { stickyH = s.offsetHeight; main().style.setProperty('--sticky-h', stickyH + 'px'); } }
// The segmented control's thumb slides under the selected tab.
function updateTabs(instant = false) {
  const tabs = $$('.tab'), thumb = $('.seg-thumb');
  for (const t of tabs) t.setAttribute('aria-selected', String(t.dataset.v === state.view));
  const cur = tabs.find(t => t.dataset.v === state.view); if (!cur || !thumb) return;
  if (instant) thumb.style.transition = 'none';
  thumb.style.width = cur.offsetWidth + 'px'; thumb.style.transform = `translateX(${cur.offsetLeft}px)`;
  if (instant) { void thumb.offsetWidth; thumb.style.transition = ''; }
}
function updateHistory() {
  const s = session(), u = $('[data-act="undo"]'), r = $('[data-act="redo"]');
  if (u) u.disabled = !s.undo.length; if (r) r.disabled = !s.redo.length;
}

// ---------- Views ----------
const KIND = { activity: '景点活动', transport: '交通', stay: '住宿', meal: '餐饮', note: '备注', checklist: '清单' };
const ENTER = { itinerary: '.rail, .day-head, .module, .empty-day, .modules-foot, .no-days', budget: '.section-title, .warn-line, .stat, .chart-card, .detail-card', bookings: '.section-title, .table' };
function renderView(mode = 'flip') {
  const view = $('#view'); if (!view || !state.project) return;
  const sc = main(), top = sc.scrollTop, list = $('.rail-list', view), left = list?.scrollLeft ?? 0, listTop = list?.scrollTop ?? 0;
  const mods = mode === 'flip' ? rects('.module', view) : null, days = mode === 'flip' || mode === 'day' ? rects('.day-btn', view) : null;
  const rail = state.view === 'itinerary' && $('.rail', view);
  if (state.view === 'itinerary' && !state.project.days.length) view.innerHTML = noDaysView();
  else if (rail && rail.dataset.sig === stripSig(state.project)) {
    // Keep the day rail so the selected day's highlight eases over instead of being rebuilt.
    const html = itineraryView();
    while (rail.nextElementSibling) rail.parentNode.removeChild(rail.nextElementSibling);
    rail.insertAdjacentHTML('afterend', html);
    for (const b of $$('.day-btn', rail)) b.classList.toggle('active', b.dataset.id === state.dayId);
  } else if (state.view === 'itinerary') { const pane = itineraryView(); view.innerHTML = `<div class="itin">${stripView()}${pane}</div>`; }
  else view.innerHTML = state.view === 'budget' ? budgetView() : bookingsView();
  const nl = $('.rail-list', view); if (nl && nl !== list) { nl.scrollLeft = left; nl.scrollTop = listTop; }
  sc.scrollTop = mode === 'flip' || mode === 'none' ? top : 0;
  if (mode === 'flip') { flip('.module', mods, true, view); flip('.day-btn', days, true, view); }
  if (mode === 'day') { flip('.day-btn', days, true, view); Motion.stagger($$('.day-head, .module, .empty-day, .modules-foot', view)); }
  if (mode === 'enter') Motion.stagger($$(ENTER[state.view], view).slice(0, 12));
  if (state.view === 'budget' && (mode === 'enter' || mode === 'day')) drawCharts();
  // Bring the selected day into view inside the rail (vertical on wide screens, horizontal on narrow).
  const a = $('.day-btn.active', view), l = $('.rail-list', view);
  if (a && l && mode !== 'flip') {
    const ar = a.getBoundingClientRect(), lr = l.getBoundingClientRect(), behavior = Motion.on && mode === 'day' ? 'smooth' : 'auto';
    if (ar.left < lr.left || ar.right > lr.right) l.scrollBy({ left: ar.left - lr.left - 12, behavior });
    if (ar.top < lr.top || ar.bottom > lr.bottom) l.scrollBy({ top: ar.top - lr.top - 8, behavior });
  }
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
  if (b.type !== 'stay' && b.location) out.push(['地点', esc(b.location)]);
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
function moduleCard(p, b, i, count) {
  const badge = M.hasBooking(b) && (b.booking === 'booked' || b.booking === 'pending') ? `<span class="badge ${b.booking}">${M.bookings[b.booking]}</span>` : '';
  const fs = facts(b), time = M.schedule(b);
  return `<div class="module" data-id="${b.id}" data-type="${b.type}">
    <div class="m-time">${time ? time.split(' — ').map(t => `<span>${esc(t)}</span>`).join('') : ''}</div>
    <div class="m-node"><span>${icon(b.type)}</span></div>
    <article class="card" data-act="item-edit" data-ctx="module" data-id="${b.id}" tabindex="0"><div class="card-body">
      <div class="card-top"><span class="kind">${b.type === 'stay' ? esc(b.action) : KIND[b.type]}</span><h3>${esc(M.title(b))}</h3>${badge}</div>
      ${b.type === 'transport' ? `<div class="legs">${legRows(p, b)}</div>` : ''}
      ${fs.length ? `<div class="facts">${fs.map(([l, t]) => `<span>${l}</span><p>${t}</p>`).join('')}</div>` : ''}
      ${b.type === 'checklist' && b.checks.length ? `<div class="checks">${b.checks.map((c, k) => `<label class="check"><input type="checkbox" data-act="check" data-id="${b.id}" data-i="${k}" ${c.done ? 'checked' : ''}><span>${esc(c.text)}</span></label>`).join('')}</div>` : ''}</div>
      <div class="card-foot"><button class="text-action" data-act="item-edit" data-id="${b.id}">编辑</button><button class="text-action mv" data-act="up" data-id="${b.id}" ${i > 0 ? '' : 'disabled'}>上移</button><button class="text-action mv" data-act="down" data-id="${b.id}" ${i < count - 1 ? '' : 'disabled'}>下移</button><button class="text-action" data-act="item-menu" data-id="${b.id}">更多</button><button class="text-action drag-handle" data-drag="${b.id}" data-tip="拖动排序，或拖到左侧的某一天">${icon('grip')}拖动</button></div>
    </article></div>`;
}
const stripSig = p => p.settings.dayStart + p.days.map(x => x.id + x.date + x.city + x.items.length).join('|');
function stripView() {
  const p = state.project, d = currentDay();
  return `<aside class="rail" data-sig="${esc(stripSig(p))}"><div class="rail-head"><span>行程日</span><span>${p.days.length} 天</span></div><div class="rail-list">${p.days.map(x => `<button class="day-btn${x.id === d?.id ? ' active' : ''}" data-act="day" data-id="${x.id}"><span class="d-num"><small>DAY</small><b>${M.dayNumber(p, x)}</b></span><span class="d-text"><b>${esc(x.city)}</b><small>${md(x.date)} ${week(x.date)}</small></span><span class="d-count">${x.items.length || ''}</span></button>`).join('')}</div>
    <button class="btn add-day" data-act="day-new" title="添加行程日" aria-label="添加行程日">${icon('add')}<span>添加行程日</span></button></aside>`;
}
function noDaysView() {
  return `<div class="no-days"><span class="big">${icon('calendar')}</span><h2>先添加第一个行程日</h2><p>每个行程日对应一个日期和当天所在的城市，之后就可以安排景点、交通和住宿。</p><button class="btn accent" data-act="day-new">${icon('add')}添加行程日</button></div>`;
}
function itineraryView() {
  const p = state.project, d = currentDay(); state.dayId = d.id;
  const idx = p.days.indexOf(d);
  return `<section class="day-pane"><div class="day-head"><div class="dh-main"><div class="dh-eyebrow"><span class="pill">DAY ${M.dayNumber(p, d)}</span><span>${d.date.slice(0, 4)}年${md(d.date)} · ${week(d.date)}</span></div><h2>${esc(d.city)}</h2>${d.notes ? `<p class="notes">${esc(d.notes)}</p>` : ''}</div>
      <div class="dh-actions"><button class="btn" data-act="day-edit">${icon('edit')}编辑当天</button><button class="btn ghost icon danger" data-act="day-delete" title="删除行程日" aria-label="删除行程日">${icon('trash')}</button></div></div>
    <div class="timeline${d.items.length ? '' : ' empty'}" data-ctx="blank">${d.items.length ? d.items.map((b, i) => moduleCard(p, b, i, d.items.length)).join('') : '<div class="empty-day"><b>这一天还没有安排</b><span>添加景点、交通、住宿或餐饮，开始规划当天的行程。</span></div>'}</div>
    <div class="modules-foot"><button class="btn add-module" data-act="item-new">${icon('add')}添加模块</button>
      <div class="prev-next"><button class="btn ghost" data-act="previous" ${idx > 0 ? '' : 'disabled'}>${icon('left')}上一天</button><button class="btn ghost" data-act="next" ${idx < p.days.length - 1 ? '' : 'disabled'}>下一天${icon('right')}</button></div></div></section>`;
}
const findItem = (p, id) => { for (const d of p.days) { const i = d.items.findIndex(b => b.id === id); if (i >= 0) return { day: d, index: i, item: d.items[i] }; } return null; };
const moduleEl = id => $(`.module[data-id="${CSS.escape(id)}"]`);
function pulse(id) {
  const card = moduleEl(id)?.querySelector('.card'); if (!card) return;
  card.classList.remove('pulse'); void card.offsetWidth; card.classList.add('pulse');
  const r = card.getBoundingClientRect();
  if (r.top < stickyH + 40 || r.bottom > innerHeight) card.scrollIntoView({ block: 'center', behavior: Motion.on ? 'smooth' : 'auto' });
}

// ---------- Bookings ----------
function bookingsView() {
  const p = state.project, all = M.entries(p).filter(({ item: b }) => b.booking === 'pending' || b.booking === 'booked');
  const rows = all.filter(({ item: b }) => (!state.filterType || b.type === state.filterType) && (!state.filterStatus || b.booking === state.filterStatus));
  const pending = all.filter(e => e.item.booking === 'pending').length;
  const filter = (k, v, opts, label) => `<label class="field">${sel('', v, opts, `data-filter="${k}" aria-label="${label}"`)}</label>`;
  return `<div class="section-title"><div><h2>预订</h2><p class="caption">已预订 ${all.length - pending} 项 · 待预订 ${pending} 项</p></div>
      <div class="filters">${filter('type', state.filterType, [['', '全部类别'], ...Object.entries(M.types)], '类别')}${filter('status', state.filterStatus, [['', '全部状态'], ['pending', '待预订'], ['booked', '已预订']], '状态')}</div></div>
    <div class="panel table"><div class="t-head"><span>日期</span><span>类别</span><span>事项</span><span>状态</span><span></span></div>
      <div class="book-list">${rows.length ? rows.map(({ day, item: b }) => bookRow(day, b)).join('') : '<div class="book-empty">没有符合条件的预订。<br>在模块中把预订状态设为“待预订”或“已预订”后，会显示在这里。</div>'}</div></div>`;
}
function bookRow(day, b) {
  const summary = bookingSummary(b);
  return `<div class="book-row" data-id="${b.id}"><div class="when"><b>${md(day.date)}</b><span>${week(day.date)}</span></div><span class="type-chip" style="--tc:var(--c-${b.type})">${KIND[b.type]}</span>
    <div class="main"><div class="name">${esc(M.title(b))}</div>${b.reservation ? `<div class="res">${esc(b.reservation)}</div>` : ''}${summary ? `<div class="det">${summary}</div>` : ''}</div>
    <div class="st"><button class="btn status-btn ${b.booking}" data-act="booking-toggle" data-id="${b.id}" data-tip="点击切换为“${b.booking === 'booked' ? '待预订' : '已预订'}”"><span class="status">${M.bookings[b.booking]}</span></button></div>
    <div class="acts"><button class="btn ghost sm" data-act="goto" data-day="${day.id}" data-id="${b.id}">${icon('edit')}编辑</button></div></div>`;
}

// ---------- Budget ----------
function budgetData() {
  const p = state.project, rows = M.rows(p), total = M.sum(p, rows), rates = p.settings.money.rates;
  const toRmb = r => r.currency === 'CNY' ? r.amount : Object.hasOwn(rates, r.currency) ? M.round(r.amount * rates[r.currency]) : null;
  const original = s => Object.entries(s.currencies).map(([c, v]) => `${c} ${n2(v)}`).join('\n');
  const cats = TYPE_KEYS.map(t => { const s = M.sum(p, rows.filter(r => r.type === t)); return { t, label: M.types[t], total: s.total, original: original(s), items: rows.filter(r => r.type === t) }; });
  const days = p.days.map(d => { const s = M.sum(p, rows.filter(r => r.date === d.date)); return { label: `DAY ${M.dayNumber(p, d)} · ${md(d.date)} · ${d.city}`, date: d.date, total: s.total, original: original(s) }; });
  return { p, rows, total, cats, days, toRmb };
}
// Tooltip text: a heading line, then the amounts in their original currencies.
const tipText = (label, original, extra = '') => esc([label, extra, original || '暂无费用'].filter(Boolean).join('\n'));
// Rounds the axis maximum up to a readable step (1, 2, 2.5, 5 × 10ⁿ) so tick labels are clean numbers.
function niceMax(v) {
  if (v <= 0) return 100;
  const step = v / 4, mag = 10 ** Math.floor(Math.log10(step)), n = step / mag;
  return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 2.5 ? 2.5 : n <= 5 ? 5 : 10) * mag * 4;
}
function barChart(days) {
  const max = niceMax(Math.max(0, ...days.map(d => d.total || 0)));
  const every = Math.max(1, Math.ceil(days.length / 12));
  const tick = v => v >= 10000 ? (v / 10000).toFixed(v % 10000 ? 1 : 0) + '万' : Math.round(v).toLocaleString('en-US');
  return `<div class="barchart"><div class="bc-axis">${[4, 3, 2, 1, 0].map(i => `<span style="top:${(4 - i) * 25}%">${tick(max * i / 4)}</span>`).join('')}</div>
    <div class="bc-plot"><div class="bc-grid">${'<i></i>'.repeat(5)}</div>
      <div class="bc-bars">${days.map(d => `<div class="bc-col" data-tip="${tipText(d.label, d.original, d.total ? '合计 ¥' + n2(d.total) : '')}">${d.total ? `<i style="height:${Math.max(1.5, d.total / max * 100)}%"></i>` : ''}</div>`).join('')}</div></div>
    <div class="bc-x">${days.map((d, i) => `<span>${i % every === 0 ? d.date.slice(5) : ''}</span>`).join('')}</div></div>`;
}
function budgetView() {
  const { p, rows, total, cats, days, toRmb } = budgetData(), limit = p.settings.money.budget;
  const left = limit !== null && total.total !== null ? M.round(limit - total.total) : null;
  const used = limit && total.total !== null ? total.total / limit : null;
  const sum = cats.reduce((s, c) => s + (c.total || 0), 0);
  let ring;
  if (!rows.length) ring = '<div class="chart-msg">添加金额后显示费用占比</div>';
  else if (total.total === null || sum <= 0) ring = `<div class="chart-msg">${total.total === null ? '补全汇率后显示图表' : '添加金额后显示费用占比'}</div>`;
  else {
    const R = 64, W = 22, C = 2 * Math.PI * R, size = 2 * R + W + 4; let off = 0;
    const segs = cats.filter(c => c.total > 0).map(c => { const len = c.total / sum * C, s = off; off += len; return `<circle class="arc" cx="${size / 2}" cy="${size / 2}" r="${R}" fill="none" stroke="var(--c-${c.t})" stroke-width="${W}" stroke-dasharray="${len} ${C - len}" stroke-dashoffset="${-s}" data-len="${len}" data-c="${C}" transform="rotate(-90 ${size / 2} ${size / 2})" data-tip="${tipText(c.label, c.original, `¥${n2(c.total)} · ${(c.total / sum * 100).toFixed(1)}%`)}"></circle>`; }).join('');
    ring = `<div class="ring-wrap"><svg class="ring" width="${size}" height="${size}" viewBox="0 0 ${size} ${size}" role="img" aria-label="费用分类">${segs}<text x="${size / 2}" y="${size / 2 - 7}" text-anchor="middle" font-size="12">合计</text><text class="big" x="${size / 2}" y="${size / 2 + 15}" text-anchor="middle" font-size="18" font-weight="700">¥${Math.round(sum).toLocaleString('en-US')}</text></svg>
      <div class="legend">${cats.filter(c => c.items.length).map(c => `<div class="legend-row" data-tip="${tipText(c.label, c.original)}"><i style="background:var(--c-${c.t})"></i><span>${c.label}</span><b>${c.total === null ? '汇率待填写' : '¥' + n2(c.total)}</b><span class="pct">${c.total === null ? '' : (c.total / sum * 100).toFixed(0) + '%'}</span></div>`).join('')}</div></div>`;
  }
  const groups = cats.filter(c => c.items.length).map(c => `<div class="detail-group"><div class="detail-head" data-tip="${tipText(c.label, c.original)}"><span><i style="background:var(--c-${c.t})"></i>${c.label}</span><span>${rmb(c.total)}</span></div>
      ${c.items.map(r => `<div class="detail-item" data-tip="${tipText(r.name || M.types[r.type], r.currency + ' ' + n2(r.amount))}"><span class="d">${md(r.date)}</span><span>${esc(r.name || M.types[r.type])}</span><span>${rmb(toRmb(r))}</span></div>`).join('')}</div>`).join('');
  const cur = Object.entries(total.currencies);
  return `<div class="section-title"><div><h2>预算</h2><p class="caption">${cur.length ? '原币合计：' + esc(cur.map(([c, v]) => `${c} ${n2(v)}`).join('  ·  ')) : '还没有填写任何金额'}</p></div><button class="btn" data-act="settings">${icon('gear')}预算及汇率</button></div>
    ${total.missing.length ? `<p class="warn-line">缺少 ${esc(total.missing.join('、'))} 兑人民币汇率，请在“预算及汇率”中填写。</p>` : ''}
    <div class="stats"><div class="panel stat"><span class="stat-label">计划费用</span><strong>${rmb(total.total)}</strong>${used !== null ? `<div class="meter"><i class="${used > 1 ? 'over' : ''}" style="width:${Math.min(1, used) * 100}%"></i></div><span class="caption">已用预算 ${(used * 100).toFixed(0)}%</span>` : '<span class="caption">人民币</span>'}</div>
      <div class="panel stat"><span class="stat-label">预算上限</span><strong>${limit === null ? '未设置' : rmb(limit)}</strong><span class="caption">人民币</span></div>
      <div class="panel stat"><span class="stat-label">剩余预算</span><strong class="${left !== null && left < 0 ? 'over' : ''}">${left === null ? '—' : rmb(left)}</strong><span class="caption">${left !== null && left < 0 ? '已超出预算' : '人民币'}</span></div></div>
    <div class="charts"><div class="panel chart-card"><div class="panel-head"><h3>费用分类</h3></div><div class="chart-body">${ring}</div></div>
      <div class="panel chart-card"><div class="panel-head"><h3>每日费用</h3><span class="caption">人民币</span></div><div class="chart-body">${!rows.length ? '<div class="chart-msg">添加金额后显示每日费用</div>' : total.total === null ? '<div class="chart-msg">补全汇率后显示图表</div>' : barChart(days)}</div></div></div>
    ${groups ? `<div class="panel detail-card"><div class="panel-head"><h3>费用明细</h3><span class="caption">人民币</span></div><div class="detail-body">${groups}</div></div>` : ''}`;
}
// Entrance animations for the budget charts: bars grow from the axis, ring segments sweep in.
function drawCharts() {
  $$('.bc-col i').forEach((b, i) => Motion.play(b, [{ transform: 'scaleY(0)' }, { transform: 'scaleY(1)' }], { duration: 640, delay: 120 + Math.min(i, 16) * 35, fill: 'backwards' }));
  $$('.ring circle.arc').forEach((c, i) => { const len = +c.dataset.len, C = +c.dataset.c; Motion.play(c, [{ strokeDasharray: `0 ${C}` }, { strokeDasharray: `${len} ${C - len}` }], { duration: 700, delay: 120 + i * 80, fill: 'backwards' }); });
  $$('.meter i').forEach(m => Motion.play(m, [{ transform: 'scaleX(0)' }, { transform: 'scaleX(1)' }], { duration: 800, delay: 150, fill: 'backwards' }));
}

// ---------- Tooltip ----------
// Appears at once under the pointer (no browser title delay) for anything with data-tip.
const tip = Object.assign(document.createElement('div'), { id: 'tip', role: 'tooltip' });
document.body.append(tip);
let tipFor = null, tipW = 0, tipH = 0, tipTimer;
function showTip(el, x, y) {
  if (tipFor !== el) {
    const [head, ...lines] = el.getAttribute('data-tip').split('\n');
    tip.innerHTML = `<b>${esc(head)}</b>${lines.map(l => `<span>${esc(l)}</span>`).join('')}`;
    tipFor = el; tipW = tip.offsetWidth; tipH = tip.offsetHeight; // measured once per content, not per move
    tip.classList.add('show');
  }
  tip.style.transform = `translate(${Math.min(innerWidth - tipW - 8, x + 14)}px, ${y + tipH + 22 > innerHeight ? y - tipH - 12 : y + 18}px)`;
}
function hideTip() { if (tipFor) { tipFor = null; tip.classList.remove('show'); } }
function hoverTip(e) {
  const el = e.target.closest?.('[data-tip]');
  if (el) showTip(el, e.clientX, e.clientY); else hideTip();
}
// Touch has no hover: a tap on a chart element shows its tip for a moment.
function touchTip(e) {
  const el = e.target.closest?.('[data-tip]');
  if (el && !el.matches('button')) { showTip(el, e.clientX, e.clientY - 40); clearTimeout(tipTimer); tipTimer = setTimeout(hideTip, 2500); }
}

// ---------- Settings page ----------
function settingsPage() {
  const t = S.pref.get('theme', 'System');
  return `<button class="btn ghost" data-act="back">${icon('back')}返回</button><h1>设置</h1>
    <h3>外观</h3><div class="panel glass radios">${THEMES.map(([v, l, ic]) => `<label class="radio"><input type="radio" name="theme" value="${v}" data-theme-pick ${t === v ? 'checked' : ''}>${icon(ic)}<span>${l}</span></label>`).join('')}</div>
    <h3>数据</h3><div class="panel glass about"><div><b>保存位置</b><span>${S.persistent ? '当前浏览器（IndexedDB）。清除网站数据会删除项目，请定期导出 .trip 备份。' : '浏览器存储不可用，关闭页面后数据会丢失。'}</span></div><div><b>项目数量</b><span>${state.records.length}</span></div></div>
    <h3>关于</h3><div class="panel glass about"><div><b>软件名称</b><span>旅行规划</span></div><div><b>软件版本</b><span>2.0.0 · 网页版</span></div><div><b>项目格式</b><span>.trip v5（与 Windows 版通用）</span></div></div>`;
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
    uiCost(p, d);
  }
  // Booking fields stay in the draft even when hidden (e.g. a stay switched to 退房), so switching back keeps them.
  d.booking ??= 'unknown'; d.reservation ??= ''; d.bookingInfo ??= M.emptyInfo();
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
      main = row('inline', fld('住宿地点', txt('place', b.place, 'maxlength="200" autofocus')), `<button type="button" class="btn" data-act="recall" ${M.rememberedStays(p, b.$day).length ? '' : 'disabled'}>已用地点</button>`) +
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
      row('c2', fld('取消 / 付款截止', dateField('bookingInfo.deadline', i.deadline, true), '可留空'), fld('预订链接', txt('bookingInfo.link', i.link, 'maxlength="1000" inputmode="url" placeholder="https://…"'))) +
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
  openPicker('添加行程模块', '', type => openItem(d.id, M.newItem(type, state.project, d.id), true));
}
function convertModule(id) {
  const p = state.project, f = findItem(p, id); if (!f) return;
  const original = f.item;
  openPicker('转换模块类型', original.type, type => {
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
    openItem(f.day.id, b, false);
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
  if (el) await Motion.exit(el); // the cards below then slide up via FLIP
  if (tryApply(p => { const f = findItem(p, id); f.day.items.splice(f.index, 1); })) toast('模块已删除，可按 Ctrl+Z 撤销', { label: '撤销', run: () => undoRedo(true) });
  else renderView('none');
}

// ---------- Day forms ----------
function openDay(day) {
  const p = state.project; if (!p) return;
  const last = p.days.at(-1);
  const data = day ? { date: day.date, city: day.city, notes: day.notes } : { date: last ? M.addDays(last.date, 1) : today(), city: '', notes: '' };
  openDialog({ narrow: true, data, id: day?.id ?? null, render: () => ({ title: day ? '编辑行程日' : '新增行程日',
    body: sec('day', '行程日', row('', fld('日期', dateField('date', form.data.date, false))) + row('', fld('当天城市', txt('city', form.data.city, 'maxlength="200" autofocus'))) + row('', fld('备注', area('notes', form.data.notes)))),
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
  try { M.validate((() => { const q = JSON.parse(state.json); q.days.splice(i, 1); return q; })()); } catch (e) { return toast(e.message); }
  await Promise.all([Motion.exit(strip), ...$$('.module, .day-head', $('#view')).map(el => Motion.play(el, [{ opacity: 1 }, { opacity: 0 }], { duration: 150, fill: 'forwards' }))]);
  state.dayId = next?.id ?? null;
  if (tryApply(q => { q.days = q.days.filter(x => x.id !== d.id); }, { silent: true })) { renderView('day'); toast('行程日已删除，可按 Ctrl+Z 撤销', { label: '撤销', run: () => undoRedo(true) }); }
}

// ---------- Project form (Forms.Project: new project and 项目设置) ----------
function openProject(create) {
  const p = create ? M.create('') : JSON.parse(state.json);
  const data = { p, rates: Object.fromEntries(Object.entries(p.settings.money.rates).map(([k, v]) => [k, String(v)])), budget: p.settings.money.budget === null ? '' : String(p.settings.money.budget), code: '', cname: '' };
  openDialog({ data, create, render: projectForm, save: saveProject });
}
function projectForm() {
  const d = form.data, p = d.p, s = p.settings, m = s.money, f = s.features, cs = M.currencyMap(p);
  const used = new Set(M.entries(p).flatMap(e => M.costs(e.item).map(c => c.currency)));
  const shown = Object.entries(cs).filter(([c]) => c !== 'CNY' && (f.multiCurrency || d.rates[c] || used.has(c)));
  const body = sec('basic', '基本信息', row('', fld('项目名称', txt('p.name', p.name, 'maxlength="200" autofocus'))) + row('', fld('简介', txt('p.description', p.description, 'maxlength="500"'))) +
      row('c2', fld('起始编号', sel('p.settings.dayStart', s.dayStart, [[1, 'Day 1'], [0, 'Day 0']])), fld('默认时区', sel('p.settings.timeZone', s.timeZone, M.zones.map(z => [z, z])))) + row('', fld('项目备注', area('p.notes', p.notes))))
    + sec('people', '同行人员', s.participants.map((x, i) => row('inline', fld('姓名', txt(`p.settings.participants.${i}.name`, x.name, 'maxlength="200"')), `<button type="button" class="btn" data-act="person-del" data-i="${i}">移除此人</button>`)).join(''), act('person-add', '增加一人'))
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
  if (state.view !== 'itinerary') { state.view = 'itinerary'; window.history.replaceState(null, '', `#/p/${pid()}/itinerary`); updateTabs(); }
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
        else { sessions.delete(p.id); if (state.project?.id === p.id) setProject(null); }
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
let menuEl = null, menuAnchor = null;
// Menus and the calendar must show above an open modal dialog, which sits in the browser's top layer
// (the 已用地点 menu used to render behind it). While a modal is open everything outside it is inert,
// so the layer goes inside the dialog; as a popover it is promoted to the top layer itself and placed
// against the viewport, unaffected by the dialog's own transform or overflow.
function floatLayer(el) {
  (dlg.open ? dlg : document.body).append(el);
  if (el.showPopover) { el.popover = 'manual'; el.showPopover(); }
}
function menu(anchor, items, point) {
  closeMenu(true); menuAnchor = anchor; anchor?.setAttribute('aria-expanded', 'true');
  const m = menuEl = document.createElement('div'); m.className = 'menu'; m.setAttribute('role', 'menu');
  m.innerHTML = items.map((x, i) => x === '-' ? '<hr>' : `<button role="${x.checked === undefined ? 'menuitem' : 'menuitemradio'}" data-i="${i}" class="${x.danger ? 'danger' : ''}${x.checked ? ' on' : ''}" ${x.checked !== undefined ? `aria-checked="${x.checked}"` : ''} ${x.disabled ? 'disabled' : ''}>${x.icon ? icon(x.icon) : ''}<span>${esc(x.label)}</span>${x.checked ? icon('tick') : ''}</button>`).join('');
  floatLayer(m);
  const w = m.offsetWidth, h = m.offsetHeight, r = point ? { left: point.x, right: point.x, top: point.y, bottom: point.y } : anchor.getBoundingClientRect();
  const up = r.bottom + h + 8 > innerHeight && r.top - h - 4 > 0;
  m.style.left = Math.max(8, Math.min(innerWidth - w - 8, point ? r.left : r.right - w)) + 'px';
  m.style.top = (up ? r.top - h - 4 : r.bottom + 4) + 'px';
  Motion.play(m, [{ opacity: 0, transform: `translateY(${up ? 8 : -8}px)` }, { opacity: 1, transform: 'none' }], { duration: 200 });
  m.addEventListener('click', e => { const b = e.target.closest('[data-i]'); if (!b) return; closeMenu(); items[+b.dataset.i].run(); });
  if (!point) setTimeout(() => m.querySelector('button:not(:disabled)')?.focus({ preventScroll: true }), 0);
}
function closeMenu(instant) {
  if (!menuEl) return;
  const m = menuEl; menuEl = null;
  menuAnchor?.setAttribute('aria-expanded', 'false'); menuAnchor = null;
  if (instant || !Motion.on) m.remove();
  else { m.style.pointerEvents = 'none'; Motion.play(m, [{ opacity: 1 }, { opacity: 0 }], { duration: 100, fill: 'forwards' }).then(() => m.remove()); }
}
function moreMenu(anchor) {
  menu(anchor, [{ label: '导出日历 (.ics)', run: exportCalendar }, { label: '导出 .trip 文件（Windows 版可打开）', run: () => exportTrip(state.project) }]);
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
    ...(() => { const f = findItem(state.project, id); return f ? [...(f.index > 0 ? [{ label: '上移', run: () => ACTIONS.up({ dataset: { id } }) }] : []), ...(f.index < f.day.items.length - 1 ? [{ label: '下移', run: () => ACTIONS.down({ dataset: { id } }) }] : []), '-'] : []; })(),
    { label: '编辑', run: () => ACTIONS['item-edit']({ dataset: { id } }) },
    { label: '复制', run: () => { const nid = M.uid(); tryApply(p => { const e = findItem(p, id), c = M.clone(e.item); c.id = nid; e.day.items.splice(e.index + 1, 0, c); }); } },
    { label: '转换类型', run: () => convertModule(id) },
    { label: '移动到其他日期', run: () => moveModule(id) },
    { label: '删除', danger: true, run: () => deleteModule(id) },
  ], point);
}
function blankMenu(point) {
  menu(null, [{ label: '添加模块', run: newModule }, { label: '撤销', disabled: !session().undo.length, run: () => undoRedo(true) }], point);
}

// ---------- Date picker ----------
// Replaces the browser's date popup with a calendar in the app's style: a bordered panel, Monday-first
// weeks, today and the chosen day highlighted, sliding month changes, and 今天 / 清除 buttons.
let dp = null;
function dpGrid(y, m, value) {
  const first = new Date(y, m, 1), start = new Date(y, m, 1 - (first.getDay() + 6) % 7), t = today();
  let html = '';
  for (let i = 0; i < 42; i++) {
    const d = new Date(start.getFullYear(), start.getMonth(), start.getDate() + i), v = ymd(d);
    html += `<button type="button" data-day="${v}" class="${d.getMonth() !== m ? 'out' : ''}${v === t ? ' today' : ''}${v === value ? ' sel' : ''}">${d.getDate()}</button>`;
  }
  return html;
}
function dpRender(dir = 0) {
  const { pop, y, m, input } = dp;
  $('.dp-title', pop).textContent = `${y}年${m + 1}月`;
  const grid = $('.dp-grid', pop); grid.innerHTML = dpGrid(y, m, input.value);
  if (dir) Motion.play(grid, [{ opacity: 0, transform: `translateX(${dir * 22}px)` }, { opacity: 1, transform: 'none' }], { duration: 300 });
}
function openCalendar(btn) {
  if (dp?.btn === btn) return closePicker();
  closePicker(true); closeMenu(true);
  const input = btn.previousElementSibling, base = input.value ? new Date(input.value + 'T00:00:00') : new Date();
  const pop = document.createElement('div'); pop.className = 'dp-pop'; pop.setAttribute('role', 'dialog'); pop.setAttribute('aria-label', '选择日期');
  pop.innerHTML = `<div class="dp-head"><button type="button" class="btn ghost sm icon" data-nav="-1" aria-label="上个月">${icon('left')}</button><b class="dp-title"></b><button type="button" class="btn ghost sm icon" data-nav="1" aria-label="下个月">${icon('right')}</button></div>
    <div class="dp-week">${'一二三四五六日'.split('').map(x => `<span>${x}</span>`).join('')}</div><div class="dp-grid"></div>
    <div class="dp-foot">${btn.hasAttribute('data-clear') ? '<button type="button" class="btn sm" data-pick="">清除</button>' : '<span></span>'}<button type="button" class="btn sm" data-pick="today">今天</button></div>`;
  floatLayer(pop);
  dp = { pop, btn, input, y: base.getFullYear(), m: base.getMonth() };
  dpRender(); btn.classList.add('open');
  const r = btn.getBoundingClientRect(), w = pop.offsetWidth, h = pop.offsetHeight, up = r.bottom + h + 8 > innerHeight && r.top - h - 8 > 0;
  pop.style.left = Math.max(8, Math.min(innerWidth - w - 8, r.left)) + 'px';
  pop.style.top = (up ? r.top - h - 6 : r.bottom + 6) + 'px';
  pop.style.transformOrigin = up ? 'bottom left' : 'top left';
  Motion.play(pop, [{ opacity: 0, transform: `translateY(${up ? 6 : -6}px) scale(.96)` }, { opacity: 1, transform: 'none' }], { duration: 260 });
  pop.addEventListener('click', e => {
    e.stopPropagation();
    const nav = e.target.closest('[data-nav]'), day = e.target.closest('[data-day]'), pick = e.target.closest('[data-pick]');
    if (nav) { const n = +nav.dataset.nav; dp.m += n; if (dp.m < 0) { dp.m = 11; dp.y--; } if (dp.m > 11) { dp.m = 0; dp.y++; } dpRender(n); }
    else if (day) setPicked(day.dataset.day);
    else if (pick) setPicked(pick.dataset.pick === 'today' ? today() : '');
  });
}
function setPicked(v) {
  const { input, btn } = dp;
  input.value = v;
  btn.classList.toggle('empty', !v); $('span', btn).textContent = v ? longDate(v) : '选择日期';
  input.dispatchEvent(new Event('change', { bubbles: true }));
  closePicker();
}
function closePicker(instant) {
  if (!dp) return;
  const { pop, btn } = dp; dp = null; btn.classList.remove('open');
  if (instant || !Motion.on) pop.remove();
  else { pop.style.pointerEvents = 'none'; Motion.play(pop, [{ opacity: 1 }, { opacity: 0, transform: 'scale(.98)' }], { duration: 120, fill: 'forwards' }).then(() => pop.remove()); }
}

// ---------- Drag & drop ----------
// Pointer events, so mouse, pen and touch all work. A floating copy of the card follows the pointer,
// the other cards slide aside to show where it will land, and dropping it on a day in the rail moves
// the module to that day.
let drag = null;
function dragTargets(d) {
  const shift = main().scrollTop - d.scroll0, others = d.list.filter(m => m !== d.mod);
  // Hit-test the rail only when the pointer actually moved.
  if (d.hx !== d.x || d.hy !== d.y) { d.hx = d.x; d.hy = d.y; const hit = document.elementFromPoint(d.x, d.y)?.closest('.day-btn'); d.hit = hit && hit.dataset.id !== state.dayId ? hit.dataset.id : null; }
  const day = d.hit;
  // Insertion index: how many other cards the floating card's centre has passed (positions from when
  // the drag began, corrected for scrolling), so neighbours move as the card reaches them.
  const cy = d.r.top + d.gy + d.r.height / 2;
  const to = day ? d.from : others.filter(m => { const r = d.rects.get(m); return r.top - shift + r.height / 2 < cy; }).length;
  // Only touch the DOM when the drop target changes, not on every pointer move.
  if (day === d.day && to === d.to && d.placed) return;
  d.day = day; d.to = to; d.placed = true;
  for (const b of $$('.day-btn')) b.classList.toggle('drop', b.dataset.id === day);
  others.forEach((m, j) => {
    const oi = d.list.indexOf(m), fin = j < d.to ? j : j + 1, s = d.day ? 0 : Math.sign(fin - oi) * d.step;
    m.style.transform = s ? `translateY(${s}px)` : '';
  });
}
// Runs every frame during a drag: the floating card eases toward the pointer instead of jumping with
// it, and the page scrolls when the pointer nears the top or bottom edge.
function dragScroll(now) {
  if (!drag) return;
  const d = drag, dt = Math.min(48, now - (d.last || now)); d.last = now;
  const k = Motion.on ? 1 - Math.pow(1 - .28, dt / 16.7) : 1;
  d.gx += (d.x - d.x0 - d.gx) * k; d.gy += (d.y - d.y0 - d.gy) * k;
  d.ghost.style.translate = `${d.gx}px ${d.gy}px`;
  const m = main(), topEdge = stickyH + 40;
  const v = d.y < topEdge ? -Math.min(14, (topEdge - d.y) / 4) : d.y > innerHeight - 60 ? Math.min(14, (d.y - innerHeight + 60) / 4) : 0;
  if (v) m.scrollTop += v;
  dragTargets(d);
  d.raf = requestAnimationFrame(dragScroll);
}
function startDrag(e) {
  const h = e.target.closest('.drag-handle'); if (!h || e.button > 0 || !state.project || drag) return false;
  e.preventDefault(); closeMenu(true); hideTip();
  const mod = h.closest('.module'), card = $('.card', mod), list = $$(':scope > .module', mod.parentNode);
  const r = card.getBoundingClientRect(), ghost = card.cloneNode(true);
  ghost.classList.add('drag-ghost'); ghost.removeAttribute('data-act');
  Object.assign(ghost.style, { left: r.left + 'px', top: r.top + 'px', width: r.width + 'px' });
  ghost.style.setProperty('--tc', getComputedStyle(mod).getPropertyValue('--tc'));
  document.body.append(ghost);
  Motion.play(ghost, [{ transform: 'none' }, { transform: 'scale(1.02) rotate(-.5deg)' }], { duration: 220, fill: 'forwards' });
  mod.classList.add('drag-src'); document.body.classList.add('drag-active');
  try { h.setPointerCapture(e.pointerId); } catch { /* pointer already released */ }
  drag = { id: mod.dataset.id, mod, ghost, list, r, from: list.indexOf(mod), to: list.indexOf(mod), x0: e.clientX, y0: e.clientY, x: e.clientX, y: e.clientY,
    rects: new Map(list.map(m => [m, m.getBoundingClientRect()])), step: mod.getBoundingClientRect().height + 12, scroll0: main().scrollTop, day: null, gx: 0, gy: 0 };
  drag.raf = requestAnimationFrame(dragScroll);
  return true;
}
async function endDrag(cancel) {
  const d = drag; if (!d) return;
  // The floating card trails the pointer slightly; decide the drop from where the pointer was released.
  if (!cancel) { d.gx = d.x - d.x0; d.gy = d.y - d.y0; dragTargets(d); }
  drag = null;
  cancelAnimationFrame(d.raf); document.body.classList.remove('drag-active'); suppressClick = true; setTimeout(() => { suppressClick = false; }, 0);
  for (const b of $$('.day-btn.drop')) b.classList.remove('drop');
  const shift = main().scrollTop - d.scroll0, cleanup = () => { d.ghost.remove(); d.mod.classList.remove('drag-src'); for (const m of d.list) m.style.transform = ''; };
  // Glide the floating card into its slot and drop the lift (scale/tilt) at the same time, so the real
  // card replaces it without a visible snap.
  const settle = async (x, y) => {
    d.ghost.style.transition = 'translate .26s cubic-bezier(.22,1,.36,1)'; d.ghost.style.translate = `${x}px ${y}px`;
    d.ghost.getAnimations().forEach(a => a.cancel());
    await Motion.play(d.ghost, [{ transform: 'scale(1.02) rotate(-.5deg)' }, { transform: 'none' }], { duration: 260, fill: 'forwards' });
  };
  if (!cancel && d.day) {
    const target = M.dayById(state.project, d.day), n = M.dayNumber(state.project, target);
    // The card shrinks into the day it was dropped on.
    const br = $(`.day-btn[data-id="${d.day}"]`)?.getBoundingClientRect();
    if (br) { d.ghost.style.transition = 'translate .3s cubic-bezier(.4,0,.2,1)'; d.ghost.style.translate = `${br.left + br.width / 2 - d.r.left - d.r.width / 2}px ${br.top + br.height / 2 - d.r.top - d.r.height / 2}px`; }
    d.ghost.getAnimations().forEach(a => a.cancel());
    await Motion.play(d.ghost, [{ opacity: 1, transform: 'scale(1.02)' }, { opacity: 0, transform: 'scale(.15)' }], { duration: 300, easing: 'cubic-bezier(.4,0,.2,1)', fill: 'forwards' });
    d.ghost.remove();
    const ok = tryApply(p => { const f = findItem(p, d.id), to = M.dayById(p, d.day); M.reanchor(p, f.item, f.day, to); f.day.items.splice(f.index, 1); to.items.push(f.item); });
    if (!ok) cleanup(); else { toast(`已移动到 DAY ${n} · ${target.city}`, { label: '查看', run: () => { selectDay(d.day); setTimeout(() => pulse(d.id), 80); } }); const btn = $(`.day-btn[data-id="${d.day}"]`); if (btn) Motion.play(btn, [{ transform: 'scale(1.06)' }, { transform: 'none' }], { duration: 400 }); }
    return;
  }
  if (cancel || d.to === d.from) { await settle(0, 0); cleanup(); return; }
  const r0 = d.rects.get(d.mod), rt = d.rects.get(d.list.filter(m => m !== d.mod)[d.to > d.from ? d.to - 1 : d.to]);
  // The slot's top (in viewport terms at drop time) minus where the card started.
  const top = (d.to > d.from ? rt.bottom - r0.height : rt.top) - shift;
  await settle(0, top - r0.top);
  cleanup();
  tryApply(p => { const f = findItem(p, d.id), items = f.day.items; items.splice(f.index, 1); items.splice(d.to, 0, f.item); }, { mode: 'none' });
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
  theme: el => themeMenu(el),
  tab: el => { if (el.dataset.v !== state.view) go(`#/p/${pid()}/${el.dataset.v}`); },
  undo: () => undoRedo(true),
  redo: () => undoRedo(false),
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
    if (state.filterStatus && b.booking !== state.filterStatus) { Motion.exit(el.closest('.book-row')).then(() => { const before = rects('.book-row'); renderView('none'); flip('.book-row', before, false); }); return; }
    el.className = `btn status-btn ${b.booking}`;
    el.dataset.tip = `点击切换为“${b.booking === 'booked' ? '待预订' : '已预订'}”`; hideTip();
    // Restart the pop animation even when the class is already present from an earlier toggle.
    const s = el.querySelector('.status'); s.textContent = M.bookings[b.booking]; s.classList.remove('pop'); void s.offsetWidth; s.classList.add('pop');
    const all = M.entries(state.project).filter(e => e.item.booking === 'pending' || e.item.booking === 'booked'), pend = all.filter(e => e.item.booking === 'pending').length;
    const cap = $('.section-title .caption'); if (cap) cap.textContent = `已预订 ${all.length - pend} 项 · 待预订 ${pend} 项`;
  },
  check: el => {
    const id = el.dataset.id, i = +el.dataset.i, done = el.checked;
    tryApply(p => { findItem(p, id).item.checks[i].done = done; }, { silent: true });
  },
  'dlg-close': () => { form?.resolve?.(null); closeDialog(); },
  confirm: el => { const r = form?.resolve; closeDialog(); r?.(el.dataset.v || null); },
  'form-save': () => form?.save?.(),
  pick: el => form?.choose?.(el.dataset.v),
  recall: el => { sync(); menu(el, M.rememberedStays(state.project, form.data.$day).map(x => ({ label: x, run: () => { form.data.place = x; renderForm(); const i = $('[data-k="place"]', dlg); Motion.play(i, [{ boxShadow: '0 0 0 3px var(--tint-3)' }, { boxShadow: '0 0 0 0 transparent' }], { duration: 600 }); } }))); },
  'leg-add': () => { sync(); const legs = form.data.legs; M.check(legs.length < 30, '最多 30 程。'); const l = M.newLeg(state.project, form.data.$day, legs.at(-1)); uiCost(state.project, l); l.timing = { mode: 'none', $h: '1', $m: '30', label: '上午' }; legs.push(l); renderForm(); const last = $$('[data-sec^="leg-"]', dlg).at(-1); last?.scrollIntoView({ block: 'start', behavior: Motion.on ? 'smooth' : 'auto' }); },
  'leg-del': async el => { sync(); const i = +el.dataset.i; await Motion.exit(el.closest('[data-sec]')); form.data.legs.splice(i, 1); renderForm(); },
  'leg-up': el => moveLeg(+el.dataset.i, -1),
  'leg-down': el => moveLeg(+el.dataset.i, 1),
  'check-add': () => { sync(); M.check(form.data.checks.length < 1000, '最多 1000 项。'); form.data.checks.push({ text: '', done: false }); renderForm(); $$('[data-k$=".text"]', dlg).at(-1)?.focus(); },
  'check-del': async el => { sync(); const i = +el.dataset.i; await Motion.exit(el.closest('.frow')); form.data.checks.splice(i, 1); renderForm(); },
  'person-add': () => { sync(); const ps = form.data.p.settings.participants; if (ps.length >= 100) return formError('最多 100 人。'); ps.push({ id: M.uid(), name: '' }); form.data.p.settings.features.multiPeople = true; renderForm(); $$('[data-k^="p.settings.participants."]', dlg).at(-1)?.focus(); },
  'person-del': async el => { sync(); const ps = form.data.p.settings.participants; if (ps.length <= 1) return formError('至少保留一位同行人员。'); await Motion.exit(el.closest('.frow')); ps.splice(+el.dataset.i, 1); renderForm(); },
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
  const dpBtn = e.target.closest('.dp-btn'); if (dpBtn) { e.preventDefault(); closeMenu(); openCalendar(dpBtn); return; }
  if (!e.target.closest('.menu') && !e.target.closest('[data-act="more"],[data-act="theme"],[data-act="item-menu"],[data-act="recall"],[data-act="project-menu"]')) closeMenu();
  const el = e.target.closest('[data-act]'); if (!el || el.disabled) return;
  if (el.dataset.act === 'check') { ACTIONS.check(el); return; }
  // Ticking a checklist item inside a card must not also open the card's editor.
  if (el.dataset.act === 'item-edit' && e.target.closest('.checks, a, .drag-handle')) return;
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
// Long-press on touch opens the context menu. movementX is not reported for touch in every browser, so
// the press is cancelled by distance from where it started.
let pressTimer = 0, pressStart = [0, 0];
function startLongPress(e) {
  pressStart = [e.clientX, e.clientY];
  pressTimer = setTimeout(() => { pressTimer = 0; if (contextAt(e.target, { x: e.clientX, y: e.clientY })) { suppressClick = true; navigator.vibrate?.(8); } }, 520);
}
function cancelLongPress() { if (pressTimer) { clearTimeout(pressTimer); pressTimer = 0; } }
document.addEventListener('change', e => {
  const el = e.target;
  if (el.dataset.themePick !== undefined) return setTheme(el.value);
  if (el.dataset.filter) { state[el.dataset.filter === 'type' ? 'filterType' : 'filterStatus'] = el.value; renderView('none'); Motion.stagger($$('.book-row, .book-empty'), 18); return; }
  if (dlg.contains(el) && el.hasAttribute('data-re')) { sync(); form.error = ''; renderForm(); }
});
// Capture phase so Esc can close the calendar before the dialog behind it sees the key.
document.addEventListener('keydown', e => {
  if (e.key === 'Escape' && dp) { e.preventDefault(); e.stopPropagation(); closePicker(); return; }
  if (e.key === 'Escape') { closeMenu(); if (drag) endDrag(true); }
  if (!dlg.open && e.key === 'Enter' && e.target.classList?.contains('card')) { e.preventDefault(); ACTIONS['item-edit'](e.target); return; }
  if (dlg.open && e.key === 'Enter' && e.target.matches('input:not([type="checkbox"])') && form?.save) { e.preventDefault(); form.save(); return; }
  const typing = /^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement?.tagName);
  if (!state.project || dlg.open || typing) return;
  const k = e.key.toLowerCase(), mod = e.ctrlKey || e.metaKey;
  if (mod && k === 'z' && !e.shiftKey) { e.preventDefault(); undoRedo(true); }
  else if (mod && (k === 'y' || (k === 'z' && e.shiftKey))) { e.preventDefault(); undoRedo(false); }
}, true);
document.addEventListener('pointerdown', e => {
  if (dp && !e.target.closest('.dp-pop, .dp-btn')) closePicker();
  hideTip();
  if (startDrag(e)) return;
  if (e.pointerType === 'touch') { touchTip(e); startLongPress(e); }
}, true);
document.addEventListener('pointermove', e => {
  if (drag) { drag.x = e.clientX; drag.y = e.clientY; return; }
  if (pressTimer && Math.hypot(e.clientX - pressStart[0], e.clientY - pressStart[1]) > 8) cancelLongPress();
  if (e.pointerType !== 'touch') hoverTip(e);
}, { passive: true });
document.addEventListener('pointerup', () => { cancelLongPress(); endDrag(false); });
document.addEventListener('pointercancel', () => { cancelLongPress(); endDrag(true); });
// Scrolling closes floating layers (unless the scroll happens inside them).
document.addEventListener('scroll', e => {
  hideTip();
  if (menuEl && !e.target.closest?.('.menu')) closeMenu();
  if (dp && !e.target.closest?.('.dp-pop')) closePicker(true);
}, { capture: true, passive: true });
let resizeTimer;
addEventListener('resize', () => { closeMenu(); clearTimeout(resizeTimer); resizeTimer = setTimeout(measureSticky, 120); });
addEventListener('hashchange', route);
darkMQ.addEventListener?.('change', applyTheme);

(async () => {
  applyTheme(); shell();
  await S.open();
  navigator.storage?.persist?.().catch(() => {});
  try { state.records = await S.all(); } catch { state.records = []; }
  route();
})();
})();
