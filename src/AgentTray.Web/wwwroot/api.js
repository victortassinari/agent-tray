// The key of this browser goes in a header, never in a cookie nor in an address.
import { T } from '/ui.js';
const store = { get: k => { try { return localStorage.getItem(k); } catch { return null; } }, set: (k, v) => { try { v === null ? localStorage.removeItem(k) : localStorage.setItem(k, v); } catch { } } };
// By a way of SSH, which ends with its window, the key is only of this tab, and is forgotten when the way falls: its port may be of another program after that.
const tab = { get: () => { try { return sessionStorage.getItem('key'); } catch { return null; } }, set: v => { try { v === null ? sessionStorage.removeItem('key') : sessionStorage.setItem('key', v); } catch { } } };
export const key = () => tab.get() || store.get('key');
const forget = () => { tab.set(null); store.set('key', null); };
export const keep = store;
export const events = new EventTarget();
const post = (path, body) => fetch(path, { method: 'POST', headers: { 'Content-Type': 'application/json', ...(key() ? { Authorization: 'Bearer ' + key() } : {}) }, body: JSON.stringify(body), credentials: 'omit', cache: 'no-store' });

/** Asks the resident. Throws with its words when it refuses. */
export async function ask(command, more = {}) {
  let r;
  try { r = await post('/api/do', { command, ...more }); } catch { throw new Error(T('The computer did not answer.', 'O computador não respondeu.')); }
  const j = await r.json().catch(() => ({}));
  if (r.status === 401) { forget(); events.dispatchEvent(new Event('out')); throw new Error(T('Sign in again.', 'Entre de novo.')); }
  if (!j.ok) throw new Error(j.error || T('Something went wrong.', 'Algo deu errado.'));
  return j;
}
const device = () => { const a = navigator.userAgent; return `${/Edg\//.test(a) ? 'Edge' : /Firefox/.test(a) ? 'Firefox' : /Chrome/.test(a) ? 'Chrome' : /Safari/.test(a) ? 'Safari' : 'Browser'} · ${/iPhone|iPad/.test(a) ? 'iOS' : /Android/.test(a) ? 'Android' : /Windows/.test(a) ? 'Windows' : /Mac/.test(a) ? 'macOS' : 'Linux'}`; };
export async function login(code, passing) {
  const r = await post('/api/login', { command: 'web-login', text: code, id: device() });
  const j = await r.json().catch(() => ({}));
  if (!j.ok) throw new Error(j.error || T('This code is not valid.', 'Este código não vale.'));
  passing ? tab.set(j.text) : store.set('key', j.text);
}
export async function logout() { try { await post('/api/logout', { command: '' }); } finally { forget(); events.dispatchEvent(new Event('out')); } }
export const socket = path => new WebSocket(`${location.protocol === 'https:' ? 'wss' : 'ws'}://${location.host}${path}`);

/** What is now, as the computer tells it. */
export const now = { state: null, machine: {}, on: false };
let live, again = 0, timer;
export function follow() {
  clearTimeout(timer);
  live?.close();
  const s = live = socket('/ws');
  s.onopen = () => s.send(JSON.stringify({ key: key() }));
  s.onmessage = m => {
    const j = JSON.parse(m.data); again = 0;
    if (j.gone) now.on = false; else { now.on = true; if (j.state?.state) now.state = j.state.state; now.machine = j.machine; }
    events.dispatchEvent(new Event('state'));
  };
  s.onclose = e => {
    if (live !== s) return;
    if (e.code === 4401) { forget(); events.dispatchEvent(new Event('out')); return; }
    if (tab.get()) { tab.set(null); live = null; events.dispatchEvent(new Event('fell')); return; }
    now.on = false; events.dispatchEvent(new Event('state'));
    timer = setTimeout(follow, Math.min(15000, 800 * 2 ** again++));
  };
}
export const unfollow = () => { clearTimeout(timer); const s = live; live = null; s?.close(); };
addEventListener('pagehide', () => { live = null; });
addEventListener('pageshow', e => { if (e.persisted) location.reload(); });
document.addEventListener('visibilitychange', () => { if (!document.hidden && live && live.readyState > 1) { again = 0; follow(); } });
