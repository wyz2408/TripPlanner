// .trip v5 contract and planner helpers, ported from Trip.Core (Contract.cs, Planner.cs, BookingDetails.cs).
// Files written here must open unchanged in the Windows app, so validation mirrors the C# rules exactly.
(function (root, factory) { const api = factory(); if (typeof module === 'object') module.exports = api; else root.TripModel = api; })(globalThis, () => {
'use strict';
const VERSION = 6.1, MAX_BYTES = 10 * 1024 * 1024, utf8 = new TextEncoder();
const OLD = '该文件版本过旧，当前版本不支持打开。', NEWER = '该文件由更新版本的旅行规划创建，请升级软件后再打开。';
const types = { activity: '景点与活动', transport: '交通', stay: '住宿', meal: '餐饮', note: '自由备注', checklist: '事项清单' };
const currencies = { CNY: '人民币', JPY: '日元', GBP: '英镑', USD: '美元', EUR: '欧元', HKD: '港币', NZD: '新西兰元' };
const zones = ['Asia/Shanghai', 'Asia/Tokyo', 'Europe/London', 'Europe/Paris', 'Asia/Singapore', 'America/New_York', 'America/Los_Angeles', 'Pacific/Auckland', 'UTC'];
const modes = ['飞机', '铁路', '地铁', '公交', '步行', '驾车', '出租车', '轮船', '其他'];
const noService = ['步行', '驾车', '出租车'];
const bookings = { unknown: '未设置', none: '无需预订', pending: '待预订', booked: '已预订' };
const stayActions = ['入住', '退房', '回酒店'];
const infoKeys = ['provider', 'contact', 'deadline'];
const infoLabels = { provider: '预订平台', contact: '联系方式', deadline: '截止日期' };

function uid() {
  const c = globalThis.crypto;
  if (typeof c?.randomUUID === 'function') return c.randomUUID();
  const b = new Uint8Array(16); c.getRandomValues(b); b[6] = (b[6] & 15) | 64; b[8] = (b[8] & 63) | 128;
  const h = [...b].map(v => v.toString(16).padStart(2, '0')).join('');
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}
const clone = x => JSON.parse(JSON.stringify(x));
const round = n => Math.round((Number(n) + Number.EPSILON) * 100) / 100;
// One shared formatter: toLocaleString with options builds a new formatter on every call.
const money2 = new Intl.NumberFormat('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const fmt = n => money2.format(round(n));

class TripError extends Error {}
const check = (ok, msg = '项目数据格式无效。') => { if (!ok) throw new TripError(msg); };
const isObj = x => x !== null && typeof x === 'object' && !Array.isArray(x);
const keys = (x, names) => { check(isObj(x)); const k = Object.keys(x); check(k.length === names.length && names.every(n => Object.hasOwn(x, n)), '项目字段缺失或包含不支持的字段。'); };
const text = (x, max = 20000, named = false) => check(typeof x === 'string' && x.length <= max && (!named || x.trim() !== ''), named ? '名称或地点为空或过长。' : '文字格式无效或超出长度限制。');
const name = x => text(x, 200, true);
const number = (x, min, max, integer = false) => check(typeof x === 'number' && Number.isFinite(x) && x >= min && x <= max && (!integer || Number.isInteger(x)), '数值超出范围或格式不正确。');
const bool = x => check(typeof x === 'boolean');
const list = (x, min, max) => check(Array.isArray(x) && x.length >= min && x.length <= max, '列表数量超出范围。');
const isClock = x => x === '' || /^([01]\d|2[0-3]):[0-5]\d$/.test(x);
const isDate = x => typeof x === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(x) && new Date(x + 'T00:00:00Z').toISOString().slice(0, 10) === x;
const isLink = x => { if (typeof x !== 'string' || x.length > 1000) return false; try { const u = new URL(x); return (u.protocol === 'http:' || u.protocol === 'https:') && u.hostname !== '' && /^https?:\/\//i.test(x); } catch { return false; } };
const dayNum = d => Date.parse(d + 'T00:00:00Z') / 86400000;
const addDays = (d, n) => new Date(Date.parse(d + 'T00:00:00Z') + n * 86400000).toISOString().slice(0, 10);

// ---- Time zones -------------------------------------------------------------
const formatters = {};
function wall(ms, zone) {
  const f = formatters[zone] ??= new Intl.DateTimeFormat('en-CA', { timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' });
  const p = Object.fromEntries(f.formatToParts(ms).map(x => [x.type, x.value]));
  return Date.UTC(+p.year, +p.month - 1, +p.day, +p.hour, +p.minute, +p.second);
}
// Every instant whose wall-clock time in `zone` equals the given local time: none inside a DST gap,
// two inside a repeated hour.
function instants(date, time, zone) {
  const target = Date.parse(date + 'T' + time + ':00Z');
  const offsets = new Set([-1, 0, 1].map(h => wall(target + h * 86400000, zone) - (target + h * 86400000)));
  return [...new Set([...offsets].map(o => target - o).filter(ms => wall(ms, zone) === target))].sort((a, b) => a - b);
}
// The file cannot encode a fold, so transport times inside a DST gap or overlap are rejected (as Contract.PointUtc).
function strictUtc(date, time, zone) {
  if (!time) return null;
  const found = instants(date, time, zone);
  check(found.length > 0, '该时刻因夏令时切换不存在，请调整时间。');
  check(found.length === 1, '该时刻处于夏令时重复时段，项目文件无法区分，请选择明确的时刻。');
  return found[0];
}
// Calendar export: a skipped time moves forward by an hour, a repeated time uses its first occurrence.
function looseUtc(date, time, zone) {
  let found = instants(date, time, zone);
  if (!found.length) { const [h, m] = time.split(':').map(Number); const t = Date.parse(date + 'T00:00:00Z') + ((h + 1) * 60 + m) * 60000; const iso = new Date(t).toISOString(); found = instants(iso.slice(0, 10), iso.slice(11, 16), zone); }
  return found[0];
}
const dayById = (p, id) => p.days.find(d => d.id === id);
function pointUtc(p, point) { if (!point.time) return null; const d = dayById(p, point.dayId); check(d, '交通关联的行程日不存在，请先调整交通日期。'); return strictUtc(d.date, point.time, point.zone); }

// ---- Contract ---------------------------------------------------------------
const hasBooking = b => b.type !== 'checklist' && (b.type !== 'stay' || b.action === '入住');
const hasCost = b => b.type !== 'stay' || b.action === '入住';
const currencyMap = p => ({ ...currencies, ...p.settings.money.customCurrencies });
const emptyInfo = () => ({ provider: '', contact: '', deadline: '' });

function read(raw) {
  check(utf8.encode(raw).length <= MAX_BYTES, '项目文件超过 10 MiB。');
  let env;
  try { env = JSON.parse(raw.replace(/^﻿/, '')); } catch { throw new TripError('文件内容损坏，无法读取。'); }
  check(isObj(env), '不支持此项目文件格式或版本。');
  if (env.format === 'trip-planner') {
    if (!Object.hasOwn(env, 'version') || typeof env.version === 'number' && env.version < 4) throw new TripError(OLD);
    if (typeof env.version === 'number' && env.version > VERSION) throw new TripError(NEWER);
  }
  check(env.format === 'trip-planner' && ([4, 5, 6, VERSION].includes(env.version)), '不支持此项目文件格式或版本。');
  keys(env, ['format', 'version', 'project']); check(isObj(env.project));
  const p = clone(env.project);
  if (env.version === 4) upgrade(p);
  if (env.version < 6 && Array.isArray(p.days)) for (const day of p.days)
    for (const item of (Array.isArray(day?.items) ? day.items : [])) if (isObj(item)) {
      delete item.reservation;
      if (isObj(item.bookingInfo)) { delete item.bookingInfo.confirmation; delete item.bookingInfo.link; }
    }
  validate(p); return p;
}
// v4 → v5: every bookable module gains an empty `bookingInfo`.
function upgrade(p) {
  if (!Array.isArray(p.days)) return;
  for (const d of p.days) for (const b of (isObj(d) && Array.isArray(d.items) ? d.items : []))
    if (isObj(b) && typeof b.type === 'string' && b.booking != null && !Object.hasOwn(b, 'bookingInfo')) b.bookingInfo = emptyInfo();
}
function write(p) {
  validate(p);
  const raw = JSON.stringify({ format: 'trip-planner', version: VERSION, project: p }, null, 2);
  check(utf8.encode(raw).length <= MAX_BYTES, '项目文件超过 10 MiB。');
  return raw;
}
function validateInfo(info) {
  keys(info, infoKeys); for (const k of infoKeys) text(info[k], 1000);
  check(info.provider.length <= 200 && info.contact.length <= 200, '预订信息超出长度限制。');
  check(info.deadline === '' || isDate(info.deadline), '预订截止日期无效。');
}
function validateCost(cost, cs) {
  check(isObj(cost));
  keys(cost, cost.basis === 'person' ? ['amount', 'currency', 'basis', 'count'] : ['amount', 'currency', 'basis']);
  number(cost.amount, 0, 999999999);
  check(Object.hasOwn(cs, cost.currency) && (cost.basis === 'person' || cost.basis === 'total'));
  if (cost.basis === 'person') number(cost.count, 1, 100, true);
}
function validate(p) {
  try { validateInternal(p); }
  catch (e) { if (e instanceof TripError) throw e; throw new TripError('项目数据格式无效。'); }
}
function validateInternal(p) {
  keys(p, ['id', 'name', 'description', 'notes', 'settings', 'days']); name(p.name); text(p.description, 500); text(p.notes);
  const ids = new Set(); const claim = x => { name(x); check(!ids.has(x), '标识重复。'); ids.add(x); };
  claim(p.id);
  const s = p.settings; keys(s, ['dayStart', 'timeZone', 'participants', 'stayPlaces', 'features', 'money']); number(s.dayStart, 0, 1, true); check(zones.includes(s.timeZone), '时区不受支持。');
  keys(s.features, ['multiCurrency', 'multiTimezone', 'multiPeople', 'budget']); for (const v of Object.values(s.features)) bool(v);
  list(s.participants, 1, 100); for (const person of s.participants) { keys(person, ['id', 'name']); claim(person.id); name(person.name); }
  list(s.stayPlaces, 0, 500); const places = new Set(); for (const place of s.stayPlaces) { name(place); check(!places.has(place)); places.add(place); }
  const m = s.money; keys(m, ['currency', 'customCurrencies', 'rates', 'budget']); check(isObj(m.customCurrencies) && Object.keys(m.customCurrencies).length <= 50);
  for (const [code, label] of Object.entries(m.customCurrencies)) { check(/^[A-Z]{3,8}$/.test(code) && !Object.hasOwn(currencies, code)); name(label); }
  const cs = currencyMap(p); check(Object.hasOwn(cs, m.currency)); if (m.budget !== null) number(m.budget, 0, 999999999);
  check(isObj(m.rates)); for (const [code, rate] of Object.entries(m.rates)) { check(code !== 'CNY' && Object.hasOwn(cs, code)); number(rate, 1e-28, 1e9); }
  list(p.days, 0, 500); const dates = new Set(); let last = '';
  for (const d of p.days) { keys(d, ['id', 'date', 'city', 'notes', 'items']); claim(d.id); check(isDate(d.date) && !dates.has(d.date) && d.date > last, '行程日期无效、重复或未按日期排序。'); dates.add(d.date); last = d.date; name(d.city); text(d.notes); list(d.items, 0, 1000); }
  const byId = Object.fromEntries(p.days.map(d => [d.id, d]));
  for (const d of p.days) for (const b of d.items) {
    check(isObj(b) && Object.hasOwn(types, b.type)); const type = b.type; const fields = ['id', 'type', 'notes'];
    if (type === 'transport') for (const key of ['multiLeg', 'overnight']) if (Object.hasOwn(b, key)) { check(typeof b[key] === 'boolean'); fields.push(key); }
    fields.push(...(type === 'transport' ? ['legs'] : type === 'stay' ? ['place', 'action', 'schedule'] : type === 'checklist' ? ['name', 'location', 'schedule', 'checks'] : ['name', 'location', 'schedule']));
    if (type === 'stay' && hasCost(b) && Object.hasOwn(b, 'stayPeriod')) {
      fields.push('stayPeriod'); keys(b.stayPeriod, ['start', 'end']);
      const start = p.days.findIndex(d => d.id === b.stayPeriod.start), end = p.days.findIndex(d => d.id === b.stayPeriod.end);
      check(start >= 0 && end > start && dayNum(p.days[end].date) - dayNum(p.days[start].date) === end - start, '住宿日期无效或缺少行程日。');
    }
    if (hasBooking(b)) fields.push('booking', 'bookingInfo'); if (hasCost(b)) fields.push('cost');
    keys(b, fields); claim(b.id); text(b.notes);
    if (hasBooking(b)) { check(Object.hasOwn(bookings, b.booking)); validateInfo(b.bookingInfo); }
    if (hasCost(b) && b.cost !== null) validateCost(b.cost, cs);
    if (type !== 'transport') {
      const sc = b.schedule; check(isObj(sc));
      switch (sc.mode) {
        case 'none': keys(sc, ['mode']); break;
        case 'period': keys(sc, ['mode', 'label']); name(sc.label); break;
        case 'time': keys(sc, ['mode', 'start', 'end', 'endDayOffset']); text(sc.start, 5); text(sc.end, 5); check(isClock(sc.start) && isClock(sc.end)); number(sc.endDayOffset, 0, dayNum('9999-12-31') - dayNum(d.date), true);
          check(sc.endDayOffset !== 0 || sc.start === '' || sc.end === '' || sc.end >= sc.start, '结束时间早于开始时间。'); break;
        default: check(false);
      }
      if (type === 'stay') { name(b.place); check(stayActions.includes(b.action)); }
      else { name(b.name); text(b.location, 500); if (type === 'checklist') { list(b.checks, 0, 1000); for (const c of b.checks) { keys(c, ['text', 'done']); name(c.text); bool(c.done); } } }
      continue;
    }
    list(b.legs, 1, 30); let previous = null;
    b.legs.forEach((l, index) => {
      check(isObj(l));
      keys(l, Object.hasOwn(l, 'cost') ? ['mode', 'service', 'from', 'to', 'seat', 'timing', 'departure', 'arrival', 'cost'] : ['mode', 'service', 'from', 'to', 'seat', 'timing', 'departure', 'arrival']);
      if (l.cost != null) { validateCost(l.cost, cs); check(b.cost === null, '交通整体金额与分程金额不能同时填写。'); }
      check(modes.includes(l.mode)); name(l.from); name(l.to); text(l.service, 300); text(l.seat, 300);
      if (noService.includes(l.mode)) check(l.service === '', '当前交通方式无需填写线路、班次或航班信息。');
      const t = l.timing; check(isObj(t));
      switch (t.mode) { case 'none': case 'time': keys(t, ['mode']); break; case 'duration': keys(t, ['mode', 'minutes']); number(t.minutes, 1, 10080, true); break; case 'period': keys(t, ['mode', 'label']); name(t.label); break; default: check(false); }
      for (const pt of [l.departure, l.arrival]) { keys(pt, ['dayId', 'time', 'zone']); check(Object.hasOwn(byId, pt.dayId), '交通关联的行程日不存在，请先调整交通日期。'); text(pt.time, 5); check(isClock(pt.time) && zones.includes(pt.zone)); check(t.mode === 'time' || pt.time === ''); }
      check(index !== 0 || l.departure.dayId === d.id, '交通模块应归属于第一程的出发行程日。');
      check(byId[l.arrival.dayId].date >= byId[l.departure.dayId].date, '到达行程日早于出发。');
      const start = pointUtc(p, l.departure), end = pointUtc(p, l.arrival);
      check(start === null || end === null || end >= start, '到达早于出发，请检查日期与时区。');
      check(previous === null || start === null || start >= previous, '下一程出发早于上一程到达。'); previous = end;
    });
  }
}

// ---- Planner ----------------------------------------------------------------
function create(projectName) {
  return { id: uid(), name: projectName, description: '', notes: '', settings: { dayStart: 1, timeZone: 'Asia/Shanghai', participants: [{ id: uid(), name: '我' }], stayPlaces: [], features: { multiCurrency: false, multiTimezone: false, multiPeople: false, budget: true }, money: { currency: 'CNY', customCurrencies: {}, rates: {}, budget: null } }, days: [] };
}
const newDay = (date, city) => ({ id: uid(), date, city, notes: '', items: [] });
function newLeg(p, dayId, previous) {
  const at = () => ({ dayId: previous?.arrival.dayId ?? dayId, time: '', zone: previous?.arrival.zone ?? p.settings.timeZone });
  return { mode: '铁路', service: '', from: previous?.to ?? '', to: '', seat: '', timing: { mode: 'none' }, departure: at(), arrival: at() };
}
function newItem(type, p, dayId) {
  const b = { id: uid(), type, notes: '' };
  if (type === 'transport') b.legs = [newLeg(p, dayId)];
  else { b.schedule = { mode: 'none' }; if (type === 'stay') { b.place = ''; b.action = '入住'; } else { b.name = ''; b.location = ''; if (type === 'checklist') b.checks = []; } }
  if (hasBooking(b)) { b.booking = 'unknown'; b.bookingInfo = emptyInfo(); }
  b.cost = null; return b;
}
function title(b) {
  if (b.type === 'stay') return b.place;
  if (b.type !== 'transport') return b.name;
  const out = []; for (const l of b.legs) for (const s of [l.from, l.to]) if (out.at(-1) !== s) out.push(s);
  return out.join(' → ');
}
const entries = p => p.days.flatMap(day => day.items.map(item => ({ day, item })));
const dayNumber = (p, d) => p.settings.dayStart + dayNum(d.date) - dayNum(p.days[0].date);
const duration = m => m >= 60 ? `${Math.floor(m / 60)} 小时` + (m % 60 ? ` ${m % 60} 分钟` : '') : `${m} 分钟`;
const costTotal = c => round(c.amount * (c.basis === 'person' ? c.count : 1));
function costs(item) { const out = []; if (item.cost) out.push(item.cost); if (item.type === 'transport') for (const l of item.legs) if (l.cost) out.push(l.cost); return out; }
const costText = c => `${c.currency} ${fmt(c.amount)}` + (c.basis === 'person' ? ` / 人 × ${c.count}  ·  合计 ${fmt(costTotal(c))}` : '  ·  合计');
function rows(p) {
  const out = [], dates = Object.fromEntries(p.days.map(d => [d.id, d.date]));
  for (const { day, item } of entries(p)) {
    if (item.cost && item.stayPeriod) {
      const nights = p.days.slice(p.days.findIndex(d => d.id === item.stayPeriod.start), p.days.findIndex(d => d.id === item.stayPeriod.end));
      const cents = Math.round(costTotal(item.cost) * 100);
      nights.forEach((d,i) => out.push({ date:d.date, type:item.type, name:title(item), currency:item.cost.currency,
        amount:(Math.round(cents*(i+1)/nights.length)-Math.round(cents*i/nights.length))/100 }));
    } else if (item.cost) out.push({ date: day.date, type: item.type, name: title(item), currency: item.cost.currency, amount: costTotal(item.cost) });
    if (item.type === 'transport') item.legs.forEach((l, i) => { if (l.cost) out.push({ date: dates[l.departure.dayId], type: item.type, name: `第 ${i + 1} 程 · ${l.from} → ${l.to}`, currency: l.cost.currency, amount: costTotal(l.cost) }); });
  }
  return out;
}
// Totals are converted to CNY with the project's rates; `total` is null while a used currency lacks a rate.
function sum(p, list = rows(p)) {
  const cur = {}; for (const r of list) cur[r.currency] = round((cur[r.currency] || 0) + r.amount);
  const rates = p.settings.money.rates;
  const missing = Object.keys(cur).filter(c => cur[c] > 0 && c !== 'CNY' && !Object.hasOwn(rates, c));
  return { currencies: cur, missing, total: missing.length ? null : round(Object.entries(cur).reduce((s, [c, v]) => s + v * (c === 'CNY' ? 1 : rates[c] || 0), 0)) };
}
function schedule(b) {
  if (b.type === 'transport') { const l = b.legs[0]; return l.timing.mode === 'time' ? l.departure.time : l.timing.mode === 'period' ? l.timing.label : ''; }
  const s = b.schedule;
  if (s.mode === 'period') return s.label;
  if (s.mode === 'time') return [s.start, s.end].filter(Boolean).join(' — ') + (s.endDayOffset > 0 ? ` (+${s.endDayOffset}天)` : '');
  return '';
}
function infoFields(b) { return b.bookingInfo ? infoKeys.filter(k => b.bookingInfo[k]).map(k => ({ key: k, label: infoLabels[k], text: b.bookingInfo[k] })) : []; }
function details(p, b, withCosts = true, withNotes = true) {
  const lines = [];
  if (b.type === 'transport') b.legs.forEach((l, i) => {
    const t = l.timing; let time = '';
    if (t.mode === 'duration') time = duration(t.minutes);
    if (t.mode === 'period') time = t.label;
    if (t.mode === 'time') {
      const pt = x => `${dayById(p, x.dayId).date} ${x.time} ${x.zone}`;
      time = pt(l.departure) + ' → ' + pt(l.arrival);
      const a = pointUtc(p, l.departure), z = pointUtc(p, l.arrival);
      if (a !== null && z !== null) time += ' · ' + duration(Math.round((z - a) / 60000));
    }
    if (withCosts && l.cost) time += (time ? '\n' : '') + '金额：' + costText(l.cost);
    lines.push(`第${i + 1}程  ${l.from} → ${l.to}\n${[l.mode, l.service, l.seat, time].filter(Boolean).join(' · ')}`);
  });
  else if (b.type === 'stay') lines.push('行动：' + b.action);
  else if (b.location) lines.push('地点：' + b.location);
  for (const f of infoFields(b)) lines.push(f.label + '：' + f.text);
  if (withCosts && b.cost) lines.push(`金额：${b.cost.currency} ${fmt(b.cost.amount)}` + (b.cost.basis === 'person' ? ` / 人 × ${b.cost.count}` : ''));
  if (withNotes && b.notes) lines.push('备注：' + b.notes);
  return lines.join('\n');
}
// Stay places offered for a day: earlier stays first (latest nearest), then remembered places.
function rememberedStays(p, dayId) {
  const date = dayById(p, dayId)?.date ?? '9999';
  const prior = entries(p).filter(x => x.item.type === 'stay' && x.day.date <= date).sort((a, b) => a.day.date.localeCompare(b.day.date)).map(x => x.item.place);
  return [...new Set([...prior.reverse(), ...p.settings.stayPlaces.slice().reverse()])];
}
function rememberStay(p, place) {
  const s = p.settings; s.stayPlaces = s.stayPlaces.filter(x => x !== place); s.stayPlaces.push(place);
  while (s.stayPlaces.length > 500) s.stayPlaces.shift();
}
function duplicate(p) {
  const c = clone(p); c.id = uid(); c.name = p.name.slice(0, 196) + '（副本）';
  for (const person of c.settings.participants) person.id = uid();
  const map = Object.fromEntries(c.days.map(d => [d.id, uid()]));
  for (const d of c.days) { d.id = map[d.id]; for (const b of d.items) { b.id = uid(); if (b.stayPeriod) for (const key of ['start','end']) b.stayPeriod[key] = map[b.stayPeriod[key]]; if (b.type === 'transport') for (const l of b.legs) for (const k of ['departure', 'arrival']) l[k].dayId = map[l[k].dayId]; } }
  validate(c); return c;
}
// Moving a transport to another day shifts every leg's day by the same number of days.
function reanchor(p, b, source, target) {
  if (source === target) return;
  if (b.stayPeriod) {
    const delta = dayNum(target.date) - dayNum(source.date);
    const shifted = {};
    for (const key of ['start','end']) {
      const date = addDays(dayById(p, b.stayPeriod[key]).date, delta);
      const next = p.days.find(d => d.date === date);
      check(next, '目标行程日不足以容纳此住宿区间，请先新增对应日期。'); shifted[key] = next.id;
    }
    b.stayPeriod = shifted;
  }
  if (b.type !== 'transport') return;
  const delta = dayNum(target.date) - dayNum(source.date);
  for (const l of b.legs) for (const k of ['departure', 'arrival']) {
    const date = addDays(dayById(p, l[k].dayId).date, delta), next = p.days.find(d => d.date === date);
    check(next, '目标行程日不足以容纳此交通安排，请先新增对应日期。'); l[k].dayId = next.id;
  }
}
const sortDays = p => p.days.sort((a, b) => a.date.localeCompare(b.date));
function checkLink(v) { v = v.trim(); if (!v) return ''; if (!v.includes('://')) v = 'https://' + v; check(isLink(v), '请输入有效的网址，例如 https://example.com。'); return v; }

return { types, zones, modes, noService, bookings, stayActions,
  uid, clone, round, fmt, check, isDate, addDays, read, write, validate, hasBooking, hasCost, currencyMap,
  emptyInfo, create, newDay, newLeg, newItem, title, entries, dayNumber, duration, costTotal, costs, costText,
  rows, sum, schedule, infoFields, details, rememberedStays, rememberStay, duplicate, reanchor, sortDays,
  pointUtc, looseUtc, dayById, checkLink };
});
