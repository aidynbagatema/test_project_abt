export type Mode = 'light' | 'dark';
const KEY = 'ts-mode';

export function getMode(): Mode {
  try {
    const v = localStorage.getItem(KEY);
    if (v === 'light' || v === 'dark') return v;
  } catch { /* ignore */ }
  return typeof window !== 'undefined' && window.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
}

export function applyMode(m: Mode) {
  document.documentElement.dataset.mode = m;
  try { localStorage.setItem(KEY, m); } catch { /* ignore */ }
}
