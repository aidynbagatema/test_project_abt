import { useState } from 'react';
import { applyMode, getMode, type Mode } from '../theme';

export function ThemeToggle() {
  const [mode, setMode] = useState<Mode>(getMode);
  const next: Mode = mode === 'dark' ? 'light' : 'dark';
  return (
    <button type="button" className="theme-switch" onClick={() => { applyMode(next); setMode(next); }}
      aria-label={next === 'dark' ? 'Включить тёмную тему' : 'Включить светлую тему'}>
      {mode === 'dark' ? '☀ Светлая' : '🌙 Тёмная'}
    </button>
  );
}
