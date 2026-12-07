import type { ReactNode } from 'react';

export function ErrorBanner({ message }: { message: string | null }) {
  return message ? <div className="banner error" role="alert">{message}</div> : null;
}

export function Loading({ loading }: { loading: boolean }) {
  return loading ? <p className="muted">Загрузка…</p> : null;
}

export function Card({ title, children, actions }: { title?: string; children: ReactNode; actions?: ReactNode }) {
  return (
    <section className="card">
      {(title || actions) && (
        <header className="card-head">{title && <h2>{title}</h2>}<div>{actions}</div></header>
      )}
      {children}
    </section>
  );
}
