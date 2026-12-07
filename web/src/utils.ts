import { useCallback, useEffect, useRef, useState } from 'react';
import { ApiError } from './api/client';

export const fmt = (iso: string | null | undefined) =>
  iso ? new Date(iso).toLocaleString('ru-RU', { dateStyle: 'short', timeStyle: 'short' }) : '—';

export const errMsg = (e: unknown) => (e instanceof ApiError ? e.message : 'Не удалось выполнить запрос.');

/** Оставшееся время по часам сервера: клиентские часы могут идти неверно, поэтому берём смещение от serverTime. */
export function remainingMs(deadlineIso: string, serverTimeIso: string, clientAtLoad: number, now: number): number {
  const offset = new Date(serverTimeIso).getTime() - clientAtLoad;
  return new Date(deadlineIso).getTime() - (now + offset);
}

export function formatClock(ms: number): string {
  const s = Math.max(0, Math.ceil(ms / 1000));
  const mm = Math.floor(s / 60).toString().padStart(2, '0');
  const ss = (s % 60).toString().padStart(2, '0');
  return `${mm}:${ss}`;
}

export function toIsoFromLocal(value: string): string {
  return new Date(value).toISOString();
}

export function useLoad<T>(fn: () => Promise<T>, deps: unknown[] = []) {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const fnRef = useRef(fn);
  fnRef.current = fn;

  const reload = useCallback(async () => {
    setLoading(true);
    try {
      setData(await fnRef.current());
      setError(null);
    } catch (e) {
      setError(errMsg(e));
    } finally {
      setLoading(false);
    }
  }, []);

  // eslint-disable-next-line react-hooks/exhaustive-deps
  useEffect(() => { void reload(); }, deps);
  return { data, error, loading, reload, setData };
}

/** ISO (UTC) → значение для <input type="datetime-local"> в локальной зоне. */
export function toLocalInput(iso: string): string {
  const d = new Date(iso);
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`;
}

/** Человекочитаемые названия событий антисписывания. */
export const EVENT_RU: Record<string, string> = {
  blur: 'Потеря фокуса окна',
  visibility_hidden: 'Переключение вкладки / сворачивание',
  copy: 'Копирование',
  paste: 'Вставка',
  fullscreen_exit: 'Выход из полноэкранного режима',
  devtools_hint: 'Признак открытых DevTools',
  device_mismatch: 'Запрос с другого устройства',
  heartbeat: 'Контрольный сигнал',
};

/** Процент набранных баллов: 1 из 2 → 50%, 1 из 3 → 33%. */
export function percent(score: number | null | undefined, max: number | null | undefined): string {
  if (score == null || !max) return '—';
  return `${Math.round((score / max) * 1000) / 10}%`;
}
