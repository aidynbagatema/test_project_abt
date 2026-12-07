import { useState, type FormEvent } from 'react';
import { api } from '../api/client';
import type { SubjectDto } from '../api/types';
import { Card, ErrorBanner, Loading } from '../components/ui';
import { errMsg, useLoad } from '../utils';

/** Справочник предметов: общий для администратора и преподавателя. */
export function SubjectsPage() {
  const { data, error, loading, reload } = useLoad(() => api.get<SubjectDto[]>('/api/subjects'));
  const [name, setName] = useState('');
  const [msg, setMsg] = useState<string | null>(null);

  async function add(e: FormEvent) {
    e.preventDefault();
    try { await api.post('/api/subjects', { name }); setName(''); setMsg(null); await reload(); } catch (err) { setMsg(errMsg(err)); }
  }
  async function rename(s: SubjectDto) {
    const n = window.prompt('Новое название предмета', s.name);
    if (!n || n.trim() === s.name) return;
    try { await api.put(`/api/subjects/${s.id}`, { name: n }); setMsg(null); await reload(); } catch (err) { setMsg(errMsg(err)); }
  }
  async function remove(s: SubjectDto) {
    if (!window.confirm(`Удалить предмет «${s.name}»?`)) return;
    try { await api.del(`/api/subjects/${s.id}`); setMsg(null); await reload(); } catch (err) { setMsg(errMsg(err)); }
  }

  return (
    <>
      <Card title="Новый предмет">
        <form className="inline-form" onSubmit={add}>
          <input aria-label="Название предмета" value={name} onChange={(e) => setName(e.target.value)} required minLength={2} maxLength={120} placeholder="Например: Информатика" />
          <button type="submit">Добавить</button>
        </form>
        <ErrorBanner message={msg} />
      </Card>
      <Card title={`Предметы (${data?.length ?? 0})`}>
        <ErrorBanner message={error} /><Loading loading={loading} />
        <table>
          <thead><tr><th>Предмет</th><th>Вопросов</th><th>Тестов</th><th /></tr></thead>
          <tbody>
            {data?.map((s) => (
              <tr key={s.id}>
                <td>{s.name}</td><td>{s.questionCount}</td><td>{s.testCount}</td>
                <td className="row-actions">
                  <button className="link" disabled={!s.canManage} onClick={() => rename(s)}>Переименовать</button>
                  <button className="link" disabled={!s.canManage} onClick={() => remove(s)}>Удалить</button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {data?.length === 0 && <p className="muted">Предметов пока нет. Добавьте первый — и в нём можно создавать вопросы и тесты.</p>}
        <p className="hint">Переименовать или удалить предмет может его создатель или администратор. Удалить можно только пустой предмет.</p>
      </Card>
    </>
  );
}
