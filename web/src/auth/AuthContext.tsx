import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { api, type ApiClient } from '../api/client';
import { parseToken, type SessionUser } from './jwt';

interface AuthState {
  user: SessionUser | null;
  /** true, пока пытаемся восстановить сессию по refresh-cookie */
  loading: boolean;
  login(login: string, password: string): Promise<void>;
  logout(): Promise<void>;
}

const Ctx = createContext<AuthState | null>(null);

export function AuthProvider({ children, client = api }: { children: ReactNode; client?: ApiClient }) {
  const [user, setUser] = useState<SessionUser | null>(null);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    client.configure({
      onTokenChange: (t) => setUser(t ? parseToken(t) : null),
      onAuthLost: () => setUser(null),
    });
    let alive = true;
    client.refresh().finally(() => alive && setLoading(false));
    return () => { alive = false; };
  }, [client]);

  const login = useCallback(async (l: string, p: string) => { await client.login(l, p); }, [client]);
  const logout = useCallback(async () => { await client.logout(); }, [client]);

  const value = useMemo(() => ({ user, loading, login, logout }), [user, loading, login, logout]);
  return <Ctx.Provider value={value}>{children}</Ctx.Provider>;
}

export function useAuth(): AuthState {
  const v = useContext(Ctx);
  if (!v) throw new Error('useAuth вне AuthProvider');
  return v;
}
