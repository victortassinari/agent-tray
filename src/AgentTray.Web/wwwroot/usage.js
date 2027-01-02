import { T, h, fill, button, ib, select, short, until, icon } from '/ui.js';
import { ask, now } from '/api.js';
import { clis } from '/home.js';

let box, left, spent, by = 'who', days = '7';
export function enter(e) {
  left = h('div.col', h('div.spin')); spent = h('div.card', h('div.spin', { style: { margin: '32px auto' } }));
  box = h('div.in', h('div.top', h('h1.grow', T('Usage', 'Uso')), ib('refresh', T('Refresh', 'Atualizar'), () => Promise.all([quotas(true), stats()]))), left,
    h('div.top', h('h2.grow', T('What was spent', 'O que foi gasto')), h('div', { style: { width: '180px' } }, select([['who', T('By agent', 'Por agente')], ['model', T('By model', 'Por modelo')], ['cli', T('By CLI', 'Por CLI')], ['account', T('By account', 'Por conta')], ['routine', T('By routine', 'Por rotina')], ['conversation', T('By conversation', 'Por conversa')], ['day', T('By day', 'Por dia')]], by, { 'aria-label': T('By', 'Por'), onchange: x => { by = x.target.value; stats(); } })), h('div', { style: { width: '160px' } }, select([['1', T('Today', 'Hoje')], ['7', T('7 days', '7 dias')], ['30', T('30 days', '30 dias')], ['90', T('90 days', '90 dias')]], days, { 'aria-label': T('Time', 'Período'), onchange: x => { days = x.target.value; stats(); } }))), spent);
  fill(e, h('div.page', box)); quotas(); stats();
}
export const leave = () => { box = null; };

const window_ = w => ({ '5h': T('5 hours', '5 horas'), week: T('Week', 'Semana'), month: T('Month', 'Mês'), day: T('Day', 'Dia') })[w] || w;
async function quotas(flag = false) {
  let r; try { r = await ask('quotas', { flag }); } catch (e) { fill(left, h('div.card.pad.bad', e.message)); return; }
  const all = (r.quotas || []).filter(q => q.status !== 'unsupported');
  fill(left, all.length === 0 ? h('div.card.empty', T('No account says how much is left.', 'Nenhuma conta informa quanto resta.')) : h('div', { style: { display: 'grid', gap: '16px', gridTemplateColumns: 'repeat(auto-fill, minmax(min(100%, 320px), 1fr))' } }, all.map(q => h('div.card.pad', { style: { display: 'flex', flexDirection: 'column', gap: '14px' } }, h('div.row', h('div.grow', h('h2.cut', q.account || clis[q.cli] || q.cli), h('div.quiet', clis[q.cli] || q.cli, q.plan && ` · ${q.plan}`, q.active && ` · ${T('in use', 'em uso')}`)), h('span.tag', { class: q.status === 'full' ? 'badly' : q.status === 'login' ? 'warn' : q.status === 'ok' ? (q.free < 20 ? 'warn' : 'good') : '' }, q.status === 'full' ? T('Used up', 'Esgotada') : q.status === 'login' ? T('Sign in again', 'Entrar de novo') : q.status === 'ok' ? `${Math.round(q.free)}% ${T('free', 'livre')}` : T('Unknown', 'Sem resposta'))),
    (q.limits || []).map(l => h('div', h('div.row', h('span.grow.cut', [l.scope, window_(l.window)].filter(Boolean).join(' · ')), h('span.quiet', `${Math.round(l.used)}%` + (l.resetsAt && l.used > 0 ? ` · ${T('renews in', 'renova em')} ${until(l.resetsAt)}` : ''))), h('div.bar', h('i', { class: l.used > 90 ? 'bad' : l.used > 75 ? 'warn' : '', style: { width: Math.min(100, l.used) + '%' } })))), q.detail && h('p.quiet', q.detail)))));
}
async function stats() {
  let r; try { r = await ask('stats', { text: by, id: days }); } catch (e) { fill(spent, h('div.pad.bad', e.message)); return; }
  const all = r.usage || [], most = Math.max(1, ...all.map(u => u.output));
  fill(spent, all.length === 0 ? h('div.empty', icon('usage'), T('Nothing was spent in these days.', 'Nada foi gasto nestes dias.')) : h('div.scrollx', h('table', h('thead', h('tr', h('th', T('Name', 'Nome')), h('th.n', T('Written', 'Escritos')), h('th.n', T('Read', 'Lidos')), h('th.n', T('From memory', 'Da memória')), h('th.n', T('Answers', 'Respostas')), h('th.n', T('Tokens/s', 'Tokens/s')))), h('tbody', all.map(u => h('tr', h('td', { style: { minWidth: '200px' } }, h('div', u.of.map(x => clis[x] || x || '-').join(' · ')), h('div.bar', { style: { maxWidth: '280px' } }, h('i', { style: { width: u.output / most * 100 + '%' } }))), h('td.n', short(u.output)), h('td.n', short(u.input + u.cacheWrite)), h('td.n', short(u.cacheRead)), h('td.n', short(u.answers)), h('td.n', u.speed ? (u.atLeast ? '> ' : '') + u.speed.toFixed(0) : '-')))))), r.text && h('p.quiet', { style: { padding: '12px 16px' } }, r.text));
}
