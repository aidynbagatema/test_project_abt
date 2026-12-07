import { useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { api } from '../api/client';
import type { ResultDto, ResultQuestionView, ResultRow } from '../api/types';
import { Card, ErrorBanner, Loading } from '../components/ui';
import { EVENT_RU, errMsg, fmt, percent, useLoad } from '../utils';
import type { AttemptEventsDto } from '../api/types';

interface GradeProps { canReview: boolean; pending: boolean; grade: string; onGrade: (v: string) => void }

function QuestionResult({ q, index, g }: { q: ResultQuestionView; index: number; g: GradeProps }) {
  const waiting = q.needsReview && g.pending && q.manualPoints == null;
  return (
    <li className={`qres ${waiting ? '' : q.isCorrect ? 'right' : 'wrong'}`}>
      <p><strong>{index + 1}.</strong> <span data-testid="result-question-text">{q.text}</span>{' '}
        <span className="muted">({waiting ? `ожидает проверки, макс. ${q.points}` : `${q.earned} / ${q.points}`} б.)</span></p>
      {q.needsReview && g.canReview && (
        <label className="grade-row">Баллы за ответ (подсказка системы: {q.suggestedPoints})
          <input type="number" min={0} max={q.points} step={0.5} value={g.grade} onChange={(e) => g.onGrade(e.target.value)} aria-label={`Баллы за вопрос ${index + 1}`} />
        </label>
      )}
      {q.type === 'Text' ? (
        <p>Ваш ответ: <em>{q.textAnswer || '—'}</em>{!q.isCorrect && <> · Правильный: <strong>{q.correctText}</strong></>}</p>
      ) : (
        <ul className="options">
          {q.options.map((o) => {
            const chosen = q.selectedOptionIds.includes(o.id);
            return (
              <li key={o.id} className={o.isCorrect ? 'opt-correct' : chosen ? 'opt-wrong' : ''}>
                {chosen ? '☑' : '☐'} {o.text} {o.isCorrect && <span className="badge ok">верный</span>}
              </li>
            );
          })}
        </ul>
      )}
    </li>
  );
}

/** Общий просмотр результата попытки: студент (свой) и преподаватель (по своему тесту). */
export function ResultDetailPage({ backTo, showEvents = false }: { backTo: string; showEvents?: boolean }) {
  const { attemptId } = useParams();
  const { data, error, loading, setData } = useLoad(() => api.get<ResultDto>(`/api/results/${attemptId}`), [attemptId]);
  const [grades, setGrades] = useState<Record<string, string>>({});
  const [msg, setMsg] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const canReview = showEvents;
  const pending = data?.reviewState === 'Pending';
  const toReview = data?.questions?.filter((q) => q.needsReview) ?? [];

  const gradeOf = (q: ResultQuestionView) => grades[q.testQuestionId] ?? String(q.manualPoints ?? q.suggestedPoints);

  async function saveReview() {
    setSaving(true); setMsg(null);
    try {
      const body = { grades: toReview.map((q) => ({ testQuestionId: q.testQuestionId, points: Number(gradeOf(q)) })) };
      setData(await api.put<ResultDto>(`/api/results/${attemptId}/review`, body));
      setGrades({});
    } catch (e) { setMsg(errMsg(e)); } finally { setSaving(false); }
  }

  return (
    <Card title={data ? `Результат: ${data.testTitle}` : 'Результат'} actions={<Link to={backTo}>← Назад</Link>}>
      <ErrorBanner message={error ?? msg} /><Loading loading={loading} />
      {data && !data.integrityOk && (
        <div className="banner error" role="alert">
          Целостность результата нарушена: подпись не совпала, оценка не отображается. Событие записано в журнал аудита.
        </div>
      )}
      {data && data.integrityOk && (
        <>
          {pending ? (
            <div className="banner info">
              <strong>Тестовая часть: {data.autoScore} из {data.autoMax} ({percent(data.autoScore, data.autoMax)}).</strong>{' '}
              {canReview
                ? 'Проверьте текстовые ответы ниже и сохраните оценку — после этого студент увидит итог.'
                : 'Текстовые ответы проверяет преподаватель. Итоговая оценка появится после проверки.'}
            </div>
          ) : (
            <>
              <p className="score">{data.score} / {data.maxScore}</p>
              <p className="score-pct">{percent(data.score, data.maxScore)}{data.reviewState === 'Reviewed' && <span className="badge ok"> проверено преподавателем</span>}</p>
            </>
          )}
          <p className="muted">Студент: {data.studentLogin} · попытка №{data.number} · завершена {fmt(data.finishedAt)}</p>
          {data.flagged && <div className="banner warn">Попытка отмечена для проверки (индекс подозрительности: {data.suspicionScore}).</div>}
          <ol className="qres-list">
            {data.questions?.map((q, i) => (
              <QuestionResult key={q.testQuestionId} q={q} index={i}
                g={{ canReview, pending, grade: gradeOf(q), onGrade: (v) => setGrades({ ...grades, [q.testQuestionId]: v }) }} />
            ))}
          </ol>
          {canReview && toReview.length > 0 && (
            <div><button onClick={saveReview} disabled={saving}>{pending ? 'Сохранить оценку' : 'Обновить оценку'}</button></div>
          )}
        </>
      )}
      {showEvents && attemptId && <EventsPanel attemptId={attemptId} />}
    </Card>
  );
}

export function MyResultsPage() {
  const { data, error, loading } = useLoad(() => api.get<ResultRow[]>('/api/results'));
  return (
    <Card title="Мои результаты">
      <ErrorBanner message={error} /><Loading loading={loading} />
      <table>
        <thead><tr><th>Завершена</th><th>Попытка</th><th>Балл</th><th /></tr></thead>
        <tbody>
          {data?.map((r) => (
            <tr key={r.attemptId}>
              <td>{fmt(r.finishedAt)}</td><td>{r.number}</td>
              <td>{!r.integrityOk ? <span className="badge bad">нарушена целостность</span> : r.reviewState === 'Pending' ? <span className="badge warn">ждёт проверки преподавателя</span> : `${r.score} / ${r.maxScore} (${percent(r.score, r.maxScore)})`}</td>
              <td><Link to={`/student/results/${r.attemptId}`}>Подробнее</Link></td>
            </tr>
          ))}
        </tbody>
      </table>
      {data?.length === 0 && <p className="muted">Завершённых попыток пока нет.</p>}
    </Card>
  );
}

/** Журнал событий антисписывания — только для преподавателя. Это сигналы, а не доказательства: решение принимает человек. */
export function EventsPanel({ attemptId }: { attemptId: string }) {
  const { data, error, loading } = useLoad(() => api.get<AttemptEventsDto>(`/api/results/${attemptId}/events`), [attemptId]);
  return (
    <section className="events" aria-label="События антисписывания">
      <h3>События антисписывания</h3>
      <ErrorBanner message={error} /><Loading loading={loading} />
      {data && (
        <>
          <p>
            Индекс подозрительности: <strong>{data.suspicionScore}</strong>
            {data.flagged ? <span className="badge warn"> отмечена для проверки</span> : <span className="badge ok"> порог не превышен</span>}
            <span className="muted"> · контрольных сигналов клиента: {data.heartbeats}</span>
          </p>
          {data.events.length === 0 ? (
            <p className="muted">Подозрительных событий не зафиксировано.</p>
          ) : (
            <>
              <ul className="event-counts">
                {Object.entries(data.counts).map(([t, n]) => <li key={t}>{EVENT_RU[t] ?? t}: <strong>{n}</strong></li>)}
              </ul>
              <table>
                <thead><tr><th>Время</th><th>Событие</th><th>Детали</th></tr></thead>
                <tbody>
                  {data.events.map((e, i) => (
                    <tr key={i}><td>{new Date(e.at).toLocaleTimeString('ru-RU')}</td><td>{EVENT_RU[e.type] ?? e.type}</td><td className="wrap">{e.details}</td></tr>
                  ))}
                </tbody>
              </table>
            </>
          )}
          <p className="hint">Нет событий ещё не значит «не списывал»; наличие событий — не доказательство. Возможны ложные срабатывания.</p>
        </>
      )}
    </section>
  );
}
