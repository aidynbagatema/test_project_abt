# 3. Модель угроз

## 3.1 Защищаемые активы

| ID | Актив | Свойство, которое важно | Где хранится |
|---|---|---|---|
| A1 | Тексты вопросов и правильные ответы | конфиденциальность, целостность | БД (зашифрованы) |
| A2 | Результаты и оценки | целостность, подлинность | БД (с подписью) |
| A3 | Учётные данные (пароли, токены) | конфиденциальность | БД (хеши) |
| A4 | Персональные данные студентов | конфиденциальность | БД |
| A5 | Журнал аудита | целостность, неотказуемость | БД (цепочка хешей) |
| A6 | Ключи шифрования и подписи | конфиденциальность | переменные окружения / secrets |
| A7 | Доступность сервиса во время теста | доступность | сервер |

## 3.2 Модель нарушителя

| Нарушитель | Возможности | Мотивация |
|---|---|---|
| H1. Недобросовестный студент | Легитимная учётная запись, браузер, DevTools, второй компьютер/телефон | Узнать ответы, списать, улучшить оценку |
| H2. Внешний злоумышленник | Доступ к сети, публичный URL, подбор паролей | Захват учётных записей, утечка вопросов |
| H3. Недобросовестный преподаватель | Права преподавателя | Тайно изменить оценку, прочитать чужие тесты |
| H4. Внутренний с доступом к БД (администратор БД, утёкший бэкап) | Чтение и запись файла БД, но **без** ключей из окружения | Прочитать вопросы, изменить оценки, стереть следы |

Вне модели: полная компрометация сервера вместе с ключами, физический доступ к процессу в памяти.

## 3.3 Угрозы STRIDE и меры защиты

Пути указаны относительно `src/` (если не начинаются с `web/` или `tests/`). Классы `RateLimitingExtensions`, `CsrfGuard`, `SecurityHeadersMiddleware` находятся в одном файле `Security/Http/HttpProtection.cs`, `DeviceBinding` — в `Security/AntiCheat/SuspicionScorer.cs`.

| № | STRIDE | Угроза | Нарушитель | Мера | Где реализовано |
|---|---|---|---|---|---|
| T1 | **S**poofing | Подбор/перебор пароля | H2, H1 | Argon2id, политика паролей, блокировка после 5 попыток, rate limiting входа | `Security/Authentication/PasswordHasher.cs`, `PasswordPolicy.cs`, `Api/Services/AuthService.cs`, `Security/Http/HttpProtection.cs` (`RateLimitingExtensions`) |
| T2 | S | Кража/повтор access- или refresh-токена | H2 | Короткий JWT (10 мин), одноразовый refresh с ротацией и обнаружением повторного использования, выход отзывает токены | `Security/Authentication/JwtTokenService.cs`, `RefreshTokenService.cs`, `Api/Services/AuthService.cs`, `Api/Program.cs` (проверка отзыва jti и роли при каждом запросе) |
| T3 | S | Прохождение теста за другого / с двух устройств | H1 | Привязка попытки к случайному идентификатору устройства (в БД только хеш; клиент передаёт его в заголовке `X-Device-Id`), запрет параллельных попыток | `Api/Services/AttemptService.cs`, `Security/AntiCheat/SuspicionScorer.cs` (`DeviceBinding`), `web/src/api/client.ts` (`X-Device-Id`) |
| T4 | **T**ampering | Изменение оценки в БД | H4, H3 | HMAC-SHA256 подпись результата, проверка при каждом чтении, флаг «целостность нарушена» | `Security/Cryptography/ResultSigner.cs`, `Api/Services/ResultService.cs` |
| T5 | T | Подмена вопросов/ответов в БД | H4 | AES-256-GCM с привязкой к идентификатору записи (AAD): перенос шифртекста между записями не проходит проверку | `Security/Cryptography/AesGcmEncryptor.cs`, `Infrastructure/AppDbContext.cs` (шифрование при сохранении и расшифровка при материализации) |
| T6 | T | Модификация ответа студента в запросе (чужой вопрос, чужая попытка) | H1 | Проверка владельца попытки на сервере, валидация принадлежности вопроса тесту | `Api/Services/AttemptService.cs` |
| T7 | T | SQL-инъекция | H1, H2 | Только EF Core (параметризованные запросы); единственный сырой SQL — `VACUUM INTO` для резервной копии, путь передаётся параметром | `Infrastructure/AppDbContext.cs`, `Infrastructure/InfrastructureServices.cs` |
| T8 | **R**epudiation | Преподаватель отрицает изменение оценки/теста | H3 | Аудит с цепочкой хешей, запись актора, времени и IP | `Security/Audit/AuditChain.cs`, `AuditService.cs`, `Infrastructure/InfrastructureServices.cs` (`EfAuditStore`) |
| T9 | R | Тихое удаление/правка записи аудита | H4 | Каждая запись содержит хеш предыдущей; проверка цепочки в админке выявляет разрыв | `Security/Audit/AuditChain.cs`, `Api/Controllers/AdminControllers.cs` (`AuditController`) |
| T10 | **I**nformation disclosure | Чтение вопросов из БД/бэкапа | H4 | Шифрование AES-256-GCM, ключ вне БД и вне репозитория | `Security/Cryptography/AesGcmEncryptor.cs`, `Security/KeyProvider.cs` |
| T11 | I | Получение правильных ответов через API до окончания теста | H1 | DTO для студента не содержит правильных ответов; показ только после завершения попытки | `Api/Dtos.cs` (`AttemptView` без признаков правильности), `Api/Services/AttemptService.cs`, `Api/Services/ResultService.cs` |
| T12 | I | Просмотр чужих результатов (IDOR) | H1, H3 | RBAC + проверка владения на уровне данных | `Api/Controllers/*` (`[Authorize(Roles)]`), `Api/Services/ResultService.cs` |
| T13 | I | Утечка секретов в логах/ошибках | H2 | Глобальный обработчик ошибок, маскирование, без стек-трейсов клиенту | `Api/Infrastructure/ApiSupport.cs` (`ErrorHandlingMiddleware`), `Security/Logging/SensitiveDataFilter.cs` (`MaskingLoggerProvider`), `Api/Program.cs` |
| T14 | I | Перехват трафика | H2 | HTTPS-редирект вне Development, заголовок HSTS; TLS терминируется на Kestrel или reverse proxy | `Api/Program.cs`, `Security/Http/HttpProtection.cs` (`SecurityHeadersMiddleware`) |
| T15 | **D**oS | Заваливание входа и отправки ответов запросами | H2, H1 | Rate limiting по IP и пользователю | `Security/Http/HttpProtection.cs` (`RateLimitingExtensions`), `Api/Controllers/AuthController.cs`, `StudentControllers.cs` (атрибуты `[EnableRateLimiting]`) |
| T16 | D | Потеря данных | — | Резервное копирование БД (при старте и по запросу админа, хранятся 10 последних) | `Infrastructure/InfrastructureServices.cs` (`BackupService`), `Api/Controllers/AdminControllers.cs` |
| T17 | **E**levation of privilege | Студент вызывает методы преподавателя/админа | H1 | RBAC на эндпоинтах, роль берётся из подписанного JWT и сверяется с БД | `Api/Controllers/*`, `Program.cs` |
| T18 | E | Повышение роли через регистрацию/изменение профиля | H1 | Нет публичной регистрации, роль не принимается из пользовательского ввода | `Api/Controllers/AdminControllers.cs` (`UsersController`) |
| T19 | T/I | XSS в тексте вопроса, названии теста | H3, H1 | React экранирует вывод, `dangerouslySetInnerHTML` не используется, CSP без `unsafe-inline` для скриптов, валидация длины и символов на сервере | `web/src/components/QuestionView.tsx`, `web/src/pages/*`, `Security/Http/HttpProtection.cs` (CSP), `Api/Controllers/TeacherControllers.cs` (валидация длины); тесты: `web/src/components/QuestionView.xss.test.tsx` |
| T20 | S/T | CSRF | H2 | Access-токен в заголовке `Authorization` (не cookie); refresh-cookie `HttpOnly; SameSite=Strict` + обязательный заголовок `X-Requested-With` на `refresh` и `logout` (проверка Origin не выполняется — достаточно SameSite=Strict и кастомного заголовка) | `Api/Controllers/AuthController.cs`, `Security/Http/HttpProtection.cs` (`CsrfGuard`) |
| T21 | — | Списывание: переключение вкладок, копирование, помощь извне | H1 | События в журнале попытки, подсчёт подозрительности, пометка для преподавателя | `Security/AntiCheat/SuspicionScorer.cs`, `Api/Controllers/StudentControllers.cs`, `Api/Services/ResultService.cs` (`GetEventsAsync`, `GET /api/results/{id}/events`), `web/src/guard/attemptGuard.ts`, `web/src/pages/StudentPages.tsx`, `web/src/pages/ResultPages.tsx` (`EventsPanel`) |
| T22 | — | Повторная отправка завершённой попытки / ответ после таймера | H1 | Серверная проверка статуса и дедлайна, идемпотентное завершение; редактирование теста запрещено после первой попытки | `Api/Services/AttemptService.cs`, `Api/Controllers/TeacherControllers.cs` (`TestsController.Update`) |

## 3.4 Остаточные риски

| Риск | Комментарий |
|---|---|
| Фото экрана на телефон, помощь третьего лица | Технически не устраняется без прокторинга; снижается случайным порядком и таймером |
| Компрометация сервера вместе с ключами | Вне модели; рекомендуется KMS/HSM |
| Отключение JS-событий в браузере студентом | Отсутствие событий само по себе подозрительно: фиксируется «молчание» клиента (heartbeat) |
| Ложные срабатывания антисписывания | Решение принимает преподаватель; система только помечает |
