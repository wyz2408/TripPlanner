const { test } = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const { randomUUID } = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

const root = path.resolve(__dirname, '../..');
const context = vm.createContext({
    nativeUUID: randomUUID,
    nativeLength: s => Buffer.byteLength(s),
    nativeHost: s => { try { return new URL(s).hostname; } catch { return ''; } }
});
for (const file of ['ios/TripPlanner/Host.js', 'web/js/model.js']) {
    vm.runInContext(fs.readFileSync(path.join(root, file), 'utf8'), context, { filename: file });
}
function call(method, ...args) {
    return JSON.parse(context.tripInvoke(method, JSON.stringify(args)));
}
function sample() {
    return call('read', fs.readFileSync(path.join(root, 'reference/handoff/杭州三日示例.trip'), 'utf8'));
}

test('桌面 v4 示例通过手机桥接接口升级为 v5，十一项行程与预算保持一致', () => {
    const p = sample();
    const items = p.days.flatMap(d => d.items);
    assert.equal(items.length, 11);
    assert.equal(call('sum', p).total, 712);
    assert.ok(items.filter(i => i.booking).every(i => typeof i.bookingInfo.confirmation === 'string'));
    const text = call('write', p);
    assert.equal(JSON.parse(text).version, 5);
    assert.deepEqual(call('read', text), p);
});
test('六种模块、预订字段、跨日交通、逐程计价以及分币种折算', () => {
    const p = call('create', '接口验证');
    const d = call('newDay', '2026-12-01', '北京');
    const next = call('newDay', '2026-12-02', '东京');
    p.days = [d, next];
    p.settings.money.rates.JPY = 0.05;
    for (const kind of ['activity', 'transport', 'stay', 'meal', 'note', 'checklist']) {
        const item = call('newItem', kind, p, d.id);
        if (kind === 'transport') {
            const leg = item.legs[0];
            Object.assign(leg, { from: '北京', to: '东京', mode: '飞机', service: 'CA123', seat: '12A' });
            leg.timing = { mode: 'time' };
            Object.assign(leg.departure, { time: '23:30', zone: 'Asia/Shanghai' });
            Object.assign(leg.arrival, { dayId: next.id, time: '04:00', zone: 'Asia/Tokyo' });
            leg.cost = { amount: 100, basis: 'person', currency: 'CNY', count: 2 };
            const transfer = call('newLeg', p, next.id, leg);
            Object.assign(transfer, { to: '市区', timing: { mode: 'duration', minutes: 45 }, cost: { amount: 1000, basis: 'total', currency: 'JPY' } });
            item.legs.push(transfer);
        } else if (kind === 'stay') item.place = '车站酒店';
        else item.name = kind;
        if (item.bookingInfo) Object.assign(item.bookingInfo, { provider: '预订平台', confirmation: 'AB123', contact: '前台', link: 'https://example.org/ticket', deadline: '2026-12-01' });
        if (kind === 'checklist') item.checks.push({ text: '带证件', done: true });
        d.items.push(item);
    }
    const reopened = call('read', call('write', p));
    assert.deepEqual(reopened, p);
    assert.equal(call('sum', p).total, 250);
    const transport = d.items.find(i => i.type === 'transport');
    const text = call('reportDetails', p, true, true)[transport.id];
    assert.match(text, /3 小时 30 分钟/);
    assert.match(text, /CA123/);
    assert.match(text, /AB123/);
    assert.match(text, /1,000.00/);
    delete p.settings.money.rates.JPY;
    assert.equal(call('sum', p).total, null);
});
test('无效时刻、超前版本及损坏文件在导入阶段拒绝', () => {
    const p = sample();
    const leg = p.days[0].items[0].legs[0];
    leg.arrival.time = '07:00';
    assert.throws(() => call('write', p));
    assert.throws(() => call('read', '{"format":"trip-planner","version":6}'), /更新版本/);
    assert.throws(() => call('read', '{broken}'));
});

