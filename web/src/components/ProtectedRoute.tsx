import { Navigate, Outlet } from 'react-router-dom';
import { useAuth } from '../auth/AuthContext';
import type { Role } from '../api/types';

export const HOME: Record<Role, string> = { Admin: '/admin/users', Teacher: '/teacher/questions', Student: '/student/tests' };

/** Скрывает разделы чужих ролей в интерфейсе. Реальную защиту обеспечивает сервер (RBAC), это лишь удобство. */
export function ProtectedRoute({ role }: { role: Role }) {
  const { user, loading } = useAuth();
  if (loading) return <p className="muted pad">Загрузка…</p>;
  if (!user) return <Navigate to="/login" replace />;
  if (user.role !== role) return <Navigate to={HOME[user.role]} replace />;
  return <Outlet />;
}
