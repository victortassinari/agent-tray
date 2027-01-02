// Before anything is drawn, so that the page does not blink in the other theme.
(() => {
  let t = 'light';
  try { t = localStorage.getItem('theme') || 'light'; } catch { }
  document.documentElement.dataset.theme = t === 'system' ? (matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light') : t;
})();
