import { T, h, fill, icon, button, ib, menu, dialog, sure, field, input, select, suggest, toggle, toast, size, until, ago, line, short } from '/ui.js';
import { ask, now } from '/api.js';

export const statuses = { working: () => T('Working', 'Trabalhando'), waiting: () => T('Waiting for you', 'Esperando você'), idle: () => T('Free', 'Livre'), asleep: () => T('Hibernating', 'Hibernando'), closed: () => T('Closed', 'Fechado'), error: () => T('Problem', 'Problema'), off: () => T('Off', 'Desligado') };
export const status = i => h('span.tag', { class: i.status, title: i.detail || '' }, (statuses[i.status] || (() => i.status))());
export const clis = { claude: 'Claude Code', codex: 'Codex', opencode: 'opencode', grok: 'Grok', qwen: 'Qwen Code', agy: 'Antigravity', shell: 'Shell' };
export const permissions = () => [['safe', T('Safe: asks before it acts', 'Seguro: pergunta antes de agir')], ['auto', T('Auto: does the usual by itself', 'Automático: faz o comum sozinho')], ['full', T('Full: does everything, without asking', 'Total: faz tudo, sem perguntar')]];
const tail = f => { const p = f.split(/[\\/]/).filter(Boolean); return p.length > 2 ? '…/' + p.slice(-2).join('/') : f; };

let box, filter = '', last = '';
export function enter(e) { box = h('div.in'); last = ''; fill(e, h('div.page', box)); state(); }
export const leave = () => { box = null; };

export function state() {
  if (!box || !now.state) return;
  const m = now.machine, s = now.state;
  const shape = JSON.stringify([s.items.map(i => ({ ...i, memoryMb: 0 })), s.settings.groups, s.inboxProblem, s.browsers, filter]);
  if (shape !== last) { last = shape; draw(s); }
  const at = box.querySelector('.meters');
  const meter = (label, v, part, more) => h('div', h('div.quiet', label), h('div.v', v), part === undefined ? h('div.quiet', { style: { fontSize: '12px', marginTop: '4px' } }, more) : h('div.bar', { title: more }, h('i', { class: part > 90 ? 'bad' : part > 75 ? 'warn' : '', style: { width: Math.min(100, part) + '%' } })));
  const pc = (a, b) => b ? Math.round(a / b * 100) : 0, up = m.up || 0;
  fill(at, m.cpu !== undefined && meter(T('Processor', 'Processador'), m.cpu + '%', m.cpu, `${m.cores} ${T('cores', 'núcleos')}`), m.memory && meter(T('Memory', 'Memória'), `${size(m.memoryUsed)} / ${size(m.memory)}`, pc(m.memoryUsed, m.memory), pc(m.memoryUsed, m.memory) + '%'),
    m.disk && meter(T('Disk', 'Disco'), `${size(m.diskUsed)} / ${size(m.disk)}`, pc(m.diskUsed, m.disk), pc(m.diskUsed, m.disk) + '%'), meter(T('On for', 'Ligado há'), up > 86400 ? `${Math.floor(up / 86400)} d ${Math.floor(up % 86400 / 3600)} h` : `${Math.floor(up / 3600)} h ${Math.floor(up % 3600 / 60)} min`, undefined, `${m.user} · Agent Tray ${m.version}`));
}

function draw(s) {
  const focused = document.activeElement?.type === 'search';
  const search = input(filter, { type: 'search', placeholder: T('Search', 'Procurar'), 'aria-label': T('Search', 'Procurar'), style: { width: '200px', borderRadius: '22px' }, oninput: e => { filter = e.target.value; state(); } });
  const items = s.items.filter(i => (i.name + i.folder + i.cli + i.group).toLowerCase().includes(filter.toLowerCase()));
  const groups = [...s.settings.groups.map(g => g.name), ''];
  const wait = items.filter(i => i.status === 'waiting');
  const sect = (name, list, color) => list.length > 0 && h('section.sect', h('div.name', color && h('i', { style: { background: color } }), name), h('div.card', list.map(row)));
  fill(box, h('div.top', h('h1.grow', now.machine.name || 'Agent Tray'), s.items.length > 5 && search, button('line', T('New agent', 'Novo agente'), () => editAgent(), 'agent'), button('fill', T('New terminal', 'Novo terminal'), () => newTerminal(), 'plus')), h('div.card.meters'),
    s.inboxProblem && h('div.card.pad.bad', s.inboxProblem), sect(T('Waiting for you', 'Esperando você'), wait),
    groups.map(g => sect(g || (groups.length > 1 ? T('Without a group', 'Sem grupo') : T('Agents and terminals', 'Agentes e terminais')), items.filter(i => i.status !== 'waiting' && (i.group === g || !g && !groups.includes(i.group))), s.settings.groups.find(x => x.name === g)?.color)),
    !filter && s.browsers?.length > 0 && h('section.sect', h('div.name', T('Browsers that agents opened', 'Navegadores que agentes abriram')), h('div.card', s.browsers.map(b => h('div.item', h('div.lead', icon('browser')), h('div.grow', h('div.title.cut', b)))))),
    items.length === 0 && h('div.card.empty', icon('terminal'), filter ? T('Nothing with this name.', 'Nada com este nome.') : T('Nothing is open. Open a terminal, or make an agent that answers your messages.', 'Nada aberto. Abra um terminal ou crie um agente que responda às suas mensagens.')));
  if (focused && search.isConnected) { search.focus(); search.setSelectionRange(99, 99); }
}

const where = i => location.hash = i.kind === 'agent' ? '#/agent/' + encodeURIComponent(i.id) : '#/terminal/' + encodeURIComponent(i.id);
function row(i) {
  const about = [clis[i.cli] || i.cli, i.model, i.account, (i.host ? i.host + ':' : '') + tail(i.folder)].filter(Boolean).join(' · ');
  return h('div.item.go', { tabIndex: 0, role: 'link', 'aria-label': i.name, onclick: () => where(i), onkeydown: e => { if (e.key === 'Enter' && e.target === e.currentTarget) where(i); } }, h('div.lead', icon(i.kind === 'agent' ? 'agent' : 'terminal')),
    h('div.grow', h('div.title.cut', i.name), h('div.sub.cut', { title: i.folder }, i.detail && i.status !== 'idle' ? i.detail : about), i.why && h('div.sub.cut', { title: i.why }, T('Open: ', 'Aberto: ') + i.why)),
    i.queued > 0 && h('span.tag.info', `${i.queued} ${T('waiting', 'na fila')}`), i.used >= 50 && h('span.tag.hide-s', { class: i.used > 85 ? 'warn' : '', title: T('How full the conversation is', 'Quanto da conversa já foi usado') }, i.used + '%'), i.since && i.status !== 'closed' && h('span.quiet.hide-s', { style: { fontSize: '12px' } }, ago(i.since)), status(i), ib('more', T('More', 'Mais'), e => menu(e.currentTarget, actions(i))));
}

export function actions(i) {
  const at = { id: i.id }, run = (c, said) => async () => { const r = await ask(c, at); toast(r.text || said); };
  if (i.kind === 'agent') return [{ icon: 'chat', text: T('Talk', 'Conversar'), act: () => where(i) }, { icon: 'terminal', text: T('Open its conversation in a terminal', 'Abrir a conversa num terminal'), act: () => { location.hash = '#/terminal/' + encodeURIComponent(i.id); } }, { icon: 'edit', text: T('Settings', 'Ajustes'), act: () => editAgent(i.id) },
    { icon: 'clock', text: T('What it does by itself', 'O que faz sozinho'), act: () => agenda(i) }, now.machine.system !== 'linux' && i.hasBrowser && { icon: 'browser', text: T('Open its browser', 'Abrir o navegador dele'), act: run('browser') }, '-', i.status === 'working' && { icon: 'stop', text: T('Stop', 'Parar'), act: run('stop', T('Stopped', 'Parado')) },
    { icon: 'refresh', text: T('Start another conversation', 'Começar outra conversa'), act: () => sure(T('Start another conversation?', 'Começar outra conversa?'), T('It forgets this one, and keeps its folder and its notes.', 'Ele esquece esta e mantém a pasta e as anotações.'), T('Start', 'Começar'), run('new-conversation', T('Done', 'Pronto')), false) }];
  const open = !['closed', 'asleep'].includes(i.status);
  return [{ icon: 'terminal', text: T('Open', 'Abrir'), act: () => where(i) }, open && i.cli !== 'shell' && { icon: 'send', text: T('Send a task', 'Mandar uma tarefa'), act: () => sendTask(i) }, i.saved && i.cli !== 'shell' && !i.host && { icon: 'clock', text: T('What it does by itself', 'O que faz sozinho'), act: () => agenda(i) }, { icon: 'edit', text: T('Settings', 'Ajustes'), act: () => editTerminal(i) }, now.machine.system !== 'linux' && i.canHide && (i.visible ? { icon: 'moon', text: T('Hide the window', 'Esconder a janela'), act: run('hide') } : { icon: 'eye', text: T('Show the window', 'Mostrar a janela'), act: run('show') }), '-',
    i.status === 'working' && { icon: 'stop', text: T('Stop', 'Parar'), act: run('stop', T('Stopped', 'Parado')) }, open && { icon: 'x', text: T('Close', 'Fechar'), act: () => sure(T('Close this terminal?', 'Fechar este terminal?'), i.cli === 'shell' ? T('What is running in it ends.', 'O que está rodando nele acaba.') : T('The conversation is kept, and can be opened again.', 'A conversa fica guardada e pode ser aberta de novo.'), T('Close', 'Fechar'), run('close', T('Closed', 'Fechado'))) },
    i.saved && { icon: 'trash', danger: true, text: T('Take out of the list', 'Tirar da lista'), act: () => sure(T('Take it out of the list?', 'Tirar da lista?'), T('The conversation stays in the CLI.', 'A conversa continua no CLI.'), T('Take out', 'Tirar'), run('forget', T('Done', 'Pronto'))) }];
}

function sendTask(i) {
  const text = h('textarea', { rows: 5 });
  dialog(T('Send a task to ', 'Mandar uma tarefa para ') + i.name, field(T('What to do', 'O que fazer'), text, T('It is typed there when the terminal is free.', 'É digitado lá quando o terminal estiver livre.')), close => [button('text', T('Cancel', 'Cancelar'), close), button('fill', T('Send', 'Mandar'), async () => { await ask('send', { id: i.id, text: text.value }); close(); toast(T('Sent', 'Enviada')); })]);
}

const groupSelect = v => select([['', T('By the folder', 'Pela pasta')], ...now.state.settings.groups.map(g => g.name)], v);
const accountsOf = cli => cli === 'claude' ? now.state.accounts : cli === 'codex' ? now.state.codexAccounts : [];
/** The model and the account follow the CLI that is chosen. */
function engine(c, withShell) {
  const local = now.machine.system === 'linux', list = [...now.state.clis.map(x => [x, clis[x] || x]), ...(withShell ? [['shell', T('Plain shell, without an agent', 'Shell simples, sem agente')]] : [])];
  const cli = select(list, c.cli), model = h('div'), account = h('div');
  let m, a;
  const follow = async first => {
    const id = cli.value, accounts = accountsOf(id);
    m = input(first ? c.model : '', { placeholder: T('The default', 'O padrão') }); a = select([['', T('The default', 'A padrão')], ...accounts], first ? c.account || '' : '');
    fill(model, id !== 'shell' && field(T('Model', 'Modelo'), m)); fill(account, accounts.length > 0 && field(T('Account', 'Conta'), a));
    if (id === 'shell') return;
    try { const r = await ask('models', { id }); if (cli.value === id && r.models?.length) { const s = suggest(m.value, r.models, { placeholder: T('The default', 'O padrão') }); m = s.querySelector('input'); fill(model, field(T('Model', 'Modelo'), s)); } } catch { }
  };
  cli.addEventListener('change', () => follow(false)); follow(true);
  return { cli, model, account, local, get: () => ({ cli: cli.value, model: m.value.trim() || null, account: a.value || null }) };
}

export async function newTerminal(start = {}) {
  const s = now.state, e = engine({ cli: start.cli || (s.clis.includes('claude') ? 'claude' : s.clis[0] || 'shell') }, true);
  const folders = [...new Set([...s.items.filter(i => !i.host).map(i => i.folder), ...s.settings.groups.flatMap(g => g.folders)])];
  const folder = suggest(start.folder ?? (folders[0] || ''), folders, { class: 'mono', placeholder: now.machine.system === 'windows' ? 'C:\\projects\\shop' : '/home/me/shop' }), name = input(''), host = select([['', T('This computer', 'Este computador')], ...s.hosts], '');
  const permission = select(permissions(), s.settings.terminalPermission), group = groupSelect(''), startup = h('input.sw', { type: 'checkbox', 'aria-label': T('Open at startup', 'Abrir ao ligar') }), resume = select([['', T('A new one', 'Uma nova')]], '');
  const perm = field(T('Permission', 'Permissão'), permission), past = field(T('Conversation', 'Conversa'), resume);
  const fit = () => { perm.hidden = e.cli.value === 'shell'; past.hidden = e.cli.value !== 'claude' || !!host.value; };
  e.cli.addEventListener('change', fit); host.addEventListener('change', fit); fit();
  ask('recent').then(r => { for (const c of r.recent || []) resume.append(h('option', { value: c.sessionId, 'data-folder': c.folder }, `${c.title.slice(0, 60)} (${ago(c.at)})`)); }).catch(() => { });
  resume.addEventListener('change', () => { const f = resume.selectedOptions[0]?.dataset.folder; if (f) folder.querySelector('input').value = f; });
  dialog(T('New terminal', 'Novo terminal'), [field(T('What opens', 'O que abre'), e.cli), field(T('Folder', 'Pasta'), folder), past, h('div.two', field(T('Name', 'Nome'), name, T('Empty: the folder', 'Vazio: a pasta')), field(T('Group', 'Grupo'), group), e.model, e.account, s.hosts.length > 0 && field(T('Computer', 'Computador'), host)), perm, h('div.row', h('span.grow', T('Open it again when the computer starts', 'Abrir de novo quando o computador ligar')), startup)],
    close => [button('text', T('Cancel', 'Cancelar'), close), button('fill', T('Open', 'Abrir'), async () => {
      const x = e.get(), shell = x.cli === 'shell';
      const r = await ask('open', { flag: true, session: { ...x, folder: folder.querySelector('input').value.trim(), name: name.value.trim(), group: group.value, host: host.value || null, permission: shell ? 'full' : permission.value, sessionId: past.hidden ? null : resume.value || null, openAtStartup: startup.checked, hibernates: !shell } });
      close(); location.hash = '#/terminal/' + encodeURIComponent(r.id);
    })]);
}

export function editTerminal(i) {
  const name = input(i.name), group = groupSelect(i.group), model = input(i.model, { placeholder: T('The default', 'O padrão') }), permission = select([['', T('As it is', 'Como está')], ...permissions()], '');
  const sw = (v, l) => h('input.sw', { type: 'checkbox', checked: v, 'aria-label': l }), startup = sw(i.openAtStartup, 'startup'), sleeps = sw(i.hibernates, 'hibernate'), shell = i.cli === 'shell';
  dialog(i.name, [h('div.two', field(T('Name', 'Nome'), name), field(T('Group', 'Grupo'), group)), !shell && h('div.two', field(T('Model', 'Modelo'), model), field(T('Permission', 'Permissão'), permission)), !shell && h('small.quiet', T('The model and the permission change when it opens again.', 'O modelo e a permissão mudam quando ele abrir de novo.')), h('div.row', h('span.grow', T('Open it again when the computer starts', 'Abrir de novo quando o computador ligar')), startup), !shell && h('div.row', h('span.grow', T('Hibernate when nobody uses it', 'Hibernar quando ninguém usa')), sleeps)],
    close => [button('text', T('Cancel', 'Cancelar'), close), button('fill', T('Save', 'Salvar'), async () => { await ask('save', { id: i.id, session: { name: name.value.trim(), group: group.value, model: model.value.trim() || null, permission: shell ? 'full' : permission.value, openAtStartup: startup.checked, hibernates: sleeps.checked } }); close(); })]);
}

export async function editAgent(id) {
  const r = id ? await ask('agent', { id }) : null, c = r?.agent || { name: '', description: '', group: '', cli: now.state.clis[0] || 'claude', permission: 'safe', enabled: true, timeoutMinutes: 60, dailyTokens: 0, extraArgs: [] };
  const e = engine(c), name = input(c.name), about = h('textarea', { rows: 3, value: c.description }), group = select([['', T('None', 'Nenhum')], ...now.state.settings.groups.map(g => g.name)], c.group), permission = select(permissions(), c.permission), effort = input(c.effort, { placeholder: T('The default', 'O padrão') }), time = input(c.timeoutMinutes, { type: 'number', min: 1 }), daily = input(c.dailyTokens || '', { type: 'number', min: 0, placeholder: T('No limit', 'Sem limite') });
  const sw = (v, l) => h('input.sw', { type: 'checkbox', checked: !!v, 'aria-label': l }), on = sw(c.enabled, 'on'), service = sw(c.service?.enabled, 'service'), perDay = input(c.service?.messagesPerDay ?? 40, { type: 'number', min: 1 });
  const wants = r?.text, code = wants?.trim().split(' ').pop();
  const save = grant => async () => {
    const agent = { ...c, ...e.get(), name: name.value.trim(), description: about.value, group: group.value, permission: permission.value, effort: effort.value.trim() || null, timeoutMinutes: +time.value || 60, dailyTokens: +daily.value || 0, enabled: on.checked, service: service.checked || c.service ? { tokensPerDay: 500000, limitText: '', ...c.service, enabled: service.checked, messagesPerDay: +perDay.value || 40 } : null };
    const x = await ask(id ? 'save-agent' : 'create-agent', { id, agent, grant }); close(); if (x.text) toast(x.text); if (!id) location.hash = '#/agent/' + encodeURIComponent(x.id || '');
  };
  const close = dialog(id ? c.name : T('New agent', 'Novo agente'), [wants && h('div.card.pad.col', h('p', wants), h('div', button('line', T('Give it what it asks for', 'Dar o que ele pede'), save(code)))), h('div.two', field(T('Name', 'Nome'), name), field(T('Group', 'Grupo'), group)), field(T('What it is for', 'Para que serve'), about), h('div.two', field('CLI', e.cli), e.model, e.account, field(T('Effort', 'Esforço'), effort)), field(T('Permission', 'Permissão'), permission),
    h('div.two', field(T('Time limit, in minutes', 'Tempo limite, em minutos'), time), field(T('Tokens in a day', 'Tokens por dia'), daily)), h('div.row', h('span.grow', T('On', 'Ligado')), on), h('div.row', h('span.grow', h('div', T('For customers', 'Para clientes')), h('small.quiet', T('It only talks: no files, no commands.', 'Só conversa: sem arquivos nem comandos.'))), service), c.service?.enabled && field(T('Messages a day, each person', 'Mensagens por dia, cada pessoa'), perDay), id && h('p.quiet.mono', r.id)],
    x => [button('text', T('Cancel', 'Cancelar'), x), !wants && button('fill', id ? T('Save', 'Salvar') : T('Create', 'Criar'), save())], { wide: true });
}

const often = n => n % 60 === 0 ? (n === 60 ? T('every hour', 'a cada hora') : T(`every ${n / 60} hours`, `a cada ${n / 60} horas`)) : n === 1 ? T('every minute', 'a cada minuto') : T(`every ${n} minutes`, `a cada ${n} minutos`);

export async function agenda(i) {
  const who = i.kind === 'agent' ? i.id : 'terminal:' + i.id, models = (await ask('models', { id: i.cli }).catch(() => ({}))).models || [];
  const box = h('div.col'), day = new Intl.DateTimeFormat(T('en', 'pt-BR'), { weekday: 'short', timeZone: 'UTC' }), name = d => day.format(new Date(Date.UTC(2023, 0, 1 + d)));
  const kind = select([['at', T('At a time', 'Num horário')], ['every', T('Repeat', 'Repetir')]], 'at'), at = input('08:00', { type: 'time' }), every = input(30, { type: 'number', min: 1, max: 1440 }), from = input('', { type: 'time' }), to = input('', { type: 'time' });
  const days = select([['daily', T('Every day', 'Todo dia')], ['weekdays', T('Weekdays', 'Dias úteis')], ['mon', T('Mondays', 'Segundas')], ['fri', T('Fridays', 'Sextas')], ['sat,sun', T('Weekends', 'Fins de semana')]], 'daily'), text = h('textarea', { rows: 3 });
  const model = suggest('', models, { placeholder: T('The one it has', 'O que ele usa') }), limit = input('', { type: 'number', min: 0, placeholder: T('No limit', 'Sem limite') }), check = input('', { placeholder: T('None', 'Nenhuma') }), chosen = () => model.querySelector('input') || model;
  const when = h('div.two'), look = () => fill(when, kind.value === 'at' ? field(T('Time', 'Hora'), at) : [field(T('Every, in minutes', 'A cada, em minutos'), every), field(T('From', 'Das'), from), field(T('To', 'Às'), to)]);
  kind.addEventListener('change', look); look();
  const about = t => [t.every ? often(t.every) : t.at, t.days.length === 7 ? T('every day', 'todo dia') : t.days.map(name).join(', '), t.from && `${t.from} - ${t.to}`, t.model, t.check && T('with a check', 'com checagem'), t.limit > 0 && `${short(t.limit)} tokens ${T('a day', 'por dia')}`, t.by && T('made by ', 'criada por ') + t.byName, t.conversation && '→ ' + t.conversation].filter(Boolean).join(' · ');
  const list = async () => {
    const r = await ask('scheduled'), mine = (r.scheduled || []).filter(t => t.agent === who);
    fill(box, mine.map(t => h('div.row', h('div.grow', h('div', t.text), h('div.quiet', about(t)), t.outcome && h('div.quiet', `${ago(t.ran)}: ${t.outcome}`)),
      toggle(!t.off, async on => { try { await ask('routine', { id: t.id, flag: on }); } finally { await list(); } }, T('On', 'Ligada')), ib('trash', T('Remove', 'Remover'), async () => { await ask('unschedule', { id: t.id }); await list(); }))));
  };
  await list();
  dialog(T('What it does by itself', 'O que faz sozinho'), [box, h('div.two', field(T('When', 'Quando'), kind), field(T('Days', 'Dias'), days)), when, field(T('What to do', 'O que fazer'), text, T('It only speaks when there is something to say.', 'Só fala quando houver algo a dizer.')),
    h('div.two', field(T('Model', 'Modelo'), model, T('A small one is enough for a simple look.', 'Um pequeno basta para uma olhada simples.')), field(T('Tokens in a day', 'Tokens por dia'), limit)),
    field(T('Check before', 'Checagem antes'), check, T('The whole path of a script. When it ends with 0, no model is woken.', 'Caminho completo de um script. Se terminar com 0, nenhum modelo é acordado.'))], close => [button('text', T('Close', 'Fechar'), close), button('fill', T('Add', 'Adicionar'), async () => {
    const turns = kind.value === 'every';
    await ask('schedule', { text: days.value, schedule: { agent: who, at: turns ? (+every.value || 0) + 'm' : at.value, from: turns && from.value || null, to: turns && to.value || null, text: text.value, model: chosen().value.trim() || null, check: check.value.trim() || null, limit: +limit.value || 0 } });
    text.value = ''; await list();
  })]);
}
