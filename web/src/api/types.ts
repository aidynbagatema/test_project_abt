export type Role = 'Admin' | 'Teacher' | 'Student';
export type QuestionType = 'Single' | 'Multiple' | 'Text';
export type AttemptStatus = 'InProgress' | 'Finished';

export interface UserDto { id: string; login: string; fullName: string; role: Role; isActive: boolean }
export interface LoginResponse { accessToken: string; expiresAt: string; user: UserDto }
export interface RefreshResponse { accessToken: string; expiresAt: string }
export interface GroupDto { id: string; name: string; memberIds: string[] }

export interface OptionInput { text: string; isCorrect: boolean }
export interface SubjectDto { id: string; name: string; questionCount: number; testCount: number; canManage: boolean }
export interface QuestionInput { subjectId?: string | null; type: QuestionType; text: string; correctText: string | null; points: number; options: OptionInput[] | null }
export interface OptionDto { id: string; text: string; isCorrect: boolean }
export interface QuestionDto { subjectId: string | null; id: string; type: QuestionType; text: string; correctText: string; points: number; corrupted: boolean; options: OptionDto[] }

export interface TestInput { subjectId?: string | null; title: string; durationMinutes: number; maxAttempts: number; availableFrom: string; availableTo: string; questionIds: string[] }
export interface TestDto { subjectId: string | null; id: string; title: string; durationMinutes: number; maxAttempts: number; availableFrom: string; availableTo: string; questionIds: string[]; groupIds: string[]; hasAttempts: boolean }

export interface MyTestDto { id: string; title: string; durationMinutes: number; maxAttempts: number; availableFrom: string; availableTo: string; attemptsUsed: number; activeAttemptId: string | null; isAvailableNow: boolean; subjectName: string | null }
export interface AnswerPayload { optionIds: string[] | null; text: string | null }
export interface AttemptOptionView { id: string; text: string }
export interface AttemptQuestionView { testQuestionId: string; type: QuestionType; text: string; points: number; options: AttemptOptionView[]; answer: AnswerPayload | null }
export interface AttemptView { id: string; testId: string; title: string; status: AttemptStatus; deadline: string; serverTime: string; questions: AttemptQuestionView[] }

export interface ResultQuestionView { testQuestionId: string; type: QuestionType; text: string; points: number; earned: number; isCorrect: boolean; selectedOptionIds: string[]; textAnswer: string | null; options: OptionDto[]; correctText: string | null; needsReview: boolean; manualPoints: number | null; suggestedPoints: number }
export type ReviewState = 'None' | 'Pending' | 'Reviewed'
export interface ResultDto { attemptId: string; testId: string; testTitle: string; studentId: string; studentLogin: string; number: number; finishedAt: string | null; integrityOk: boolean; score: number | null; maxScore: number | null; suspicionScore: number; flagged: boolean; questions: ResultQuestionView[] | null; reviewState: ReviewState; autoScore: number | null; autoMax: number | null }
export interface ResultRow { attemptId: string; studentLogin: string; studentName: string; number: number; finishedAt: string | null; integrityOk: boolean; score: number | null; maxScore: number | null; suspicionScore: number; flagged: boolean; reviewState: ReviewState }
export interface QuestionStat { testQuestionId: string; text: string; answered: number; correct: number; correctRate: number }
export interface TestStats { attempts: number; averageScorePercent: number; questions: QuestionStat[] }

export interface AuditItem { id: number; at: string; actorId: string | null; action: string; details: string; ip: string; hash: string }
export interface AuditPage { total: number; items: AuditItem[] }
export interface ChainReport { isValid: boolean; checked: number; firstBrokenId: number | null; reason: string | null }

export interface AttemptEventDto { type: string; at: string; details: string }
export interface AttemptEventsDto { attemptId: string; studentLogin: string; suspicionScore: number; flagged: boolean; heartbeats: number; counts: Record<string, number>; events: AttemptEventDto[] }
