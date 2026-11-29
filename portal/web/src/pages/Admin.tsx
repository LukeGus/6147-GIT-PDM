import { useMutation, useQueryClient } from "@tanstack/react-query";
import { HardDrive, KeyRound, Monitor, Plus, ShieldCheck, Trash2, UserCheck, UserPlus, Users, UserX } from "lucide-react";
import { useEffect, useState } from "react";
import { api, currentRepo, setRepo } from "../api/client";
import { keys, useClients, useMe, useRepos, useSettings, useStorage, useUsers } from "../api/hooks";
import type { Settings, SubsystemEdit, TempPassword, UserRow } from "../api/types";
import { PageHead } from "../layout/Shell";
import { bytes } from "../lib/time";
import {
  Button,
  Card,
  CopyButton,
  Dialog,
  EmptyState,
  Input,
  LoadError,
  Notice,
  Select,
  Skeleton,
  StatusBadge,
  Tabs,
  Time,
  errorText,
  useToast,
} from "../ui";

type Tab = "users" | "settings" | "storage" | "addin";

function PasswordDialog({ result, onClose, reset }: { result: TempPassword | null; onClose: () => void; reset: boolean }) {
  return (
    <Dialog
      open={result != null}
      title={reset ? "New temporary password" : "Account made"}
      onClose={onClose}
      footer={
        <Button kind="primary" onClick={onClose}>
          I wrote it down
        </Button>
      }
    >
      {result && (
        <>
          <p>
            Give this to <strong>{result.login}</strong>. They sign in with it once, then Gitea asks them to pick their own password.
          </p>
          <div className="password" data-testid="temp-password">
            {result.password}
          </div>
          <div>
            <CopyButton text={result.password} label="Copy password" withText />
          </div>
          <p className="muted small">This password is shown only now. If it gets lost, reset it again.</p>
        </>
      )}
    </Dialog>
  );
}

function AddUserDialog({ open, onClose, onMade }: { open: boolean; onClose: () => void; onMade: (r: TempPassword) => void }) {
  const [login, setLogin] = useState("");
  const [name, setName] = useState("");
  const [admin, setAdmin] = useState(false);
  const qc = useQueryClient();
  const add = useMutation({
    mutationFn: () => api<TempPassword>("/admin/users", { method: "POST", json: { login: login.trim().toLowerCase(), fullName: name.trim(), admin } }),
    onSuccess: (r) => {
      qc.invalidateQueries({ queryKey: keys.users });
      setLogin("");
      setName("");
      setAdmin(false);
      add.reset();
      onMade(r);
    },
  });
  const close = () => {
    add.reset();
    onClose();
  };
  return (
    <Dialog
      open={open}
      title="Add a person"
      onClose={close}
      footer={
        <>
          <Button onClick={close}>Cancel</Button>
          <Button kind="primary" icon={UserPlus} disabled={add.isPending || !login.trim() || !name.trim()} onClick={() => add.mutate()}>
            {add.isPending ? "Adding" : name.trim() ? `Add ${name.trim().split(" ")[0]}` : "Add person"}
          </Button>
        </>
      }
    >
      <Input label="Name" value={name} onChange={(e) => setName(e.target.value)} placeholder="Cayden Wiederanders" autoFocus />
      <Input
        label="User name"
        value={login}
        onChange={(e) => setLogin(e.target.value)}
        placeholder="cayden-w"
        autoCapitalize="off"
        autoCorrect="off"
        spellCheck={false}
        help="Lower case letters, digits and dashes. They sign in with this."
      />
      <label className="check">
        <input type="checkbox" checked={admin} onChange={(e) => setAdmin(e.target.checked)} />
        Admin (can break check outs and manage people)
      </label>
      {add.isError && (
        <Notice kind="error" title="Could not add them">
          <p>{errorText(add.error)}</p>
        </Notice>
      )}
    </Dialog>
  );
}

function UsersTab() {
  const me = useMe();
  const q = useUsers(true);
  const qc = useQueryClient();
  const toast = useToast();
  const [adding, setAdding] = useState(false);
  const [pw, setPw] = useState<{ r: TempPassword; reset: boolean } | null>(null);
  const [confirm, setConfirm] = useState<{ user: UserRow; action: "disable" | "reset" } | null>(null);

  const act = useMutation({
    mutationFn: async ({ user, action }: { user: UserRow; action: "disable" | "enable" | "reset" }) => {
      if (action === "reset") return api<TempPassword>(`/admin/users/${encodeURIComponent(user.login)}/reset-password`, { method: "POST" });
      await api(`/admin/users/${encodeURIComponent(user.login)}/${action}`, { method: "POST" });
      return null;
    },
    onSuccess: (r, v) => {
      qc.invalidateQueries({ queryKey: keys.users });
      setConfirm(null);
      if (r) setPw({ r, reset: true });
      else toast(v.action === "disable" ? `${v.user.login} can no longer sign in.` : `${v.user.login} can sign in again.`);
    },
    onError: (e) => toast(errorText(e), "error"),
  });

  const people = q.data?.filter((u) => !u.system) ?? [];
  const system = q.data?.filter((u) => u.system) ?? [];

  return (
    <>
      <div className="card-body btn-row">
        <Button kind="primary" icon={UserPlus} onClick={() => setAdding(true)}>
          Add a person
        </Button>
        <span className="muted small">New people get a temporary password and pick their own at first sign in.</span>
      </div>
      {q.isPending ? (
        <Skeleton rows={6} label="Loading people" />
      ) : q.isError ? (
        <LoadError error={q.error} retry={q.refetch} />
      ) : people.length === 0 ? (
        <EmptyState icon={Users} title="No people yet">
          Add the team with the button above.
        </EmptyState>
      ) : (
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th>Name</th>
                <th>Role</th>
                <th className="hide-narrow">Last sign in</th>
                <th>
                  <span className="visually-hidden">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {people.map((u) => (
                <tr key={u.login}>
                  <td>
                    <div className="stack-tight">
                      <span>{u.fullName || u.login}</span>
                      <span className="muted small mono">{u.login}</span>
                    </div>
                  </td>
                  <td className="nowrap">
                    {u.disabled ? (
                      <StatusBadge kind="deleted">Turned off</StatusBadge>
                    ) : u.admin ? (
                      <span className="badge">
                        <ShieldCheck className="icon" strokeWidth={1.75} aria-hidden="true" /> Admin
                      </span>
                    ) : u.team ? (
                      <span className="badge">Team</span>
                    ) : (
                      <span className="badge c-warning">Not on the team</span>
                    )}
                  </td>
                  <td className="hide-narrow muted small nowrap">{u.lastLogin ? <Time value={u.lastLogin} /> : "Never"}</td>
                  <td>
                    <div className="btn-row">
                      <Button icon={KeyRound} onClick={() => setConfirm({ user: u, action: "reset" })}>
                        Reset password
                      </Button>
                      {u.disabled ? (
                        <Button icon={UserCheck} onClick={() => act.mutate({ user: u, action: "enable" })}>
                          Turn on
                        </Button>
                      ) : (
                        u.login !== me.data?.login && (
                          <Button kind="danger" icon={UserX} onClick={() => setConfirm({ user: u, action: "disable" })}>
                            Turn off
                          </Button>
                        )
                      )}
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {system.length > 0 && (
        <details className="card-body">
          <summary className="muted small">{system.length} system and test accounts (made by the setup scripts)</summary>
          <p className="muted small mono">{system.map((u) => u.login).join(", ")}</p>
        </details>
      )}
      <AddUserDialog open={adding} onClose={() => setAdding(false)} onMade={(r) => {
        setAdding(false);
        setPw({ r, reset: false });
      }} />
      <PasswordDialog result={pw?.r ?? null} reset={pw?.reset ?? false} onClose={() => setPw(null)} />
      <Dialog
        open={confirm != null}
        title={confirm?.action === "disable" ? `Turn off ${confirm.user.fullName || confirm.user.login}?` : `Reset the password of ${confirm?.user.fullName || confirm?.user.login}?`}
        onClose={() => setConfirm(null)}
        footer={
          confirm && (
            <>
              <Button onClick={() => setConfirm(null)}>Cancel</Button>
              <Button
                kind={confirm.action === "disable" ? "danger-fill" : "primary"}
                disabled={act.isPending}
                onClick={() => act.mutate(confirm)}
              >
                {confirm.action === "disable" ? `Turn off ${confirm.user.login}` : `Reset ${confirm.user.login}'s password`}
              </Button>
            </>
          )
        }
      >
        {confirm?.action === "disable" ? (
          <p>
            {confirm.user.login} will not be able to sign in to the portal, Gitea or SOLIDWORKS. Their files and history stay. You can turn
            them back on later.
          </p>
        ) : (
          <p>Their old password stops working. You get a new temporary one to give them.</p>
        )}
      </Dialog>
    </>
  );
}

function SettingsTab() {
  const q = useSettings(true);
  const qc = useQueryClient();
  const toast = useToast();
  const [season, setSeason] = useState(0);
  const [subs, setSubs] = useState<SubsystemEdit[]>([]);
  const [procs, setProcs] = useState<string[]>([]);
  useEffect(() => {
    if (q.data) {
      setSeason(q.data.season);
      setSubs(q.data.subsystems);
      setProcs(q.data.processes ?? []);
    }
  }, [q.data]);

  const save = useMutation({
    mutationFn: () => api<Settings>(`/admin/settings${currentRepo() ? `?repo=${encodeURIComponent(currentRepo()!)}` : ""}`, { method: "PUT", json: { season, subsystems: subs, processes: procs } }),
    onSuccess: (s) => {
      qc.setQueryData(keys.settings(), s);
      toast("Season settings and folders are up to date.");
    },
  });

  if (q.isPending) return <Skeleton rows={6} label="Loading settings" />;
  if (q.isError) return <LoadError error={q.error} retry={q.refetch} />;

  const orig = q.data;
  const added = subs.filter((s) => s.code && !orig.subsystems.some((o) => o.code === s.code.toUpperCase()));
  const removed = orig.subsystems.filter((o) => !subs.some((s) => s.code.toUpperCase() === o.code));
  const renamed = subs.filter((s) => orig.subsystems.some((o) => o.code === s.code.toUpperCase() && o.name !== s.name));
  const changes = [
    season !== orig.season && `season ${season}`,
    added.length > 0 && `add ${added.map((s) => s.code.toUpperCase()).join(", ")}`,
    removed.length > 0 && `remove ${removed.map((s) => s.code).join(", ")}`,
    renamed.length > 0 && `rename ${renamed.map((s) => s.code).join(", ")}`,
    procs.join("|") !== (orig.processes ?? []).join("|") && "processes",
  ].filter(Boolean) as string[];
  const label = changes.length ? `Save: ${changes.join(", ")}` : "Ensure season folders";

  return (
    <form
      className="form"
      onSubmit={(e) => {
        e.preventDefault();
        save.mutate();
      }}
    >
      <Notice>
        <p>Saving sets the active numbering year and creates any missing season and subsystem folders. The add-in picks up the layout with Get latest.</p>
      </Notice>
      <div className="form-row">
        <Input
          label="Season"
          type="number"
          min={2000}
          max={2099}
          value={season || ""}
          onChange={(e) => setSeason(Number(e.target.value))}
          help={`Part numbers use the last two digits, like ${String(season % 100).padStart(2, "0")}.`}
        />
      </div>
      <div className="stack">
        <h3>Subsystems</h3>
        {subs.map((s, i) => (
          <div className="sub-edit" key={i}>
            <Input
              label="Code"
              value={s.code}
              maxLength={2}
              onChange={(e) => setSubs(subs.map((x, j) => (j === i ? { ...x, code: e.target.value.toUpperCase() } : x)))}
              disabled={orig.subsystems.some((o) => o.code === s.code) && i < orig.subsystems.length}
            />
            <Input label="Name" value={s.name} onChange={(e) => setSubs(subs.map((x, j) => (j === i ? { ...x, name: e.target.value } : x)))} />
            <Button kind="ghost" iconOnly icon={Trash2} label={`Remove ${s.code || "this subsystem"}`} onClick={() => setSubs(subs.filter((_, j) => j !== i))} />
          </div>
        ))}
        <div>
          <Button icon={Plus} onClick={() => setSubs([...subs, { code: "", name: "", folder: null }])}>
            Add a subsystem
          </Button>
        </div>
      </div>
      <div className="stack">
        <h3>Processes</h3>
        <p className="muted small">How parts get made. The data card offers these, and Done groups released parts by them.</p>
        {procs.map((p, i) => (
          <div className="sub-edit sub-edit--one" key={i}>
            <Input label="Process" value={p} maxLength={40} onChange={(e) => setProcs(procs.map((x, j) => (j === i ? e.target.value : x)))} />
            <Button kind="ghost" iconOnly icon={Trash2} label={`Remove ${p || "this process"}`} onClick={() => setProcs(procs.filter((_, j) => j !== i))} />
          </div>
        ))}
        <div>
          <Button icon={Plus} onClick={() => setProcs([...procs, ""])}>
            Add a process
          </Button>
        </div>
      </div>
      {save.isError && (
        <Notice kind="error" title="Not saved">
          <p>{errorText(save.error)}</p>
        </Notice>
      )}
      <div className="btn-row">
        <Button type="submit" kind="primary" disabled={save.isPending}>
          {save.isPending ? "Saving" : label}
        </Button>
        {changes.length > 0 && (
          <Button
            onClick={() => {
              setSeason(orig.season);
              setSubs(orig.subsystems);
              setProcs(orig.processes ?? []);
              save.reset();
            }}
          >
            Undo my edits
          </Button>
        )}
      </div>
    </form>
  );
}

function StorageTab() {
  const q = useStorage(true);
  const repos = useRepos(true);
  const qc = useQueryClient();
  const [repo, setRepoState] = useState(currentRepo() ?? "vault");

  if (q.isPending) return <Skeleton rows={5} label="Loading storage" />;
  if (q.isError) return <LoadError error={q.error} retry={q.refetch} />;
  const s = q.data;
  const used = s.diskTotal - s.diskFree;
  const pct = s.diskTotal ? Math.round((used / s.diskTotal) * 100) : 0;
  return (
    <div className="card-body stack">
      <div className="stat">
        <span className="muted">Server disk</span>
        <strong>
          {bytes(used)} used of {bytes(s.diskTotal)}
        </strong>
        <div className="meter" role="meter" aria-valuenow={pct} aria-valuemin={0} aria-valuemax={100} aria-label="Disk used">
          <span style={{ width: `${pct}%` }} />
        </div>
        <span className={pct >= 85 ? "c-warning small" : "muted small"}>
          {bytes(s.diskFree)} free{pct >= 85 ? ". Getting full. Tell the server admin to grow the disk." : "."}
        </span>
      </div>
      <dl className="facts">
        <dt>Vault on the server</dt>
        <dd>{bytes(s.vaultSizeOnServer)}, with every old version</dd>
        <dt>CAD file versions</dt>
        <dd>
          {bytes(s.cadVersionsSize)} in {s.versions} versions of {s.cadFiles} files
        </dd>
        <dt>Previews and shop files</dt>
        <dd>{bytes(s.portalFiles)}</dd>
      </dl>
      <div className="stack">
        <h3>Show data from</h3>
        <p className="muted small">For testing only. The test repo has sample parts. It applies to this browser only.</p>
        {repos.isSuccess && (
          <div className="form-row">
            <Select
              label="Repo"
              value={repo}
              onChange={(e) => {
                const v = e.target.value;
                setRepoState(v);
                try {
                  if (v === "vault") localStorage.removeItem("pdm.repo");
                  else localStorage.setItem("pdm.repo", v);
                } catch {
                  // Private window: the switch lasts until reload.
                }
                setRepo(v === "vault" ? null : v);
                qc.invalidateQueries();
              }}
            >
              {repos.data.map((r) => (
                <option key={r.name} value={r.vault ? "vault" : r.name}>
                  {r.vault ? `${r.name} (the real vault)` : r.name}, {r.files} files
                </option>
              ))}
            </Select>
          </div>
        )}
      </div>
    </div>
  );
}

function AddinTab() {
  const q = useClients(true);
  if (q.isPending) return <Skeleton rows={4} label="Loading add-in versions" />;
  if (q.isError) return <LoadError error={q.error} retry={q.refetch} />;
  if (q.data.length === 0)
    return (
      <EmptyState icon={Monitor} title="No add-in has signed in yet">
        Each person's add-in version shows up here after they use it.
      </EmptyState>
    );
  const versions = [...new Set(q.data.map((c) => c.version))];
  return (
    <>
      <div className="card-body muted small">
        {versions.length === 1 ? `Everyone is on ${versions[0]}.` : `${versions.length} different versions in use.`}
      </div>
      <div className="table-wrap">
        <table className="table">
          <thead>
            <tr>
              <th>Who</th>
              <th>Program</th>
              <th>Version</th>
              <th>Last used</th>
            </tr>
          </thead>
          <tbody>
            {q.data.map((c) => (
              <tr key={`${c.user}-${c.client}`}>
                <td>{c.user}</td>
                <td>{c.client === "addin" ? "SOLIDWORKS add-in" : c.client}</td>
                <td className="mono">{c.version}</td>
                <td className="muted small nowrap">
                  <Time value={c.lastSeen} />
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </>
  );
}

export function AdminPage() {
  const me = useMe();
  const [tab, setTab] = useState<Tab>("users");
  if (me.isPending)
    return (
      <Card>
        <Skeleton rows={6} />
      </Card>
    );
  if (!me.data?.admin)
    return (
      <Notice kind="warning" title="Only admins can open this page">
        <p>Ask an admin if you need something changed.</p>
      </Notice>
    );
  return (
    <>
      <PageHead title="Admin" sub="People, season and subsystems, storage and add-in versions." />
      <Card>
        <Tabs
          label="Admin sections"
          value={tab}
          onChange={setTab}
          tabs={[
            { id: "users", label: "People" },
            { id: "settings", label: "Season and subsystems" },
            { id: "storage", label: "Storage and test data" },
            { id: "addin", label: "Add-in versions" },
          ]}
        />
        <div role="tabpanel" id={`panel-${tab}`} aria-labelledby={`tab-${tab}`}>
          {tab === "users" && <UsersTab />}
          {tab === "settings" && <SettingsTab />}
          {tab === "storage" && <StorageTab />}
          {tab === "addin" && <AddinTab />}
        </div>
      </Card>
      <p className="muted small inline-row">
        <HardDrive className="icon" strokeWidth={1.75} aria-hidden="true" />
        Server changes like disk size are done with the scripts in the repo. See docs/RUNBOOK.md.
      </p>
    </>
  );
}
