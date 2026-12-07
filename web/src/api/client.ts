import type { RefreshResponse } from './types';

export class ApiError extends Error {
  constructor(public status: number, message: string) {
    super(message);
    this.name = 'ApiError';
  }
}

const DEVICE_KEY = 'ts.deviceId';

/** Случайный идентификатор устройства/вкладки: sessionStorage — продолжить попытку можно только в том же сеансе браузера. */
export function getDeviceId(): string {
  try {
    let id = sessionStorage.getItem(DEVICE_KEY);
    if (!id) {
      id = crypto.randomUUID();
      sessionStorage.setItem(DEVICE_KEY, id);
    }
    return id;
  } catch {
    return 'no-storage';
  }
}

export interface ClientOptions {
  fetchImpl?: typeof fetch;
  /** Вызывается, когда сессию восстановить не удалось (refresh отклонён). */
  onAuthLost?: () => void;
  onTokenChange?: (token: string | null) => void;
}

/**
 * HTTP-клиент: access-токен только в памяти (не в localStorage — защита от XSS-кражи),
 * refresh — HttpOnly-cookie, которую браузер шлёт сам. При 401 один раз обновляем токен
 * (параллельные запросы ждут один и тот же refresh) и повторяем запрос.
 */
export class ApiClient {
  private token: string | null = null;
  private refreshing: Promise<boolean> | null = null;
  private readonly fetchImpl: typeof fetch;

  constructor(private opts: ClientOptions = {}) {
    this.fetchImpl = opts.fetchImpl ?? ((...a) => fetch(...a));
  }

  configure(opts: ClientOptions) {
    this.opts = { ...this.opts, ...opts };
  }

  get accessToken() { return this.token; }

  setToken(t: string | null) {
    this.token = t;
    this.opts.onTokenChange?.(t);
  }

  /** Вход: сервер выставляет refresh-cookie, токен доступа хранится в памяти. */
  async login(login: string, password: string) {
    const res = await this.raw('POST', '/api/auth/login', { login, password }, false);
    const body = await this.parse<import('./types').LoginResponse>(res);
    this.setToken(body.accessToken);
    return body;
  }

  async logout() {
    try {
      await this.raw('POST', '/api/auth/logout', undefined, true, { 'X-Requested-With': 'XMLHttpRequest' });
    } catch { /* выходим локально в любом случае */ }
    this.setToken(null);
  }

  /** Попытка восстановить сессию по refresh-cookie (при загрузке страницы и при 401). */
  refresh(): Promise<boolean> {
    if (!this.refreshing) {
      this.refreshing = (async () => {
        try {
          const res = await this.raw('POST', '/api/auth/refresh', undefined, false, { 'X-Requested-With': 'XMLHttpRequest' });
          if (!res.ok) { this.setToken(null); return false; }
          const body = (await res.json()) as RefreshResponse;
          this.setToken(body.accessToken);
          return true;
        } catch {
          this.setToken(null);
          return false;
        } finally {
          this.refreshing = null;
        }
      })();
    }
    return this.refreshing;
  }

  get<T>(url: string) { return this.request<T>('GET', url); }
  post<T>(url: string, body?: unknown) { return this.request<T>('POST', url, body); }
  put<T>(url: string, body?: unknown) { return this.request<T>('PUT', url, body); }
  del<T>(url: string) { return this.request<T>('DELETE', url); }

  async blob(url: string): Promise<Blob> {
    const res = await this.send('GET', url, undefined);
    if (!res.ok) throw await this.toError(res);
    return res.blob();
  }

  async request<T>(method: string, url: string, body?: unknown): Promise<T> {
    return this.parse<T>(await this.send(method, url, body));
  }

  private async send(method: string, url: string, body: unknown): Promise<Response> {
    let res = await this.raw(method, url, body, true);
    if (res.status === 401 && this.token !== null) {
      if (await this.refresh()) res = await this.raw(method, url, body, true);
      else this.opts.onAuthLost?.();
    }
    return res;
  }

  private raw(method: string, url: string, body: unknown, auth: boolean, extra: Record<string, string> = {}): Promise<Response> {
    const headers: Record<string, string> = { 'X-Device-Id': getDeviceId(), ...extra };
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    if (auth && this.token) headers['Authorization'] = `Bearer ${this.token}`;
    return this.fetchImpl(url, {
      method,
      headers,
      body: body === undefined ? undefined : JSON.stringify(body),
      credentials: 'same-origin',
    });
  }

  private async parse<T>(res: Response): Promise<T> {
    if (!res.ok) throw await this.toError(res);
    if (res.status === 204) return undefined as T;
    const text = await res.text();
    return (text ? JSON.parse(text) : undefined) as T;
  }

  private async toError(res: Response): Promise<ApiError> {
    let detail = '';
    try {
      const p = await res.clone().json();
      detail = typeof p?.detail === 'string' ? p.detail : '';
      if (!detail && p?.errors) detail = Object.values(p.errors as Record<string, string[]>).flat().join(' ');
    } catch { /* тело не JSON */ }
    return new ApiError(res.status, detail || fallbackMessage(res.status));
  }
}

export function fallbackMessage(status: number): string {
  switch (status) {
    case 401: return 'Требуется вход.';
    case 403: return 'Доступ запрещён.';
    case 404: return 'Не найдено.';
    case 409: return 'Операция невозможна в текущем состоянии.';
    case 423: return 'Учётная запись временно заблокирована.';
    case 429: return 'Слишком много запросов. Подождите минуту.';
    default: return status >= 500 ? 'Ошибка сервера. Попробуйте позже.' : 'Некорректный запрос.';
  }
}

export const api = new ApiClient();
