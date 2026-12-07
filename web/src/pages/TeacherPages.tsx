import { useState, type FormEvent } from 'react';
import { Link, useParams } from 'react-router-dom';
import { api } from '../api/client';
import type { GroupDto, SubjectDto, QuestionDto, QuestionInput, QuestionType, ResultRow, TestDto, TestStats } from '../api/types';
import { Card, ErrorBanner, Loading } from '../components/ui';
import { SubjectPicker, loadSubject, saveSubject } from '../components/SubjectPicker';
import { errMsg, fmt, percent, toIsoFromLocal, toLocalInput, useLoad } from '../utils';

const TYPE_RU: Record<QuestionType, string> = { Single: 'Один ответ', Multiple: 'Несколько ответов', Text: 'Текстовый ответ' };
const emptyQ = (): QuestionInput => ({ type: 'Single', text: '', correctText: '', points: 1, options: [{ text: '', isCorrect: true }, { text: '', isCorrect: false }] });

export function QuestionsPage() {
  const { data, error, loading, reload } = useLoad(() => api.get<QuestionDto[]>('/api/questions'));
  const subjects = useLoad(() => api.get<SubjectDto[]>('/api/subjects'));
  const [subjectId, setSubjectIdRaw] = useState(loadSubject);
  const setSubjectId = (id: string) => { setSubjectIdRaw(id); saveSubject(id); };
  const [form, setForm] = useState<QuestionInput>(emptyQ());
  const [editing, setEditing] = useState<string | null>(null);
  const [msg, setMsg] = useState<string | null>(null);

  const shown = (data ?? []).filter((q) => !subjectId || q.subjectId === subjectId);
  const subjName = (id: string | null) => subjects.data?.find((x) => x.id === id)?.name;
  const opts = form.options ?? [];
  const setOpt = (i: number, patch: Partial<{ text: string; isCorrect: boolean }>) =>
    setForm({ ...form, options: opts.map((o, j) => (j === i ? { ...o, ...patch } : o)) });

  function changeType(type: QuestionType) {
    setForm({ ...form, type, options: type === 'Text' ? null : (opts.length ? opts : emptyQ().options),
      correctText: type === 'Text' ? form.correctText ?? '' : null });
  }

  function markCorrect(i: number, checked: boolean) {
    if (form.type === 'Single') setForm({ ...form, options: opts.map((o, j) => ({ ...o, isCorrect: j === i })) });
    else setOpt(i, { isCorrect: checked });
  }

  async function save(e: FormEvent) {
    e.preventDefault();
    if (!subjectId) { setMsg('Сначала выберите предмет или добавьте новый.'); return; }
    try {
      const body = { ...form, subjectId, correctText: form.type === 'Text' ? form.correctText : null, options: form.type === 'Text' ? null : form.options };
      if (editing) await api.put(`/api/questions/${editing}`, body); else await api.post('/api/questions', body);
      setForm(emptyQ()); setEditing(null); setMsg(null);
      await reload();
    } catch (err) { setMsg(errMsg(err)); }
  }

  function edit(q: QuestionDto) {
    setEditing(q.id);
    if (q.subjectId) setSubjectId(q.subjectId);
    setForm({ type: q.type, text: q.text, correctText: q.type === 'Text' ? q.correctText : null, points: q.points,
      options: q.type === 'Text' ? null : q.options.map((o) => ({ text: o.text, isCorrect: o.isCorrect })) });
    window.scrollTo({ top: 0 });
  }

  async function remove(q: QuestionDto) {
    if (!window.confirm('Удалить вопрос?')) return;
    try { await api.del(`/api/questions/${q.id}`); await reload(); setMsg(null); } catch (err) { setMsg(errMsg(err)); }
  }

  return (
    <>
      <Card title="Предмет">
        <SubjectPicker subjects={subjects.data} value={subjectId} onChange={setSubjectId} reload={subjects.reload} />
        {!subjectId && <p className="hint">Чтобы добавить вопрос, выберите предмет. Если его нет в списке — добавьте кнопкой «+ Новый предмет».</p>}
      </Card>
      <Card title={editing ? 'Редактирование вопроса' : 'Новый вопрос'}>
        <form onSubmit={save} className="stack">
          <div className="grid-form">
            <label>Тип
              <select value={form.type} onChange={(e) => changeType(e.target.value as QuestionType)}>
                {(Object.keys(TYPE_RU) as QuestionType[]).map((t) => <option key={t} value={t}>{TYPE_RU[t]}</option>)}
              </select>
            </label>
            <label>Баллы<input type="number" min={0.5} max={100} step={0.5} value={form.points} onChange={(e) => setForm({ ...form, points: Number(e.target.value) })} /></label>
          </div>
          <label>Текст вопроса<textarea value={form.text} onChange={(e) => setForm({ ...form, text: e.target.value })} required maxLength={4000} rows={3} /></label>
          {form.type === 'Text' ? (
            <label>Правильный ответ<input value={form.correctText ?? ''} onChange={(e) => setForm({ ...form, correctText: e.target.value })} required maxLength={1000} /></label>
          ) : (
            <div>
              <p className="hint">Отметьте правильные варианты.</p>
              {opts.map((o, i) => (
                <div className="opt-row" key={i}>
                  <input type={form.type === 'Single' ? 'radio' : 'checkbox'} name="correct" aria-label={`Вариант ${i + 1} верный`} checked={o.isCorrect} onChange={(e) => markCorrect(i, e.target.checked)} />
                  <input aria-label={`Вариант ${i + 1}`} value={o.text} onChange={(e) => setOpt(i, { text: e.target.value })} required maxLength={1000} />
                  <button type="button" className="link" disabled={opts.length <= 2} onClick={() => setForm({ ...form, options: opts.filter((_, j) => j !== i) })}>Убрать</button>
                </div>
              ))}
              <button type="button" className="secondary" disabled={opts.length >= 10} onClick={() => setForm({ ...form, options: [...opts, { text: '', isCorrect: false }] })}>+ Вариант</button>
            </div>
          )}
          <ErrorBanner message={msg} />
          <div>
            <button type="submit" disabled={!subjectId}>{editing ? 'Сохранить' : 'Добавить'}</button>{' '}
            {editing && <button type="button" className="secondary" onClick={() => { setEditing(null); setForm(emptyQ()); }}>Отмена</button>}
          </div>
        </form>
      </Card>
      <Card title={`Банк вопросов (${shown.length})`}>
        <ErrorBanner message={error} /><Loading loading={loading} />
        <table>
          <thead><tr><th>Вопрос</th><th>Предмет</th><th>Тип</th><th>Баллы</th><th /></tr></thead>
          <tbody>
            {shown.map((q) => (
              <tr key={q.id}>
                <td className="wrap">{q.corrupted ? <em className="danger">Данные повреждены (проверка целостности)</em> : q.text}</td>
                <td>{subjName(q.subjectId) ?? <span className="muted">без предмета</span>}</td>
                <td>{TYPE_RU[q.type]}</td><td>{q.points}</td>
                <td className="row-actions"><button className="link" onClick={() => edit(q)} disabled={q.corrupted}>Изменить</button><button className="link" onClick={() => remove(q)}>Удалить</button></td>
              </tr>
            ))}
          </tbody>
        </table>
      </Card>
    </>
  );
}

export function TestsPage() {
  const tests = useLoad(() => api.get<TestDto[]>('/api/tests'));
  const questions = useLoad(() => api.get<QuestionDto[]>('/api/questions'));
  const groups = useLoad(() => api.get<GroupDto[]>('/api/groups'));
  const subjects = useLoad(() => api.get<SubjectDto[]>('/api/subjects'));
  const [subjectId, setSubjectIdRaw] = useState(loadSubject);
  const setSubjectId = (id: string) => { setSubjectIdRaw(id); saveSubject(id); if (!editing) setPicked([]); };
  const [msg, setMsg] = useState<string | null>(null);
  const [f, setF] = useState({ title: '', durationMinutes: 30, maxAttempts: 1, from: '', to: '' });
  const [picked, setPicked] = useState<string[]>([]);
  const [editing, setEditing] = useState<string | null>(null);
  const emptyForm = { title: '', durationMinutes: 30, maxAttempts: 1, from: '', to: '' };

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!subjectId) { setMsg('Сначала выберите предмет или добавьте новый.'); return; }
    try {
      const body = { subjectId, title: f.title, durationMinutes: f.durationMinutes, maxAttempts: f.maxAttempts,
        availableFrom: toIsoFromLocal(f.from), availableTo: toIsoFromLocal(f.to), questionIds: picked };
      if (editing) await api.put(`/api/tests/${editing}`, body); else await api.post('/api/tests', body);
      cancelEdit(); setMsg(null);
      await tests.reload();
    } catch (err) { setMsg(errMsg(err)); }
  }

  function startEdit(t: TestDto) {
    setEditing(t.id);
    if (t.subjectId) { setSubjectIdRaw(t.subjectId); saveSubject(t.subjectId); }
    setF({ title: t.title, durationMinutes: t.durationMinutes, maxAttempts: t.maxAttempts,
      from: toLocalInput(t.availableFrom), to: toLocalInput(t.availableTo) });
    setPicked(t.questionIds);
    setMsg(null);
    window.scrollTo({ top: 0 });
  }

  function cancelEdit() { setEditing(null); setF(emptyForm); setPicked([]); }

  async function toggleGroup(t: TestDto, gid: string) {
    const ids = t.groupIds.includes(gid) ? t.groupIds.filter((x) => x !== gid) : [...t.groupIds, gid];
    try { await api.put(`/api/tests/${t.id}/assignments`, { groupIds: ids }); await tests.reload(); setMsg(null); } catch (err) { setMsg(errMsg(err)); }
  }

  async function remove(t: TestDto) {
    if (!window.confirm('Удалить тест?')) return;
    try { await api.del(`/api/tests/${t.id}`); await tests.reload(); setMsg(null); } catch (err) { setMsg(errMsg(err)); }
  }

  const valid = questions.data?.filter((q) => !q.corrupted && !!subjectId && q.subjectId === subjectId) ?? [];
  const shownTests = (tests.data ?? []).filter((t) => !subjectId || t.subjectId === subjectId);
  const subjName = (id: string | null) => subjects.data?.find((x) => x.id === id)?.name;

  return (
    <>
      <Card title="Предмет">
        <SubjectPicker subjects={subjects.data} value={subjectId} onChange={setSubjectId} reload={subjects.reload} />
        {!subjectId && <p className="hint">Выберите предмет: в тест попадают только вопросы этого предмета.</p>}
      </Card>
      <Card title={editing ? "Редактирование теста" : "Новый тест"}>
        <form className="stack" onSubmit={submit}>
          <div className="grid-form">
            <label>Название<input value={f.title} onChange={(e) => setF({ ...f, title: e.target.value })} required maxLength={200} /></label>
            <label>Длительность, мин<input type="number" min={1} max={600} value={f.durationMinutes} onChange={(e) => setF({ ...f, durationMinutes: Number(e.target.value) })} /></label>
            <label>Попыток<input type="number" min={1} max={20} value={f.maxAttempts} onChange={(e) => setF({ ...f, maxAttempts: Number(e.target.value) })} /></label>
            <label>Доступен с<input type="datetime-local" value={f.from} onChange={(e) => setF({ ...f, from: e.target.value })} required /></label>
            <label>Доступен по<input type="datetime-local" value={f.to} onChange={(e) => setF({ ...f, to: e.target.value })} required /></label>
          </div>
          <fieldset><legend>Вопросы ({picked.length})</legend>
            {valid.length === 0 && <p className="muted">{subjectId ? 'В этом предмете пока нет вопросов — добавьте их в банке вопросов.' : 'Сначала выберите предмет.'}</p>}
            <ul className="checks">
              {valid.map((q) => (
                <li key={q.id}><label>
                  <input type="checkbox" checked={picked.includes(q.id)} onChange={() => setPicked(picked.includes(q.id) ? picked.filter((x) => x !== q.id) : [...picked, q.id])} /> {q.text}
                </label></li>
              ))}
            </ul>
          </fieldset>
          <ErrorBanner message={msg} />
          <div>
            <button type="submit" disabled={picked.length === 0}>{editing ? "Сохранить изменения" : "Создать тест"}</button>{" "}
            {editing && <button type="button" className="secondary" onClick={cancelEdit}>Отмена</button>}
          </div>
        </form>
      </Card>
      <ErrorBanner message={tests.error} />
      {shownTests.map((t) => (
        <Card key={t.id} title={t.title} actions={<><Link to={`/teacher/tests/${t.id}/results`}>Результаты</Link> <button className="link" disabled={t.hasAttempts} title={t.hasAttempts ? "Есть попытки — редактирование невозможно" : "Изменить тест"} onClick={() => startEdit(t)}>Изменить</button> <button className="link" onClick={() => remove(t)}>Удалить</button></>}>
          <p className="muted">{subjName(t.subjectId) ?? 'без предмета'} · {t.durationMinutes} мин · попыток: {t.maxAttempts} · {fmt(t.availableFrom)} — {fmt(t.availableTo)} · вопросов: {t.questionIds.length}</p>
          <p><strong>Назначен группам:</strong></p>
          <ul className="checks inline">
            {groups.data?.map((g) => (
              <li key={g.id}><label><input type="checkbox" checked={t.groupIds.includes(g.id)} onChange={() => toggleGroup(t, g.id)} /> {g.name}</label></li>
            ))}
          </ul>
        </Card>
      ))}
    </>
  );
}

export function TestResultsPage() {
  const { id } = useParams();
  const rows = useLoad(() => api.get<ResultRow[]>(`/api/tests/${id}/results`), [id]);
  const stats = useLoad(() => api.get<TestStats>(`/api/tests/${id}/stats`), [id]);
  const [msg, setMsg] = useState<string | null>(null);

  async function download() {
    try {
      const blob = await api.blob(`/api/tests/${id}/export.csv`);
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url; a.download = `results-${id}.csv`; a.click();
      URL.revokeObjectURL(url);
    } catch (e) { setMsg(errMsg(e)); }
  }

  return (
    <>
      <Card title="Результаты" actions={<button onClick={download}>Экспорт в CSV</button>}>
        <ErrorBanner message={rows.error ?? msg} /><Loading loading={rows.loading} />
        <table>
          <thead><tr><th>Студент</th><th>Попытка</th><th>Завершена</th><th>Балл</th><th>Подозрительность</th><th>Целостность</th><th /></tr></thead>
          <tbody>
            {rows.data?.map((r) => (
              <tr key={r.attemptId} className={r.flagged ? 'flagged' : ''}>
                <td>{r.studentName} <span className="muted">({r.studentLogin})</span></td>
                <td>{r.number}</td><td>{fmt(r.finishedAt)}</td>
                <td>{!r.integrityOk ? '—' : r.reviewState === 'Pending' ? <span className="badge warn">ждёт проверки</span> : <>{r.score} / {r.maxScore} ({percent(r.score, r.maxScore)})</>}</td>
                <td>{r.suspicionScore}{r.flagged && <span className="badge warn" title="Превышен порог подозрительности"> проверить</span>}</td>
                <td>{r.integrityOk ? <span className="badge ok">ок</span> : <span className="badge bad">нарушена</span>}</td>
                <td><Link to={`/teacher/results/${r.attemptId}`}>Подробнее</Link></td>
              </tr>
            ))}
          </tbody>
        </table>
        {rows.data?.length === 0 && <p className="muted">Завершённых попыток пока нет.</p>}
      </Card>
      {stats.data && (
        <Card title="Статистика">
          <p>Завершённых попыток с целой подписью: <strong>{stats.data.attempts}</strong>, средний результат: <strong>{stats.data.averageScorePercent}%</strong></p>
          <table>
            <thead><tr><th>Вопрос</th><th>Верно</th><th>Доля верных</th></tr></thead>
            <tbody>
              {[...stats.data.questions].sort((a, b) => a.correctRate - b.correctRate).map((q) => (
                <tr key={q.testQuestionId}><td className="wrap">{q.text}</td><td>{q.correct} / {stats.data!.attempts}</td><td>{Math.round(q.correctRate * 100)}%</td></tr>
              ))}
            </tbody>
          </table>
          <p className="hint">Вопросы отсортированы от самых сложных.</p>
        </Card>
      )}
    </>
  );
}
