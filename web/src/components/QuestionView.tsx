import type { AnswerPayload, AttemptQuestionView } from '../api/types';

interface Props {
  question: AttemptQuestionView;
  index: number;
  answer: AnswerPayload | null;
  disabled?: boolean;
  onChange: (a: AnswerPayload) => void;
}

/**
 * Текст вопроса и вариантов выводится ТОЛЬКО как текст React (автоэкранирование).
 * dangerouslySetInnerHTML в проекте не используется — защита от XSS через содержимое вопросов (SEC-14).
 */
export function QuestionView({ question, index, answer, disabled, onChange }: Props) {
  const selected = answer?.optionIds ?? [];
  const name = `q-${question.testQuestionId}`;

  function toggle(id: string) {
    if (question.type === 'Single') onChange({ optionIds: [id], text: null });
    else onChange({ optionIds: selected.includes(id) ? selected.filter((x) => x !== id) : [...selected, id], text: null });
  }

  const done = question.type === 'Text' ? (answer?.text ?? '').trim() !== '' : selected.length > 0;
  const prompt = question.type === 'Single' ? 'Выберите один ответ:' : question.type === 'Multiple' ? 'Выберите один или несколько ответов:' : 'Ваш ответ:';

  return (
    <div className="que" id={`question-${index + 1}`} role="group" aria-label={`Вопрос ${index + 1}`}>
      <div className="info">
        <span className="no">Вопрос <span className="qno">{index + 1}</span></span>
        <div className="state">{done ? 'Ответ сохранён' : 'Ещё нет ответа'}</div>
        <div className="grade">Балл: {question.points}</div>
      </div>
      <div className="content">
        <fieldset className="formulation" disabled={disabled} style={{ margin: 0, minWidth: 0 }}>
          <p className="qtext" data-testid="question-text">{question.text}</p>
          <p className="prompt">{prompt}</p>
      {question.type === 'Text' ? (
        <input
          type="text"
          aria-label={`Ответ на вопрос ${index + 1}`}
          maxLength={2000}
          value={answer?.text ?? ''}
          onChange={(e) => onChange({ optionIds: null, text: e.target.value })}
          autoComplete="off"
        />
      ) : (
        <ul className="options">
          {question.options.map((o) => (
            <li key={o.id}>
              <label>
                <input
                  type={question.type === 'Single' ? 'radio' : 'checkbox'}
                  name={name}
                  checked={selected.includes(o.id)}
                  onChange={() => toggle(o.id)}
                />
                <span data-testid="option-text">{o.text}</span>
              </label>
            </li>
          ))}
        </ul>
      )}
        </fieldset>
      </div>
    </div>
  );
}
