// iCalendar (RFC 5545) export, ported from Trip.Core/Calendar.cs. Events are written in UTC, UIDs come from
// stable .trip ids so re-importing an updated export replaces earlier events instead of duplicating them.
(function (root, factory) { const api = factory(root.TripModel || require('./model.js')); if (typeof module === 'object') module.exports = api; else root.TripCalendar = api; })(globalThis, M => {
'use strict';
const UID_DOMAIN = 'trip-planner.local', HOUR = 3600000;

const isTimed = b => b.type === 'transport'
  ? b.legs.every(l => l.timing.mode === 'time' && l.departure.time !== '')
  : b.schedule.mode === 'time' && (b.schedule.start !== '' || b.schedule.end !== '');
const untimed = p => M.entries(p).filter(e => !isTimed(e.item));

const pad = n => String(n).padStart(2, '0');
const utc = ms => { const d = new Date(ms); return `${d.getUTCFullYear()}${pad(d.getUTCMonth() + 1)}${pad(d.getUTCDate())}T${pad(d.getUTCHours())}${pad(d.getUTCMinutes())}${pad(d.getUTCSeconds())}Z`; };
const escape = t => t.replace(/\\/g, '\\\\').replace(/;/g, '\\;').replace(/,/g, '\\,').replace(/\r\n|\r/g, '\n').replace(/\n/g, '\\n');
// Content lines fold at 75 octets without splitting a UTF-8 sequence.
function fold(line) {
  let out = '', used = 0;
  for (const ch of line) {
    const cp = ch.codePointAt(0), size = cp < 0x80 ? 1 : cp < 0x800 ? 2 : cp < 0x10000 ? 3 : 4; // UTF-8 length
    if (used + size > 75) { out += '\r\n '; used = 1; }
    out += ch; used += size;
  }
  return out + '\r\n';
}
const summary = b => { const t = M.title(b); return b.type === 'stay' ? b.action + ' · ' + t : (t.trim() ? t : M.types[b.type]); };
const checks = b => b.type !== 'checklist' ? '' : b.checks.map(c => (c.done ? '☑ ' : '☐ ') + c.text).join('\n');
const point = (p, pt) => { try { return M.pointUtc(p, pt); } catch { return null; } };

function write(p, { dayOverview = true, reminderMinutes = 0, costs = false } = {}, now = Date.now()) {
  const zone = p.settings.timeZone, stamp = utc(now);
  const lines = ['BEGIN:VCALENDAR', 'VERSION:2.0', 'PRODID:-//TripPlanner//旅行规划 1.0//ZH', 'CALSCALE:GREGORIAN', 'METHOD:PUBLISH', 'X-WR-CALNAME:' + escape(p.name), 'X-WR-TIMEZONE:' + zone];
  let events = 0;
  function event(uid, title, start, end, location, description, busy, alarm) {
    lines.push('BEGIN:VEVENT', 'UID:' + uid + '@' + UID_DOMAIN, 'DTSTAMP:' + stamp, start, end, 'SUMMARY:' + escape(title));
    if (location) lines.push('LOCATION:' + escape(location));
    if (description) lines.push('DESCRIPTION:' + escape(description));
    lines.push('TRANSP:' + (busy ? 'OPAQUE' : 'TRANSPARENT'));
    if (alarm && reminderMinutes > 0) lines.push('BEGIN:VALARM', 'ACTION:DISPLAY', 'DESCRIPTION:' + escape(title), `TRIGGER:-PT${reminderMinutes}M`, 'END:VALARM');
    lines.push('END:VEVENT'); events++;
  }
  const timed = (uid, title, start, end, location, description) =>
    event(uid, title, 'DTSTART:' + utc(start), 'DTEND:' + utc(end != null && end > start ? end : start + HOUR), location, description, true, true);
  const join = (...parts) => parts.filter(x => x && x.trim()).join('\n');
  for (const d of p.days) {
    if (dayOverview) {
      const outline = d.items.map(b => { const t = M.schedule(b); return (t ? t + '  ' : '') + summary(b); });
      if (d.notes) outline.push('备注：' + d.notes);
      event('day-' + d.id, `DAY ${M.dayNumber(p, d)} · ${d.city}`, 'DTSTART;VALUE=DATE:' + d.date.replace(/-/g, ''), 'DTEND;VALUE=DATE:' + M.addDays(d.date, 1).replace(/-/g, ''), d.city, outline.join('\n'), false, false);
    }
    for (const b of d.items.filter(isTimed)) {
      if (b.type === 'transport') {
        b.legs.forEach((l, i) => {
          const start = point(p, l.departure); if (start == null) return;
          const info = [`第 ${i + 1} 程  ${l.from} → ${l.to}`, ...[l.mode, l.service, l.seat].filter(Boolean)];
          if (costs && l.cost) info.push('金额：' + M.costText(l.cost));
          info.push(...M.infoFields(b).map(f => f.label + '：' + f.text));
          const description = join(...info, b.reservation ? '预约说明：' + b.reservation : '', b.notes ? '备注：' + b.notes : '');
          const title = [l.mode, l.service].filter(Boolean).join(' ') + ' · ' + l.from + ' → ' + l.to;
          timed(b.id + '-' + (i + 1), title, start, l.arrival.time ? point(p, l.arrival) : null, l.from, description);
        });
        continue;
      }
      const s = b.schedule;
      const first = M.looseUtc(d.date, s.start || s.end, zone);
      const last = s.start && s.end ? M.looseUtc(M.addDays(d.date, s.endDayOffset), s.end, zone) : null;
      timed(b.id, summary(b), first, last, b.type === 'stay' ? b.place : b.location, join(M.details(p, b, costs, true), checks(b)));
    }
  }
  lines.push('END:VCALENDAR');
  return { text: lines.map(fold).join(''), events };
}

return { untimed, write };
});
