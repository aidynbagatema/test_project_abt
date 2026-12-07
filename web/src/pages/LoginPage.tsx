import { useState, type FormEvent } from 'react';
import { Navigate, useNavigate } from 'react-router-dom';
import { useAuth } from '../auth/AuthContext';
import { HOME } from '../components/ProtectedRoute';
import { ApiError } from '../api/client';
import { ErrorBanner } from '../components/ui';
import { ThemeToggle } from '../components/ThemeToggle';

export function LoginPage() {
  const { user, login } = useAuth();
  const nav = useNavigate();
  const [l, setL] = useState('');
  const [p, setP] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  if (user) return <Navigate to={HOME[user.role]} replace />;

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await login(l.trim(), p);
      nav('/');
    } catch (err) {
      if (err instanceof ApiError && err.status === 423) setError('Учётная запись заблокирована на 15 минут из-за неудачных попыток входа.');
      else if (err instanceof ApiError && err.status === 401) setError('Неверный логин или пароль.');
      else if (err instanceof ApiError && err.status === 429) setError('Слишком много попыток. Повторите через минуту.');
      else setError('Не удалось выполнить вход. Попробуйте позже.');
      setP(''); // пароль не остаётся в форме после ошибки
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="login-wrap">
      <form className="card login" onSubmit={submit}>
        <div style={{ justifySelf: 'end' }}><ThemeToggle /></div>
        <h1>Вход в систему</h1>
        <ErrorBanner message={error} />
        <label>Логин
          <input value={l} onChange={(e) => setL(e.target.value)} autoComplete="username" autoFocus required maxLength={64} />
        </label>
        <label>Пароль
          <input type="password" value={p} onChange={(e) => setP(e.target.value)} autoComplete="current-password" required maxLength={128} />
        </label>
        <button type="submit" disabled={busy}>{busy ? 'Вход…' : 'Войти'}</button>
      </form>
    </div>
  );
}
