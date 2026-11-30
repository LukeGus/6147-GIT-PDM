import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, currentRepo, withRepo } from "./client";
import type * as T from "./types";

const r = () => currentRepo() ?? "vault";

export const keys = {
  me: ["me"] as const,
  search: (q: string) => ["search", r(), q] as const,
  file: (id: number) => ["file", id] as const,
  history: (id: number) => ["history", id] as const,
  bom: (id: number) => ["bom", id] as const,
  whereUsed: (id: number) => ["whereUsed", id] as const,
  locks: () => ["locks", r()] as const,
  activity: () => ["activity", r()] as const,
  releases: () => ["releases", r()] as const,
  tree: (path: string) => ["tree", r(), path] as const,
  library: () => ["tree", r(), "library"] as const,
  // A colon cannot be in a vault folder name, so this never clashes with a folder key.
  overview: () => ["tree", r(), ":overview"] as const,
  shop: () => ["shop", r()] as const,
  deleted: () => ["deleted", r()] as const,
  users: ["users"] as const,
  settings: () => ["settings", r()] as const,
  storage: ["storage"] as const,
  clients: ["clients"] as const,
  repos: ["repos"] as const,
};

export const useMe = () => useQuery({ queryKey: keys.me, queryFn: () => api<T.Me>("/me"), staleTime: 5 * 60_000 });
export const useAddin = () =>
  useQuery({ queryKey: ["addin"], queryFn: () => api<{ downloadUrl: string }>("/addin"), staleTime: 5 * 60_000 });

export const useSearch = (q: string) =>
  useQuery({
    queryKey: keys.search(q),
    queryFn: () => api<T.SearchHit[]>(withRepo(`/search?q=${encodeURIComponent(q)}&limit=20`)),
    enabled: q.trim().length > 0,
    staleTime: 30_000,
    placeholderData: (prev) => prev,
  });

export const useFile = (id: number) => useQuery({ queryKey: keys.file(id), queryFn: () => api<T.FileDetail>(`/files/${id}`) });
export const useHistory = (id: number) =>
  useQuery({ queryKey: keys.history(id), queryFn: () => api<T.Version[]>(`/files/${id}/history`) });
export const useBom = (id: number, enabled: boolean) =>
  useQuery({ queryKey: keys.bom(id), queryFn: () => api<T.BomRow[]>(`/files/${id}/bom`), enabled });
export const useWhereUsed = (id: number) =>
  useQuery({ queryKey: keys.whereUsed(id), queryFn: () => api<T.WhereUsedRow[]>(`/files/${id}/where-used`) });

export const useLocks = () => useQuery({ queryKey: keys.locks(), queryFn: () => api<T.Lock[]>(withRepo("/locks")) });
export const useActivity = (limit = 30) =>
  useQuery({ queryKey: [...keys.activity(), limit], queryFn: () => api<T.Activity[]>(withRepo(`/activity?limit=${limit}`)) });
export const useRecentReleases = (limit = 10) =>
  useQuery({ queryKey: [...keys.releases(), limit], queryFn: () => api<T.RecentRelease[]>(withRepo(`/releases?limit=${limit}`)) });
export const useTree = (path: string) =>
  useQuery({
    queryKey: keys.tree(path),
    queryFn: () => api<T.Tree>(withRepo(`/tree?path=${encodeURIComponent(path)}`)),
    placeholderData: (prev) => prev,
  });
export const useTreeOverview = () =>
  useQuery({ queryKey: keys.overview(), queryFn: () => api<T.TreeOverview>(withRepo("/tree/overview")), staleTime: 30_000 });
export const useLibrary = () =>
  useQuery({ queryKey: keys.library(), queryFn: () => api<T.LibraryItem[]>(withRepo("/library")), staleTime: 60_000 });
export const useLibraryRequests = () =>
  useQuery({ queryKey: ["libraryRequests", r()] as const, queryFn: () => api<T.LibraryRequest[]>(withRepo("/library/requests")) });
export const useLibraryCategories = () =>
  useQuery({ queryKey: ["libraryCategories"] as const, queryFn: () => api<string[]>("/library/categories"), staleTime: Infinity });
export const useShop = (archived = false) => useQuery({
  queryKey: archived ? [...keys.shop(), "archived"] : keys.shop(),
  queryFn: () => api<T.ShopGroup[]>(withRepo(archived ? "/done?archived=true" : "/done")),
});
export function useShopArchive() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (releaseId?: number) => api(withRepo(releaseId == null ? "/done/archive" : `/done/${releaseId}/reopen`), { method: "POST" }),
    onSuccess: () => qc.invalidateQueries({ queryKey: keys.shop() }),
  });
}
export const useDeleted = () => useQuery({ queryKey: keys.deleted(), queryFn: () => api<T.DeletedFile[]>(withRepo("/deleted")) });
export const useUsers = (enabled: boolean) => useQuery({ queryKey: keys.users, queryFn: () => api<T.UserRow[]>("/admin/users"), enabled });
export const useSettings = (enabled: boolean) =>
  useQuery({ queryKey: keys.settings(), queryFn: () => api<T.Settings>(withRepo("/admin/settings")), enabled });
export const useStorage = (enabled: boolean) => useQuery({ queryKey: keys.storage, queryFn: () => api<T.Storage>("/admin/storage"), enabled });
export const useClients = (enabled: boolean) =>
  useQuery({ queryKey: keys.clients, queryFn: () => api<T.ClientSeen[]>("/admin/clients"), enabled });
export const useRepos = (enabled: boolean) => useQuery({ queryKey: keys.repos, queryFn: () => api<T.RepoInfo[]>("/repos"), enabled });

export function useSetMade() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ releaseId, made }: { releaseId: number; made: boolean }) =>
      api(`/done/${releaseId}/made`, { method: "PUT", json: { made } }),
    onMutate: async ({ releaseId, made }) => {
      await qc.cancelQueries({ queryKey: keys.shop() });
      const before = qc.getQueryData<T.ShopGroup[]>(keys.shop());
      qc.setQueryData<T.ShopGroup[]>(keys.shop(), (groups) =>
        groups?.map((g) => ({ ...g, items: g.items.map((i) => (i.releaseId === releaseId ? { ...i, made } : i)) })),
      );
      return { before };
    },
    onError: (_e, _v, ctx) => qc.setQueryData(keys.shop(), ctx?.before),
    onSettled: () => qc.invalidateQueries({ queryKey: keys.shop() }),
  });
}

export function useBreakLock() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: ({ id, reason }: { id: string; reason: string }) =>
      api(withRepo(`/locks/${encodeURIComponent(id)}/break`), { method: "POST", json: { reason } }),
    onSettled: () => qc.invalidateQueries({ queryKey: keys.locks() }),
  });
}

// Website work: check out, check in and the rest without the add-in.

export const useNotifications = () =>
  useQuery({ queryKey: ["notifications"], queryFn: () => api<T.Notification[]>("/notifications"), refetchInterval: 120_000 });
export const useCardRules = () =>
  useQuery({ queryKey: ["cardRules", r()], queryFn: () => api<T.CardRules>(withRepo("/card-rules")), staleTime: 10 * 60_000 });
export const useTemplates = () =>
  useQuery({ queryKey: ["templates", r()], queryFn: () => api<T.Template[]>(withRepo("/templates")), staleTime: 10 * 60_000 });
export const useSubsystems = () =>
  useQuery({ queryKey: ["subsystems"], queryFn: () => api<T.Subsystem[]>("/subsystems"), staleTime: 10 * 60_000 });
export const useMyNumbers = () => useQuery({ queryKey: ["myNumbers"], queryFn: () => api<T.NumberReservation[]>("/numbers/mine") });
export const useMine = () => useQuery({ queryKey: ["mine", r()], queryFn: () => api<T.Inspect>(withRepo("/checkin")) });
export const useReleasePlan = (id: number, enabled: boolean) =>
  useQuery({ queryKey: ["releasePlan", id], queryFn: () => api<T.ReleasePlan>(`/files/${id}/release-plan`), enabled, staleTime: 0 });

// Everything a check out, check in or file change can touch.
const WORK = new Set(["locks", "tree", "file", "history", "activity", "search", "mine", "bom", "whereUsed", "deleted", "releases", "shop", "myNumbers", "notifications"]);
export function refreshWork(qc: ReturnType<typeof useQueryClient>) {
  return qc.invalidateQueries({ predicate: (q) => WORK.has(String(q.queryKey[0])) });
}

function useWork<V, R>(fn: (v: V) => Promise<R>) {
  const qc = useQueryClient();
  return useMutation({ mutationFn: fn, onSettled: () => refreshWork(qc) });
}

export const useCheckOut = () =>
  useWork(({ id, note }: { id: number; note?: string }) => api<{ lockId: string }>(`/files/${id}/checkout`, { method: "POST", json: { note: note ?? null } }));
export const useUndoCheckOut = () => useWork((id: number) => api<void>(`/files/${id}/checkout`, { method: "DELETE" }));
export const useAsk = () =>
  useWork(({ id, message }: { id: number; message?: string }) => api<void>(`/files/${id}/ask`, { method: "POST", json: { message: message ?? null } }));
export const useRollback = () =>
  useWork(({ id, versionId, keep }: { id: number; versionId: number; keep: boolean }) =>
    api<T.CheckInResult>(`/files/${id}/rollback`, { method: "POST", json: { versionId, keepCheckedOut: keep, comment: null } }));
export const useRestore = () => useWork((id: number) => api<T.CheckInResult>(`/deleted/${id}/restore`, { method: "POST", json: {} }));
export const useCopy = () =>
  useWork(({ id, description }: { id: number; description: string }) => api<T.CheckInResult>(`/files/${id}/copy`, { method: "POST", json: { description } }));
export const useMove = () =>
  useWork(({ id, folder, description }: { id: number; folder: string; description?: string }) =>
    api<T.CheckInResult>(`/files/${id}/move`, { method: "POST", json: { folder, description: description || null } }));
export const useMarkRead = () => useWork(() => api<void>("/notifications/read", { method: "POST" }));

export const useFolders = () =>
  useQuery({ queryKey: ["folders", r()], queryFn: () => api<string[]>(withRepo("/folders")), staleTime: 60_000 });
// Names from the team material list (Materials page).
export const useMaterialChoices = () =>
  useQuery({
    queryKey: ["materials", "choices", r()],
    queryFn: async () =>
      (await api<{ profiles: T.MaterialChoice[] }>(withRepo("/materials"))).profiles.map((p) => ({ name: p.name, densityKgM3: p.densityKgM3 })),
    staleTime: 10 * 60_000,
  });
export const useSaveCard = () =>
  useWork(({ id, card }: { id: number; card: T.Card }) => api<T.CheckInResult>(`/files/${id}/card`, { method: "POST", json: { card } }));
