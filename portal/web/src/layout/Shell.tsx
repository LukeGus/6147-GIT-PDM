import { useQueryClient } from "@tanstack/react-query";
import {
  Activity,
  Download,
  Factory,
  FilePlus,
  FolderTree,
  House,
  Layers,
  Lock,
  LogIn,
  LogOut,
  Menu,
  Moon,
  Settings,
  Sun,
  Trash2,
  Upload,
  X,
  type LucideIcon,
  Package,
} from "lucide-react";
import { useEffect, useState, type ReactNode } from "react";
import { Link, NavLink, Outlet, useLocation } from "react-router";
import { api, currentRepo, signInUrl } from "../api/client";
import { useLocks, useMe } from "../api/hooks";
import { useLiveUpdates } from "../lib/live";
import { Button, Icon, Notice } from "../ui";
import { Notifications } from "./Notifications";
import { SearchBox } from "./SearchBox";

type Theme = "dark" | "light";

function readTheme(): Theme {
  return document.documentElement.dataset.theme === "light" ? "light" : "dark";
}

function useTheme(): [Theme, () => void] {
  const [theme, setTheme] = useState<Theme>(readTheme);
  const toggle = () => {
    const next: Theme = theme === "dark" ? "light" : "dark";
    document.documentElement.dataset.theme = next;
    try {
      localStorage.setItem("pdm.theme", next);
    } catch {
      // Private window: the choice lasts until the tab closes.
    }
    setTheme(next);
  };
  return [theme, toggle];
}

type NavItem = { to: string; label: string; icon: LucideIcon; admin?: boolean; count?: "mine" };

const GROUPS: { title: string; items: NavItem[] }[] = [
  {
    title: "My work",
    items: [
      { to: "/", label: "Home", icon: House },
      { to: "/check-in", label: "Check in", icon: Upload, count: "mine" },
      { to: "/new", label: "New file", icon: FilePlus },
    ],
  },
  {
    title: "Vault",
    items: [
      { to: "/browse", label: "Browse", icon: FolderTree },
      { to: "/library", label: "Library", icon: Package },
      { to: "/done", label: "Done", icon: Factory },
      { to: "/materials", label: "Materials", icon: Layers },
    ],
  },
  {
    title: "Team",
    items: [
      { to: "/checkouts", label: "Who has what", icon: Lock },
      { to: "/activity", label: "Activity", icon: Activity },
      { to: "/deleted", label: "Deleted", icon: Trash2 },
      { to: "/admin", label: "Admin", icon: Settings, admin: true },
    ],
  },
];

function MineCount() {
  const me = useMe();
  const locks = useLocks();
  const n = locks.data?.filter((l) => l.owner === me.data?.login).length ?? 0;
  if (!n) return null;
  return (
    <span className="count" aria-label={`${n} checked out`}>
      {n}
    </span>
  );
}

export function Shell() {
  const me = useMe();
  const qc = useQueryClient();
  const live = useLiveUpdates(qc, me.isSuccess);
  const [theme, toggleTheme] = useTheme();
  const [menu, setMenu] = useState(false);
  const loc = useLocation();
  useEffect(() => setMenu(false), [loc.pathname]);

  const signOut = async () => {
    try {
      await api("/auth/logout", { method: "POST" });
    } finally {
      qc.clear();
      location.assign("/signed-out");
    }
  };

  const repo = currentRepo();

  return (
    <div className="app">
      <a className="skip" href="#main">
        Skip to content
      </a>
      <header className="topbar">
        <div className="topbar-inner">
          <Button
            kind="ghost"
            iconOnly
            icon={menu ? X : Menu}
            label={menu ? "Close menu" : "Open menu"}
            className="show-phone"
            aria-expanded={menu}
            aria-controls="nav"
            onClick={() => setMenu((m) => !m)}
          />
          <NavLink to="/" className="brand" aria-label="6147 PDM home">
            <img src="/logo.png" alt="" width={32} height={32} />
            <span>6147 PDM</span>
          </NavLink>
          <SearchBox />
          <div className="topbar-tools">
            <Notifications />
            <Link to="/downloads" className="btn btn--ghost btn--icon" title="Get the SOLIDWORKS add-in" aria-label="Get the SOLIDWORKS add-in">
              <Icon icon={Download} />
            </Link>
            <Button
              kind="ghost"
              iconOnly
              icon={theme === "dark" ? Sun : Moon}
              label={theme === "dark" ? "Switch to light mode" : "Switch to dark mode"}
              onClick={toggleTheme}
            />
            {me.data && (
              <span className="who small muted" title={me.data.fullName || me.data.login}>
                {me.data.login}
              </span>
            )}
            <Button kind="ghost" iconOnly icon={LogOut} label="Sign out" onClick={signOut} className="hide-phone" />
          </div>
        </div>
      </header>
      <div className="frame">
        <nav id="nav" className={"side" + (menu ? " is-open" : "")} aria-label="Main">
          {GROUPS.map((g) => {
            const items = g.items.filter((n) => !n.admin || me.data?.admin);
            return (
              <div key={g.title} className="side-group">
                <p className="side-title">{g.title}</p>
                {items.map((n) => (
                  <NavLink key={n.to} to={n.to} end={n.to === "/"} className="nav-link">
                    <Icon icon={n.icon} />
                    <span className="grow">{n.label}</span>
                    {n.count === "mine" && <MineCount />}
                  </NavLink>
                ))}
              </div>
            );
          })}
          <div className="side-group show-phone-block">
            <button type="button" className="nav-link" onClick={signOut}>
              <Icon icon={LogOut} />
              Sign out
            </button>
          </div>
        </nav>
        <main id="main" className="page">
          {repo && repo !== "vault" && (
            <Notice kind="warning" title={`Showing test data from ${repo}`}>
              <p>This is not the real vault. Change it under Admin, Show data from.</p>
            </Notice>
          )}
          {me.data && !me.data.canWork && (
            <Notice title="Sign in once more to work from the website">
              <p>The portal can now check out and check in for you. It needs you to sign in again to allow that.</p>
              <p>
                <a className="btn" href={signInUrl()}>
                  <Icon icon={LogIn} /> Sign in again
                </a>
              </p>
            </Notice>
          )}
          {!live && (
            <Notice kind="warning" title="Live updates paused">
              <p>Lost the connection to the server. Trying again. Lists may be out of date until then.</p>
            </Notice>
          )}
          <Outlet />
        </main>
      </div>
    </div>
  );
}

export function PageHead({ title, sub, actions }: { title: ReactNode; sub?: ReactNode; actions?: ReactNode }) {
  return (
    <div className="page-head">
      <div className="page-head-text">
        {typeof title === "string" ? <h1>{title}</h1> : title}
        {sub && <p className="muted">{sub}</p>}
      </div>
      {actions && <div className="btn-row">{actions}</div>}
    </div>
  );
}
