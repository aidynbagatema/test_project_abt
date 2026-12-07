import { useCallback, useEffect, useRef, useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { api, ApiError, getDeviceId } from '../api/client';
import type { AnswerPayload, AttemptView, MyTestDto } from '../api/types';
import { Card, ErrorBanner, Loading } from '../components/ui';
import { QuestionView } from '../components/QuestionView';
import { AttemptGuard } from '../guard/attemptGuard';
import { errMsg, fmt, formatClock, remainingMs, useLoad } from '../utils';

export function MyTestsPage() {
  const nav = useNavigate();
  const { data, error, loading } = useLoad(() => api.get<MyTestDto[]>('/api/my/tests'));
  const [msg, setMsg] = useState<string | null>(null);

  async function open(t: MyTestDto) {
    setMsg(null);
    try {
      const id = t.activeAttemptId
        ?? (await api.post<AttemptView>(`/api/tests/${t.id}/attempts`, { deviceId: getDeviceId() })).id;
      nav(`/student/attempt/${id}`);
    } catch (e) {
      setMsg(errMsg(e));
    }
  }

  return (
    <Card title="Мои тесты">
      <ErrorBanner message={error ?? msg} /><Loading loading={loading} />
      <table>
        <thead><tr><th>Предмет</th><th>Тест</th><th>Доступен</th><th>Время</th><th>Попытки</th><th /></tr></thead>
        <tbody>
          {data?.map((t) => {
            const left = t.maxAttempts - t.attemptsUsed;
            const canStart = t.isAvailableNow && (t.activeAttemptId !== null || left > 0);
            return (
              <tr key={t.id}>
                <td>{t.subjectName ?? <span className="muted">—</span>}</td>
                <td>{t.title}</td>
                <td>{fmt(t.availableFrom)} — {fmt(t.availableTo)}</td>
                <td>{t.durationMinutes} мин</td>
                <td>{t.attemptsUsed} / {t.maxAttempts}</td>
                <td>
                  <button disabled={!canStart} onClick={() => open(t)}>{t.activeAttemptId ? 'Продолжить' : 'Начать'}</button>
                  {!t.isAvailableNow && <span className="muted"> вне окна доступа</span>}
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
      {data?.length === 0 && <p className="muted">Вам пока не назначено ни одного теста.</p>}
      <p className="hint">Во время теста копирование текста запрещено. Переключение вкладок, потеря фокуса, попытки копирования и вставка фиксируются и видны преподавателю.</p>
    </Card>
  );
}

type SaveState = 'idle' | 'saving' | 'saved' | 'error';

export function AttemptPage() {
  const { id } = useParams();
  const nav = useNavigate();
  const [attempt, setAttempt] = useState<AttemptView | null>(null);
  const [answers, setAnswers] = useState<Record<string, AnswerPayload>>({});
  const [fatal, setFatal] = useState<string | null>(null);
  const [remaining, setRemaining] = useState(Number.POSITIVE_INFINITY);
  const [save, setSave] = useState<SaveState>('idle');
  const loadedAt = useRef(Date.now());
  const finishing = useRef(false);
  const debounce = useRef<Record<string, ReturnType<typeof setTimeout>>>({});
  const latest = useRef<Record<string, AnswerPayload>>({});

  const goResult = useCallback(async () => {
    nav(`/student/results/${id}`, { replace: true });
  }, [id, nav]);

  // загрузка (в том числе восстановление после перезагрузки страницы)
  useEffect(() => {
    let alive = true;
    api.get<AttemptView>(`/api/attempts/${id}`).then((a) => {
      if (!alive) return;
      if (a.status === 'Finished') { void goResult(); return; }
      loadedAt.current = Date.now();
      setAttempt(a);
      const init: Record<string, AnswerPayload> = {};
      a.questions.forEach((q) => { if (q.answer) init[q.testQuestionId] = q.answer; });
      latest.current = init;
      setAnswers(init);
    }).catch((e) => alive && setFatal(e instanceof ApiError && e.status === 403
      ? 'Эта попытка начата на другом устройстве или в другой вкладке. Продолжить её можно только там.'
      : errMsg(e)));
    return () => { alive = false; };
  }, [id, goResult]);

  const sendAnswer = useCallback(async (tqId: string, a: AnswerPayload) => {
    setSave('saving');
    try {
      await api.put(`/api/attempts/${id}/answers/${tqId}`, a);
      setSave('saved');
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) { await goResult(); return; } // время вышло — сервер уже завершил
      setSave('error');
    }
  }, [id, goResult]);

  const finish = useCallback(async () => {
    if (finishing.current) return;
    finishing.current = true;
    Object.values(debounce.current).forEach(clearTimeout);
    try {
      // сохраняем последние (возможно, ещё не отправленные) ответы перед завершением
      await Promise.allSettled(Object.entries(latest.current).map(([k, v]) => api.put(`/api/attempts/${id}/answers/${k}`, v)));
      await api.post(`/api/attempts/${id}/finish`);
    } catch (e) {
      finishing.current = false;
      if (!(e instanceof ApiError && e.status === 409)) { setFatal(errMsg(e)); return; }
    }
    await goResult();
  }, [id, goResult]);

  // антисписывание: события браузера → сервер
  useEffect(() => {
    if (!attempt) return;
    const guard = new AttemptGuard((type) => api.post(`/api/attempts/${attempt.id}/events`, { type }));
    guard.start();
    return () => guard.stop();
  }, [attempt]);

  // таймер по часам сервера
  useEffect(() => {
    if (!attempt) return;
    const tick = () => {
      const left = remainingMs(attempt.deadline, attempt.serverTime, loadedAt.current, Date.now());
      setRemaining(left);
      if (left <= 0) void finish();
    };
    tick();
    const h = setInterval(tick, 500);
    return () => clearInterval(h);
  }, [attempt, finish]);

  useEffect(() => () => { Object.values(debounce.current).forEach(clearTimeout); }, []);

  function change(tqId: string, isText: boolean, a: AnswerPayload) {
    latest.current = { ...latest.current, [tqId]: a };
    setAnswers(latest.current);
    clearTimeout(debounce.current[tqId]);
    if (isText) debounce.current[tqId] = setTimeout(() => void sendAnswer(tqId, a), 600);
    else void sendAnswer(tqId, a);
  }

  if (fatal) return <Card title="Тест"><ErrorBanner message={fatal} /><button onClick={() => nav('/student/tests')}>К списку тестов</button></Card>;
  if (!attempt) return <p className="muted pad">Загрузка…</p>;

  const answered = attempt.questions.filter((q) => {
    const a = answers[q.testQuestionId];
    return a && ((a.optionIds?.length ?? 0) > 0 || (a.text ?? '').trim() !== '');
  }).length;

  return (
    <div className="attempt">
      <h1 className="attempt-title">{attempt.title}</h1>
      <div className="attempt-main">
        {save === 'error' && <div className="banner error" role="alert">Ответ не сохранён. Проверьте соединение — изменение будет отправлено при следующем действии.</div>}
        {attempt.questions.map((q, i) => (
          <QuestionView key={q.testQuestionId} question={q} index={i} answer={answers[q.testQuestionId] ?? null}
            onChange={(a) => change(q.testQuestionId, q.type === 'Text', a)} />
        ))}
        <div className="attempt-actions">
          <button onClick={() => { if (window.confirm('Завершить тест? Изменить ответы после этого будет нельзя.')) void finish(); }}>Завершить тест</button>
        </div>
      </div>
      <aside className="qnav" aria-label="Навигация по тесту">
        <h3>Навигация по тесту</h3>
        <div className="qnav-body">
          <div className="qnav-grid">
            {attempt.questions.map((q, i) => {
              const a = answers[q.testQuestionId];
              const ok = !!a && ((a.optionIds?.length ?? 0) > 0 || (a.text ?? '').trim() !== '');
              return <a key={q.testQuestionId} href={`#question-${i + 1}`} className={ok ? 'answered' : ''} aria-label={`Перейти к вопросу ${i + 1}`}>{i + 1}</a>;
            })}
          </div>
          <div>
            <div className="timer-label">Осталось времени</div>
            <span className={`timer ${remaining < 60_000 ? 'low' : ''}`} role="timer" aria-label="Оставшееся время">{formatClock(remaining)}</span>
          </div>
          <span className="muted">Отвечено: {answered} / {attempt.questions.length}</span>
          <span className="muted" aria-live="polite">
            {save === 'saving' ? 'Сохранение…' : save === 'saved' ? 'Сохранено' : save === 'error' ? 'Ошибка сохранения!' : ''}
          </span>
        </div>
      </aside>
    </div>
  );
}
