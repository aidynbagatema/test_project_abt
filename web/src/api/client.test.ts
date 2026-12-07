import { vi } from 'vitest';
import { ApiClient, ApiError, getDeviceId } from './client';

const json = (status: number, body?: unknown) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function setup(handler: (url: string, init: RequestInit) => Response | Promise<Response>) {
  const calls: Array<{ url: string; init: RequestInit }> = [];
  const fetchImpl = vi.fn(async (url: RequestInfo | URL, init?: RequestInit) => {
    calls.push({ url: String(url), init: init ?? {} });
    return handler(String(url), init ?? {});
  }) as unknown as typeof fetch;
  const onAuthLost = vi.fn();
  const client = new ApiClient({ fetchImpl, onAuthLost });
  return { client, calls, onAuthLost };
}
const hdr = (c: { init: RequestInit }, name: string) => (c.init.headers as Record<string, string>)[name];

describe('ApiClient', () => {
  it('login сохраняет токен в памяти (не в хранилищах браузера)', async () => {
    const { client } = setup(() => json(200, { accessToken: 'AAA', expiresAt: '', user: {} }));
    await client.login('u', 'p');
    expect(client.accessToken).toBe('AAA');
    expect(JSON.stringify(localStorage)).not.toContain('AAA');
    expect(JSON.stringify(sessionStorage)).not.toContain('AAA');
  });

  it('добавляет Bearer-токен и идентификатор устройства', async () => {
    const { client, calls } = setup(() => json(200, { ok: 1 }));
    client.setToken('TOKEN');
    await client.get('/api/x');
    expect(hdr(calls[0], 'Authorization')).toBe('Bearer TOKEN');
    expect(hdr(calls[0], 'X-Device-Id')).toBe(getDeviceId());
  });

  it('deviceId стабилен в рамках сеанса', () => {
    expect(getDeviceId()).toBe(getDeviceId());
    expect(getDeviceId().length).toBeGreaterThan(10);
  });

  it('при 401 обновляет токен через refresh (с CSRF-заголовком) и повторяет запрос', async () => {
    let first = true;
    const { client, calls } = setup((url) => {
      if (url === '/api/auth/refresh') return json(200, { accessToken: 'NEW', expiresAt: '' });
      if (first) { first = false; return json(401); }
      return json(200, { data: 42 });
    });
    client.setToken('OLD');
    const res = await client.get<{ data: number }>('/api/data');
    expect(res.data).toBe(42);
    const refresh = calls.find((c) => c.url === '/api/auth/refresh')!;
    expect(hdr(refresh, 'X-Requested-With')).toBe('XMLHttpRequest');
    expect(refresh.init.credentials).toBe('same-origin');
    expect(hdr(calls[calls.length - 1], 'Authorization')).toBe('Bearer NEW');
  });

  it('параллельные запросы с 401 используют один refresh', async () => {
    let valid = false;
    const { client, calls } = setup((url, init) => {
      if (url === '/api/auth/refresh') { valid = true; return json(200, { accessToken: 'NEW', expiresAt: '' }); }
      return (init.headers as Record<string, string>).Authorization === 'Bearer NEW' && valid ? json(200, {}) : json(401);
    });
    client.setToken('OLD');
    await Promise.all([client.get('/a'), client.get('/b'), client.get('/c')]);
    expect(calls.filter((c) => c.url === '/api/auth/refresh')).toHaveLength(1);
  });

  it('если refresh отклонён — токен сбрасывается и вызывается onAuthLost', async () => {
    const { client, onAuthLost } = setup((url) => (url === '/api/auth/refresh' ? json(401) : json(401)));
    client.setToken('OLD');
    await expect(client.get('/api/x')).rejects.toMatchObject({ status: 401 });
    expect(client.accessToken).toBeNull();
    expect(onAuthLost).toHaveBeenCalledOnce();
  });

  it('без токена 401 не вызывает refresh (например, неверный пароль)', async () => {
    const { client, calls } = setup(() => json(401, { detail: 'Неверный логин или пароль.' }));
    await expect(client.login('a', 'b')).rejects.toMatchObject({ status: 401, message: 'Неверный логин или пароль.' });
    expect(calls).toHaveLength(1);
  });

  it('преобразует ошибки в ApiError: ProblemDetails.detail, errors, запасные тексты', async () => {
    const { client } = setup((url) => {
      if (url === '/a') return json(409, { detail: 'Лимит попыток исчерпан.' });
      if (url === '/b') return json(400, { errors: { Role: ['Неверная роль'] } });
      if (url === '/c') return new Response('<html>boom</html>', { status: 500 });
      return json(423);
    });
    client.setToken('T');
    await expect(client.get('/a')).rejects.toThrow('Лимит попыток исчерпан.');
    await expect(client.get('/b')).rejects.toThrow('Неверная роль');
    await expect(client.get('/c')).rejects.toThrow('Ошибка сервера');
    const e = (await client.get("/d").catch((x: unknown) => x)) as ApiError;
    expect(e).toBeInstanceOf(ApiError);
    expect(e.status).toBe(423);
  });

  it('204 возвращает undefined, тело сериализуется в JSON', async () => {
    const { client, calls } = setup(() => new Response(null, { status: 204 }));
    client.setToken('T');
    expect(await client.put('/x', { a: 1 })).toBeUndefined();
    expect(calls[0].init.body).toBe('{"a":1}');
    expect(hdr(calls[0], 'Content-Type')).toBe('application/json');
  });

  it('logout очищает токен даже если сервер недоступен', async () => {
    const { client } = setup(() => { throw new Error('network'); });
    client.setToken('T');
    await client.logout();
    expect(client.accessToken).toBeNull();
  });

  it('refresh при сетевой ошибке возвращает false', async () => {
    const { client } = setup(() => { throw new Error('network'); });
    expect(await client.refresh()).toBe(false);
  });
});
