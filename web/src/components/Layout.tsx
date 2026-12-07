import { NavLink, Outlet, useNavigate } from 'react-router-dom';
import { useAuth } from '../auth/AuthContext';
import { ThemeToggle } from './ThemeToggle';
import type { Role } from '../api/types';


const NAV: Record<Role, Array<[string, string]>> = {
  Admin: [['/admin/users', 'Пользователи'], ['/admin/groups', 'Группы'], ['/admin/subjects', 'Предметы'], ['/admin/audit', 'Журнал аудита']],
  Teacher: [['/teacher/subjects', 'Предметы'], ['/teacher/questions', 'Банк вопросов'], ['/teacher/tests', 'Тесты']],
  Student: [['/student/tests', 'Мои тесты'], ['/student/results', 'Мои результаты']],
};
const ROLE_RU: Record<Role, string> = { Admin: 'Администратор', Teacher: 'Преподаватель', Student: 'Студент' };

export function Layout() {
  const { user, logout } = useAuth();
  const nav = useNavigate();
  if (!user) return null;
  return (
    <div className="shell">
      <header className="topbar">
        <strong className="brand">Система онлайн-тестирования</strong>
        <nav aria-label="Основная навигация">
          {NAV[user.role].map(([to, label]) => <NavLink key={to} to={to}>{label}</NavLink>)}
        </nav>
        <div className="who">
          <ThemeToggle />
          <span className="avatar" aria-hidden="true">{user.login[0]}</span>
          <span>{user.login} · {ROLE_RU[user.role]}</span>
          <button className="link" onClick={async () => { await logout(); nav('/login'); }}>Выйти</button>
        </div>
      </header>
      <main><Outlet /></main>
    </div>
  );
}
