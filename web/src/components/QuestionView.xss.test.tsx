import { render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { vi } from 'vitest';
import { QuestionView } from './QuestionView';
import type { AttemptQuestionView, ResultDto } from '../api/types';

const PAYLOADS = [
  '<script>alert(1)</script>',
  '<img src=x onerror=alert(1)>',
  '<svg onload=alert(1)>',
  '"><iframe src="javascript:alert(1)"></iframe>',
];

// SEC-14: вредоносная разметка в вопросах и вариантах отображается как обычный текст
describe('QuestionView XSS (SEC-14)', () => {
  it.each(PAYLOADS)('выводит %s как текст и не создаёт DOM-элементов', (payload) => {
    const q: AttemptQuestionView = {
      testQuestionId: 'tq1', type: 'Single', text: payload, points: 1, answer: null,
      options: [{ id: 'o1', text: payload }, { id: 'o2', text: 'нормальный' }],
    };
    const { container } = render(<QuestionView question={q} index={0} answer={null} onChange={() => {}} />);

    expect(screen.getByTestId('question-text').textContent).toBe(payload);
    expect(screen.getAllByTestId('option-text')[0].textContent).toBe(payload);
    expect(container.querySelector('script, img, svg, iframe')).toBeNull();
    expect(container.innerHTML).not.toMatch(/<(script|img|svg|iframe)\b/i);
    expect(container.innerHTML).toContain('&lt;'); // угловые скобки экранированы
  });

  it('обработчик onerror не срабатывает', () => {
    const spy = vi.fn();
    (window as unknown as { alert: typeof spy }).alert = spy;
    const q: AttemptQuestionView = { testQuestionId: 't', type: 'Text', text: '<img src=x onerror=alert(1)>', points: 1, options: [], answer: null };
    render(<QuestionView question={q} index={0} answer={{ optionIds: null, text: '<script>alert(2)</script>' }} onChange={() => {}} />);
    expect(spy).not.toHaveBeenCalled();
    // введённый ответ — это значение поля, а не разметка
    expect(screen.getByLabelText('Ответ на вопрос 1')).toHaveValue('<script>alert(2)</script>');
  });

  it('в исходниках интерфейса не используется dangerouslySetInnerHTML', async () => {
    const files = import.meta.glob('../**/*.tsx', { query: '?raw', import: 'default', eager: true }) as Record<string, string>;
    const offenders = Object.entries(files)
      .filter(([name]) => !name.endsWith('.test.tsx'))
      .filter(([, src]) => /dangerouslySetInnerHTMLs*=/.test(src) || /\.innerHTML\s*=/.test(src))
      .map(([name]) => name);
    expect(offenders).toEqual([]);
  });
});

describe('Результат: текст вопроса экранируется', () => {
  it('ResultDetailPage выводит разметку как текст', async () => {
    vi.resetModules();
    vi.doMock('../api/client', async (orig) => {
      const real = await orig<typeof import('../api/client')>();
      const dto: ResultDto = {
        attemptId: 'a', testId: 't', testTitle: '<b>Тест</b>', studentId: 's', studentLogin: '<i>x</i>', number: 1,
        finishedAt: null, integrityOk: true, score: 0, maxScore: 1, suspicionScore: 0, flagged: false,
        questions: [{ testQuestionId: 'q', type: 'Text', text: '<img src=x onerror=alert(1)>', points: 1, earned: 0, isCorrect: false,
          selectedOptionIds: [], textAnswer: '<script>1</script>', options: [], correctText: '<u>ответ</u>', needsReview: false, manualPoints: null, suggestedPoints: 0 }],
        reviewState: 'None', autoScore: null, autoMax: null,
      };
      return { ...real, api: { get: vi.fn().mockResolvedValue(dto) } };
    });
    const { ResultDetailPage } = await import('../pages/ResultPages');
    const { container, findByTestId } = render(
      <MemoryRouter initialEntries={['/r/a']}>
        <Routes><Route path="/r/:attemptId" element={<ResultDetailPage backTo="/" />} /></Routes>
      </MemoryRouter>,
    );
    expect((await findByTestId('result-question-text')).textContent).toBe('<img src=x onerror=alert(1)>');
    expect(container.querySelector('img, script, b, i, u')).toBeNull();
    vi.doUnmock('../api/client');
  });
});
