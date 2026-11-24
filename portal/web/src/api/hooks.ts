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
  shop: () => ["shop", r()] as const,
  deleted: () => ["deleted", r()] as const,
  subsystems: ["subsystems"] as const,
  myNumbers: ["myNumbers"] as const,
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
export const useShop = () => useQuery({ queryKey: keys.shop(), queryFn: () => api<T.ShopGroup[]>(withRepo("/shop")) });
export const useDeleted = () => useQuery({ queryKey: keys.deleted(), queryFn: () => api<T.DeletedFile[]>(withRepo("/deleted")) });
export const useSubsystems = () =>
  useQuery({ queryKey: keys.subsystems, queryFn: () => api<T.Subsystem[]>("/subsystems"), staleTime: 60_000 });
export const useMyNumbers = () => useQuery({ queryKey: keys.myNumbers, queryFn: () => api<T.NumberReservation[]>("/numbers/mine") });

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
      api(`/shop/${releaseId}/made`, { method: "PUT", json: { made } }),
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

export function useNewNumber() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (req: { subsystem: string; kind: "part" | "assembly"; description: string }) =>
      api<T.NumberReservation>("/numbers", { method: "POST", json: req }),
    onSuccess: () => qc.invalidateQueries({ queryKey: keys.myNumbers }),
  });
}
