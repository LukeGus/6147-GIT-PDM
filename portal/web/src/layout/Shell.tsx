import { useQueryClient } from "@tanstack/react-query";
import {
  Factory,
  FolderTree,
  Layers,
  Download,
  House,
  Lock,
  LogOut,
  Menu,
  Moon,
  Settings,
  Sun,
  Trash2,
  X,
  type LucideIcon,
} from "lucide-react";
import { useEffect, useState, type ReactNode } from "react";
import { NavLink, Outlet, useLocation } from "react-router";
import { api, currentRepo } from "../api/client";
import { useMe } from "../api/hooks";
import { useLiveUpdates } from "../lib/live";
import { Button, Icon, Notice } from "../ui";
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

const NAV: { to: string; label: string; icon: LucideIcon; admin?: boolean }[] = [
  { to: "/", label: "Home", icon: House },
  { to: "/browse", label: "Browse", icon: FolderTree },
  { to: "/shop", label: "Shop", icon: Factory },
  { to: "/checkouts", label: "Who has what", icon: Lock },
  { to: "/materials", label: "Materials", icon: Layers },
  { to: "/downloads", label: "Downloads", icon: Download },
  { to: "/deleted", label: "Deleted", icon: Trash2 },
  { to: "/admin", label: "Admin", icon: Settings, admin: true },
];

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

  const links = NAV.filter((n) => !n.admin || me.data?.admin);
  const repo = currentRepo();

  return (
    <div className="app">
      <a className="skip" href="#main">
        Skip to content
      </a>
      <header className="topbar">
        <div className="topbar-inner">
          <NavLink to="/" className="brand" aria-label="6147 PDM home">
            <img src="/logo.png" alt="" width={32} height={32} />
            <span>6147 PDM</span>
          </NavLink>
          <SearchBox />
          <div className="topbar-tools">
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
          </div>
        </div>
        <nav id="nav" className={"nav" + (menu ? " is-open" : "")} aria-label="Main">
          <div className="nav-inner">
            {links.map((n) => (
              <NavLink key={n.to} to={n.to} end={n.to === "/"} className="nav-link">
                <Icon icon={n.icon} />
                {n.label}
              </NavLink>
            ))}
            <button type="button" className="nav-link show-phone" onClick={signOut}>
              <Icon icon={LogOut} />
              Sign out
            </button>
          </div>
        </nav>
      </header>
      <main id="main" className="page">
        {repo && repo !== "vault" && (
          <Notice kind="warning" title={`Showing test data from ${repo}`}>
            <p>
              This is not the real vault. Change it under Admin, Show data from.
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
