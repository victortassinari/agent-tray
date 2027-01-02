import { T, h, fill, icon, button, ib, menu, lang } from '/ui.js';
import { ask, now } from '/api.js';
import { actions, editAgent, status, clis } from '/home.js';

let id, talk, head, timer, seen = '', drafts = {};
export function enter(e, which) {
  id = which; seen = ''; head = h('div.head2'); talk = h('div.talk', { tabIndex: 0, 'aria-label': T('Conversation', 'Conversa') }, h('div.spin'));
  const text = h('textarea', { rows: 1, placeholder: T('Ask for something', 'Peça alguma coisa'), 'aria-label': T('Ask for something', 'Peça alguma coisa'), value: drafts[id] || '', oninput: () => { drafts[id] = text.value; grow(); }, onkeydown: x => { if (x.key === 'Enter' && !x.shiftKey && !x.isComposing && matchMedia('(pointer: fine)').matches) { x.preventDefault(); go.click(); } } });
  const grow = () => { text.style.height = 'auto'; text.style.height = Math.min(200, text.scrollHeight) + 'px'; };
  const go = ib('send', T('Send', 'Enviar'), async () => { if (!text.value.trim()) return; await ask('ask', { id, text: text.value }); text.value = drafts[id] = ''; grow(); await read(); talk.scrollTop = talk.scrollHeight; }, 'send');
  fill(e, h('div.chat', head, talk, h('div.composer', text, go)));
  state(); loop(); text.focus();
}
export const leave = () => { clearTimeout(timer); talk = null; };
async function loop() { const mine = talk; try { await read(); } catch (e) { if (talk && !seen) fill(talk, h('p.bad', e.message)); } if (talk && talk === mine) timer = setTimeout(loop, 2000); }

async function read() {
  const mine = id, r = await ask('agent', { id }), all = (r.activity || []).slice(-200), shape = JSON.stringify([all.length, all.at(-1), r.text]);
  if (!talk || mine !== id || shape === seen) return;
  const low = !seen || talk.scrollHeight - talk.scrollTop - talk.clientHeight < 80; seen = shape;
  const at = new Intl.DateTimeFormat(lang(), { dateStyle: 'short', timeStyle: 'short' });
  fill(talk, r.text && h('div.line.error', h('div.said', r.text, h('div', { style: { marginTop: '8px' } }, button('line.small', T('See', 'Ver'), () => editAgent(id))))), all.map(a => h('div.line', { class: ['in', 'out', 'error'].includes(a.kind) ? a.kind : 'info' }, h('div.said', a.text, ['in', 'out', 'error'].includes(a.kind) && h('time', at.format(new Date(a.at)))))), all.length === 0 && h('div.empty', { style: { margin: 'auto' } }, icon('agent'), T('Nothing was asked yet.', 'Nada foi pedido ainda.')));
  if (low) talk.scrollTop = talk.scrollHeight;
}
export function state() {
  if (!talk) return;
  const i = now.state?.items.find(x => x.id === id);
  fill(head, ib('back', T('Back', 'Voltar'), () => { location.hash = '#/'; }), h('div.grow', h('h2.cut', i?.name || id), i && h('div.quiet.cut', i.detail || [clis[i.cli] || i.cli, i.model, i.account].filter(Boolean).join(' · '))), i && status(i), i?.status === 'working' && button('line.small', T('Stop', 'Parar'), () => ask('stop', { id }), 'stop'), i && ib('more', T('More', 'Mais'), e => menu(e.currentTarget, actions(i).filter(a => a?.icon !== 'chat'))));
}
