import { Navigate, Route, Routes } from 'react-router-dom';
import { useAuth } from './auth/AuthContext';
import { Layout } from './components/Layout';
import { HOME, ProtectedRoute } from './components/ProtectedRoute';
import { LoginPage } from './pages/LoginPage';
import { AuditPageView, GroupsPage, UsersPage } from './pages/AdminPages';
import { QuestionsPage, TestResultsPage, TestsPage } from './pages/TeacherPages';
import { AttemptPage, MyTestsPage } from './pages/StudentPages';
import { SubjectsPage } from './pages/SubjectsPage';
import { MyResultsPage, ResultDetailPage } from './pages/ResultPages';

function Root() {
  const { user, loading } = useAuth();
  if (loading) return <p className="muted pad">Загрузка…</p>;
  return <Navigate to={user ? HOME[user.role] : '/login'} replace />;
}

export function App() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route path="/" element={<Root />} />
      <Route element={<Layout />}>
        <Route element={<ProtectedRoute role="Admin" />}>
          <Route path="/admin/users" element={<UsersPage />} />
          <Route path="/admin/groups" element={<GroupsPage />} />
          <Route path="/admin/subjects" element={<SubjectsPage />} />
          <Route path="/admin/audit" element={<AuditPageView />} />
        </Route>
        <Route element={<ProtectedRoute role="Teacher" />}>
          <Route path="/teacher/subjects" element={<SubjectsPage />} />
          <Route path="/teacher/questions" element={<QuestionsPage />} />
          <Route path="/teacher/tests" element={<TestsPage />} />
          <Route path="/teacher/tests/:id/results" element={<TestResultsPage />} />
          <Route path="/teacher/results/:attemptId" element={<ResultDetailPage backTo="/teacher/tests" showEvents />} />
        </Route>
        <Route element={<ProtectedRoute role="Student" />}>
          <Route path="/student/tests" element={<MyTestsPage />} />
          <Route path="/student/attempt/:id" element={<AttemptPage />} />
          <Route path="/student/results" element={<MyResultsPage />} />
          <Route path="/student/results/:attemptId" element={<ResultDetailPage backTo="/student/results" />} />
        </Route>
      </Route>
      <Route path="*" element={<Root />} />
    </Routes>
  );
}
