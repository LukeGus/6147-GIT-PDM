// Shapes of the portal API answers. See portal/api/README.md and /api/openapi.json.

export type FileState = "WorkInProgress" | "Released" | "Revising";
export type Kind = "part" | "assembly" | "drawing" | "other";

export interface Me {
  login: string;
  fullName: string;
  team: boolean;
  admin: boolean;
}

export interface FileSummary {
  id: number;
  repo: string;
  path: string;
  name: string;
  kind: Kind;
  number: string | null;
  description: string | null;
  state: FileState;
  revision: string | null;
  deleted: boolean;
  updatedAt: string;
}

export interface Version {
  id: number;
  commit: string;
  seq: number;
  path: string;
  change: string;
  lfsOid: string | null;
  lfsSize: number | null;
  author: string;
  comment: string;
  date: string;
  metaError: string | null;
  releasedRevision: string | null;
}

export interface Lock {
  id: string;
  repo: string;
  path: string;
  owner: string;
  lockedAt: string;
  ageHours: number;
  fileId: number | null;
  number: string | null;
  name: string | null;
}

export interface ShopFile {
  name: string;
  size: number;
  sha256: string;
  uploadedBy: string;
  uploadedAt: string;
}

export interface Release {
  id: number;
  number: string;
  revision: string;
  comment: string;
  releasedBy: string;
  releasedAt: string;
  commit: string;
  path: string;
  lfsOid: string | null;
  tag: string;
  revisedBy: string | null;
  revisedAt: string | null;
  revisedReason: string | null;
  shopFiles: ShopFile[];
}

export interface MetaConfiguration {
  name: string;
  properties?: Record<string, string>;
}

export interface Meta {
  number?: string;
  kind?: string;
  swVersion?: number;
  properties?: Record<string, string>;
  configurations?: MetaConfiguration[];
  mass?: number;
  material?: string;
}

export interface FileDetail {
  file: FileSummary;
  properties: Record<string, string>;
  meta: Meta | null;
  latest: Version | null;
  lock: Lock | null;
  revisingBy: string | null;
  revisingSince: string | null;
  revisingReason: string | null;
  previews: string[];
  releases: Release[];
}

export interface BomRow {
  level: number;
  fileId: number | null;
  path: string;
  number: string | null;
  name: string | null;
  configuration: string | null;
  quantity: number;
  totalQuantity: number;
  process: string | null;
  vendor: string | null;
  material: string | null;
  state: FileState | null;
  revision: string | null;
  missing: boolean;
}

export interface WhereUsedRow {
  fileId: number;
  path: string;
  number: string | null;
  name: string;
  configuration: string | null;
  quantity: number | null;
}

export interface SearchHit {
  file: FileSummary;
  rank: number;
}

export interface Activity {
  id: number;
  time: string;
  type: string;
  user: string;
  repo: string;
  fileId: number | null;
  number: string | null;
  path: string | null;
  commitSha: string | null;
  text: string;
}

export interface DeletedFile {
  fileId: number;
  repo: string;
  path: string;
  number: string | null;
  deletedBy: string;
  deletedAt: string;
  deletedInCommit: string;
  restoreFromCommit: string;
  lastLfsOid: string | null;
  restoreCommand: string;
}

export interface TreeFolder {
  name: string;
  path: string;
  files: number;
}

export interface TreeFile {
  file: FileSummary;
  checkedOutBy: string | null;
  checkedOutAt: string | null;
}

export interface Tree {
  path: string;
  folders: TreeFolder[];
  files: TreeFile[];
}

export interface RecentRelease {
  release: Release;
  fileId: number | null;
  name: string;
  description: string | null;
  kind: Kind;
  current: boolean;
}

export interface ShopItem {
  releaseId: number;
  fileId: number | null;
  number: string;
  name: string;
  description: string | null;
  revision: string;
  material: string | null;
  releasedBy: string;
  releasedAt: string;
  comment: string;
  files: ShopFile[];
  made: boolean;
  madeBy: string | null;
  madeAt: string | null;
}

export interface ShopGroup {
  process: string;
  items: ShopItem[];
}

export interface Subsystem {
  code: string;
  name: string;
  folder: string;
}

export interface NumberReservation {
  number: string;
  subsystem: string;
  kind: "part" | "assembly";
  description: string | null;
  reservedBy: string;
  reservedAt: string;
  usedAt: string | null;
  releasedAt: string | null;
  expiresAt: string;
}

export interface UserRow {
  login: string;
  fullName: string;
  team: boolean;
  admin: boolean;
  disabled: boolean;
  system: boolean;
  lastLogin: string | null;
  created: string | null;
}

export interface TempPassword {
  login: string;
  password: string;
}

export interface SubsystemEdit {
  code: string;
  name: string;
  folder: string | null;
}

export interface Settings {
  season: number;
  subsystems: SubsystemEdit[];
  commit: string;
}

export interface Storage {
  diskTotal: number;
  diskFree: number;
  portalFiles: number;
  vaultSizeOnServer: number;
  cadVersionsSize: number;
  cadFiles: number;
  versions: number;
}

export interface ClientSeen {
  user: string;
  client: string;
  version: string;
  lastSeen: string;
}

export interface RepoInfo {
  name: string;
  vault: boolean;
  files: number;
  lastRunAt: string | null;
  lastError: string | null;
}

export interface LiveEvent {
  type: string;
  repo: string;
  user: string | null;
  path: string | null;
  number: string | null;
  text: string | null;
  time: string;
}
