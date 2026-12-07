export type GuardEventType =
  | 'blur' | 'visibility_hidden' | 'copy' | 'paste' | 'fullscreen_exit' | 'devtools_hint' | 'heartbeat';

export type Sender = (type: GuardEventType) => void | Promise<unknown>;

export const HEARTBEAT_MS = 15_000;
const DEVTOOLS_THRESHOLD = 200; // разница внешнего и внутреннего размера окна, типичная для открытых DevTools
const DEVTOOLS_CHECK_MS = 2_000;

/**
 * Клиентский сбор событий антисписывания. Это сигнал для преподавателя, а не барьер:
 * браузерные события можно обойти, поэтому решение всегда принимает человек (docs, п. 1.5).
 */
export class AttemptGuard {
  private disposers: Array<() => void> = [];
  private devtoolsOpen = false;
  private running = false;

  constructor(private send: Sender, private target: Window = window, private doc: Document = document) {}

  start() {
    if (this.running) return;
    this.running = true;
    const on = <T extends EventTarget>(t: T, ev: string, h: EventListener) => {
      t.addEventListener(ev, h);
      this.disposers.push(() => t.removeEventListener(ev, h));
    };

    on(this.target, 'blur', () => this.emit('blur'));
    on(this.doc, 'visibilitychange', () => { if (this.doc.visibilityState === 'hidden') this.emit('visibility_hidden'); });
    // копирование запрещено: событие блокируется и фиксируется для преподавателя
    const block = (e: Event) => { e.preventDefault(); this.emit('copy'); };
    on(this.doc, 'copy', block);
    on(this.doc, 'cut', block);
    on(this.doc, 'contextmenu', (e) => e.preventDefault());
    on(this.doc, 'dragstart', (e) => e.preventDefault());
    on(this.doc, 'paste', () => this.emit('paste'));
    on(this.doc, 'fullscreenchange', () => { if (!this.doc.fullscreenElement) this.emit('fullscreen_exit'); });

    const hb = setInterval(() => this.emit('heartbeat'), HEARTBEAT_MS);
    const dt = setInterval(() => this.checkDevtools(), DEVTOOLS_CHECK_MS);
    this.disposers.push(() => clearInterval(hb), () => clearInterval(dt));
    this.emit('heartbeat');
  }

  stop() {
    this.disposers.forEach((d) => d());
    this.disposers = [];
    this.running = false;
  }

  private checkDevtools() {
    const w = this.target;
    const open = w.outerWidth - w.innerWidth > DEVTOOLS_THRESHOLD || w.outerHeight - w.innerHeight > DEVTOOLS_THRESHOLD;
    if (open && !this.devtoolsOpen) this.emit('devtools_hint'); // только при переходе «закрыто → открыто»
    this.devtoolsOpen = open;
  }

  private emit(type: GuardEventType) {
    try {
      const r = this.send(type);
      if (r && typeof (r as Promise<unknown>).catch === 'function') (r as Promise<unknown>).catch(() => {});
    } catch { /* сбой отправки не должен ломать тест */ }
  }
}

export async function enterFullscreen(doc: Document = document): Promise<boolean> {
  try {
    if (doc.fullscreenElement) return true;
    await doc.documentElement.requestFullscreen();
    return true;
  } catch {
    return false;
  }
}

export async function leaveFullscreen(doc: Document = document) {
  try { if (doc.fullscreenElement) await doc.exitFullscreen(); } catch { /* ignore */ }
}
