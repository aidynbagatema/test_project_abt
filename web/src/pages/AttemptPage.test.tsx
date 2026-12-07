import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { vi } from 'vitest';
import type { AttemptView } from '../api/types';

const NOW = Date.parse('2026-03-01T10:00:00Z');

const attempt = (deadlineMin = 30): AttemptView => ({
  id: 'att1', testId: 't1', title: 'Контрольная', status: 'InProgress',
  deadline: new Date(NOW + deadlineMin * 60_000).toISOString(), serverTime: new Date(NOW).toISOString(),
  questions: [
    { testQuestionId: 'q1', type: 'Single', text: 'Столица Франции?', points: 1, answer: null,
      options: [{ id: 'o1', text: 'Берлин' }, { id: 'o2', text: 'Париж' }] },
    { testQuestionId: 'q2', type: 'Text', text: 'Столица России?', points: 1, answer: { optionIds: null, text: 'Мос' }, options: [] },
  ],
});

type Real = typeof import('../api/client');
type Mocks = { get?: ReturnType<typeof vi.fn>; put?: ReturnType<typeof vi.fn>; post?: ReturnType<typeof vi.fn> };

async function mountAttempt(view: AttemptView, overrides: (real: Real) => Mocks = () => ({})) {
  vi.resetModules();
  const get = vi.fn().mockResolvedValue(view);
  const put = vi.fn().mockResolvedValue(undefined);
  const post = vi.fn().mockResolvedValue(undefined);
  let used = { get, put, post };
  vi.doMock('../api/client', async (orig) => {
    const real = await orig<Real>();
    used = { get, put, post, ...overrides(real) } as typeof used;
    return { ...real, api: used };
  });
  const { AttemptPage } = await import('./StudentPages');
  render(
    <MemoryRouter initialEntries={['/student/attempt/att1']}>
      <Routes>
        <Route path="/student/attempt/:id" element={<AttemptPage />} />
        <Route path="/student/results/:id" element={<div>Страница результата</div>} />
        <Route path="/student/tests" element={<div>Список тестов</div>} />
      </Routes>
    </MemoryRouter>,
  );
  return { get, put, post };
}

describe('AttemptPage', () => {
  afterEach(() => { vi.useRealTimers(); vi.doUnmock('../api/client'); });

  it('показывает вопросы, восстанавливает сохранённый ответ и отправляет heartbeat', async () => {
    const { post } = await mountAttempt(attempt());
    expect(await screen.findByText('Столица Франции?')).toBeInTheDocument();
    expect(screen.getByLabelText('Ответ на вопрос 2')).toHaveValue('Мос');
    expect(post).toHaveBeenCalledWith('/api/attempts/att1/events', { type: 'heartbeat' });
  });

  it('выбор варианта сразу сохраняется на сервере', async () => {
    const { put } = await mountAttempt(attempt());
    await userEvent.setup().click(await screen.findByLabelText('Париж'));
    expect(put).toHaveBeenCalledWith('/api/attempts/att1/answers/q1', { optionIds: ['o2'], text: null });
    expect(await screen.findByText('Сохранено')).toBeInTheDocument();
  });

  it('текстовый ответ сохраняется с задержкой (debounce), а не на каждую букву', async () => {
    const { put } = await mountAttempt(attempt());
    const input = await screen.findByLabelText('Ответ на вопрос 2');
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
    await user.clear(input);
    await user.type(input, 'Москва');
    expect(put).not.toHaveBeenCalled();
    await act(async () => { vi.advanceTimersByTime(700); });
    expect(put).toHaveBeenCalledTimes(1);
    expect(put).toHaveBeenCalledWith('/api/attempts/att1/answers/q2', { optionIds: null, text: 'Москва' });
  });

  it('при нуле на таймере тест завершается автоматически', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const { post } = await mountAttempt(attempt(1)); // осталась минута
    await screen.findByText('Столица Франции?');
    await act(async () => { vi.advanceTimersByTime(61_000); });
    expect(post).toHaveBeenCalledWith('/api/attempts/att1/finish');
    expect(await screen.findByText('Страница результата')).toBeInTheDocument();
  });

  it('уже завершённая попытка ведёт на страницу результата', async () => {
    await mountAttempt({ ...attempt(), status: 'Finished', questions: [] });
    expect(await screen.findByText('Страница результата')).toBeInTheDocument();
  });

  it('ответ 409 при сохранении (время вышло) ведёт на результат', async () => {
    await mountAttempt(attempt(), (real) => ({ put: vi.fn().mockRejectedValue(new real.ApiError(409, 'Время вышло')) }));
    await userEvent.setup().click(await screen.findByLabelText('Берлин'));
    expect(await screen.findByText('Страница результата')).toBeInTheDocument();
  });

  it('403 (другое устройство) показывает понятное сообщение без вопросов', async () => {
    await mountAttempt(attempt(), (real) => ({ get: vi.fn().mockRejectedValue(new real.ApiError(403, 'x')) }));
    expect(await screen.findByRole('alert')).toHaveTextContent('на другом устройстве');
    expect(screen.queryByText('Столица Франции?')).toBeNull();
  });

  it('завершение вручную требует подтверждения', async () => {
    const { post } = await mountAttempt(attempt());
    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValueOnce(true);
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Завершить тест' }));
    expect(post).not.toHaveBeenCalledWith('/api/attempts/att1/finish');
    await user.click(screen.getByRole('button', { name: 'Завершить тест' }));
    expect(post).toHaveBeenCalledWith('/api/attempts/att1/finish');
    expect(confirm).toHaveBeenCalledTimes(2);
    expect(await screen.findByText('Страница результата')).toBeInTheDocument();
  });
});
