// What every page uses: elements, words, icons, dialogs. Text always goes in as text, never as HTML: names and answers come from agents and from other people.
const paths = {
  home: 'M4 11l8-7 8 7v8a1 1 0 01-1 1h-4v-6H9v6H5a1 1 0 01-1-1z', terminal: 'M3 5h18v14H3zM7 9l3 3-3 3M13 15h4', agent: 'M6 9h12v9H6zM12 9V5M12 5h.01M9.5 13v1M14.5 13v1M3 12v3M21 12v3', chat: 'M4 5h16v11H9l-5 4z',
  usage: 'M5 20V11M12 20V4M19 20v-6', settings: 'M4 7h9M17 7h3M4 17h3M11 17h9M13 5v4M7 15v4', plus: 'M12 5v14M5 12h14', x: 'M6 6l12 12M18 6L6 18', more: 'M12 5v.01M12 5.500v-.5M12 12.200v-.4M12 19v-.5', send: 'M12 19V5M6 11l6-6 6 6',
  stop: 'M7 7h10v10H7z', split: 'M4 5h16v14H4zM12 5v14', expand: 'M9 4H4v5M15 4h5v5M9 20H4v-5M15 20h5v-5', refresh: 'M20 11a8 8 0 10-2 6M20 5v6h-6', back: 'M19 12H5M11 6l-6 6 6 6', edit: 'M4 20l1-4L16 5l3 3L8 19z', trash: 'M5 7h14M10 7V4h4v3M7 7l1 13h8l1-13',
  key: 'M14 10a4 4 0 11-4-4 4 4 0 014 4zM13 13l7 7M17 17l2-2', browser: 'M12 3a9 9 0 100 18 9 9 0 000-18zM3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18', clock: 'M12 3a9 9 0 100 18 9 9 0 000-18zM12 7v5l3 2', person: 'M12 12a4 4 0 100-8 4 4 0 000 8zM5 20c0-4 3-6 7-6s7 2 7 6', people: 'M9 11a3.5 3.5 0 100-7 3.5 3.5 0 000 7zM3 19c0-3 2.5-5 6-5s6 2 6 5M16 4.5a3.5 3.5 0 010 6.5M17.5 14c2 .5 3.5 2.300 3.500 5',
  moon: 'M19 14A8 8 0 0110 5a8 8 0 109 9z', check: 'M5 12l5 5 9-10', eye: 'M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 9a3 3 0 100 6 3 3 0 000-6z', copy: 'M9 9h11v11H9zM5 15H4V4h11v1', play: 'M8 5l11 7-11 7z', link: 'M10 14l4-4M8 11l-2 2a3.500 3.500 0 005 5l2-2M16 13l2-2a3.500 3.500 0 00-5-5l-2 2',
};
export const icon = name => { const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg'); s.setAttribute('viewBox', '0 0 24 24'); s.setAttribute('class', 'i'); s.setAttribute('aria-hidden', 'true'); const p = document.createElementNS(s.namespaceURI, 'path'); p.setAttribute('d', paths[name]); s.append(p); return s; };

/** h('div.card', { onclick }, children...) */
export function h(what, ...rest) {
  const [tag, ...classes] = what.split('.');
  const e = document.createElement(tag || 'div');
  if (classes.length) e.className = classes.join(' ');
  for (const r of rest.flat(Infinity)) {
    if (r === null || r === undefined || r === false || r === true) continue;
    if (typeof r !== 'object' || r instanceof Node) { e.append(r); continue; }
    for (const [k, v] of Object.entries(r)) {
      if (v === undefined || v === null || v === false) continue;
      if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
      else if (k === 'class') e.className += ' ' + v;
      else if (k === 'style') Object.assign(e.style, v);
      else if (k in e && k !== 'list' && k !== 'form') e[k] = v;
      else e.setAttribute(k, v === true ? '' : v);
    }
  }
  return e;
}
export const fill = (e, ...c) => { e.replaceChildren(...c.flat(Infinity).filter(x => x !== null && x !== undefined && x !== false)); return e; };

let portuguese = (navigator.language || '').toLowerCase().startsWith('pt');
export const speak = l => { portuguese = l === 'pt' || (l !== 'en' && (navigator.language || '').toLowerCase().startsWith('pt')); document.documentElement.lang = portuguese ? 'pt-BR' : 'en'; };
export const T = (en, pt) => portuguese ? pt : en;
export const lang = () => portuguese ? 'pt-BR' : 'en';

export const button = (kind, text, act, i) => h('button.b.' + kind, { type: 'button', onclick: busy(act) }, i && icon(i), text);
export const ib = (i, label, act, cls) => h('button.ib', { type: 'button', title: label, 'aria-label': label, class: cls || '', onclick: busy(act) }, icon(i));
/** A button that waits is not pressed twice, and what goes wrong is said. */
export const busy = act => async ev => { const b = ev.currentTarget; ev.stopPropagation(); if (b.disabled) return; let p; try { p = act(ev); if (p instanceof Promise) { b.disabled = true; await p; } } catch (e) { toast(e.message); } finally { b.disabled = false; } };

export function toast(text) { if (!text) return; const e = h('div.toast', String(text)); document.getElementById('toasts').append(e); setTimeout(() => e.remove(), Math.min(9000, 3500 + String(text).length * 40)); }

const over = () => document.getElementById('over');
export function dialog(title, body, foot, { wide } = {}) {
  const back = document.activeElement;
  const close = () => { s.remove(); document.removeEventListener('keydown', key); back?.focus?.(); };
  const d = h('div.dialog', { role: 'dialog', 'aria-modal': 'true', 'aria-label': title, style: wide ? { maxWidth: '760px' } : {} }, h('h1', title), h('div.body', body), h('div.foot', foot(close)));
  const s = h('div.scrim', { onpointerdown: e => { if (e.target === s) close(); } }, d);
  const key = e => {
    if (e.key === 'Escape' && !document.querySelector('.menu')) { e.stopPropagation(); close(); }
    if (e.key !== 'Tab') return;
    const all = [...d.querySelectorAll('button,input,select,textarea,a[href]')].filter(x => !x.disabled && x.offsetParent);
    const [first, last] = [all[0], all.at(-1)];
    if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); } else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
  };
  document.addEventListener('keydown', key);
  over().append(s);
  (d.querySelector('.body input:not([type=checkbox]), .body select, .body textarea') || d.querySelector('.foot button:last-child'))?.focus();
  return close;
}
export const sure = (title, text, yes, act, danger = true) => dialog(title, h('p.quiet', text), close => [button('text', T('Cancel', 'Cancelar'), close), button('fill' + (danger ? '.danger' : ''), yes, async () => { await act(); close(); })]);
export const show = (title, text) => dialog(title, h('pre.out', text), close => button('text', T('Close', 'Fechar'), close), { wide: true });

export function menu(at, items) {
  document.querySelector('.menu')?.remove();
  const close = () => { m.remove(); document.removeEventListener('pointerdown', out, true); document.removeEventListener('keydown', key, true); };
  const out = e => { if (!m.contains(e.target)) close(); };
  const key = e => { const all = [...m.querySelectorAll('button')], i = all.indexOf(document.activeElement); if (e.key === 'Escape') { e.stopPropagation(); close(); at.focus(); } else if (e.key === 'ArrowDown') { e.preventDefault(); all[(i + 1) % all.length].focus(); } else if (e.key === 'ArrowUp') { e.preventDefault(); all[(i - 1 + all.length) % all.length].focus(); } };
  const m = h('div.menu', { role: 'menu' }, items.filter(Boolean).map(i => i === '-' ? h('hr') : h('button', { role: 'menuitem', class: i.danger ? 'danger' : '', onclick: async () => { close(); try { await i.act(); } catch (e) { toast(e.message); } } }, icon(i.icon), i.text)));
  over().append(m);
  const r = at.getBoundingClientRect();
  m.style.left = Math.max(8, Math.min(r.right - m.offsetWidth, innerWidth - m.offsetWidth - 8)) + 'px';
  m.style.top = (r.bottom + m.offsetHeight + 8 > innerHeight ? Math.max(8, r.top - m.offsetHeight - 4) : r.bottom + 4) + 'px';
  m.querySelector('button')?.focus();
  document.addEventListener('pointerdown', out, true); document.addEventListener('keydown', key, true);
}

export const field = (label, control, help) => h('label.field', h('span', label), control, help && h('small', help));
export const input = (value, more) => h('input', { type: 'text', value: value ?? '', autocomplete: 'off', spellcheck: false, ...more });
export const select = (options, value, more) => { const s = h('select', more, options.map(o => { const [v, t] = Array.isArray(o) ? o : [o, o]; return h('option', { value: v }, t); })); s.value = value ?? ''; if (s.selectedIndex < 0 && options.length) { s.prepend(h('option', { value }, value)); s.value = value; } return s; };
export const suggest = (value, options, more) => { const id = 'l' + Math.random().toString(36).slice(2), l = h('datalist', { id }, options.map(o => h('option', { value: o }))); return Object.assign(h('div', h('input', { type: 'text', value: value ?? '', autocomplete: 'off', spellcheck: false, 'list': id, ...more }), l), {}); };
export const toggle = (on, change, label) => h('input.sw', { type: 'checkbox', role: 'switch', checked: !!on, 'aria-label': label, onchange: async e => { const s = e.target; try { await change(s.checked); } catch (x) { s.checked = !s.checked; toast(x.message); } } });
export const segment = (options, value, change) => { const s = h('div.seg', { role: 'group' }, options.map(([v, t]) => h('button', { type: 'button', class: v === value ? 'on' : '', 'aria-pressed': String(v === value), onclick: async e => { try { await change(v); for (const b of s.children) { b.classList.toggle('on', b === e.target); b.setAttribute('aria-pressed', String(b === e.target)); } } catch (x) { toast(x.message); } } }, t))); return s; };
export const line = (title, help, control) => h('div.set', h('div.grow', h('div', title), help && h('div.quiet', { style: { fontSize: '13px' } }, help)), control);

export const ago = when => { const s = (Date.now() - new Date(when)) / 1000; const f = new Intl.RelativeTimeFormat(lang(), { numeric: 'auto', style: 'short' }); return s < 60 ? T('now', 'agora') : s < 3600 ? f.format(-Math.floor(s / 60), 'minute') : s < 86400 ? f.format(-Math.floor(s / 3600), 'hour') : f.format(-Math.floor(s / 86400), 'day'); };
export const until = when => { const s = (new Date(when) - Date.now()) / 1000; const d = Math.floor(s / 86400), hh = Math.floor(s % 86400 / 3600), m = Math.ceil(s % 3600 / 60); return s <= 0 ? T('now', 'agora') : d ? `${d} d ${hh} h` : hh ? `${hh} h ${m} min` : `${m} min`; };
export const short = n => new Intl.NumberFormat(lang(), { notation: 'compact', maximumFractionDigits: 1 }).format(n || 0);
const num = (n, d) => new Intl.NumberFormat(lang(), { maximumFractionDigits: d }).format(n);
export const size = mb => mb >= 1024 * 1024 ? num(mb / 1048576, 1) + ' TB' : mb >= 1024 ? num(mb / 1024, mb >= 10240 ? 0 : 1) + ' GB' : mb + ' MB';
export const copy = async text => { await navigator.clipboard.writeText(text); toast(T('Copied', 'Copiado')); };
