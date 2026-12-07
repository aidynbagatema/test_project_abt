# 4. Диаграммы

Все диаграммы в формате Mermaid и отображаются в GitHub, GitLab, VS Code (расширение Markdown Preview Mermaid Support) и на https://mermaid.live.

## 4.1 Диаграмма вариантов использования (Use Case)

```mermaid
flowchart LR
    Admin([Администратор])
    Teacher([Преподаватель])
    Student([Студент])

    subgraph Система онлайн-тестирования
        UC1((Вход / выход))
        UC2((Управление пользователями))
        UC3((Управление группами))
        UC4((Просмотр журнала аудита))
        UC5((Проверка целостности журнала))
        UC6((Ведение банка вопросов))
        UC7((Создание теста))
        UC8((Назначение теста группе))
        UC9((Просмотр результатов и статистики))
        UC10((Экспорт в CSV))
        UC11((Разбор подозрительных попыток))
        UC12((Прохождение теста))
        UC13((Просмотр своих результатов))
    end

    Admin --- UC1 & UC2 & UC3 & UC4 & UC5
    Teacher --- UC1 & UC6 & UC7 & UC8 & UC9 & UC10 & UC11
    Student --- UC1 & UC12 & UC13
    UC12 -. include .-> UC1
```

## 4.2 ER-диаграмма базы данных

Поля с суффиксом `Enc` хранятся зашифрованными (AES-256-GCM).

```mermaid
erDiagram
    USER ||--o{ GROUP_MEMBER : "состоит"
    GROUP ||--o{ GROUP_MEMBER : "включает"
    USER ||--o{ REFRESH_TOKEN : "имеет"
    USER ||--o{ QUESTION : "автор"
    USER ||--o{ TEST : "автор"
    QUESTION ||--|{ ANSWER_OPTION : "содержит"
    TEST ||--|{ TEST_QUESTION : "включает"
    QUESTION ||--o{ TEST_QUESTION : "используется"
    TEST ||--o{ TEST_ASSIGNMENT : "назначен"
    GROUP ||--o{ TEST_ASSIGNMENT : "получает"
    TEST ||--o{ ATTEMPT : "проходят"
    USER ||--o{ ATTEMPT : "студент"
    ATTEMPT ||--o{ ATTEMPT_ANSWER : "содержит"
    ATTEMPT ||--o{ ATTEMPT_EVENT : "журнал событий"
    TEST_QUESTION ||--o{ ATTEMPT_ANSWER : "на вопрос"

    USER {
        guid Id PK
        string Login UK
        string FullName
        string PasswordHash
        string Role
        int FailedLoginCount
        datetime LockoutEnd
        bool IsActive
    }
    GROUP {
        guid Id PK
        string Name UK
    }
    GROUP_MEMBER {
        guid UserId FK
        guid GroupId FK
    }
    REFRESH_TOKEN {
        guid Id PK
        guid UserId FK
        guid FamilyId
        string TokenHash
        datetime ExpiresAt
        datetime RevokedAt
        guid ReplacedById
    }
    QUESTION {
        guid Id PK
        guid AuthorId FK
        string Type
        string TextEnc
        string CorrectTextEnc
        decimal Points
    }
    ANSWER_OPTION {
        guid Id PK
        guid QuestionId FK
        string TextEnc
        string IsCorrectEnc
    }
    TEST {
        guid Id PK
        guid AuthorId FK
        string Title
        int DurationMinutes
        int MaxAttempts
        datetime AvailableFrom
        datetime AvailableTo
    }
    TEST_QUESTION {
        guid Id PK
        guid TestId FK
        guid QuestionId FK
        int Position
    }
    TEST_ASSIGNMENT {
        guid TestId FK
        guid GroupId FK
    }
    ATTEMPT {
        guid Id PK
        guid TestId FK
        guid StudentId FK
        int Number
        int Seed
        string Status
        datetime StartedAt
        datetime Deadline
        datetime FinishedAt
        string DeviceHash
        decimal Score
        decimal MaxScore
        int SuspicionScore
        bool Flagged
        string ResultSignature
    }
    ATTEMPT_ANSWER {
        guid Id PK
        guid AttemptId FK
        guid TestQuestionId FK
        string AnswerJson
    }
    ATTEMPT_EVENT {
        guid Id PK
        guid AttemptId FK
        string Type
        datetime At
        string Details
    }
    AUDIT_LOG {
        long Id PK
        datetime At
        guid ActorId
        string Action
        string Details
        string Ip
        string PrevHash
        string Hash
    }
```

## 4.3 Диаграмма классов ключевых сущностей и сервисов

```mermaid
classDiagram
    class User {
        +Guid Id
        +string Login
        +string PasswordHash
        +Role Role
        +int FailedLoginCount
        +DateTime? LockoutEnd
        +RegisterFailure()
        +IsLockedOut(now) bool
    }
    class Question {
        +Guid Id
        +QuestionType Type
        +string Text
        +List~AnswerOption~ Options
    }
    class Test {
        +string Title
        +int DurationMinutes
        +int MaxAttempts
        +IsAvailable(now) bool
    }
    class Attempt {
        +int Seed
        +AttemptStatus Status
        +DateTime Deadline
        +decimal Score
        +int SuspicionScore
        +string ResultSignature
        +Finish(now)
    }
    class AttemptEvent {
        +EventType Type
        +DateTime At
    }
    class AuditLog {
        +long Id
        +string PrevHash
        +string Hash
    }
    class IPasswordHasher {
        <<interface>>
        +Hash(password) string
        +Verify(password, hash) bool
    }
    class IEncryptor {
        <<interface>>
        +Encrypt(plain, aad) string
        +Decrypt(cipher, aad) string
    }
    class IResultSigner {
        <<interface>>
        +Sign(attempt) string
        +Verify(attempt) bool
    }
    class IAuditService {
        <<interface>>
        +Write(action, details)
        +VerifyChain() ChainReport
    }
    class ISuspicionScorer {
        <<interface>>
        +Score(events) int
    }
    class Argon2PasswordHasher
    class AesGcmEncryptor
    class HmacResultSigner
    class AuditService
    class SuspicionScorer

    IPasswordHasher <|.. Argon2PasswordHasher
    IEncryptor <|.. AesGcmEncryptor
    IResultSigner <|.. HmacResultSigner
    IAuditService <|.. AuditService
    ISuspicionScorer <|.. SuspicionScorer
    Test "1" --> "*" Attempt
    User "1" --> "*" Attempt
    Test "*" --> "*" Question
    Attempt "1" --> "*" AttemptEvent
    AuditService ..> AuditLog
    HmacResultSigner ..> Attempt
    SuspicionScorer ..> AttemptEvent
```

## 4.4 Диаграммы последовательности

### Вход с блокировкой, JWT и refresh-токеном

```mermaid
sequenceDiagram
    actor U as Пользователь
    participant W as Web (React)
    participant A as API / AuthController
    participant S as AuthService
    participant H as PasswordHasher
    participant D as БД
    participant L as Audit

    U->>W: логин и пароль
    W->>A: POST /api/auth/login (rate limit)
    A->>S: Login(login, password)
    S->>D: найти пользователя
    alt заблокирован (LockoutEnd > now)
        S->>L: LoginBlocked
        S-->>A: 423 Locked
    else проверка пароля
        S->>H: Verify(password, hash)
        alt неверный пароль
            S->>D: FailedLoginCount++ (при 5 → LockoutEnd)
            S->>L: LoginFailed
            S-->>A: 401 (одинаковый ответ для всех причин)
        else верный пароль
            S->>D: сброс счётчика, сохранить хеш refresh-токена
            S->>L: LoginSuccess
            S-->>A: access JWT (10 мин) + refresh
            A-->>W: JWT в теле, refresh в HttpOnly cookie
        end
    end
    Note over W,A: Обновление: POST /api/auth/refresh. Старый refresh отзывается, выдаётся новый. Повторное предъявление старого → отзыв всей цепочки.
```

### Прохождение теста

```mermaid
sequenceDiagram
    actor St as Студент
    participant W as Web
    participant A as API / Attempts
    participant S as AttemptService
    participant C as AesGcmEncryptor
    participant D as БД

    St->>W: «Начать тест»
    W->>A: POST /api/tests/{id}/attempts (+ deviceId)
    A->>S: Start(student, test, device)
    S->>D: проверка назначения, окна доступа, лимита попыток
    S->>D: нет активной попытки (запрет параллельных)
    S->>D: создать Attempt (Seed, Deadline, DeviceHash)
    S->>C: расшифровать вопросы
    S-->>W: вопросы в порядке по Seed, БЕЗ правильных ответов
    loop пока идёт тест
        W->>A: PUT /api/attempts/{id}/answers/{q} (rate limit)
        A->>S: SaveAnswer (владелец? устройство? дедлайн?)
        S->>D: upsert ответа
        W->>A: POST /api/attempts/{id}/events (blur, copy, fullscreen_exit…)
        A->>D: сохранить событие
    end
    alt студент нажал «Завершить» или истёк таймер
        W->>A: POST /api/attempts/{id}/finish
        Note over S: см. диаграмму «Подпись результата»
        S-->>W: итог + правильные ответы
    end
```

### Подпись и проверка результата

```mermaid
sequenceDiagram
    participant S as AttemptService
    participant C as AesGcmEncryptor
    participant G as SuspicionScorer
    participant Sg as ResultSigner (HMAC-SHA256)
    participant D as БД
    participant L as Audit
    participant R as ResultService

    S->>C: расшифровать правильные ответы
    S->>S: проверка ответов, Score / MaxScore
    S->>G: Score(events)
    G-->>S: SuspicionScore
    S->>Sg: Sign(AttemptId, StudentId, TestId, Score, MaxScore, FinishedAt)
    Sg-->>S: HMAC (ключ из окружения)
    S->>D: сохранить Score, статус Finished, ResultSignature
    S->>L: AttemptFinished (запись в цепочку хешей)

    Note over R,D: Позже, при чтении результата
    R->>D: загрузить попытку
    R->>Sg: Verify(поля, ResultSignature)
    alt подпись совпала (сравнение за постоянное время)
        R-->>R: результат отдаётся как есть
    else подпись не совпала
        R->>L: IntegrityViolation
        R-->>R: пометка «целостность нарушена», оценка не показывается
    end
```

## 4.5 DFD уровня 0 (контекстная)

```mermaid
flowchart LR
    St[Студент]
    Te[Преподаватель]
    Ad[Администратор]
    SYS((Система онлайн-тестирования))

    St -- учётные данные, ответы, события --> SYS
    SYS -- вопросы, результаты --> St
    Te -- вопросы, тесты, назначения --> SYS
    SYS -- результаты, статистика, CSV, флаги --> Te
    Ad -- управление пользователями --> SYS
    SYS -- журнал аудита, отчёт целостности --> Ad
```

## 4.6 DFD уровня 1

```mermaid
flowchart TB
    St[Студент]
    Te[Преподаватель]
    Ad[Администратор]

    P1((1. Аутентификация и авторизация))
    P2((2. Управление тестами и вопросами))
    P3((3. Прохождение теста))
    P4((4. Проверка и подпись результата))
    P5((5. Антисписывание))
    P6((6. Аудит))
    P7((7. Управление пользователями))

    D1[(D1 Пользователи и токены)]
    D2[(D2 Вопросы, тесты — зашифровано)]
    D3[(D3 Попытки и ответы)]
    D4[(D4 Результаты с подписью)]
    D5[(D5 Журнал аудита — цепочка хешей)]
    K[[Ключи: переменные окружения]]

    St & Te & Ad -- логин, пароль --> P1
    P1 <--> D1
    P1 -- запись событий --> P6
    Te -- вопросы, тесты --> P2
    P2 <--> D2
    K -.-> P2
    St -- ответы --> P3
    P3 <--> D3
    D2 -- вопросы без ответов --> P3
    P3 -- попытка завершена --> P4
    D2 -- правильные ответы --> P4
    K -.-> P4
    P4 --> D4
    P4 -- оценка --> St
    St -- события браузера --> P5
    P5 --> D3
    P5 -- подозрительность --> P4
    D4 & D3 --> Te
    Ad --> P7
    P7 <--> D1
    P7 --> P6
    P2 --> P6
    P4 --> P6
    P6 --> D5
    D5 --> Ad
```

## 4.7 Диаграмма развёртывания

```mermaid
flowchart TB
    subgraph Client[Клиент: браузер]
        SPA[React SPA]
    end
    subgraph Server[Сервер приложений]
        RP[Reverse proxy / Kestrel — HTTPS, HSTS]
        API[ASP.NET Core Web API]
        SEC[Модуль Security]
        ENV[(Переменные окружения: ключи)]
        API --- SEC
        SEC -.-> ENV
        RP --> API
    end
    subgraph Data[Хранилище]
        DB[(SQLite / PostgreSQL)]
        BK[(Резервные копии)]
    end
    SPA -- HTTPS REST + JSON --> RP
    API -- EF Core, параметризованные запросы --> DB
    DB -- копирование --> BK
```
