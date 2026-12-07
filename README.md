# Система онлайн-тестирования со встроенными средствами защиты информации

Веб-приложение для тестирования студентов: администратор управляет пользователями и журналом аудита, преподаватель ведёт банк вопросов и анализирует результаты, студент проходит назначенные тесты. Основной упор — защита информации: шифрование вопросов, подпись оценок, журнал с цепочкой хешей, контроль целостности, антисписывание.

Стек: ASP.NET Core 8 · EF Core (SQLite / PostgreSQL) · Argon2id · React 19 + TypeScript + Vite · xUnit · Vitest.

## Запуск за 3 команды

Нужны .NET SDK 8 и Node.js 20+.

```powershell
dotnet run --project src/TestingSystem.Api --launch-profile http   # 1. backend  → http://localhost:5006
cd web; npm install                                                 # 2. зависимости фронтенда
npm run dev                                                         # 3. интерфейс → http://localhost:5173
```

Первую команду выполняйте в одном терминале, вторую и третью — в другом. При первом запуске создаются БД, ключи для разработки (`src/TestingSystem.Api/.dev-keys.json`) и демо-пользователи.

## Учётные записи

| Роль | Логин | Пароль |
|---|---|---|
| Администратор | `admin` | случайный, **печатается в консоль backend один раз** при первом запуске (или задайте `TS_ADMIN_PASSWORD`) |
| Преподаватель | `teacher1` | `Teacher#12345` (только Development) |
| Студент | `student1` | `Student#12345` (только Development, группа «Группа-101») |

## Тесты

```powershell
dotnet test TestingSystem.sln    # xUnit: 155 тестов (модульные + интеграционные)
cd web; npm test                 # Vitest: 63 теста
```

Подробный план и фактические результаты по каждому тест-кейсу — [`docs/06-test-plan.md`](docs/06-test-plan.md).

## Структура проекта

```
TestingSystem.sln
├─ src/
│  ├─ TestingSystem.Domain/          сущности и перечисления, без зависимостей
│  ├─ TestingSystem.Security/        МОДУЛЬ ЗАЩИТЫ (не зависит от EF и контроллеров)
│  │  ├─ Authentication/             Argon2id, политика паролей, JWT, refresh-токены
│  │  ├─ Cryptography/               AES-256-GCM, HMAC-подпись результатов
│  │  ├─ Audit/                      цепочка хешей, AuditService
│  │  ├─ AntiCheat/                  индекс подозрительности, привязка к устройству
│  │  ├─ Http/                       заголовки безопасности, CSRF, rate limiting
│  │  ├─ Logging/                    маскирование секретов в логах
│  │  └─ KeyProvider.cs              загрузка ключей из окружения / .env / dev-файла
│  ├─ TestingSystem.Infrastructure/  AppDbContext (шифрование полей), аудит-хранилище, бэкап, seed
│  └─ TestingSystem.Api/             контроллеры, сервисы, DTO, Program.cs
├─ tests/
│  ├─ TestingSystem.Security.Tests/  модульные тесты модуля защиты
│  └─ TestingSystem.Api.Tests/       интеграционные тесты (WebApplicationFactory + SQLite)
├─ web/                              React-интерфейс трёх ролей (src/api, auth, guard, pages, components)
├─ scripts/new-env.mjs               создаёт .env со случайными ключами
├─ docs/                             постановка, требования, модель угроз, диаграммы, архитектура, тест-план, руководство
└─ .env.example                      шаблон конфигурации
```

## Реализованные меры защиты

| Свойство / угроза | Мера | Где |
|---|---|---|
| Подбор паролей (T1) | Argon2id (m=19 МиБ, t=2), политика ≥10 символов и 3 вида, блокировка на 15 мин после 5 неудач, rate limiting входа, единый ответ для «нет пользователя» и «неверный пароль», выравнивание времени | `Security/Authentication`, `Api/Services/AuthService.cs` |
| Кража токенов (T2) | JWT HS256 на 10 мин; refresh — 64 случайных байта, в БД только SHA-256, одноразовый с ротацией; повторное предъявление отзывает всю цепочку; logout отзывает `jti`; роль и активность сверяются с БД на каждом запросе; access-токен только в памяти браузера, refresh — HttpOnly SameSite=Strict cookie | `JwtTokenService`, `AuthService`, `Program.cs`, `web/src/api/client.ts` |
| CSRF (T20) | Обязательный `X-Requested-With` на refresh/logout, SameSite=Strict | `CsrfGuard` |
| Конфиденциальность вопросов (T5, T10) | AES-256-GCM, случайный nonce, AAD = тип·id·поле (перенос шифртекста между записями/полями не проходит), ключ вне БД; повреждённая запись помечается и блокирует старт теста | `AesGcmEncryptor`, `AppDbContext` |
| Целостность оценок (T4) | HMAC-SHA256 над AttemptId·StudentId·TestId·Score·MaxScore·FinishedAt, ключ отдельный; проверка при каждом чтении, при несовпадении оценка не показывается и пишется `IntegrityViolation` | `ResultSigner`, `ResultService` |
| Неотказуемость (T8, T9) | Журнал аудита: HMAC-цепочка (ключ отдельный), проверка цепочки в админке; пароли и токены в журнал не попадают | `AuditChain`, `AuditService` |
| Утечка ответов (T11) | DTO активной попытки не содержит признаков правильности; правильные ответы — только после завершения | `Dtos.cs`, `AttemptService` |
| IDOR, повышение прав (T12, T17, T18) | RBAC на эндпоинтах + проверка владения в запросах (чужое → 404); по умолчанию всё закрыто (fallback policy); нет публичной регистрации | контроллеры, `Program.cs` |
| Списывание (T3, T21, T22) | События браузера (blur, смена вкладки, copy/paste, выход из fullscreen, DevTools, heartbeat), индекс подозрительности, привязка попытки к устройству, запрет параллельных попыток, дедлайн по часам сервера, идемпотентное завершение, журнал событий для преподавателя | `AttemptGuard`, `SuspicionScorer`, `AttemptService`, `ResultService` |
| XSS (T19) | React-экранирование, `dangerouslySetInnerHTML` не используется (проверяется тестом), CSP `default-src 'self'` | `QuestionView.tsx`, `SecurityHeadersMiddleware` |
| SQL-инъекции (T7) | Только EF Core / параметры | `Infrastructure` |
| Перехват, заголовки (T14) | HSTS, CSP, X-Frame-Options, X-Content-Type-Options, Referrer-Policy, Permissions-Policy, `Cache-Control: no-store` для API, скрыт заголовок Server | `HttpProtection.cs` |
| DoS (T15) | Rate limiting: вход (по IP), ответы/события (по пользователю), лимит размера тела запроса | `RateLimitingExtensions`, `Program.cs` |
| Утечки в логах/ошибках (T13) | ProblemDetails без стек-трейса, трассировка только в лог; все логи проходят маскирование паролей/токенов/ключей | `ErrorHandlingMiddleware`, `MaskingLoggerProvider` |
| Секреты (NFR-07) | Ключи только из окружения / `.env` / user-secrets; в Production запуск без ключей невозможен; ключи должны различаться; `.env`, `.dev-keys.json`, `*.db`, `backups/` в `.gitignore` | `KeyProvider`, `.gitignore` |
| Потеря данных (T16) | Резервная копия БД при старте и по запросу (VACUUM INTO), хранятся 10 последних | `BackupService` |
| CSV-инъекции | Значения, начинающиеся с `= + - @`, экранируются; UTF-8 BOM | `ResultService.Csv` |

Полная модель угроз с соответствием «угроза → мера → файл» — [`docs/03-threat-model.md`](docs/03-threat-model.md).

## Известные ограничения

- Схема БД создаётся `EnsureCreated`; для продакшена на PostgreSQL нужны миграции EF.
- Запись аудита сохраняется отдельным `SaveChanges`, а не в одной транзакции с действием; удаление **последней** записи цепочки не обнаруживается (нужен внешний «якорь» хеша).
- События антисписывания — сигнал, а не доказательство; браузерные средства можно обойти, решение принимает преподаватель.
- Сборка фронтенда (`web/dist`) backend не раздаёт: в продакшене нужен reverse proxy или раздача статики.
- Редактирование теста запрещено после первой попытки (осознанное решение: условия начатых и подписанных попыток не меняются).
- Компрометация сервера вместе с ключами и «фото экрана» вне модели нарушителя.

## Что можно улучшить

SSO/LDAP, двухфакторная аутентификация, KMS/HSM для ключей, внешний якорь журнала аудита, миграции EF и outbox для аудита, прокторинг.

## Деплой на Render

1. Залейте репозиторий на GitHub.
2. Render Dashboard → **New → Blueprint** → выберите репозиторий (используется `render.yaml`).
3. Когда Render спросит, задайте `TS_ADMIN_PASSWORD` (≥ 10 символов, 3 вида символов). Логин первого администратора — `admin`.
4. После деплоя приложение (API + фронтенд) доступно по адресу `https://testing-system.onrender.com` (или имя, которое выдаст Render).

Ключи `TS_*` Render генерирует сам. Не меняйте `TS_ENCRYPTION_KEY` после первого запуска. База — Postgres (`testing-db`); демо-пользователи в Production не создаются.
