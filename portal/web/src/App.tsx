import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { LogIn, SearchX } from "lucide-react";
import { Component, Suspense, useState, type ReactNode } from "react";
import { BrowserRouter, Route, Routes, useLocation } from "react-router";
import { ApiError, setRepo, signInUrl } from "./api/client";
import { useMe } from "./api/hooks";
import { PageHead, Shell } from "./layout/Shell";
import { ActivityPage } from "./pages/ActivityPage";
import { AdminPage } from "./pages/Admin";
import { BrowsePage } from "./pages/Browse";
import { LibraryPage } from "./pages/Library";
import { CheckInPage } from "./pages/CheckIn";
import { CheckoutsPage } from "./pages/Checkouts";
import { DeletedPage } from "./pages/Deleted";
import { HomePage } from "./pages/Home";
import { MaterialsPage } from "./pages/Materials";
import { NewFilePage } from "./pages/NewFile";
import { DownloadsPage } from "./pages/Downloads";
import { SearchPage } from "./pages/SearchPage";
import { ShopPage } from "./pages/Shop";
import { Button, ButtonLink, Card, EmptyState, Notice, Skeleton, ToastProvider } from "./ui";

import FilePage from "./pages/File";

function makeClient() {
  return new QueryClient({
    defaultOptions: {
      queries: {
        staleTime: 15_000,
        refetchOnWindowFocus: true,
        retry: (n, e) => !(e instanceof ApiError && e.status >= 400 && e.status < 500) && n < 2,
      },
    },
  });
}

class ErrorBoundary extends Component<{ children: ReactNode; resetKey: string }, { error: Error | null; key: string }> {
  state = { error: null as Error | null, key: this.props.resetKey };
  static getDerivedStateFromError(error: Error) {
    return { error };
  }
  static getDerivedStateFromProps(p: { resetKey: string }, s: { key: string; error: Error | null }) {
    return p.resetKey !== s.key ? { error: null, key: p.resetKey } : null;
  }
  render() {
    if (!this.state.error) return this.props.children;
    return (
      <Notice kind="error" title="This page hit a problem">
        <p>{this.state.error.message}</p>
        <p>
          <Button onClick={() => location.reload()}>Reload the page</Button>
        </p>
      </Notice>
    );
  }
}

function Page({ children }: { children: ReactNode }) {
  const loc = useLocation();
  return (
    <ErrorBoundary resetKey={loc.pathname}>
      <Suspense fallback={<Card><Skeleton rows={6} /></Card>}>{children}</Suspense>
    </ErrorBoundary>
  );
}

function NotFound() {
  return (
    <>
      <PageHead title="Page not found" />
      <Card>
        <EmptyState icon={SearchX} title="There is nothing at this address">
          Check the link, or search for the part with the box at the top.
        </EmptyState>
        <div className="card-body center">
          <ButtonLink to="/" kind="primary">
            Go to Home
          </ButtonLink>
        </div>
      </Card>
    </>
  );
}

function SignedOut() {
  return (
    <div className="gate">
      <Card>
        <EmptyState icon={LogIn} title="You are signed out">
          Your Gitea sign in may still be open in this browser. Sign out there too on a shared computer.
        </EmptyState>
        <div className="card-body center">
          <a className="btn btn--primary" href={signInUrl("/")}>
            Sign in again
          </a>
        </div>
      </Card>
    </div>
  );
}

// Set by admins under Admin, Show data from. Kept per browser, so a shared shop PC shows what its admin picked.
function loadRepo() {
  let repo: string | null = null;
  try {
    repo = localStorage.getItem("pdm.repo");
  } catch {
    repo = null;
  }
  setRepo(repo && repo !== "vault" ? repo : null);
}
loadRepo();

function Gate({ children }: { children: ReactNode }) {
  const me = useMe();
  if (me.isPending || (me.error instanceof ApiError && me.error.status === 401)) {
    return <div className="gate"><Card><Skeleton rows={3} label="Checking sign in" /></Card></div>;
  }
  if (me.isError) {
    const forbidden = me.error instanceof ApiError && me.error.status === 403;
    return (
      <div className="gate">
        <Notice kind="error" title={forbidden ? "You are not on the team yet" : "Could not reach the portal"}>
          <p>{me.error.message}</p>
          <p>
            <Button onClick={() => me.refetch()}>Try again</Button>
          </p>
        </Notice>
      </div>
    );
  }
  return <>{children}</>;
}

export default function App() {
  const [client] = useState(makeClient);
  return (
    <QueryClientProvider client={client}>
      <ToastProvider>
        <BrowserRouter>
          <Routes>
            <Route path="/signed-out" element={<SignedOut />} />
            <Route
              element={
                <Gate>
                  <Shell />
                </Gate>
              }
            >
              <Route index element={<Page><HomePage /></Page>} />
              <Route path="search" element={<Page><SearchPage /></Page>} />
              <Route path="files/:id" element={<Page><FilePage /></Page>} />
              <Route path="browse/*" element={<Page><BrowsePage /></Page>} />
              <Route path="library" element={<Page><LibraryPage /></Page>} />
              <Route path="done" element={<Page><ShopPage /></Page>} />
              <Route path="checkouts" element={<Page><CheckoutsPage /></Page>} />
              <Route path="check-in" element={<Page><CheckInPage /></Page>} />
              <Route path="new" element={<Page><NewFilePage /></Page>} />
              <Route path="activity" element={<Page><ActivityPage /></Page>} />
              <Route path="materials" element={<Page><MaterialsPage /></Page>} />
              <Route path="downloads" element={<Page><DownloadsPage /></Page>} />
              <Route path="deleted" element={<Page><DeletedPage /></Page>} />
              <Route path="admin" element={<Page><AdminPage /></Page>} />
              <Route path="*" element={<NotFound />} />
            </Route>
          </Routes>
        </BrowserRouter>
      </ToastProvider>
    </QueryClientProvider>
  );
}
