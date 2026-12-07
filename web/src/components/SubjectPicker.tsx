import { useState, type FormEvent } from 'react';
import { api } from '../api/client';
import type { SubjectDto } from '../api/types';
import { errMsg } from '../utils';
import { ErrorBanner } from './ui';

const KEY = 'ts-subject';

/** Выбранный предмет запоминается между страницами «Банк вопросов» и «Тесты». '' — все предметы. */
export function loadSubject(): string {
  try { return localStorage.getItem(KEY) ?? ''; } catch { return ''; }
}
export function saveSubject(id: string) {
  try { localStorage.setItem(KEY, id); } catch { /* ignore */ }
}

interface Props {
  subjects: SubjectDto[] | null;
  value: string;
  onChange: (id: string) => void;
  reload: () => Promise<unknown> | void;
  allowAll?: boolean;
}

/** Выбор предмета; если нужного нет — его можно сразу добавить (преподаватель или администратор). */
export function SubjectPicker({ subjects, value, onChange, reload, allowAll = true }: Props) {
  const [adding, setAdding] = useState(false);
  const [name, setName] = useState('');
  const [err, setErr] = useState<string | null>(null);

  async function add(e: FormEvent) {
    e.preventDefault();
    try {
      const s = await api.post<SubjectDto>('/api/subjects', { name });
      await reload();
      onChange(s.id);
      setName(''); setAdding(false); setErr(null);
    } catch (e2) { setErr(errMsg(e2)); }
  }

  return (
    <div className="stack">
      <div className="subject-row">
        <label>Предмет
          <select value={value} onChange={(e) => onChange(e.target.value)}>
            {allowAll && <option value="">Все предметы</option>}
            {!allowAll && <option value="">— выберите предмет —</option>}
            {subjects?.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </select>
        </label>
        {!adding && <button type="button" className="secondary" onClick={() => setAdding(true)}>+ Новый предмет</button>}
      </div>
      {adding && (
        <form className="subject-row" onSubmit={add}>
          <label>Название нового предмета
            <input value={name} onChange={(e) => setName(e.target.value)} autoFocus required minLength={2} maxLength={120} placeholder="Например: Математика" />
          </label>
          <div><button type="submit">Добавить</button>{' '}
            <button type="button" className="secondary" onClick={() => { setAdding(false); setErr(null); }}>Отмена</button></div>
        </form>
      )}
      <ErrorBanner message={err} />
    </div>
  );
}
