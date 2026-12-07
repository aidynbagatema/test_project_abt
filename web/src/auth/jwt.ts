import type { Role } from '../api/types';

export interface SessionUser { id: string; login: string; role: Role }

/** Разбор payload только для отображения интерфейса; доступ всё равно проверяет сервер. */
export function parseToken(token: string): SessionUser | null {
  try {
    const part = token.split('.')[1];
    const json = decodeURIComponent(
      atob(part.replace(/-/g, '+').replace(/_/g, '/')).split('').map((c) => '%' + c.charCodeAt(0).toString(16).padStart(2, '0')).join(''),
    );
    const p = JSON.parse(json);
    if (!p.sub || !p.role) return null;
    return { id: p.sub, login: p.name ?? '', role: p.role as Role };
  } catch {
    return null;
  }
}
