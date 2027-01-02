import { T, h, fill, icon, button, ib, dialog, field, input, select, toggle, toast, show, sure, line, menu, lang } from '/ui.js';
import { ask, now } from '/api.js';
import { permissions } from '/home.js';

let box, tab = 'now', data, routes;
export function enter(e, which) { tab = which || tab; box = h('div.in', h('div.spin')); fill(e, h('div.page', box)); load(); }
export const leave = () => { box = null; };
async function load() {
  const mine = box;
  try { const [c, r] = await Promise.all([ask('courier'), ask('conversations').catch(e => ({ error: e.message }))]); data = c.data; routes = r.conversations || []; } catch (e) { if (mine === box && box) fill(box, h('div.card.pad.bad', e.message)); return; }
  if (mine === box && box) draw();
}
const run = (what, id) => async () => { const r = await ask('courier-run', { text: what, id }); if (r.text.length > 90 || r.text.includes('\n')) show('Courier', r.text); else toast(r.text); setTimeout(() => box && load(), 1500); };
const shell = what => async () => { const r = await ask('courier-terminal', { text: what }); location.hash = '#/terminal/' + encodeURIComponent(r.id); };
const states = { connected: [() => T('Connected', 'Conectada'), 'good'], disconnected: [() => T('Connecting again', 'Reconectando'), 'warn'], needs_pairing: [() => T('Needs to be paired', 'Precisa parear'), 'badly'], off: [() => T('Off', 'Desligada'), ''] };

function draw() {
  const linux = data.canInstall;
  if (!data.installed) {
    fill(box, h('div.top', h('h1', T('Messages', 'Mensagens'))), h('div.card.empty', icon('chat'), h('p', { style: { maxWidth: '520px' } }, T('With WhatsApp Agent Courier, your agents answer on WhatsApp and Telegram, and ask you there when they need something.', 'Com o WhatsApp Agent Courier, os seus agentes respondem no WhatsApp e no Telegram, e perguntam por lá quando precisam de você.')),
      data.found ? button('fill', T('Use the one in ', 'Usar o que está em ') + data.found, async () => { await ask('settings', { settings: { ...now.state.settings, courierFolder: data.found } }); load(); }) : linux ? button('fill', T('Install and set up', 'Instalar e configurar'), shell('install'), 'plus') : h('p', T('Choose its folder in the settings.', 'Escolha a pasta dele nos ajustes.'))));
    return;
  }
  const s = data.status || {}, on = s.courier === 'running';
  const tabs = [['now', T('Overview', 'Visão geral')], ['people', T('Conversations', 'Conversas')], ['limits', T('Rules', 'Regras')], ['lost', T('Not delivered', 'Não entregues') + (data.dropped?.length ? ` (${data.dropped.length})` : '')], ['trail', T('History', 'Histórico')]];
  const body = { now: overview, people, limits, lost, trail }[tab] || overview;
  const inside = h('div.col');
  fill(box, h('div.top', h('h1.grow', T('Messages', 'Mensagens')), h('span.tag', { class: on ? 'good' : 'badly' }, on ? T('Courier running', 'Courier ligado') : T('Courier stopped', 'Courier parado')), ib('refresh', T('Refresh', 'Atualizar'), load),
    on ? button('line', T('Stop', 'Parar'), () => sure(T('Stop the courier?', 'Parar o courier?'), T('Until you start it again, no message arrives or goes out.', 'Até ligar de novo, nenhuma mensagem chega nem sai.'), T('Stop', 'Parar'), run('stop')), 'stop') : button('fill', T('Start', 'Ligar'), run('start'), 'play')), data.problem && h('div.card.pad.bad', data.problem),
    h('div.tabs', { role: 'tablist' }, tabs.map(([k, t]) => h('button', { role: 'tab', 'aria-selected': String(tab === k), class: tab === k ? 'on' : '', onclick: () => { tab = k; draw(); } }, t))), inside);
  body(inside, s, linux);
}

function overview(e, s, linux) {
  fill(e, h('div.card', h('div.head', h('h2.grow', T('Accounts', 'Contas')), linux && button('text', T('Add Telegram', 'Adicionar Telegram'), shell('telegram'), 'plus')), (s.accounts || []).map(a => { const [t, c] = states[a.state] || [() => a.state, '']; return h('div.item', h('div.lead', icon('chat')), h('div.grow', h('div.title', a.label, a.default && h('span.quiet', { style: { fontWeight: 400 } }, '  ' + T('main', 'principal'))), h('div.sub', a.problem || `${a.sent_today} ${T('sent today', 'enviadas hoje')}`)), h('span.tag', { class: c }, t()), ib('more', T('More', 'Mais'), x => menu(x.currentTarget, [!a.default && { icon: 'check', text: T('Use for notices', 'Usar para avisos'), act: run('use', a.id) }, linux && a.channel === 'whatsapp' && { icon: 'link', text: T('Pair again', 'Parear de novo'), act: shell('pair') }, { icon: 'check', text: T('Check', 'Conferir'), act: run('doctor') }]))); })),
    h('div.card.meters', num(T('Sent today', 'Enviadas hoje'), s.sent_today + (s.daily_limit ? ` / ${s.daily_limit}` : '')), num(T('In the queue', 'Na fila'), s.queued), num(T('Audios this month', 'Áudios neste mês'), s.voice_this_month?.audios ?? 0), num(T('Quiet hours', 'Horário de silêncio'), s.quiet_hours ? [].concat(s.quiet_hours.start ?? s.quiet_hours, s.quiet_hours.end ?? []).join(' – ') : T('None', 'Nenhum'))),
    h('div.row.wrap', button('tone', T('Send a message', 'Mandar uma mensagem'), send, 'send'), button('line', T('Check everything', 'Conferir tudo'), run('doctor'), 'check'), linux && button('line', T('Set up', 'Configurar'), shell('setup'), 'settings'), linux && button('line', T('Update', 'Atualizar'), () => sure(T('Update the courier?', 'Atualizar o courier?'), T('It stops for a moment, and a terminal shows how it goes.', 'Ele para por um momento, e um terminal mostra o andamento.'), T('Update', 'Atualizar'), shell('update'), false), 'refresh')),
    h('p.quiet.mono', data.folder));
}
const num = (t, v) => h('div', h('div.quiet', t), h('div.v', String(v ?? 0)));

function send() {
  const to = select((data.conversations || []).map(c => [c.alias, `${c.label} (${c.account})`]), data.conversations?.[0]?.alias), text = h('textarea', { rows: 4 });
  dialog(T('Send a message', 'Mandar uma mensagem'), [field(T('To', 'Para'), to), field(T('Message', 'Mensagem'), text)], close => [button('text', T('Cancel', 'Cancelar'), close), button('fill', T('Send', 'Enviar'), async () => { const r = await ask('courier-send', { id: to.value, text: text.value }); close(); toast(r.text); })]);
}

function people(e) {
  const name = a => a.startsWith('terminal:') ? now.state.items.find(i => i.id === a.slice(9))?.name || a : now.state.items.find(i => i.id === a)?.name || a;
  const list = routes.length ? routes : [];
  fill(e, h('div.card', list.map(c => { const its = (data.conversations || []).find(x => x.alias === c.alias && x.account === c.account), who = its?.people || []; return h('div.item', h('div.lead', icon(c.kind === 'group' ? 'people' : 'person')), h('div.grow', h('div.title.cut', c.alias ? c.label || c.alias : T('Everyone else', 'Todos os outros')), h('div.sub.cut', c.account + (who.length && c.alias ? ' · ' + who.map(p => `${p.alias}: ${p.role === 'owner' ? T('owner', 'dono') : p.permission === 'execute' ? T('may ask', 'pode pedir') : T('only reads', 'só consulta')}`).join(', ') : ''))),
    c.agent ? h('span.tag.info', name(c.agent)) : h('span.tag', T('Nobody answers', 'Ninguém responde')), ib('more', T('More', 'Mais'), x => menu(x.currentTarget, [{ icon: 'agent', text: T('Who answers', 'Quem responde'), act: () => answer(c) }, c.alias && who.some(p => p.role !== 'owner') && { icon: 'key', text: T('What each person may do', 'O que cada pessoa pode'), act: () => allow(c, who, its) }, c.kind === 'group' && { icon: 'people', text: T('Put in the group who is missing', 'Pôr no grupo quem falta'), act: run('add-members', c.alias) }]))); }), list.length === 0 && h('div.empty', T('No conversation yet.', 'Nenhuma conversa ainda.'))));
}
function answer(c) {
  const s = now.state.items, to = select([['', T('Nobody', 'Ninguém')], ...s.filter(i => i.kind === 'agent').map(i => [i.id, i.name]), ...(c.alias ? s.filter(i => i.kind === 'terminal' && i.saved && i.cli === 'claude' && !i.host).map(i => ['terminal:' + i.id, `${i.name} (${T('terminal', 'terminal')})`]) : [])], c.agent || ''), p = select([['', T('The one of the agent', 'A do agente')], ...permissions()], c.permission || '');
  dialog(T('Who answers ', 'Quem responde ') + (c.label || c.alias), [field(T('Agent or terminal', 'Agente ou terminal'), to), field(T('Permission here', 'Permissão aqui'), p, T('It can only take freedom away from the agent.', 'Só pode tirar liberdade do agente.')), !c.alias && h('p.quiet', T('Only an agent for customers can answer who is not in your list.', 'Só um agente para clientes pode responder a quem não está na sua lista.'))], close => [button('text', T('Cancel', 'Cancelar'), close), button('fill', T('Save', 'Salvar'), async () => { const r = await ask('route', { route: { account: c.account, conversation: c.alias, agent: to.value, permission: to.value.startsWith('terminal:') ? null : p.value || null } }); close(); toast(r.text); load(); })]);
}
function allow(c, who, its) {
  const project = input(its.projects?.[0] || '');
  const change = more => ask('courier-person', { id: c.alias, text: JSON.stringify(more) });
  dialog(c.label || c.alias, [who.filter(p => p.role !== 'owner').map(p => h('div.row', h('span.grow', p.alias), h('div', { style: { width: '260px' } }, select([['read', T('Only reads and asks', 'Só consulta e pergunta')], ['execute', T('May ask for work', 'Pode pedir trabalho')]], p.permission, { 'aria-label': p.alias, onchange: async x => { try { await change({ person: p.alias, permission: x.target.value }); toast(T('Saved', 'Salvo')); } catch (er) { x.target.value = p.permission; toast(er.message); } } })))), c.kind && field(T('Project', 'Projeto'), project)], close => [button('text', T('Close', 'Fechar'), () => { close(); load(); }), button('fill', T('Save the project', 'Salvar o projeto'), async () => { await change({ project: project.value }); close(); load(); })]);
}

function limits(e) {
  const c = data.settings || {}, save = async (k, v) => { await ask('courier-settings', { text: JSON.stringify({ [k]: v }) }); c[k] = v; toast(T('Saved', 'Salvo')); };
  const n = (k, t, help, usual) => line(t, help, input(c[k] ?? '', { type: 'number', min: 0, placeholder: usual, 'aria-label': t, onchange: async x => { try { await save(k, x.target.value === '' ? null : +x.target.value); } catch (er) { toast(er.message); } } }));
  const b = (k, t, help, usual = false) => line(t, help, toggle(c[k] ?? usual, v => save(k, v), t));
  const q = c.quietHours, from = input(q?.start || '', { type: 'time', 'aria-label': T('From', 'De'), style: { width: '136px' } }), to = input(q?.end || '', { type: 'time', 'aria-label': T('To', 'Até'), style: { width: '136px' } }), quiet = () => { if (!from.value !== !to.value) return; save('quietHours', from.value ? { ...(typeof q === 'object' ? q : {}), start: from.value, end: to.value } : null).catch(x => toast(x.message)); };
  from.onchange = to.onchange = quiet;
  fill(e, h('div.card', line(T('Quiet hours', 'Horário de silêncio'), T('Only what is urgent goes out. Empty: none.', 'Só sai o que é urgente. Vazio: nenhum.'), h('div.row', from, to)), n('dailyLimit', T('Messages in a day', 'Mensagens por dia'), T('Empty: no limit.', 'Vazio: sem limite.')), n('minIntervalSeconds', T('Seconds between messages', 'Segundos entre mensagens')), n('repeatMinutes', T('Minutes without repeating the same notice', 'Minutos sem repetir o mesmo aviso')), n('expireHours', T('Hours until a message gives up', 'Horas até uma mensagem desistir')), n('maxLength', T('Longest message', 'Maior mensagem')), n('keepDays', T('Days that messages are kept', 'Dias em que as mensagens ficam guardadas'))),
    h('div.card', b('replyWithVoice', T('Answer an audio with an audio', 'Responder áudio com áudio')), b('react', T('React to what arrives', 'Reagir ao que chega'), null, true), b('allowLinks', T('Allow links', 'Permitir links')), b('filterOwnerSecrets', T('Hide passwords in messages to you', 'Esconder senhas nas mensagens para você'), T('For other people they are always hidden.', 'Para outras pessoas elas são sempre escondidas.'), true), line(T('Language', 'Idioma'), null, select([['', T('The one of the computer', 'O do computador')], ['en', 'English'], ['pt-BR', 'Português']], c.language || '', { onchange: x => save('language', x.target.value || null).catch(y => toast(y.message)) }))),
    h('p.quiet', T('It takes effect at once. Numbers of people and tokens are never shown here.', 'Vale na hora. Números de pessoas e tokens nunca aparecem aqui.')));
}
const lost = e => fill(e, h('div.card', (data.dropped || []).map(d => h('div.item', h('div.grow', h('div.title', `${d.agent || '-'} → ${d.to}`), h('div.sub', `${d.time} · ${d.account} · ${d.project || ''}`)), h('span.tag.warn', T('Expired', 'Expirou')))), !data.dropped?.length && h('div.empty', icon('check'), T('Everything that was sent arrived.', 'Tudo o que foi enviado chegou.'))));
async function trail(e) {
  fill(e, h('div.spin')); const r = await ask('messages', { flag: false }), by = Map.groupBy ? Map.groupBy(r.steps || [], s => s.id) : (r.steps || []).reduce((m, s) => m.set(s.id, [...(m.get(s.id) || []), s]), new Map()), at = new Intl.DateTimeFormat(lang(), { dateStyle: 'short', timeStyle: 'medium' });
  const words = { received: T('received', 'recebida'), routed: T('sent on', 'encaminhada'), queued: T('in the queue', 'na fila'), read: T('read', 'lida'), typed: T('typed', 'digitada'), answered: T('answered', 'respondida'), delivered: T('delivered', 'entregue'), waiting: T('waiting', 'esperando'), dropped: T('dropped', 'descartada'), failed: T('failed', 'falhou') };
  fill(e, h('div.card', [...by].map(([, steps]) => { const l = steps.at(-1); return h('details', h('summary.item.go', h('div.grow', h('div.title.cut', steps.find(s => s.from)?.from || '-'), h('div.sub', at.format(new Date(l.at)))), h('span.tag', { class: ['answered', 'delivered', 'read'].includes(l.what) ? 'good' : ['dropped', 'failed'].includes(l.what) ? 'badly' : '' }, words[l.what] || l.what)), h('pre.out', { style: { borderRadius: 0 } }, steps.map(s => `${at.format(new Date(s.at))}  ${words[s.what] || s.what}  ${s.who || ''} ${s.why || ''}`).join('\n'))); }), by.size === 0 && h('div.empty', T('No messages yet.', 'Nenhuma mensagem ainda.'))));
}
