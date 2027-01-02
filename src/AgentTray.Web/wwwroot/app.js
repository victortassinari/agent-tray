import { T, h, fill, icon, button, input, field, speak, toast } from '/ui.js';
import { key, login, follow, unfollow, events, now, ask, keep } from '/api.js';
import * as home from '/home.js';
import * as terminal from '/terminal.js';
import * as agent from '/agent.js';
import * as courier from '/courier.js';
import * as usage from '/usage.js';
import * as settings from '/settings.js';

const app = document.getElementById('app');
const pages = { '': home, terminal, agent, courier, usage, settings };
let main, rail, note, page, name;

const dark = matchMedia('(prefers-color-scheme: dark)');
export function theme(t) {
  if (t) keep.set('theme', t);
  const is = keep.get('theme') || 'light', d = is === 'dark' || is === 'system' && dark.matches;
  document.documentElement.dataset.theme = d ? 'dark' : 'light';
  document.querySelector('meta[name=theme-color]').content = d ? '#131314' : '#f8f9fa';
  events.dispatchEvent(new Event('theme'));
}
dark.addEventListener('change', () => theme());

function frame() {
  const go = (to, i, text) => h('a', { href: '#/' + to, 'data-to': to }, h('span.pill', icon(i)), text);
  rail = h('nav.rail', { 'aria-label': 'Agent Tray' }, h('img.logo', { src: '/icon.png', alt: '' }), go('', 'home', T('Home', 'Início')), go('terminal', 'terminal', T('Terminals', 'Terminais')), go('courier', 'chat', T('Messages', 'Mensagens')), go('usage', 'usage', T('Usage', 'Uso')), go('settings', 'settings', T('Settings', 'Ajustes')));
  note = h('div.offline', { hidden: true }, T('Without connection with the computer. Trying again…', 'Sem conexão com o computador. Tentando de novo…'));
  main = h('main');
  fill(app, h('div.frame', rail, h('div', { style: { display: 'contents' } }, main)));
}

function route() {
  if (!main) return;
  const [n = '', ...rest] = location.hash.replace(/^#\/?/, '').split('/').map(decodeURIComponent);
  page?.leave?.();
  name = n in pages ? n : '';
  for (const a of rail.querySelectorAll('a')) { const on = a.dataset.to === (name === 'agent' ? '' : name); a.classList.toggle('on', on); on ? a.setAttribute('aria-current', 'page') : a.removeAttribute('aria-current'); }
  page = pages[name];
  const body = h('div', { style: { display: 'contents' } });
  fill(main, note, body);
  page.enter(body, ...rest);
  title();
}

const title = () => { const w = now.state?.items.filter(i => i.status === 'waiting').length; document.title = `${w ? `(${w}) ` : ''}${now.machine.name || 'Agent Tray'} · Agent Tray`; };
let words = '';
events.addEventListener('state', () => {
  if (!key()) return;
  if (!main && !now.state) return;
  const s = now.state.settings;
  if (words !== s.language) { words = s.language; speak(s.language); main = null; }
  if (!main) { if (!keep.get('theme')) theme(s.theme); frame(); route(); }
  note.hidden = now.on;
  title();
  page?.state?.();
});
events.addEventListener('out', () => { unfollow(); page?.leave?.(); terminal.closeAll(); page = main = null; words = ''; now.state = null; enter(); });
addEventListener('hashchange', () => { if (/^#code=/.test(location.hash)) begin(); else route(); });

function enter(problem) {
  const code = input('', { placeholder: 'XXXXX-XXXXX-XXXXX-XXXXX', 'aria-label': T('Code', 'Código'), class: 'mono', autocapitalize: 'characters' });
  const go = async () => { try { await login(code.value); location.hash = '#/'; start(); } catch (e) { enter(e.message); } };
  fill(app, h('div.login', h('form.card', { onsubmit: e => { e.preventDefault(); go(); } }, h('img', { src: '/icon.png', alt: '' }), h('div', h('h1', T('Sign in to this computer', 'Entrar neste computador')), h('p.quiet', { style: { marginTop: '8px' } }, T('In a terminal of it, run this command, and open the address that it shows or type the code here.', 'Num terminal dele, rode este comando e abra o endereço que aparece, ou digite o código aqui.'))),
    h('pre.out', 'atray web'), field(T('Code', 'Código'), code), problem && h('p.bad', { role: 'alert' }, problem), h('button.b.fill', { type: 'submit' }, T('Sign in', 'Entrar')))));
  code.focus();
}

function start() { fill(app, h('div.login', h('div.spin'))); follow(); }

async function begin() {
  const [, way, code, at = ''] = /^#(code|way)=([\w-]+)(?:&at=(\/[\w\/.%-]*))?$/.exec(location.hash) || [];
  // Out of the address at once: it is not for the history.
  if (code) history.replaceState(null, '', '/#' + (at || '/'));
  if (key() && way !== 'way') { try { await ask('web'); start(); return; } catch (e) { if (key()) { start(); return; } } }
  if (!code) { enter(); return; }
  try { await login(code, way === 'way'); start(); } catch (e) { enter(e.message); }
}
events.addEventListener('fell', () => { page?.leave?.(); main = null; fill(app, h('div.login', h('div.card', h('h1', T('The way to this computer ended', 'O caminho até este computador terminou')), h('p.quiet', T('What is running there goes on. Connect again in Agent Tray, or with atray connect.', 'O que está rodando lá continua. Conecte de novo no Agent Tray, ou com atray connect.'))))); });
addEventListener('unhandledrejection', e => { if (e.reason?.message) toast(e.reason.message); });
theme();
speak('system');
begin();
