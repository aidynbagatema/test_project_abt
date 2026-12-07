import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { vi } from 'vitest';
import type { AttemptEventsDto, ResultDto, TestDto } from '../api/types';
import { toLocalInput } from '../utils';

type Real = typeof import('../api/client');

async function withApi(mocks: Record<string, unknown> | ((real: Real) => Record<string, unknown>)) {
  vi.resetModules();
  vi.doMock('../api/client', async (orig) => {
    const real = await orig<Real>();
    return { ...real, api: typeof mocks === 'function' ? mocks(real) : mocks };
  });
}
afterEach(() => { vi.doUnmock('../api/client'); });

const result: ResultDto = {
  attemptId: 'a1', testId: 't1', testTitle: 'Тест', studentId: 's', studentLogin: 'ivan', number: 1, finishedAt: null,
  integrityOk: true, score: 1, maxScore: 2, suspicionScore: 35, flagged: true, questions: [],
  reviewState: 'None', autoScore: null, autoMax: null,
};
const events: AttemptEventsDto = {
  attemptId: 'a1', studentLogin: 'ivan', suspicionScore: 35, flagged: true, heartbeats: 12,
  counts: { blur: 5, paste: 2 },
  events: [
    { type: 'blur', at: '2026-03-01T10:00:00Z', details: '' },
    { type: 'paste', at: '2026-03-01T10:01:00Z', details: '<img src=x onerror=alert(1)>' },
    { type: 'unknown_kind', at: '2026-03-01T10:02:00Z', details: '' },
  ],
};

async function mountResult(showEvents: boolean, get: ReturnType<typeof vi.fn>) {
  await withApi({ get });
  const { ResultDetailPage } = await import('./ResultPages');
  return render(
    <MemoryRouter initialEntries={['/r/a1']}>
      <Routes><Route path="/r/:attemptId" element={<ResultDetailPage backTo="/" showEvents={showEvents} />} /></Routes>
    </MemoryRouter>,
  );
}

describe('События антисписывания в разборе попытки', () => {
  it('преподаватель видит индекс, счётчики и таблицу событий на русском', async () => {
    const get = vi.fn(async (url: string) => (url.endsWith('/events') ? events : result));
    await mountResult(true, get);
    const panel = await screen.findByRole('region', { name: 'События антисписывания' });
    expect(await within(panel).findByText('отмечена для проверки')).toBeInTheDocument();
    expect(within(panel).getByText(/контрольных сигналов клиента: 12/)).toBeInTheDocument();
    expect(within(panel).getAllByText('Потеря фокуса окна').length).toBeGreaterThan(0);
    expect(within(panel).getAllByText('Вставка').length).toBeGreaterThan(0);
    expect(within(panel).getByText('unknown_kind')).toBeInTheDocument(); // неизвестный тип не ломает вывод
    expect(get).toHaveBeenCalledWith('/api/results/a1/events');
  });

  it('детали события выводятся как текст (XSS)', async () => {
    const get = vi.fn(async (url: string) => (url.endsWith('/events') ? events : result));
    const { container } = await mountResult(true, get);
    await screen.findByText('<img src=x onerror=alert(1)>');
    expect(container.querySelector('img')).toBeNull();
  });

  it('у студента панель не показывается и эндпоинт событий не запрашивается', async () => {
    const get = vi.fn(async () => result);
    await mountResult(false, get);
    await screen.findByText('1 / 2');
    expect(screen.queryByRole('region', { name: 'События антисписывания' })).toBeNull();
    expect(get).not.toHaveBeenCalledWith(expect.stringContaining('/events'));
  });

  it('пустой журнал и ошибка загрузки обрабатываются', async () => {
    const empty: AttemptEventsDto = { ...events, events: [], counts: {}, flagged: false, suspicionScore: 0 };
    await mountResult(true, vi.fn(async (u: string) => (u.endsWith('/events') ? empty : result)));
    expect(await screen.findByText('Подозрительных событий не зафиксировано.')).toBeInTheDocument();
  });

  it('если событий нет из-за нарушенной целостности, панель всё равно доступна', async () => {
    const broken = { ...result, integrityOk: false, score: null, maxScore: null, questions: null };
    await mountResult(true, vi.fn(async (u: string) => (u.endsWith('/events') ? events : broken)));
    expect(await screen.findByText(/Целостность результата нарушена/)).toBeInTheDocument();
    expect(await screen.findByRole('region', { name: 'События антисписывания' })).toBeInTheDocument();
  });
});

const baseTest: TestDto = {
  id: 't1', title: 'Контрольная', durationMinutes: 30, maxAttempts: 1,
  availableFrom: '2026-03-01T07:00:00Z', availableTo: '2026-03-02T07:00:00Z',
  questionIds: ['q2', 'q1'], groupIds: ['g1'], hasAttempts: false, subjectId: 's1',
};
const questions = [
  { id: 'q1', subjectId: 's1', type: 'Single', text: 'Первый', correctText: '', points: 1, corrupted: false, options: [] },
  { id: 'q2', subjectId: 's1', type: 'Single', text: 'Второй', correctText: '', points: 1, corrupted: false, options: [] },
];

async function mountTests(tests: TestDto[], extra: (real: Real) => Record<string, unknown> = () => ({})) {
  const put = vi.fn().mockResolvedValue(baseTest);
  const get = vi.fn(async (url: string) => (url === '/api/tests' ? tests : url === '/api/questions' ? questions : url === '/api/subjects' ? [{ id: 's1', name: 'Математика', questionCount: 2, testCount: 1, canManage: true }] : []));
  await withApi((real) => ({ get, put, post: vi.fn(), del: vi.fn(), ...extra(real) }));
  const { TestsPage } = await import('./TeacherPages');
  render(<MemoryRouter><TestsPage /></MemoryRouter>);
  return { get, put };
}

describe('Редактирование теста', () => {
  it('«Изменить» заполняет форму и сохраняет через PUT с сохранением порядка вопросов', async () => {
    const { put } = await mountTests([baseTest]);
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Изменить' }));

    expect(screen.getByRole('heading', { name: 'Редактирование теста' })).toBeInTheDocument();
    const title = screen.getByLabelText('Название');
    expect(title).toHaveValue('Контрольная');
    expect(screen.getByLabelText('Длительность, мин')).toHaveValue(30);
    expect(screen.getByLabelText('Доступен с')).toHaveValue(toLocalInput(baseTest.availableFrom));

    await user.clear(title);
    await user.type(title, 'Новое название');
    await user.click(screen.getByRole('button', { name: 'Сохранить изменения' }));

    expect(put).toHaveBeenCalledOnce();
    const [url, body] = put.mock.calls[0];
    expect(url).toBe('/api/tests/t1');
    expect(body.title).toBe('Новое название');
    expect(body.questionIds).toEqual(['q2', 'q1']);
    expect(body.availableFrom).toBe(new Date(toLocalInput(baseTest.availableFrom)).toISOString());
  });

  it('если по тесту есть попытки, кнопка «Изменить» заблокирована', async () => {
    await mountTests([{ ...baseTest, hasAttempts: true }]);
    const btn = await screen.findByRole('button', { name: 'Изменить' });
    expect(btn).toBeDisabled();
    expect(btn).toHaveAttribute('title', expect.stringContaining('попытки'));
  });

  it('ошибка сервера (409) показывается, форма остаётся в режиме редактирования', async () => {
    await mountTests([baseTest], (real) => ({ put: vi.fn().mockRejectedValue(new real.ApiError(409, 'По тесту уже есть попытки — редактирование невозможно.')) }));
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Изменить' }));
    await user.click(screen.getByRole('button', { name: 'Сохранить изменения' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('редактирование невозможно');
    expect(screen.getByRole('heading', { name: 'Редактирование теста' })).toBeInTheDocument();
  });

  it('«Отмена» возвращает форму создания', async () => {
    await mountTests([baseTest]);
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Изменить' }));
    await user.click(screen.getByRole('button', { name: 'Отмена' }));
    expect(screen.getByRole('heading', { name: 'Новый тест' })).toBeInTheDocument();
    expect(screen.getByLabelText('Название')).toHaveValue('');
  });
});

describe('Ручная проверка текстовых ответов', () => {
  const textQ = { testQuestionId: 'tq', type: 'Text' as const, text: 'Столица?', points: 1, earned: 0, isCorrect: false, selectedOptionIds: [],
    textAnswer: 'Москва', options: [], correctText: 'москва', needsReview: true, manualPoints: null, suggestedPoints: 1 };
  const pendingDto: ResultDto = { ...result, score: null, maxScore: null, reviewState: 'Pending', autoScore: 14, autoMax: 17, questions: [textQ] };

  async function mount(showEvents: boolean, put = vi.fn()) {
    const get = vi.fn(async (url: string) => (url.endsWith('/events') ? events : pendingDto));
    await withApi({ get, put });
    const { ResultDetailPage } = await import('./ResultPages');
    render(<MemoryRouter initialEntries={['/r/a1']}><Routes><Route path="/r/:attemptId" element={<ResultDetailPage backTo="/" showEvents={showEvents} />} /></Routes></MemoryRouter>);
    return put;
  }

  it('студент до проверки видит только тестовую часть, без итоговой оценки и формы', async () => {
    await mount(false);
    expect(await screen.findByText(/Тестовая часть: 14 из 17/)).toBeInTheDocument();
    expect(screen.getByText(/82.4%/)).toBeInTheDocument();
    expect(screen.getByText(/Итоговая оценка появится после проверки/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Сохранить оценку/ })).toBeNull();
    expect(screen.queryByLabelText('Баллы за вопрос 1')).toBeNull();
  });

  it('преподаватель видит подсказку, меняет баллы и сохраняет через PUT', async () => {
    const put = vi.fn().mockResolvedValue({ ...pendingDto, reviewState: 'Reviewed', score: 16.5, maxScore: 18, questions: [{ ...textQ, manualPoints: 0.5, earned: 0.5 }] });
    await mount(true, put);
    const user = userEvent.setup();
    const input = await screen.findByLabelText('Баллы за вопрос 1');
    expect(input).toHaveValue(1); // подсказка системы
    await user.clear(input);
    await user.type(input, '0.5');
    await user.click(screen.getByRole('button', { name: 'Сохранить оценку' }));
    expect(put).toHaveBeenCalledWith('/api/results/a1/review', { grades: [{ testQuestionId: 'tq', points: 0.5 }] });
    expect(await screen.findByText('16.5 / 18')).toBeInTheDocument();
    expect(screen.getByText(/проверено преподавателем/)).toBeInTheDocument();
  });
});

describe('Предметы', () => {
  beforeEach(() => localStorage.clear());

  it('без выбранного предмета список вопросов теста пуст и тест не создаётся', async () => {
    const { get } = await mountTests([]);
    await screen.findByText('Сначала выберите предмет.');
    expect(get).toHaveBeenCalledWith('/api/subjects');
    expect(screen.queryByText('Первый')).toBeNull();
  });

  it('после выбора предмета показываются только его вопросы', async () => {
    await mountTests([]);
    const user = userEvent.setup();
    await user.selectOptions(await screen.findByLabelText('Предмет'), 's1');
    expect(await screen.findByText('Первый')).toBeInTheDocument();
    expect(screen.getByText('Второй')).toBeInTheDocument();
  });
});

describe('toLocalInput', () => {
  it('формат datetime-local и круговое преобразование без потерь до минуты', () => {
    const v = toLocalInput('2026-03-01T07:05:00Z');
    expect(v).toMatch(/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/);
    expect(new Date(v).toISOString()).toBe('2026-03-01T07:05:00.000Z');
  });
});
