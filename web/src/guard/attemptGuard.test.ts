import { vi } from 'vitest';
import { AttemptGuard, HEARTBEAT_MS, type GuardEventType } from './attemptGuard';

function make() {
  const sent: GuardEventType[] = [];
  const guard = new AttemptGuard((t) => { sent.push(t); });
  return { guard, sent };
}

function setVisibility(state: 'hidden' | 'visible') {
  Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => state });
  document.dispatchEvent(new Event('visibilitychange'));
}

describe('AttemptGuard (SEC-24, клиентская часть)', () => {
  beforeEach(() => { vi.useFakeTimers(); });
  afterEach(() => { vi.useRealTimers(); setVisibility('visible'); });

  it('сообщает о потере фокуса, скрытии вкладки, копировании и вставке', () => {
    const { guard, sent } = make();
    guard.start();
    sent.length = 0;
    window.dispatchEvent(new Event('blur'));
    setVisibility('hidden');
    document.dispatchEvent(new Event('copy'));
    document.dispatchEvent(new Event('cut'));
    document.dispatchEvent(new Event('paste'));
    expect(sent).toEqual(['blur', 'visibility_hidden', 'copy', 'copy', 'paste']);
    guard.stop();
  });

  it('возврат на вкладку не считается нарушением', () => {
    const { guard, sent } = make();
    guard.start(); sent.length = 0;
    setVisibility('visible');
    expect(sent).toEqual([]);
    guard.stop();
  });

  it('выход из полноэкранного режима фиксируется, вход — нет', () => {
    const { guard, sent } = make();
    guard.start(); sent.length = 0;
    Object.defineProperty(document, 'fullscreenElement', { configurable: true, get: () => document.body });
    document.dispatchEvent(new Event('fullscreenchange'));
    expect(sent).toEqual([]);
    Object.defineProperty(document, 'fullscreenElement', { configurable: true, get: () => null });
    document.dispatchEvent(new Event('fullscreenchange'));
    expect(sent).toEqual(['fullscreen_exit']);
    guard.stop();
  });

  it('шлёт heartbeat сразу и затем периодически', () => {
    const { guard, sent } = make();
    guard.start();
    expect(sent).toEqual(['heartbeat']);
    vi.advanceTimersByTime(HEARTBEAT_MS * 3);
    expect(sent.filter((t) => t === 'heartbeat')).toHaveLength(4);
    guard.stop();
  });

  it('devtools_hint отправляется один раз при открытии панели разработчика', () => {
    const { guard, sent } = make();
    guard.start(); sent.length = 0;
    Object.defineProperty(window, 'outerWidth', { configurable: true, value: 1400 });
    Object.defineProperty(window, 'innerWidth', { configurable: true, value: 1000 });
    vi.advanceTimersByTime(2000);
    vi.advanceTimersByTime(2000);
    expect(sent.filter((t) => t === 'devtools_hint')).toHaveLength(1);
    Object.defineProperty(window, 'innerWidth', { configurable: true, value: 1400 });
    vi.advanceTimersByTime(2000);
    Object.defineProperty(window, 'innerWidth', { configurable: true, value: 900 });
    vi.advanceTimersByTime(2000);
    expect(sent.filter((t) => t === 'devtools_hint')).toHaveLength(2);
    guard.stop();
  });

  it('после stop() события не отправляются и таймеры остановлены', () => {
    const { guard, sent } = make();
    guard.start(); guard.stop(); sent.length = 0;
    window.dispatchEvent(new Event('blur'));
    document.dispatchEvent(new Event('paste'));
    vi.advanceTimersByTime(HEARTBEAT_MS * 5);
    expect(sent).toEqual([]);
  });

  it('повторный start() не дублирует обработчики', () => {
    const { guard, sent } = make();
    guard.start(); guard.start(); sent.length = 0;
    window.dispatchEvent(new Event('blur'));
    expect(sent).toEqual(['blur']);
    guard.stop();
  });

  it('ошибка отправки (reject / throw) не ломает страницу', async () => {
    const guard = new AttemptGuard(() => Promise.reject(new Error('offline')));
    expect(() => { guard.start(); window.dispatchEvent(new Event('blur')); }).not.toThrow();
    const thrower = new AttemptGuard(() => { throw new Error('x'); });
    expect(() => { thrower.start(); document.dispatchEvent(new Event('copy')); }).not.toThrow();
    guard.stop(); thrower.stop();
  });
});
