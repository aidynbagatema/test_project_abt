# 6. План тестирования и фактические результаты

## 6.1 Уровни

| Уровень | Инструмент | Что проверяется | Объём |
|---|---|---|---|
| Модульные | xUnit (`tests/TestingSystem.Security.Tests`) | Хеширование, политика паролей, AES-GCM, подпись, цепочка аудита, подозрительность, ключи, маскирование логов, JWT | 73 теста |
| Интеграционные | xUnit + `WebApplicationFactory` + файловая SQLite на каждый класс (`tests/TestingSystem.Api.Tests`) | Сквозные сценарии API, RBAC, блокировка, подмена данных в БД «снаружи», шифрование, время (управляемые часы) | 82 теста |
| Фронтенд | Vitest + Testing Library (`web/src/**/*.test.*`) | API-клиент и refresh, сборщик событий антисписывания, страница прохождения, роли, вход, XSS, разбор попытки, редактирование теста | 63 теста |
| Ручные | по сценариям в п. 6.5 | Работа в настоящем браузере | **не проводились** (см. п. 6.5) |

## 6.2 Тест-кейсы безопасности

Результат: ✔ — автотест проходит. Ссылки вида `Класс.Метод` относятся к `Api.Tests`, `Security.Tests` или Vitest (указано).

| ID | Угроза | Шаги | Ожидаемый результат | Автотест | Результат |
|---|---|---|---|---|---|
| SEC-01 | Подбор пароля (T1) | 6 раз подряд войти с неверным паролем | После 5-й неудачи учётная запись блокируется (423); верный пароль в период блокировки тоже отклоняется; запись `LoginBlocked` в аудите; через 15 мин вход возможен | `AuthTests.Lockout_After_FiveFailures`, `AuthTests.Lockout_Expires_After15Minutes`; `Security.UserLockoutTests` | ✔ |
| SEC-02 | Rate limiting входа (T15) | 30 запросов входа за минуту с одного IP (лимит 10) | 10 получают 401, остальные 20 — 429 | `HttpProtectionTests.Login_IsRateLimited` | ✔ |
| SEC-03 | Слабый пароль (T1) | Создать пользователя с паролем `12345` и др. | 400, сообщение о нарушении политики | `Security.PasswordPolicyTests`, `AuthTests.CreateUser_WithWeakPassword_Returns400` | ✔ |
| SEC-04 | Хранение пароля (T1) | Прочитать `PasswordHash` из БД | Строка Argon2id, не равна паролю; одинаковые пароли дают разные хеши | `Security.PasswordHasherTests.Salt_MakesHashesDifferent`, `AuthTests.PasswordHash_InDatabase_IsArgon2id_NotPlaintext` | ✔ |
| SEC-05 | IDOR (T12) | Студент B запрашивает результат студента A (и пытается читать/завершать/слать события в чужую попытку) | 404, содержимое не раскрыто | `AuthorizationTests.Student_Cannot_Read_Foreign_Result`, `AuthorizationTests.Teacher_Cannot_See_Other_Teachers_Tests_Questions_Or_Results` | ✔ |
| SEC-06 | Повышение привилегий (T17) | Студент вызывает `POST /api/tests`, `GET /api/audit` и др.; преподаватель — админские | 403; аноним — 401 | `AuthorizationTests.Student_Cannot_Call_Teacher_Or_Admin_Endpoints` (+ `Teacher_…`, `Admin_…`, `Anonymous_…`) | ✔ |
| SEC-07 | Правильные ответы до конца теста (T11) | Студент запрашивает вопросы активной попытки | В JSON нет `isCorrect`, `correctText`, текст правильного ответа; результат активной попытки недоступен (409) | `AttemptTests.ActiveAttempt_DoesNotLeakCorrectAnswers` | ✔ |
| SEC-08 | Подмена оценки в БД (T4) | Прямым SQL изменить `Score` (или `StudentId`) завершённой попытки | Подпись не совпала → «целостность нарушена», оценка не отдаётся, исключена из статистики, в аудите `IntegrityViolation` | `IntegrityTests.TamperedScore_IsDetected`, `TamperedStudentOrSignature_IsDetected`, `TamperedStatistics_ExcludeBrokenAttempts`; `Security.ResultSignerTests` | ✔ |
| SEC-09 | Подмена шифртекста (T5) | Скопировать зашифрованный текст вопроса A в вопрос B | Расшифровка B не проходит (AAD), запись помечена повреждённой, старт теста блокируется, событие в аудите | `EncryptionTests.CiphertextMovedBetweenRecords_IsDetected`, `CorruptedQuestion_BlocksTestStart_…`; `Security.EncryptionTests.CiphertextMovedBetweenRecords_Fails` | ✔ |
| SEC-10 | Чтение БД (T10) | Прочитать таблицы `Questions`, `AnswerOptions` напрямую | Открытого текста нет, формат `v1.nonce.ciphertext.tag` | `EncryptionTests.DatabaseDoesNotContainPlaintext` | ✔ |
| SEC-11 | Повтор refresh-токена (T2) | Использовать один refresh дважды | Второй раз 401, вся цепочка отозвана, запись в аудите; в БД только хеш токена | `TokenTests.ReusedRefreshToken_RevokesChain`, `TokenTests.RefreshToken_IsStoredOnlyAsHash` | ✔ |
| SEC-12 | Токен после выхода (T2) | Выйти, затем вызвать API со старым access-токеном | 401; refresh тоже недействителен | `TokenTests.AccessToken_RejectedAfterLogout`; `AuthTests.DeactivatedUser_LosesAccessImmediately` | ✔ |
| SEC-13 | Истёкший/поддельный токен (T2) | Токен с истёкшим сроком; `alg=none`; мусор; подмена роли в payload | 401 | `TokenTests.ExpiredToken_Rejected`, `ForgedAndGarbageTokens_Rejected`, `TamperedRoleClaim_Rejected`; `Security.RefreshAndJwtTests` | ✔ |
| SEC-14 | XSS в тексте вопроса (T19) | Вопрос с `<script>…`, `<img onerror>`, `<svg onload>`, `<iframe>`; открыть как студент, в результате и в событиях | Выводится как текст, элементы не создаются, CSP присутствует; `dangerouslySetInnerHTML` не используется | Vitest `QuestionView.xss.test.tsx`, `Stage4.test.tsx`; `HttpProtectionTests.SecurityHeaders_…` | ✔ |
| SEC-15 | SQL-инъекция (T7) | Логин `' OR '1'='1' --` | 401, без ошибок сервера, БД цела | `AuthTests.SqlInjectionInLogin_IsHarmless`; `GroupAndUserAdminTests.Users_DuplicateLogin_InvalidLogin_RoleChange` | ✔ |
| SEC-16 | Параллельное прохождение (T3) | Начать вторую попытку при активной первой | 409 | `AttemptTests.ParallelAttempt_Rejected` | ✔ |
| SEC-17 | Другое устройство (T3) | Запрос с другим / без `X-Device-Id` | 403, событие `device_mismatch`, рост подозрительности, запись аудита | `AttemptTests.DeviceMismatch_Rejected_And_RaisesSuspicion` | ✔ |
| SEC-18 | Ответ после таймера (T22) | Отправить ответ после дедлайна | 409; попытка автозавершена, засчитаны только ответы, данные вовремя | `DeadlineTests.AnswerAfterDeadline_Rejected_And_AttemptAutoFinished` | ✔ |
| SEC-19 | Повторное завершение (T22) | Дважды вызвать `finish`; править ответ после завершения | Идемпотентно, подпись и оценка не меняются, ответ после завершения — 409, одна запись в аудите | `AttemptTests.Finish_IsIdempotent` | ✔ |
| SEC-20 | Правка журнала аудита (T9) | Изменить `Details` одной записи, удалить другую | `VerifyChain` возвращает первую повреждённую запись; удаление обнаруживается; пересчёт без ключа обнаруживается | `Security.AuditChainTests` (изменение, удаление, перестановка, пересчёт без ключа), `AuditApiTests.Modification_And_Deletion_Detected`, `Deletion_Alone_IsDetected` | ✔ |
| SEC-21 | Защитные заголовки (T14, T19) | Запросить успешный ресурс, ошибку 401, 404, 500 | Есть CSP, HSTS, X-Frame-Options, X-Content-Type-Options, Referrer-Policy; нет заголовка `Server` | `HttpProtectionTests.SecurityHeaders_Present_OnSuccess_Errors_And_Unauthorized` | ✔ |
| SEC-22 | Утечка в ошибках и логах (T13) | Спровоцировать исключение; пройти вход с неверным паролем | `ProblemDetails` без стек-трейса и внутренних сообщений; в логах нет паролей и токенов, секреты замаскированы | `HttpProtectionTests.Exception_ReturnsProblemDetails_…`, `Logs_DoNotContain_Passwords_OrTokens_…`; `Security.SensitiveDataFilterTests` | ✔ |
| SEC-23 | CSRF на refresh/logout (T20) | `POST /api/auth/refresh` и `logout` без `X-Requested-With` | 403 | `AuthTests.Refresh_WithoutCsrfHeader_Rejected`, `TokenTests.Logout_WithoutCsrfHeader_Rejected` | ✔ |
| SEC-24 | Антисписывание (T21) | Отправить события blur ×5, paste ×2; нештатные типы событий | `SuspicionScore` = 35, попытка помечена; клиент не может слать серверное `device_mismatch` | `Security.SuspicionScorerTests`, `AttemptTests.SuspiciousEvents_FlagTheAttemptForTeacher`, `InvalidAnswers_AreRejected`; Vitest `attemptGuard.test.ts` | ✔ |
| SEC-25 | Секреты в репозитории / запуск без ключей (NFR-07) | Production без `TS_*`; `git add -A` с `.env`, `.dev-keys.json`, `*.db`, `backups/`, `*.pfx` | Приложение не стартует; перечисленные файлы игнорируются, отслеживается только `.env.example` | `HttpProtectionTests.Production_WithoutKeys_ApplicationRefusesToStart`, `Security.KeyProviderTests`; проверка git на копии проекта | ✔ |

## 6.3 Функциональные тест-кейсы

| ID | Сценарий | Ожидаемый результат | Автотест | Результат |
|---|---|---|---|---|
| FUN-01 | Преподаватель создаёт вопрос каждого типа, редактирует и удаляет | Сохраняется, в БД зашифрован; невалидные данные — 400; вопрос из теста удалить нельзя | `EncryptionTests.QuestionValidation`, `QuestionUpdateAndDelete`, `DatabaseDoesNotContainPlaintext` | ✔ |
| FUN-02 | Два студента открывают один тест | Порядок вопросов и вариантов отличается | `AttemptTests.DifferentStudents_GetDifferentOrder` | ✔ |
| FUN-03 | Перезагрузка страницы во время теста | Порядок прежний, ответы восстановлены, «Мои тесты» знает об активной попытке | `AttemptTests.Reload_KeepsOrder_And_RestoresAnswers`; Vitest `AttemptPage.test.tsx` | ✔ (API); в браузере — не проводилось |
| FUN-04 | Таймер истёк | Попытка завершена автоматически, балл рассчитан; клиент завершает тест по нулю на таймере | `DeadlineTests.OpeningExpiredAttempt_AutoFinishes`, `ExpiredActiveAttempt_…`; Vitest `AttemptPage.test.tsx` | ✔ |
| FUN-05 | Проверка вопросов всех типов | Одиночный — всё или ничего; множественный — полное совпадение; текст — без учёта регистра и лишних пробелов | `AttemptTests.Grading_AllTypes`, `AllCorrectAnswers_GiveFullScore_…` | ✔ |
| FUN-06 | Лимит попыток исчерпан | Новая попытка запрещена | `AttemptTests.AttemptLimit_IsEnforced` | ✔ |
| FUN-07 | Тест вне окна доступа / не назначен группе | Старт запрещён | `AttemptTests.OutsideAvailabilityWindow_StartDenied`, `AuthorizationTests.Student_Cannot_Start_Test_Not_Assigned_To_Their_Group` | ✔ |
| FUN-08 | Экспорт CSV | UTF-8 BOM; ячейки с `=`, `+`, `-`, `@` экранируются | `AttemptTests.CsvExport_HasBom_AndNeutralizesFormulas`, `Csv_Escaping` | ✔ (файл; открытие в Excel — вручную не проверялось) |
| FUN-09 | Статистика | Средний балл и доля верных ответов по вопросам; нарушенные попытки исключаются | `AttemptTests.Statistics_AverageAndPerQuestionRates`, `IntegrityTests.TamperedStatistics_…` | ✔ |
| FUN-10 | Редактирование теста | Меняются поля и состав вопросов (порядок сохраняется), назначения групп сохраняются; после первой попытки — 409 и кнопка «Изменить» недоступна; чужой тест — 404 | `TestEditingTests.*`; Vitest `Stage4.test.tsx` («Редактирование теста») | ✔ |
| FUN-11 | События антисписывания в разборе попытки | Преподаватель видит счётчики и таблицу событий (heartbeat свёрнут); студент, админ, чужой преподаватель, аноним — нет | `AttemptEventsApiTests.*`; Vitest `Stage4.test.tsx` («События антисписывания…») | ✔ |
| FUN-12 | Резервные копии | Копия создаётся, является рабочей БД, пишется аудит; хранятся 10 последних | `AuditApiTests.Backup_CreatesRestorableCopy_…`, `BackupRetentionTests.OnlyLastTenBackupsAreKept` | ✔ |
| FUN-13 | Администрирование | Группы (только студенты), дубликаты логина, блокировка, сброс пароля завершает сессии, нельзя заблокировать себя | `GroupAndUserAdminTests.*`, `AuthTests.PasswordReset_…`, `Admin_CannotDeactivateOrDemoteSelf` | ✔ |
| FUN-14 | Загрузка `.env` | Значения из окружения приоритетнее, пустые значения шаблона игнорируются | `DotEnvTests.*` | ✔ |

## 6.4 Критерии приёмки

| Критерий | Результат |
|---|---|
| Все автотесты проходят (`dotnet test`, `npm test`) | ✔ 73 + 82 + 63 = **218 из 218** |
| Все кейсы SEC-01…SEC-25 выполнены (автоматически или вручную) | ✔ все автоматически; ручной проверки в браузере не было |
| Сборка без предупреждений и ошибок | ✔ `dotnet build` — 0 предупреждений, 0 ошибок; `tsc --noEmit` и `vite build` — без ошибок |

## 6.5 Что не проверялось

Эти проверки автотестами не заменяются, их нужно провести вручную перед сдачей:

1. Прохождение теста в Chrome/Edge/Firefox: реальные события `blur`, `visibilitychange`, `copy/paste`, `fullscreenchange` (в автотестах они имитируются в jsdom), поведение при сворачивании окна и открытых DevTools.
2. Открытие CSV-экспорта в Excel (кодировка, отображение формул).
3. Нагрузка (NFR-11: ответ ≤ 300 мс при 100 одновременных студентах) — не измерялась.
4. Работа по HTTPS (флаг `Secure` у cookie, HSTS в браузере) и с PostgreSQL — автотесты идут по HTTP на SQLite.
5. Внешний вид и удобство интерфейса (NFR-13), в том числе на разных разрешениях.

## 6.6 Как воспроизвести

```powershell
dotnet test TestingSystem.sln       # 155 тестов, ~30 с
cd web; npm test                    # 63 теста, ~5 с
cd web; npm run build               # проверка типов и production-сборка
```

Результат последнего прогона: Security.Tests — 73/73, Api.Tests — 82/82, Vitest — 63/63.
