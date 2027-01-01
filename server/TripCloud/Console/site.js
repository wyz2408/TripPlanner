'use strict';
const $ = selector => document.querySelector(selector);
const text = (selector, value) => { $(selector).textContent = value; };
const login = $('#login'), editor = $('#editor'), detail = $('#detail'), action = $('#action');
let token = '', users = [], chatCapacity = 0, registration, selected, operation, toastTimer, expiry;
let keyboard = false;
function modality(value) {
  keyboard = value;
  document.body.classList.toggle('keyboard', value);
}
document.addEventListener('keydown', () => modality(true));
document.addEventListener('pointerdown', () => modality(false));
const motion = () => !keyboard && !matchMedia('(prefers-reduced-motion: reduce)').matches;
function show(dialog) {
  dialog.showModal();
  if (motion()) dialog.animate([
    { opacity: 0, transform: 'translateY(10px) scale(.97)' },
    { opacity: 1, transform: 'none' }
  ], { duration: 220, easing: 'cubic-bezier(.23,1,.32,1)' });
}
async function dismiss(dialog) {
  if (dialog.dataset.busy || !dialog.open) return;
  if (motion()) await dialog.animate([{opacity:1},{opacity:0,transform:'translateY(5px) scale(.98)'}],
    {duration:130,easing:'ease-out'}).finished;
  dialog.close();
}
for (const dialog of [detail, action]) {
  dialog.querySelector('.close').onclick = () => dismiss(dialog);
  dialog.oncancel = e => { e.preventDefault(); dismiss(dialog); };
}
action.onclose = () => editor.reset();
function notify(message) {
  clearTimeout(toastTimer);
  text('#toast', message);
  $('#toast').classList.add('visible');
  toastTimer = setTimeout(() => $('#toast').classList.remove('visible'), 2700);
}
function session(active) {
  for (const item of ['nav','#tools','#workspace']) $(item).hidden = !active;
  login.hidden = active;
  if (active) return;
  clearTimeout(expiry);
  token = '';
  selected = null;
  users = [];
  detail.close();
  action.close();
  editor.reset();
  login.reset();
  $('#filter').value = $('#state').value = '';
  $('#list').replaceChildren();
  $('#facts').replaceChildren();
  $('#chatFacts').replaceChildren();
  text('#email', '');
  text('#description', '');
  text('#login .error', '');
  text('#notice', '');
  $('#key').focus();
}
async function api(path, body) {
  const sessionToken = token;
  const headers = { 'Content-Type':'application/json' };
  if (token) headers.Authorization = 'Bearer ' + token;
  const response = await fetch('/admin/' + path, {
    method:body ? 'POST' : 'GET', headers, body:JSON.stringify(body), cache:'no-store', signal:AbortSignal.timeout(15000)
  }).catch(() => { throw Error('无法连接服务器，请检查网络后重试'); });
  if (response.status === 401) {
    if (path === 'login') throw Error('管理员密码不正确');
    if (token === sessionToken) session(false);
    throw Error('登录已过期，请重新登录');
  }
  if (response.status === 429) throw Error('操作过于频繁，请稍后再试');
  if (!response.ok) {
    const data = await response.json().catch(() => ({}));
    throw Error(data.error || (response.status === 404 ? '用户不存在，请刷新列表' : '请求失败，请重试'));
  }
  if (response.status !== 204) return response.json();
}
function error(e) {
  text(login.hidden ? action.open ? '#editor .error' : detail.open ? '#detail .error' : '#notice' : '#login .error', e.message);
}
function size(n) {
  const i = n >= 1e12 ? 4 : n >= 1e9 ? 3 : n >= 1e6 ? 2 : n >= 1000 ? 1 : 0;
  return (n / (1000 ** i)).toLocaleString('zh-CN',{maximumFractionDigits:2}) + ' ' + ['B','KB','MB','GB','TB'][i];
}
const full = u => u.used >= u.capacity;
const sum = key => users.reduce((n, u) => n + u[key], 0);
const chatSum = key => users.reduce((n,u) => n + u.chat[key], 0);
const occupied = u => u.chat.textBytes + u.chat.imageBytes + u.chat.reserved;
const warning = u => occupied(u) >= chatCapacity * .8;
const number = n => n.toLocaleString('zh-CN');
function composition(selector, parts) {
  const total = parts.reduce((n, part) => n + part[2], 0);
  const segments = $(selector);
  segments.closest('.chart').querySelector('strong').textContent = size(total);
  segments.replaceChildren();
  let offset = 0;
  for (const [id, color, amount] of parts) {
    text('#'+id,size(amount));
    if (!amount || !total) continue;
    const ratio = 100 * amount / total;
    const arc = document.createElementNS('http://www.w3.org/2000/svg','circle');
    for (const [key,value] of Object.entries({cx:60,cy:60,r:51,pathLength:100,stroke:'var(--'+color+')',
      'stroke-dasharray':ratio+' 100','stroke-dashoffset':-offset})) arc.setAttribute(key,value);
    segments.append(arc);
    offset += ratio;
  }
}
function render(data) {
  users = data.users;
  registration = data.registration;
  text('#total',users.length);
  for (const key of ['trips','recycled','devices']) text('#'+key,sum(key));
  chatCapacity = data.chatCapacity;
  const trips = sum('tripBytes'), recycled = sum('recycleBytes');
  composition('#segments', [
    ['activeSize','trip',trips], ['binSize','bin',recycled], ['otherSize','other',Math.max(0,sum('used')-trips-recycled)]
  ]);
  const textBytes = chatSum('textBytes'), imageBytes = chatSum('imageBytes');
  text('#chatUsed','已用 '+size(textBytes + imageBytes));
  composition('#chatSegments', [
    ['textSize','textMsg',textBytes], ['imageSize','imageMsg',imageBytes], ['pendingSize','staged',chatSum('reserved')]
  ]);
  const texts = chatSum('texts'), images = chatSum('images'), alerts = users.filter(warning).length;
  text('#messageCount',number(texts+images));
  text('#messageTypes','文字 '+number(texts)+' · 图片 '+number(images));
  text('#friendCount',number(chatSum('friends') / 2));
  text('#pendingRequests',number(chatSum('requests'))+' 条待处理申请');
  text('#sharedCount',number(chatSum('hosting')));
  text('#chatLimit','每人 '+size(chatCapacity)+' · 80% 预警');
  text('#chatWarnings',number(alerts)+' 人');
  $('#chatWarnings').classList.toggle('danger',alerts>0);
  text('#warningCount',number(alerts)+' 人');
  const used = data.diskSize - data.free;
  text('#disk',size(used)+' / '+size(data.diskSize));
  $('#usage').max = data.diskSize;
  $('#usage').value = used;
  text('#free','可用 '+size(data.free));
  text('#memory',size(data.memory));
  text('#policy',registration ? '已开放' : '已暂停');
  $('#policy').classList.toggle('good',registration);
  text('#reg',registration ? '暂停注册' : '开放注册');
  const disabled = users.filter(u => u.disabled).length;
  text('#enabled',(users.length-disabled)+' 正常 · '+disabled+' 已停用');
  text('#full', users.filter(full).length+' 人');
  text('#updated',new Date().toLocaleTimeString('zh-CN',{hour12:false})+' 更新');
  if (!$('#directory').hidden) list();
  if (detail.open) {
    const fresh = users.find(u => u.id === selected.id);
    if (fresh) describe(fresh); else detail.close();
  }
}
function page(directory, filter) {
  if (filter !== undefined) {
    $('#state').value = filter;
    $('#filter').value = '';
  }
  $('#summary').hidden = directory;
  $('#directory').hidden = !directory;
  text('.title h1',directory ? '用户' : '仪表盘');
  $(directory ? '#overview' : '#accounts').removeAttribute('aria-current');
  $(directory ? '#accounts' : '#overview').setAttribute('aria-current','page');
  if (directory) list();
  window.scrollTo(0,0);
}
function node(tag, value) {
  const el = document.createElement(tag);
  el.textContent = value;
  return el;
}
function usageCell(label, used, capacity, alert) {
  const cell = node('span',size(used)+' / '+size(capacity));
  cell.prepend(node('small',label+' '));
  const bar = document.createElement('progress');
  bar.setAttribute('aria-hidden','true');
  bar.max = Math.max(1,capacity);
  bar.value = Math.min(used,bar.max);
  if (alert) cell.className = 'danger';
  cell.append(bar);
  return cell;
}
function list() {
  const query = $('#filter').value.trim().toLowerCase(), state = $('#state').value;
  const rows = document.createDocumentFragment();
  for (const u of users) {
    if (!u.email.toLowerCase().includes(query) || (state === 'full' && !full(u)) ||
        (state === 'active' && u.disabled) || (state === 'disabled' && !u.disabled) ||
        (state === 'warning' && !warning(u)) || (state === 'chat' && !occupied(u)) ||
        (state === 'sharing' && !u.chat.hosting && !u.chat.joined)) continue;
    const row = document.createElement('button');
    row.className = 'line';
    row.setAttribute('aria-haspopup','dialog');
    const status = node('span',u.disabled ? '已停用' : '正常');
    status.className = u.disabled ? 'danger' : 'good';
    row.append(node('span',u.email),status);
    for (const [name, count] of [['行程',u.trips],['设备',u.devices]]) {
      const cell = node('span',count);
      cell.prepend(node('small',name+' '));
      row.append(cell);
    }
    row.append(usageCell('行程用量',u.used,u.capacity,full(u)),
      usageCell('聊天占用',occupied(u),chatCapacity,warning(u)),$('#openUsers svg').cloneNode(true));
    row.onclick = () => { describe(u); show(detail); };
    rows.append(row);
  }
  const count = rows.childElementCount;
  text('#count','共 '+count+' 人');
  $('#empty').hidden = count > 0;
  text('#empty',query || state ? '没有符合条件的用户' : '暂无注册用户');
  $('#list').replaceChildren(rows);
}
function facts(selector, rows) {
  $(selector).replaceChildren(...rows.map(([name,value]) => {
    const line = document.createElement('div');
    line.append(node('dt',name),node('dd',value));
    return line;
  }));
}
function describe(u) {
  selected = u;
  text('#email',u.email);
  text('#detail .error','');
  text('#condition', (u.disabled ? '已停用' : '正常') + (full(u) ? ' · 行程配额已满' : '') +
    (warning(u) ? ' · 聊天空间预警' : ''));
  text('#toggle',u.disabled ? '启用账户' : '停用账户');
  $('#toggle').classList.toggle('danger',!u.disabled);
  $('#revoke').hidden = !u.devices;
  facts('#facts', [
    ['存储用量 / 配额',size(u.used)+' / '+size(u.capacity)],
    ['云端行程',u.trips+' 份 · '+size(u.tripBytes)],
    ['回收站',u.recycled+' 份 · '+size(u.recycleBytes)],
    ['头像与设置',size(Math.max(0,u.used-u.tripBytes-u.recycleBytes))],
    ['已登录设备',u.devices+' 台'],
    ['最近设备活动',u.lastSeen ? new Date(u.lastSeen*1000).toLocaleString('zh-CN',{hour12:false}) : '暂无记录']
  ]);
  const c = u.chat;
  facts('#chatFacts', [
    ['含预占 / 配额',size(occupied(u))+' / '+size(chatCapacity)],
    ['已发文字',number(c.texts)+' 条 · '+size(c.textBytes)],
    ['图片及缩略图',number(c.images)+' 张 · '+size(c.imageBytes)],
    ['待发送预占',number(c.pendingImages)+' 张 · '+size(c.reserved)],
    ['好友 / 待处理申请',number(c.friends)+' / '+number(c.requests)],
    ['共享行程','发起 '+number(c.hosting)+' · 加入 '+number(c.joined)]
  ]);
}
function promptFor(kind, title, description, apply, destructive=false) {
  operation = kind;
  text('#editor .error','');
  text('#actionName',title);
  text('#description',description);
  text('#apply',apply);
  $('#apply').classList.toggle('destructive',destructive);
  $('#passwords').hidden = kind !== 'password';
  for (const input of $('#passwords').querySelectorAll('input')) input.disabled = kind !== 'password';
  $('#amount').hidden = $('#mb').disabled = kind !== 'quota';
  if (kind === 'quota') $('#mb').value = selected.capacity/1e6;
  show(action);
}
let refreshId = 0;
async function refresh() {
  const current = token;
  const request = ++refreshId;
  $('#reload').disabled = $('#reg').disabled = true;
  text('#notice','');
  try {
    const data = await api('api/users');
    if (current === token && request === refreshId) render(data);
  } catch(e) { if (current === token || !token) error(e); }
  finally { if (request === refreshId) $('#reload').disabled = $('#reg').disabled = false; }
}
login.onsubmit = async e => {
  e.preventDefault();
  $('#login button').disabled = true;
  text('#login .error','');
  try {
    const result = await api('login',{password:$('#key').value});
    token = result.token;
    login.reset();
    const data = await api('api/users');
    page(false);
    render(data);
    session(true);
    expiry = setTimeout(() => { session(false); notify('登录已过期，请重新登录'); },3600000);
  } catch(e) { token = ''; error(e); }
  finally { $('#login button').disabled = false; }
};
editor.onsubmit = async e => {
  e.preventDefault();
  if (action.dataset.busy) return;
  action.dataset.busy = 'true';
  $('#apply').disabled = true;
  text('#editor .error','');
  try {
    if (operation === 'password') {
      if ($('#newKey').value !== $('#confirmKey').value) throw Error('两次输入的新密码不一致');
      await api('api/password',{current:$('#current').value,password:$('#newKey').value});
      session(false);
      notify('密码已更改，请重新登录');
      return;
    }
    if (operation === 'registration') await api('api/registration',{open:!registration});
    else {
      const bytes = operation === 'quota' ? Math.round($('#mb').valueAsNumber*1e6) : undefined;
      await api('api/users/'+encodeURIComponent(selected.id),{action:operation,bytes});
    }
    action.close();
    if (detail.open) {
      detail.dataset.busy = 'true';
      detail.querySelectorAll('button').forEach(b => b.disabled = true);
    }
    await refresh();
    if (!detail.open && token) notify('设置已更新');
  } catch(e) { error(e); }
  finally {
    delete action.dataset.busy;
    delete detail.dataset.busy;
    detail.querySelectorAll('button').forEach(b => b.disabled = false);
    $('#apply').disabled = false;
  }
};
$('#change').onclick = () => promptFor('password','更改管理员密码','保存后，所有管理员会话都需重新登录。','保存密码');
$('#reg').onclick = () => promptFor('registration',registration ? '暂停新用户注册？' : '开放新用户注册？',
  registration ? '现有用户仍可登录和同步行程。' : '所有人都可以注册新账户。',$('#reg').textContent,registration);
$('#quota').onclick = () => promptFor('quota','调整行程配额',selected.email+' · 已用 '+size(selected.used)+'。包含头像与设置，聊天配额独立计算。','保存');
$('#revoke').onclick = () => promptFor('revoke','退出所有设备？',selected.email+' 的所有设备都需重新登录。','退出所有设备',true);
$('#toggle').onclick = () => selected.disabled
  ? promptFor('enable','启用账户？',selected.email+' 将可重新登录。','启用')
  : promptFor('disable','停用账户？',selected.email+' 将退出所有设备，云端数据保留。','停用',true);
$('#overview').onclick = () => page(false);
$('#accounts').onclick = () => page(true,'');
$('#openUsers').onclick = $('#accounts').onclick;
$('#openFull').onclick = () => page(true,'full');
$('#openChat').onclick = () => page(true,'chat');
$('#openWarning').onclick = () => page(true,'warning');
$('#filter').oninput = $('#state').onchange = list;
$('#reload').onclick = refresh;
$('#logout').onclick = async () => {
  const request = api('api/logout',{});
  session(false);
  try { await request; } catch { notify('本地已退出，未能确认服务器注销状态'); }
};
