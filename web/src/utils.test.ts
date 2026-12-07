import { formatClock, remainingMs } from './utils';
import { parseToken } from './auth/jwt';

describe('таймер', () => {
  it('считает остаток по часам сервера, а не клиента', () => {
    // сервер отстаёт от клиента на час: клиент «думает», что уже 13:00, сервер — 12:00
    const clientAtLoad = Date.parse('2026-01-01T13:00:00Z');
    const left = remainingMs('2026-01-01T12:30:00Z', '2026-01-01T12:00:00Z', clientAtLoad, clientAtLoad + 60_000);
    expect(left).toBe(29 * 60_000);
  });

  it('отрицательный остаток после дедлайна', () => {
    const t = Date.parse('2026-01-01T12:00:00Z');
    expect(remainingMs('2026-01-01T12:00:00Z', '2026-01-01T11:59:00Z', t, t + 120_000)).toBeLessThan(0);
  });

  it.each([[0, '00:00'], [-5000, '00:00'], [1, '00:01'], [59_000, '00:59'], [61_000, '01:01'], [3_599_000, '59:59'], [3_600_000, '60:00']])(
    'formatClock(%i) = %s', (ms, expected) => expect(formatClock(ms)).toBe(expected));
});

describe('parseToken', () => {
  const b64 = (o: object) => btoa(JSON.stringify(o)).replace(/=/g, '').replace(/\+/g, '-').replace(/\//g, '_');
  it('извлекает пользователя и роль', () => {
    const t = `h.${b64({ sub: 'u1', name: 'ivan', role: 'Teacher' })}.s`;
    expect(parseToken(t)).toEqual({ id: 'u1', login: 'ivan', role: 'Teacher' });
  });
  it('возвращает null для мусора и токенов без роли', () => {
    expect(parseToken('garbage')).toBeNull();
    expect(parseToken(`h.${b64({ sub: 'x' })}.s`)).toBeNull();
    expect(parseToken('a.!!!.c')).toBeNull();
  });
});
