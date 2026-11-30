// Shapes of the portal API answers. See portal/api/README.md and /api/openapi.json.

export type FileState = "WorkInProgress" | "Released" | "Revising";
export type Kind = "part" | "assembly" | "drawing" | "other";

export interface Me {
  login: string;
  fullName: string;
  team: boolean;
  admin: boolean;
  canWork: boolean;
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
  ownerName?: string | null;
  lockedAt: string;
  ageHours: number;
  fileId: number | null;
  number: string | null;
  name: string | null;
  note?: string | null;
  kind?: Kind | null;
  source?: string | null;
}

export interface ShopFile {
  name: string;
  size: number;
  sha256: string;
  uploadedBy: string;
  uploadedAt: string;
}

export type PackageStatus = "Pending" | "NeedsAttention" | "Ready" | null;

export interface Release {
  packageStatus?: PackageStatus;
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
  drawingPaths?: string[];
}

export interface MetaConfiguration {
  name: string;
  mass?: number;
  properties?: Record<string, string>;
}

export interface Meta {
  number?: string;
  kind?: string;
  swVersion?: number;
  properties?: Record<string, string>;
  configurations?: MetaConfiguration[];
  references?: MetaRef[];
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
  checkedOutByName?: string | null;
  checkedOutAt: string | null;
  previewOid?: string | null;
}

export interface OverviewFolder {
  path: string;
  files: number;
  checkedOut: number;
  lastAt: string | null;
  lastBy: string | null;
}

export interface TreeOverview {
  season: number | null;
  subsystems: { code: string; name: string; path: string }[];
  folders: OverviewFolder[];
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
  packageStatus?: PackageStatus;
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
  archivedAt: string | null;
  canReopen: boolean;
}

export interface ShopGroup {
  process: string;
  items: ShopItem[];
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
  processes?: string[];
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

export interface MetaRef {
  path: string;
  configuration?: string | null;
  quantity?: number | null;
}

export interface CardConfig {
  name: string;
  properties: Record<string, string>;
  // Sent on save: "" works the weight out from the material again, a number in kg is a typed weight.
  weight?: string | null;
  // The weight now in kg, from the server.
  mass?: number | null;
}

export interface MaterialChoice {
  name: string;
  densityKgM3: number;
}

export interface Card {
  properties: Record<string, string>;
  configurations: CardConfig[];
  references: MetaRef[];
}

export interface CheckLine {
  ok: boolean;
  text: string;
}

export type StagedRole = "update" | "new" | "blocked";

export interface StagedItem {
  name: string;
  size: number;
  sha256: string;
  fromZip: string | null;
  role: StagedRole;
  fileId: number | null;
  path: string | null;
  kind: Kind;
  number: string | null;
  folder: string | null;
  checks: CheckLine[];
  card: Card | null;
}

export interface MineItem {
  fileId: number;
  path: string;
  name: string;
  kind: Kind;
  number: string | null;
  uploaded: boolean;
  card: Card;
}

export interface Inspect {
  uploadId: string;
  files: StagedItem[];
  checkedOut: MineItem[];
}

export interface CardField {
  name: string;
  type: "text" | "list" | "number";
  list: string | null;
  level: "file" | "configuration";
  appliesTo: Kind[];
  filledBy: "user" | "addin";
  requiredAtCheckIn: boolean;
  requiredAtRelease: boolean;
  requiredForReleaseProcess: string | null;
}

export interface CardRules {
  fields: CardField[];
  lists: Record<string, string[]>;
  example: string;
  vaultPath: string;
}

export interface CheckInResult {
  commit: string;
  files: { fileId: number | null; path: string; lfsOid: string | null }[];
}

export interface ReleaseExport {
  name: string;
  kind: "pdf" | "step" | "stl" | "dxf";
  member: string;
  configuration: string | null;
  how: string;
}

export interface ReleasePlan {
  revision: string;
  members: string[];
  problems: string[];
  exports: ReleaseExport[];
}

export interface WebRelease {
  release: Release;
  exports: ReleaseExport[];
}

export interface Notification {
  id: number;
  type: "ask" | "broken" | string;
  from: string;
  fromName: string | null;
  fileId: number | null;
  path: string | null;
  text: string;
  createdAt: string;
  read: boolean;
}

export interface Template {
  fileId: number;
  name: string;
  path: string;
  kind: Kind;
}

export interface Subsystem {
  code: string;
  name: string;
  folder: string;
}

export interface NumberReservation {
  number: string;
  subsystem: string;
  kind: Kind;
  description: string | null;
  reservedBy: string;
  reservedAt: string;
  usedAt: string | null;
  expiresAt: string;
}

export type LibraryRequestStatus = "upload" | "waiting" | "working" | "done" | "failed";

export interface LibraryRequest {
  id: number;
  status: LibraryRequestStatus;
  vendor: string;
  vendorPn: string;
  name: string;
  category: string;
  material: string | null;
  sourcePage: string | null;
  url: string | null;
  fileName: string | null;
  fileSize: number | null;
  requestedBy: string;
  requestedAt: string;
  claimedBy: string | null;
  claimedAt: string | null;
  resultPath: string | null;
  error: string | null;
  finishedAt: string | null;
}

export interface LibraryItem {
  file: FileSummary;
  group: string;
  category: string;
  name: string | null;
  vendor: string | null;
  vendorPn: string | null;
  material: string | null;
  source: string | null;
  previewOid: string | null;
}
