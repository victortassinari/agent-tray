import { T, h, fill, button, ib, line, toggle, segment, input, select, toast, sure, dialog, field, ago, copy, icon, lang } from '/ui.js';
import { ask, now, logout, keep, events } from '/api.js';
import { permissions } from '/home.js';
import { theme } from '/app.js';

let box, web, trust;
export async function enter(e) { box = h('div.in', h('div.spin')); fill(e, h('div.page', box)); await load(); }
export const leave = () => { box = null; };
async function load() { const mine = box; [web, trust] = (await Promise.all([ask('web'), ask('accounts')])).map((r, i) => i ? r.accounts : r.web); if (mine === box && box) draw(); }
/** Always over what is now: something else may have changed the rest. */
const save = async more => { const s = (await ask('state')).state.settings; await ask('settings', { settings: { ...s, ...more } }); Object.assign(now.state.settings, more); };
const change = (k, of = v => v) => async v => { await save({ [k]: of(v) }); toast(T('Saved', 'Salvo')); };
const text = (k, label, more = {}) => input(now.state.settings[k], { 'aria-label': label, onchange: e => change(k)(e.target.value.trim()).catch(x => { e.target.value = now.state.settings[k]; toast(x.message); }), ...more });

function draw() {
  const s = now.state.settings, sect = (t, ...c) => h('section.sect', h('div.name', t), h('div.card', c));
  fill(box, h('div.top', h('h1.grow', T('Settings', 'Ajustes')), button('text', T('Sign out', 'Sair'), logout)),
    sect(T('Look', 'Aparência'), line(T('Theme', 'Tema'), null, segment([['light', T('Light', 'Claro')], ['dark', T('Dark', 'Escuro')], ['system', T('System', 'Sistema')]], keep.get('theme') || 'light', async v => { theme(v); await save({ theme: v }); })), line(T('Language', 'Idioma'), null, select([['system', T('The one of the computer', 'O do computador')], ['en', 'English'], ['pt', 'Português']], s.language, { 'aria-label': T('Language', 'Idioma'), onchange: e => save({ language: e.target.value }).catch(x => toast(x.message)) }))),
    sect(T('Access to this panel', 'Acesso a este painel'), line(T('Keep the panel on', 'Manter o painel ligado'), T('It starts together with Agent Tray. It listens only on this computer: from outside, it is reached by SSH.', 'Liga junto com o Agent Tray. Só escuta neste computador: de fora, chega-se a ele por SSH.'), toggle(s.webPanel, async v => { if (!v) { sure(T('Turn the panel off?', 'Desligar o painel?'), T('This page stops working. To have it back, run: atray web', 'Esta página para de funcionar. Para voltar, rode: atray web'), T('Turn off', 'Desligar'), () => save({ webPanel: false })); throw new Error(''); } await save({ webPanel: true }); }, T('Keep the panel on', 'Manter o painel ligado'))),
      line(T('Another browser', 'Outro navegador'), T('A code for one sign-in, good for ten minutes.', 'Um código para entrar uma vez, que vale por dez minutos.'), button('line', T('Make a code', 'Gerar código'), code, 'key')), line(T('Names of a proxy', 'Nomes de um proxy'), T('As the one of Tailscale. Any other name is refused. One or more, with a space between them.', 'Como o do Tailscale. Qualquer outro nome é recusado. Um ou mais, separados por espaço.'), input(s.webHosts.join(' '), { 'aria-label': T('Names of a proxy', 'Nomes de um proxy'), class: 'mono', onchange: e => change('webHosts', v => v.split(/\s+/).filter(Boolean))(e.target.value).catch(x => toast(x.message)) })),
      web.devices.map(d => h('div.set', h('div.grow', h('div', d.name), h('div.quiet', `${T('Seen', 'Visto')} ${ago(d.seen)} · ${T('since', 'desde')} ${new Date(d.created).toLocaleDateString()}`)), ib('trash', T('Take away', 'Remover'), () => sure(T('Take this browser away?', 'Remover este navegador?'), d.name + T(' will have to sign in again.', ' vai precisar entrar de novo.'), T('Take away', 'Remover'), async () => { await ask('web-revoke', { id: d.id }); await load(); })))), web.devices.length > 1 && h('div.set', button('text.danger', T('Take all of them away, this one included', 'Remover todos, inclusive este'), () => sure(T('Take all away?', 'Remover todos?'), T('Each browser will have to sign in again.', 'Cada navegador vai precisar entrar de novo.'), T('Take away', 'Remover'), async () => { await ask('web-revoke', { id: 'all' }); events.dispatchEvent(new Event('out')); })))),
    sect(T('Terminals', 'Terminais'), line(T('Permission of a new terminal', 'Permissão de um terminal novo'), null, select(permissions(), s.terminalPermission, { 'aria-label': T('Permission', 'Permissão'), onchange: e => change('terminalPermission')(e.target.value).catch(x => toast(x.message)) })), line(T('Open again what was open', 'Abrir de novo o que estava aberto'), T('After the computer restarts.', 'Depois que o computador reinicia.'), toggle(s.restoreSessions, change('restoreSessions'), 'restore')), line(T('Go on with what was being done', 'Continuar o que estava fazendo'), null, toggle(s.continueWork, change('continueWork'), 'continue')), line(T('Trust the folders that I open', 'Confiar nas pastas que eu abro'), T('The question about trusting a folder is answered by itself.', 'A pergunta sobre confiar na pasta é respondida sozinha.'), toggle(s.trustFolders, change('trustFolders'), 'trust')),
      line(T('Hibernate after, in minutes', 'Hibernar depois de, em minutos'), T('A terminal that nobody uses is closed until someone needs it. 0: never.', 'Um terminal sem uso fecha até alguém precisar dele. 0: nunca.'), input(s.hibernateAfter, { type: 'number', min: 0, 'aria-label': 'hibernate', onchange: e => change('hibernateAfter', Number)(e.target.value).catch(x => toast(x.message)) }))),
    sect(T('Messages', 'Mensagens'), line(T('Ask me where I last spoke', 'Perguntar onde falei por último'), T('At the screen, or by message.', 'Na tela ou por mensagem.'), toggle(s.writtenQuestions, change('writtenQuestions'), 'questions')), line(T('Say "got it" after, in seconds', 'Dizer "recebi" depois de, em segundos'), T('0: never.', '0: nunca.'), input(s.receivedAfter, { type: 'number', min: 0, 'aria-label': 'received', onchange: e => change('receivedAfter', Number)(e.target.value).catch(x => toast(x.message)) })), line(T('Summary of the day, at', 'Resumo do dia, às'), T('It goes to the conversation of the approvals. Empty: none.', 'Vai para a conversa das aprovações. Vazio: nenhum.'), text('summaryAt', 'summary', { type: 'time' })), line(T('Approvals by message', 'Aprovações por mensagem'), T('Where you are asked when a terminal stops at a question.', 'Onde você é consultado quando um terminal para numa pergunta.'), button('line', s.approvals ? s.approvals.conversation : T('Choose', 'Escolher'), approvals))),
    sect(T('Groups', 'Grupos'), s.groups.map(g => h('div.set', h('i', { style: { width: '12px', height: '12px', borderRadius: '6px', background: g.color } }), h('div.grow', h('div', g.name), h('div.quiet.mono.cut', g.folders.join('  '))), ib('edit', T('Change', 'Mudar'), () => group(g)))), h('div.set', button('text', T('New group', 'Novo grupo'), () => group(), 'plus'))),
    sect(T('Between groups', 'Entre grupos'), h('div.set', h('div.quiet.grow', T('What agents and terminals may do with each other. Without a rule, whatever their permission lets them. A rule only takes away, and you always see everything. It is not a wall of the system: an agent that may run any command still reads your files.', 'O que agentes e terminais podem fazer uns com os outros. Sem regra, vale o que a permissão deles deixa. Uma regra só tira acesso, e você sempre vê tudo. Não é uma barreira do sistema: um agente que pode rodar qualquer comando ainda lê os seus arquivos.'))),
      (s.walls || []).map(w => h('div.set', h('div.grow', h('div', `${w.from === w.of ? T('Each other, in the same group', 'Uns aos outros, no mesmo grupo') : called(w.from)} → ${called(w.of)}`), h('div.quiet', `${T('May', 'Pode')}: ${w.allow.length === 4 ? T('everything', 'tudo') : w.allow.map(a => verbs()[a][0]).join(', ') || T('nothing', 'nada')}`)), ib('edit', T('Change', 'Mudar'), () => wall(w)), ib('trash', T('Take away', 'Remover'), () => walls(w)))), h('div.set', button('text', T('New rule', 'Nova regra'), () => wall(), 'plus'))),
    sect(T('Accounts of Claude', 'Contas do Claude'), h('div.set', h('div.quiet.grow', T('When a conversation of one account is opened in another, Claude Code asks whether to copy it. Between accounts of the same group, Agent Tray answers yes for you, that one time. In any other case, you are asked.', 'Quando uma conversa de uma conta é aberta em outra, o Claude Code pergunta se pode copiar. Entre contas do mesmo grupo, o Agent Tray responde que sim por você, só naquela vez. Em qualquer outro caso, você é perguntado.'))),
      !trust.may && h('div.set', h('div.grow', T('This browser only sees the groups. To change them, open the panel from the window of Agent Tray on the computer ("In the browser").', 'Este navegador só vê os grupos. Para mudar, abra o painel pela janela do Agent Tray no computador ("No navegador").'))),
      trust.groups.map(g => h('div.set', h('div.grow', h('div', g.name, g.off && h('span.quiet', ' · ' + T('off: always asks', 'desligado: sempre pergunta'))), h('div.quiet', g.accounts.join(', ')), h('div.quiet', `${T('On this computer', 'Neste computador')}: ${mails(g.name).join(', ') || T('none', 'nenhuma')}`)),
        trust.may && [toggle(!g.off, v => accounts(all => all.map(x => x.name === g.name ? { ...x, off: !v } : x)), `${T('On', 'Ligado')}: ${g.name}`), ib('edit', `${T('Change', 'Mudar')}: ${g.name}`, () => trusted(g)), ib('trash', `${T('Remove', 'Remover')}: ${g.name}`, () => sure(T('Remove this group?', 'Remover este grupo?'), g.name + T(': you will be asked again.', ': você volta a ser perguntado.'), T('Remove', 'Remover'), () => accounts(all => all.filter(x => x.name !== g.name))))])),
      mails('').length > 0 && h('div.set', h('div.quiet.grow', `${T('In no group, always asked', 'Em nenhum grupo, sempre pergunta')}: ${mails('').join(', ')}`)),
      h('div.set', trust.may && button('text', T('New group of accounts', 'Novo grupo de contas'), () => trusted(), 'plus'), button('text', T('What was copied without asking', 'O que foi copiado sem perguntar'), copied))),
    sect(T('This computer', 'Este computador'), line(T('Start with the computer', 'Ligar junto com o computador'), null, toggle(now.state.startsWithWindows, v => ask('startup', { flag: v }), 'startup')), line(T('Folder of the agents', 'Pasta dos agentes'), null, text('agentsFolder', 'agents', { class: 'mono' })), line(T('Folder of the courier', 'Pasta do courier'), null, text('courierFolder', 'courier', { class: 'mono' }))));
}
const mails = group => Object.entries(trust.known).filter(([, g]) => g === group).map(([m]) => m);
/** Over the groups that there are now. */
async function accounts(change) {
  const s = (await ask('state')).state.settings; await ask('settings', { settings: { ...s, copyBetween: change(s.copyBetween || []) } });
  trust = (await ask('accounts')).accounts; now.state.settings.copyBetween = trust.groups; draw();
}
function trusted(g) {
  const name = input(g?.name), list = h('textarea.mono', { rows: 4, value: (g?.accounts || []).join('\n') }), free = mails('');
  const add = m => { if (!list.value.split('\n').includes(m)) list.value = `${list.value.trimEnd()}\n${m}`.trimStart(); };
  dialog(g ? g.name : T('New group of accounts', 'Novo grupo de contas'), [field(T('Name of the group', 'Nome do grupo'), name), field(T('Accounts, one in each line', 'Contas, uma por linha'), list, T('A whole e-mail, or @company.com for everybody of that domain, also the accounts to come.', 'Um e-mail inteiro, ou @empresa.com para todas as contas desse domínio, inclusive as que vierem.')),
    free.length > 0 && h('div', free.map(m => button('text', m, () => add(m), 'plus')))],
    close => [button('text', T('Cancel', 'Cancelar'), close), button('fill', T('Save', 'Salvar'), async () => {
      const made = { name: name.value.trim(), accounts: list.value.split(/[\s,;]+/).filter(Boolean) };
      if (!made.name) throw new Error(T('It needs a name.', 'Falta o nome.')); if (!made.accounts.length) throw new Error(T('It needs an account.', 'Falta uma conta.'));
      await accounts(all => {
        if (!g && all.some(x => x.name.toLowerCase() === made.name.toLowerCase())) throw new Error(T('There is a group with this name: change that one.', 'Já existe um grupo com esse nome: mude aquele.'));
        return g && all.some(x => x.name === g.name) ? all.map(x => x.name === g.name ? { ...x, ...made } : x) : [...all, made];
      }); close();
    })]);
}
async function copied() {
  const all = (await ask('accounts')).accounts.copied;
  dialog(T('Copied without asking', 'Copiado sem perguntar'), all.length ? all.map(c => h('div.set', h('div.grow', h('div', `${c.from} → ${c.to}`), h('div.quiet', `${new Date(c.at).toLocaleString(lang())} · ${c.group} · ${c.name}`)))) : h('p.quiet', T('Nothing yet.', 'Nada ainda.')), close => button('text', T('Close', 'Fechar'), close));
}
async function code() {
  const w = (await ask('web-code')).web, link = `${location.origin}/#code=${w.code}`;
  dialog(T('Code for one sign-in', 'Código para entrar uma vez'), [h('p.quiet', T('Whoever has it can do everything here that you can. Do not send it in a conversation.', 'Quem tiver este código pode fazer aqui tudo o que você pode. Não mande numa conversa.')), h('pre.out', { style: { fontSize: '18px', textAlign: 'center' } }, w.code)], close => [button('text', T('Close', 'Fechar'), close), button('fill', T('Copy the address', 'Copiar o endereço'), () => copy(link), 'copy')]);
}
async function approvals() {
  const r = await ask('conversations'), s = now.state.settings, all = r.conversations.filter(c => c.alias), v = c => JSON.stringify([c.account, c.alias]);
  const to = select([['', T('Off', 'Desligado')], ...all.map(c => [v(c), `${c.label || c.alias} (${c.account})`])], s.approvals ? JSON.stringify([s.approvals.account, s.approvals.conversation]) : '');
  dialog(T('Approvals by message', 'Aprovações por mensagem'), field(T('Conversation', 'Conversa'), to), close => [button('text', T('Cancel', 'Cancelar'), close), button('fill', T('Save', 'Salvar'), async () => { const [account, conversation] = to.value ? JSON.parse(to.value) : []; await save({ approvals: to.value ? { account, conversation } : null }); close(); draw(); })]);
}
const verbs = () => ({ see: [T('see', 'ver'), T('See that it exists', 'Ver que existe')], talk: [T('talk', 'conversar'), T('Talk to it', 'Conversar com ele')], watch: [T('see what it does', 'ver o que faz'), T('See what it does and did: screen, answers, history, numbers', 'Ver o que faz e o que já fez: tela, respostas, histórico, números')], meddle: [T('step in', 'intrometer-se'), T('Step in: open, stop, close, edit, schedule', 'Intrometer-se: abrir, parar, fechar, editar, agendar')] });
const sides = () => [...now.state.settings.groups.map(g => ['group:' + g.name, `${T('Group', 'Grupo')}: ${g.name}`]), ['group:', T('Whatever has no group', 'O que não tem grupo')], ...now.state.items.filter(i => i.kind === 'agent' || i.saved).map(i => [`${i.kind}:${i.id}`, `${i.kind === 'agent' ? T('Agent', 'Agente') : 'Terminal'}: ${i.name}`])];
const called = who => who === 'others' ? T('The other groups', 'Os outros grupos') : sides().find(([v]) => v === who)?.[1] || who;
/** Over the rules that there are now, without this one, and with what takes its place. */
async function walls(old, made) {
  const s = (await ask('state')).state.settings, same = (a, b) => b && a.of === b.of && a.from === b.from;
  const list = [...(s.walls || []).filter(w => !same(w, old) && !same(w, made)), ...(made ? [made] : [])];
  await ask('settings', { settings: { ...s, walls: list } }); now.state.settings.walls = list; draw();
}
function wall(w) {
  const of = select(sides(), w?.of ?? sides()[0][0]), from = select([['others', called('others')], ...sides()], w?.from ?? 'others');
  const may = Object.entries(verbs()).map(([k, [, label]]) => [k, h('input', { type: 'checkbox', checked: w ? w.allow.includes(k) : k === 'see' }), label]), box = k => may.find(m => m[0] === k)[1];
  // Who talks to it, or sees what it does, knows that it is there.
  for (const [k, b] of may) b.addEventListener('change', () => { if (k === 'see' && !b.checked) for (const m of may) m[1].checked = false; else if (b.checked) box('see').checked = true; });
  dialog(w ? T('Change the rule', 'Mudar a regra') : T('New rule', 'Nova regra'), [field(T('Who', 'Quem'), from), field(T('With whom', 'Com quem'), of), h('div.field', h('span', T('May', 'Pode')), may.map(([, b, label]) => h('label.row', b, h('span', label))))],
    close => [button('text', T('Cancel', 'Cancelar'), close), button('fill', T('Save', 'Salvar'), async () => { await walls(w, { of: of.value, from: from.value, allow: may.filter(m => m[1].checked).map(m => m[0]) }); close(); })]);
}
function group(g) {
  const name = input(g?.name), color = h('input', { type: 'color', value: g?.color || '#1a73e8', style: { width: '64px', height: '44px', border: 0, background: 'none', padding: 0 } }), folders = h('textarea.mono', { rows: 3, value: (g?.folders || []).join('\n') });
  const put = async list => { await save({ groups: list }); draw(); };
  dialog(g ? g.name : T('New group', 'Novo grupo'), [h('div.row', h('div.grow', field(T('Name', 'Nome'), name)), field(T('Color', 'Cor'), color)), field(T('Folders', 'Pastas'), folders, T('One in each line. What opens in them belongs to this group.', 'Uma por linha. O que abre nelas é deste grupo.'))], close => [g && button('text.danger', T('Remove', 'Remover'), async () => { await put(now.state.settings.groups.filter(x => x.name !== g.name)); close(); }), button('text', T('Cancel', 'Cancelar'), close), button('fill', T('Save', 'Salvar'), async () => {
    const made = { ...g, name: name.value.trim(), color: color.value, folders: folders.value.split('\n').map(x => x.trim()).filter(Boolean) }; if (!made.name) throw new Error(T('It needs a name.', 'Falta o nome.'));
    const list = g ? now.state.settings.groups.map(x => x.name === g.name ? made : x) : [...now.state.settings.groups, made];
    const s = (await ask('state')).state.settings; await ask('settings', { settings: { ...s, groups: list }, text: g?.name, id: made.name }); now.state.settings.groups = list; draw(); close();
  })]);
}
