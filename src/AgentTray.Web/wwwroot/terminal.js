import { T, h, fill, icon, button, ib, menu, toast } from '/ui.js';
import { now, key, socket, events, keep } from '/api.js';
import { actions, newTerminal, status } from '/home.js';
import { Terminal } from '/vendor/xterm.mjs';
import { FitAddon } from '/vendor/addon-fit.mjs';
import { WebLinksAddon } from '/vendor/addon-web-links.mjs';
import { Unicode11Addon } from '/vendor/addon-unicode11.mjs';

const light = { background: '#ffffff', foreground: '#1f1f1f', cursor: '#0b57d0', cursorAccent: '#ffffff', selectionBackground: '#c2dbff', black: '#1f1f1f', red: '#b3261e', green: '#146c2e', yellow: '#8a5000', blue: '#0b57d0', magenta: '#8e3a80', cyan: '#00687a', white: '#747775', brightBlack: '#5f6368', brightRed: '#c5221f', brightGreen: '#188038', brightYellow: '#a06000', brightBlue: '#1a73e8', brightMagenta: '#a8478f', brightCyan: '#007b8f', brightWhite: '#3c4043' };
const dark = { background: '#1e1f20', foreground: '#e3e3e3', cursor: '#a8c7fa', cursorAccent: '#1e1f20', selectionBackground: '#004a77', black: '#1e1f20', red: '#f28b82', green: '#81c995', yellow: '#fdd663', blue: '#8ab4f8', magenta: '#e6a5d8', cyan: '#78d9ec', white: '#c4c7c5', brightBlack: '#8e918f', brightRed: '#f6aea9', brightGreen: '#a8dab5', brightYellow: '#fde293', brightBlue: '#aecbfa', brightMagenta: '#f0c0e6', brightCyan: '#a1e4f2', brightWhite: '#ffffff' };
const isDark = () => document.documentElement.dataset.theme === 'dark' || keep.get('terminal-theme') === 'dark';
const utf8 = new TextEncoder();

/** id → what is open in this page. Leaving the page does not close them; closing a tab only stops looking. */
const open = new Map();
let panes = [], focus = 0, page, tabs, grid, keysBar, control = false;
const item = id => now.state?.items.find(i => i.id === id);

class Screen {
  constructor(id) {
    this.id = id; this.size = +(keep.get('font') || 13);
    this.term = new Terminal({ allowProposedApi: true, fontFamily: '"Roboto Mono", "Cascadia Mono", Menlo, Consolas, monospace', fontSize: this.size, lineHeight: 1.15, scrollback: 5000, cursorBlink: true, minimumContrastRatio: 4.5, theme: isDark() ? dark : light, macOptionIsMeta: true, rightClickSelectsWord: false });
    this.fit = new FitAddon(); this.term.loadAddon(this.fit); this.term.loadAddon(new Unicode11Addon()); this.term.unicode.activeVersion = '11';
    // Only addresses of the web, and never with a way back to this page.
    this.term.loadAddon(new WebLinksAddon((e, url) => { if (/^https?:\/\//i.test(url)) window.open(url, '_blank', 'noopener,noreferrer'); }));
    // A program there may put in the clipboard what the person just selected, as tmux does. At another moment nobody asked for it, and it may not read it.
    this.term.parser.registerOscHandler(52, d => { const t = d.slice(d.indexOf(';') + 1); if (t !== '?' && t.length < 1e6 && Date.now() - (this.chosen || 0) < 1500) try { this.chosen = 0; navigator.clipboard.writeText(new TextDecoder().decode(Uint8Array.from(atob(t), c => c.charCodeAt(0)))).catch(() => { }); } catch { } return true; });
    this.term.parser.registerCsiHandler({ final: 't' }, p => { if (p[0] === 8 && this.fixed) { this.term.resize(Math.min(500, p[2]), Math.min(200, p[1])); return true; } return true; });
    this.term.onData(d => this.type(d)); this.term.onBinary(d => this.send(Uint8Array.from(d, c => c.charCodeAt(0))));
    this.term.onResize(s => { if (!this.fixed) this.tell({ columns: s.cols, rows: s.rows }); });
    this.term.attachCustomKeyEventHandler(e => {
      if (e.type !== 'keydown') return true;
      const k = e.key.toLowerCase(), c = e.ctrlKey || e.metaKey;
      if (c && k === 'v') return false; // the browser pastes
      if (c && k === 'c' && (e.shiftKey || e.metaKey || this.term.hasSelection())) { if (this.term.hasSelection()) { navigator.clipboard.writeText(this.term.getSelection()).catch(() => { }); this.term.clearSelection(); } e.preventDefault(); return false; }
      return true;
    });
    this.place = h('div.screen', { onpointerdown: e => { this.from = [e.clientX, e.clientY]; }, onpointerup: e => { if (this.from && Math.hypot(e.clientX - this.from[0], e.clientY - this.from[1]) > 6) this.chosen = Date.now(); this.from = null; } }); this.over = h('div.ended', { hidden: true });
    this.name = h('span.cut', { style: { fontWeight: 500 } }); this.state = h('span'); this.about = h('span.quiet.cut.mono.grow.wide');
    this.box = h('div.pane', { onpointerdown: () => aim(panes.indexOf(this.id)) }, h('div.bar2', this.name, this.about, h('span.grow'), this.state, ib('more', T('More', 'Mais'), e => { const i = item(this.id); menu(e.currentTarget, [...(i ? actions(i).filter(a => a && a.icon !== 'terminal' || a === '-') : []), '-', { icon: 'plus', text: T('Larger text', 'Texto maior'), act: () => zoom(1) }, { icon: 'edit', text: T('Smaller text', 'Texto menor'), act: () => zoom(-1) }, { icon: 'moon', text: T('Dark terminal, always', 'Terminal escuro, sempre'), act: () => { keep.set('terminal-theme', keep.get('terminal-theme') === 'dark' ? null : 'dark'); paint(); } }]); })), this.place, this.over);
    this.watch = new ResizeObserver(() => this.adjust());
    this.scrollByTouch();
  }
  begin() {
    if (this.begun) return; this.begun = true;
    this.term.open(this.place); this.watch.observe(this.place); this.connect();
    document.fonts.load('13px "Roboto Mono"').then(() => { this.term.options.fontFamily += ', monospace'; this.adjust(); });
  }
  connect() {
    if (!key()) return;
    this.total = 0; this.said = 0; this.why = undefined; this.over.hidden = true; this.term.reset(); this.adjust();
    const s = this.ws = socket('/ws/terminal'); s.binaryType = 'arraybuffer';
    s.onopen = () => s.send(JSON.stringify({ key: key(), id: this.id, columns: this.term.cols, rows: this.term.rows }));
    s.onmessage = m => {
      if (typeof m.data === 'string') {
        const j = JSON.parse(m.data);
        if (j.kind) { this.again = 0; this.fixed = j.kind === 'console'; this.place.classList.toggle('scroll', this.fixed); if (!this.fixed) { this.adjust(); this.tell({ columns: this.term.cols, rows: this.term.rows }); } }
        if (j.ended !== undefined) this.why = j.ended;
        return;
      }
      const n = m.data.byteLength;
      this.term.write(new Uint8Array(m.data), () => { this.total += n; if (this.total - this.said > 200000) { this.said = this.total; this.tell({ drawn: this.total }); } });
    };
    s.onclose = e => {
      if (this.ws !== s) return;
      if (e.code === 4401) { events.dispatchEvent(new Event('out')); return; }
      if (this.why === undefined && (this.again = (this.again || 0) + 1) < 8) { this.say(T('Connecting again…', 'Conectando de novo…')); this.timer = setTimeout(() => this.connect(), Math.min(10000, 500 * 2 ** this.again)); return; }
      this.say(this.why || T('This terminal is not being shown any more.', 'Este terminal não está mais sendo mostrado.'), true);
    };
  }
  say(text, end) { this.over.hidden = false; fill(this.over, end ? null : h('div.spin', { style: { margin: 0 } }), h('p', text), end && h('div.row', button('text', T('Close the tab', 'Fechar a aba'), () => shut(this.id)), button('tone', T('Open again', 'Abrir de novo'), () => { this.again = 0; this.connect(); }, 'refresh'))); }
  adjust() { if (this.begun && !this.fixed && this.place.offsetWidth > 40 && this.place.offsetHeight > 40) this.fit.fit(); }
  tell(o) { if (this.ws?.readyState === 1) this.ws.send(JSON.stringify(o)); }
  send(bytes) { if (this.ws?.readyState === 1) for (let i = 0; i < bytes.length; i += 60000) this.ws.send(bytes.subarray(i, i + 60000)); }
  type(d) { if (control && d.length === 1) { const c = d.toUpperCase().charCodeAt(0); if (c >= 64 && c < 96) d = String.fromCharCode(c - 64); control = false; keys(); } this.send(utf8.encode(d)); }
  /** A finger moves what was written before, as the wheel does. */
  scrollByTouch() {
    let y = null, rest = 0;
    this.place.addEventListener('touchstart', e => { y = e.touches.length === 1 ? e.touches[0].clientY : null; rest = 0; }, { passive: true });
    this.place.addEventListener('touchmove', e => {
      if (y === null || this.fixed) return;
      rest += y - e.touches[0].clientY; y = e.touches[0].clientY;
      const step = this.size * 1.2, at = e.touches[0];
      while (Math.abs(rest) > step) { const d = Math.sign(rest); rest -= d * step; this.place.querySelector('.xterm-screen')?.dispatchEvent(new WheelEvent('wheel', { deltaY: d * step, deltaMode: 0, clientX: at.clientX, clientY: at.clientY, bubbles: true, cancelable: true })); }
      e.preventDefault();
    }, { passive: false });
  }
  end() { clearTimeout(this.timer); const s = this.ws; this.ws = null; s?.close(); this.watch.disconnect(); this.term.dispose(); this.box.remove(); }
}

const zoom = d => { const n = Math.max(9, Math.min(24, +(keep.get('font') || 13) + d)); keep.set('font', n); for (const s of open.values()) { s.size = n; s.term.options.fontSize = n; s.adjust(); } };
const paint = () => { for (const s of open.values()) { s.term.options.theme = isDark() ? dark : light; s.box.style.setProperty('--term', (isDark() ? dark : light).background); } };
events.addEventListener('theme', paint);

function look(id) {
  if (!open.has(id)) open.set(id, new Screen(id));
  if (!panes.includes(id)) { if (panes.length) panes[focus] = id; else panes = [id]; }
  focus = panes.indexOf(id);
}
function shut(id) {
  open.get(id)?.end(); open.delete(id);
  const at = panes.indexOf(id);
  if (at >= 0) { const next = [...open.keys()].find(x => !panes.includes(x)); if (next) panes[at] = next; else panes.splice(at, 1); }
  focus = Math.max(0, Math.min(focus, panes.length - 1));
  where(); draw();
}
const where = () => history.replaceState(null, '', '#/terminal' + (panes[focus] ? '/' + encodeURIComponent(panes[focus]) : ''));
function aim(n) { if (n < 0 || n === focus) return; focus = n; where(); mark(); }
function divide() {
  if (panes.length >= 4) { panes = [panes[focus]]; focus = 0; draw(); return; }
  const more = [...open.keys()].find(x => !panes.includes(x));
  if (!more) { if (panes.length > 1) { panes = [panes[focus]]; focus = 0; draw(); } else toast(T('Open another terminal to see two side by side.', 'Abra outro terminal para ver dois lado a lado.')); return; }
  panes.push(more); focus = panes.length - 1; where(); draw();
}

export function enter(e, id) {
  tabs = h('div.ttabs'); grid = h('div.panes'); keysBar = h('div.keys'); page = h('div.term', tabs, grid, keysBar);
  fill(e, page);
  if (id) look(id);
  keys(); draw();
}
export function leave() { document.body.classList.remove('typing'); if (grid) for (const s of open.values()) s.box.remove(); page = grid = null; }
export const closeAll = () => { for (const s of open.values()) s.end(); open.clear(); panes = []; focus = 0; };

function draw() {
  if (!grid) return;
  grid.className = 'panes n' + Math.max(1, panes.length);
  if (!panes.length) {
    const list = (now.state?.items || []).filter(i => i.kind === 'terminal');
    fill(grid, h('div.pane', { style: { overflow: 'auto' } }, h('div.empty', { style: { margin: 'auto' } }, icon('terminal'), h('p', list.length ? T('Choose a terminal, or open another one.', 'Escolha um terminal ou abra outro.') : T('No terminal yet.', 'Nenhum terminal ainda.')), h('div.col', { style: { gap: '4px', width: 'min(420px, 80vw)' } }, list.map(i => h('button.item.go', { style: { border: 0, borderRadius: '12px', minHeight: '52px' }, onclick: () => { look(i.id); where(); draw(); } }, h('span.st', { class: i.status }), h('span.grow.cut', i.name), status(i)))), button('fill', T('New terminal', 'Novo terminal'), () => newTerminal(), 'plus'))));
  } else { fill(grid, panes.map(p => open.get(p).box)); paint(); for (const p of panes) { open.get(p).begin(); open.get(p).adjust(); } if (matchMedia('(pointer: fine)').matches) open.get(panes[focus]).term.focus(); }
  mark();
}
function mark() {
  if (!tabs) return;
  fill(tabs, h('div.list', [...open.keys()].map(id => { const i = item(id); return h('div.tt', { class: panes[focus] === id ? 'on' : '' }, h('span.st', { class: i?.status || '' }), h('button.cut', { title: i?.folder, onclick: () => { look(id); where(); draw(); } }, i?.name || id), h('button.x', { 'aria-label': T('Close the tab', 'Fechar a aba'), title: T('Stop looking; it keeps running', 'Parar de ver; ele continua rodando'), onclick: () => shut(id) }, icon('x'))); })), ib('plus', T('New terminal', 'Novo terminal'), () => newTerminal()), ib('split', T('Side by side', 'Lado a lado'), divide, 'hide-s' + (panes.length > 1 ? ' on' : '')), ib('expand', T('Full screen', 'Tela cheia'), () => document.fullscreenElement ? document.exitFullscreen() : page.requestFullscreen(), 'hide-s'));
  panes.forEach((p, n) => {
    const s = open.get(p), i = item(p); s.box.classList.toggle('on', n === focus);
    s.name.textContent = i?.name || p; s.about.textContent = i ? [i.model, (i.host ? i.host + ':' : '') + i.folder].filter(Boolean).join('  ') : ''; fill(s.state, i && status(i));
  });
}
export const state = mark;

function keys() {
  if (!keysBar) return;
  const k = (t, d) => h('button', { onpointerdown: e => e.preventDefault(), onclick: () => { const s = open.get(panes[focus]); if (s) s.send(utf8.encode(d)); } }, t);
  fill(keysBar, k('Esc', '\x1b'), k('Tab', '\t'), h('button', { class: control ? 'on' : '', 'aria-pressed': String(control), onpointerdown: e => e.preventDefault(), onclick: () => { control = !control; keys(); } }, 'Ctrl'), k('↑', '\x1b[A'), k('↓', '\x1b[B'), k('←', '\x1b[D'), k('→', '\x1b[C'), k('⇧Tab', '\x1b[Z'), k('^C', '\x03'), k('Enter', '\r'), h('button', { onclick: async () => { try { open.get(panes[focus])?.term.paste(await navigator.clipboard.readText()); } catch { toast(T('The browser did not let it paste.', 'O navegador não deixou colar.')); } } }, T('Paste', 'Colar')));
}
addEventListener('focusin', e => document.body.classList.toggle('typing', !!e.target.closest?.('.xterm') && matchMedia('(pointer: coarse)').matches));
addEventListener('focusout', () => document.body.classList.remove('typing'));
