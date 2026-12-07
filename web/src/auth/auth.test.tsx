import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { vi } from 'vitest';
import { ApiClient } from '../api/client';
import { AuthProvider } from './AuthContext';
import { ProtectedRoute } from '../components/ProtectedRoute';
import { LoginPage } from '../pages/LoginPage';

const b64 = (o: object) => btoa(JSON.stringify(o)).replace(/=/g, '').replace(/\+/g, '-').replace(/\//g, '_');
const tokenFor = (role: string) => `h.${b64({ sub: 'u1', name: 'tester', role })}.s`;
const res = (status: number, body?: unknown) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function mount(client: ApiClient, initial: string) {
  return render(
    <MemoryRouter initialEntries={[initial]}>
      <AuthProvider client={client}>
        <Routes>
          <Route path="/login" element={<LoginPage />} />
          <Route element={<ProtectedRoute role="Admin" />}><Route path="/admin/users" element={<div>Раздел администратора</div>} /></Route>
          <Route path="/student/tests" element={<div>Раздел студента</div>} />
          <Route path="/teacher/questions" element={<div>Раздел преподавателя</div>} />
        </Routes>
      </AuthProvider>
    </MemoryRouter>,
  );
}

describe('ProtectedRoute + AuthProvider', () => {
  it('без сессии перенаправляет на страницу входа', async () => {
    const client = new ApiClient({ fetchImpl: vi.fn(async () => res(401)) as unknown as typeof fetch });
    mount(client, '/admin/users');
    expect(await screen.findByRole('heading', { name: 'Вход в систему' })).toBeInTheDocument();
  });

  it('восстанавливает сессию по refresh-cookie при загрузке', async () => {
    const client = new ApiClient({ fetchImpl: vi.fn(async () => res(200, { accessToken: tokenFor('Admin'), expiresAt: '' })) as unknown as typeof fetch });
    mount(client, '/admin/users');
    expect(await screen.findByText('Раздел администратора')).toBeInTheDocument();
  });

  it('студент не попадает в раздел администратора — уходит в свой', async () => {
    const client = new ApiClient({ fetchImpl: vi.fn(async () => res(200, { accessToken: tokenFor('Student'), expiresAt: '' })) as unknown as typeof fetch });
    mount(client, '/admin/users');
    expect(await screen.findByText('Раздел студента')).toBeInTheDocument();
    expect(screen.queryByText('Раздел администратора')).toBeNull();
  });
});

describe('LoginPage', () => {
  async function tryLogin(status: number, body?: unknown) {
    const fetchImpl = vi.fn(async (url: RequestInfo | URL) =>
      String(url).includes('refresh') ? res(401) : res(status, body)) as unknown as typeof fetch;
    mount(new ApiClient({ fetchImpl }), '/login');
    const user = userEvent.setup();
    await user.type(await screen.findByLabelText('Логин'), 'ivan');
    await user.type(screen.getByLabelText('Пароль'), 'Secret#12345');
    await user.click(screen.getByRole('button', { name: 'Войти' }));
  }

  it('успешный вход ведёт в раздел роли', async () => {
    await tryLogin(200, { accessToken: tokenFor('Teacher'), expiresAt: '', user: { id: 'u1', login: 'tester', fullName: 'T', role: 'Teacher', isActive: true } });
    expect(await screen.findByText('Раздел преподавателя')).toBeInTheDocument();
  });

  it('неверный пароль: нейтральное сообщение, поле пароля очищается', async () => {
    await tryLogin(401, { detail: 'Неверный логин или пароль.' });
    expect(await screen.findByRole('alert')).toHaveTextContent('Неверный логин или пароль.');
    await waitFor(() => expect(screen.getByLabelText('Пароль')).toHaveValue(''));
  });

  it('блокировка (423) и лимит запросов (429) объясняются пользователю', async () => {
    await tryLogin(423);
    expect(await screen.findByRole('alert')).toHaveTextContent('заблокирована на 15 минут');
  });

  it('429 → сообщение про лимит', async () => {
    await tryLogin(429);
    expect(await screen.findByRole('alert')).toHaveTextContent('Слишком много попыток');
  });

  it('поле пароля — type=password с autocomplete', async () => {
    mount(new ApiClient({ fetchImpl: vi.fn(async () => res(401)) as unknown as typeof fetch }), '/login');
    const pw = await screen.findByLabelText('Пароль');
    expect(pw).toHaveAttribute('type', 'password');
    expect(pw).toHaveAttribute('autocomplete', 'current-password');
  });
});
