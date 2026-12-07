import { useState, type FormEvent } from 'react';
import { api } from '../api/client';
import type { AuditPage, ChainReport, GroupDto, Role, UserDto } from '../api/types';
import { Card, ErrorBanner, Loading } from '../components/ui';
import { errMsg, fmt, useLoad } from '../utils';
import { useAuth } from '../auth/AuthContext';

const ROLE_RU: Record<Role, string> = { Admin: 'Администратор', Teacher: 'Преподаватель', Student: 'Студент' };

export function UsersPage() {
  const { user: me } = useAuth();
  const { data, error, loading, reload } = useLoad(() => api.get<UserDto[]>('/api/users'));
  const [msg, setMsg] = useState<string | null>(null);
  const groups = useLoad(() => api.get<GroupDto[]>('/api/groups'));
  const [form, setForm] = useState({ login: '', fullName: '', role: 'Student' as Role, password: '' });
  // '' — без группы, NEW — создать новую группу, иначе id существующей
  const [groupId, setGroupId] = useState('');
  const [newGroup, setNewGroup] = useState('');

  const ROLE_ORDER: Record<Role, number> = { Admin: 0, Teacher: 1, Student: 2 };
  const sorted = data ? [...data].sort((a, b) => ROLE_ORDER[a.role] - ROLE_ORDER[b.role] || a.login.localeCompare(b.login)) : undefined;
  const groupOf = (uid: string) => groups.data?.find((g) => g.memberIds.includes(uid))?.name ?? '—';

  async function act(fn: () => Promise<unknown>, ok?: string) {
    setMsg(null);
    try { await fn(); await reload(); await groups.reload(); if (ok) setMsg(ok); } catch (e) { setMsg(errMsg(e)); }
  }

  async function create(e: FormEvent) {
    e.preventDefault();
    await act(async () => {
      const created = await api.post<UserDto>('/api/users', form);
      if (form.role === 'Student' && groupId) {
        let target = groups.data?.find((g) => g.id === groupId);
        if (groupId === 'NEW') target = await api.post<GroupDto>('/api/groups', { name: newGroup });
        if (target) await api.put(`/api/groups/${target.id}/members`, { userIds: [...target.memberIds, created.id] });
      }
      setForm({ login: '', fullName: '', role: 'Student', password: '' });
      setGroupId(''); setNewGroup('');
    }, 'Пользователь создан.');
  }

  async function reset(u: UserDto) {
    const pw = window.prompt(`Новый пароль для ${u.login} (не менее 10 символов, 3 вида символов):`);
    if (pw) await act(() => api.post(`/api/users/${u.id}/reset-password`, { newPassword: pw }), 'Пароль изменён, сессии пользователя завершены.');
  }

  return (
    <>
      <Card title="Новый пользователь">
        <form className="grid-form" onSubmit={create}>
          <label>Логин<input value={form.login} onChange={(e) => setForm({ ...form, login: e.target.value })} required minLength={3} maxLength={64} /></label>
          <label>ФИО<input value={form.fullName} onChange={(e) => setForm({ ...form, fullName: e.target.value })} required maxLength={128} /></label>
          <label>Роль
            <select value={form.role} onChange={(e) => setForm({ ...form, role: e.target.value as Role })}>
              {(Object.keys(ROLE_RU) as Role[]).map((r) => <option key={r} value={r}>{ROLE_RU[r]}</option>)}
            </select>
          </label>
          {form.role === 'Student' && (
            <label>Группа
              <select value={groupId} onChange={(e) => setGroupId(e.target.value)}>
                <option value="">Пусто</option>
                {groups.data?.map((g) => <option key={g.id} value={g.id}>{g.name}</option>)}
                <option value="NEW">+ Создать новую группу…</option>
              </select>
            </label>
          )}
          {form.role === 'Student' && groupId === 'NEW' && (
            <label>Название новой группы<input value={newGroup} onChange={(e) => setNewGroup(e.target.value)} required maxLength={64} /></label>
          )}
          <label>Пароль<input type="password" value={form.password} onChange={(e) => setForm({ ...form, password: e.target.value })} required autoComplete="new-password" /></label>
          <p className="hint">Пароль: не менее 10 символов, минимум 3 вида из: строчные, прописные, цифры, спецсимволы.</p>
          <button type="submit">Создать</button>
        </form>
        {msg && <div className="banner info" role="status">{msg}</div>}
      </Card>
      <Card title="Пользователи">
        <ErrorBanner message={error} /><Loading loading={loading} />
        <table>
          <thead><tr><th>Логин</th><th>ФИО</th><th>Роль</th><th>Группа</th><th>Статус</th><th /></tr></thead>
          <tbody>
            {sorted?.map((u) => (
              <tr key={u.id}>
                <td>{u.login}</td><td>{u.fullName}</td><td>{ROLE_RU[u.role]}</td>
                <td>{u.role === 'Student' ? groupOf(u.id) : '—'}</td>
                <td>{u.isActive ? 'активен' : 'заблокирован'}</td>
                <td className="row-actions">
                  <button className="link" disabled={u.id === me?.id}
                    onClick={() => act(() => api.put(`/api/users/${u.id}`, { isActive: !u.isActive }))}>
                    {u.isActive ? 'Заблокировать' : 'Разблокировать'}
                  </button>
                  <button className="link" onClick={() => reset(u)}>Сбросить пароль</button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </Card>
    </>
  );
}

export function GroupsPage() {
  const groups = useLoad(() => api.get<GroupDto[]>('/api/groups'));
  const users = useLoad(() => api.get<UserDto[]>('/api/users'));
  const [name, setName] = useState('');
  const [msg, setMsg] = useState<string | null>(null);
  const students = users.data?.filter((u) => u.role === 'Student') ?? [];

  async function create(e: FormEvent) {
    e.preventDefault();
    try { await api.post('/api/groups', { name }); setName(''); await groups.reload(); setMsg(null); } catch (err) { setMsg(errMsg(err)); }
  }

  async function toggle(g: GroupDto, userId: string) {
    const ids = g.memberIds.includes(userId) ? g.memberIds.filter((x) => x !== userId) : [...g.memberIds, userId];
    try { await api.put(`/api/groups/${g.id}/members`, { userIds: ids }); await groups.reload(); setMsg(null); } catch (err) { setMsg(errMsg(err)); }
  }

  return (
    <>
      <Card title="Новая группа">
        <form className="inline-form" onSubmit={create}>
          <input aria-label="Название группы" value={name} onChange={(e) => setName(e.target.value)} required maxLength={64} placeholder="Название" />
          <button type="submit">Создать</button>
        </form>
        <ErrorBanner message={msg ?? groups.error} />
      </Card>
      {groups.data?.map((g) => (
        <Card key={g.id} title={`${g.name} (${g.memberIds.length})`}>
          {students.length === 0 && <p className="muted">Нет студентов. Создайте их на вкладке «Пользователи».</p>}
          <ul className="checks">
            {students.map((s) => (
              <li key={s.id}>
                <label><input type="checkbox" checked={g.memberIds.includes(s.id)} onChange={() => toggle(g, s.id)} /> {s.fullName} <span className="muted">({s.login})</span></label>
              </li>
            ))}
          </ul>
        </Card>
      ))}
    </>
  );
}

const PAGE = 50;

export function AuditPageView() {
  const [skip, setSkip] = useState(0);
  const { data, error, loading } = useLoad(() => api.get<AuditPage>(`/api/audit?skip=${skip}&take=${PAGE}`), [skip]);
  const [report, setReport] = useState<ChainReport | null>(null);
  const [note, setNote] = useState<string | null>(null);

  async function verify() {
    setNote(null);
    try { setReport(await api.get<ChainReport>('/api/audit/verify')); } catch (e) { setNote(errMsg(e)); }
  }

  async function backup() {
    try { const r = await api.post<{ file: string }>('/api/admin/backup'); setNote(`Резервная копия создана: ${r.file}`); } catch (e) { setNote(errMsg(e)); }
  }

  return (
    <Card title="Журнал аудита" actions={<><button onClick={verify}>Проверить целостность</button> <button className="secondary" onClick={backup}>Резервная копия БД</button></>}>
      {report && (
        <div className={`banner ${report.isValid ? 'ok' : 'error'}`} role="status">
          {report.isValid
            ? `Цепочка цела. Проверено записей: ${report.checked}.`
            : `Цепочка нарушена! Первая повреждённая запись: №${report.firstBrokenId}. ${report.reason ?? ''}`}
        </div>
      )}
      {note && <div className="banner info" role="status">{note}</div>}
      <ErrorBanner message={error} /><Loading loading={loading} />
      <table>
        <thead><tr><th>№</th><th>Время</th><th>Действие</th><th>Детали</th><th>IP</th></tr></thead>
        <tbody>
          {data?.items.map((a) => (
            <tr key={a.id} className={report && !report.isValid && report.firstBrokenId === a.id ? 'broken' : ''}>
              <td>{a.id}</td><td>{fmt(a.at)}</td><td>{a.action}</td><td className="wrap">{a.details}</td><td>{a.ip}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <div className="pager">
        <button className="secondary" disabled={skip === 0} onClick={() => setSkip(Math.max(0, skip - PAGE))}>← Новее</button>
        <span className="muted">{data ? `${skip + 1}–${Math.min(skip + PAGE, data.total)} из ${data.total}` : ''}</span>
        <button className="secondary" disabled={!data || skip + PAGE >= data.total} onClick={() => setSkip(skip + PAGE)}>Старше →</button>
      </div>
    </Card>
  );
}
