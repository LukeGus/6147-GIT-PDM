using System.Text.Json;
using NpgsqlTypes;

namespace Pdm.Portal.Data;

public enum FileState
{
    WorkInProgress = 0,
    Released = 1,
    Revising = 2,
}

public sealed class PurgedDeletion
{
    public string Repo { get; set; } = "";
    public string Path { get; set; } = "";
    public string CommitSha { get; set; } = "";
}

// One commit on the branch, in the order the indexer saw it.
public sealed class IndexedCommit
{
    public long Id { get; set; }
    public string Repo { get; set; } = "";
    public string Sha { get; set; } = "";
    public int Seq { get; set; }
    public string ParentSha { get; set; } = "";
    public string Author { get; set; } = "";
    public string AuthorEmail { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTimeOffset Date { get; set; }
    public DateTimeOffset IndexedAt { get; set; }
}

// A file in the vault (CAD or other LFS file). Keeps its id through renames.
public sealed class PdmFile
{
    public long Id { get; set; }
    public string Repo { get; set; } = "";
    public string Path { get; set; } = "";
    public string Kind { get; set; } = "other";
    public string? Number { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public JsonDocument Properties { get; set; } = JsonDocument.Parse("{}");
    public string SearchText { get; set; } = "";
    public NpgsqlTsVector SearchVector { get; set; } = null!;
    public FileState State { get; set; }
    public string? Revision { get; set; }
    public string? RevisingBy { get; set; }
    public DateTimeOffset? RevisingSince { get; set; }
    public string? RevisingReason { get; set; }
    public bool Deleted { get; set; }
    public long? DeletedCommitId { get; set; }
    public IndexedCommit? DeletedCommit { get; set; }
    public long? LatestVersionId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<FileVersion> Versions { get; set; } = new();
}

public sealed class FileVersion
{
    public long Id { get; set; }
    public long FileId { get; set; }
    public PdmFile File { get; set; } = null!;
    public long CommitId { get; set; }
    public IndexedCommit Commit { get; set; } = null!;
    public int Seq { get; set; }
    public string Repo { get; set; } = "";
    public string Path { get; set; } = "";
    // A added, M changed, R renamed, D deleted
    public string Change { get; set; } = "M";
    public string? LfsOid { get; set; }
    public long? LfsSize { get; set; }
    public string? MetaBlob { get; set; }
    public string? Number { get; set; }
    public JsonDocument? Meta { get; set; }
    public string? MetaError { get; set; }
    public List<FileReference> References { get; set; } = new();
}

public sealed class FileReference
{
    public long Id { get; set; }
    public long VersionId { get; set; }
    public FileVersion Version { get; set; } = null!;
    public string ChildPath { get; set; } = "";
    public string? Configuration { get; set; }
    public int? Quantity { get; set; }
}

// .pdm/settings.json as of a commit.
public sealed class RepoSettings
{
    public long Id { get; set; }
    public string Repo { get; set; } = "";
    public int Seq { get; set; }
    public string CommitSha { get; set; } = "";
    public JsonDocument Json { get; set; } = JsonDocument.Parse("{}");
}

// One row per season and subsystem. Locked with FOR UPDATE while a number is picked.
public sealed class NumberCounter
{
    public int Season { get; set; }
    public string Subsystem { get; set; } = "";
    public DateTimeOffset LastIssuedAt { get; set; }
}

public sealed class NumberReservation
{
    public long Id { get; set; }
    public string Number { get; set; } = "";
    public int Season { get; set; }
    public string Subsystem { get; set; } = "";
    public int Seq { get; set; }
    public string Kind { get; set; } = "part";
    public string? Description { get; set; }
    public string ReservedBy { get; set; } = "";
    public DateTimeOffset ReservedAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public long? UsedByFileId { get; set; }
    public DateTimeOffset? ReleasedAt { get; set; }
}

public sealed class LockMirror
{
    public string Repo { get; set; } = "";
    public string LockId { get; set; } = "";
    public string Path { get; set; } = "";
    public string Owner { get; set; } = "";
    public DateTimeOffset LockedAt { get; set; }
    public DateTimeOffset SeenAt { get; set; }
}

public sealed class Release
{
    public long Id { get; set; }
    public long? FileId { get; set; }
    public PdmFile? File { get; set; }
    public string Repo { get; set; } = "";
    public string Number { get; set; } = "";
    public string Revision { get; set; } = "";
    public string Comment { get; set; } = "";
    public string ReleasedBy { get; set; } = "";
    public DateTimeOffset ReleasedAt { get; set; }
    public string CommitSha { get; set; } = "";
    public string Path { get; set; } = "";
    public string? LfsOid { get; set; }
    public string? MetaBlob { get; set; }
    public string TagName { get; set; } = "";
    public string[] DrawingPaths { get; set; } = [];
    public string? RevisedBy { get; set; }
    public DateTimeOffset? RevisedAt { get; set; }
    public string? RevisedReason { get; set; }
    public string? PackageStatus { get; set; }
    public List<ShopFile> ShopFiles { get; set; } = new();
}

public sealed class ShopFile
{
    public long Id { get; set; }
    public long ReleaseId { get; set; }
    public Release Release { get; set; } = null!;
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string UploadedBy { get; set; } = "";
    public DateTimeOffset UploadedAt { get; set; }
}

// Preview files (PNG, GLB) keyed by the CAD file's LFS oid.
public sealed class StoredBlob
{
    public string Oid { get; set; } = "";
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string UploadedBy { get; set; } = "";
    public DateTimeOffset UploadedAt { get; set; }
}

public sealed class Activity
{
    public long Id { get; set; }
    public DateTimeOffset Time { get; set; }
    public string Type { get; set; } = "";
    public string User { get; set; } = "";
    public string Repo { get; set; } = "";
    public long? FileId { get; set; }
    public string? Number { get; set; }
    public string? Path { get; set; }
    public string? CommitSha { get; set; }
    public string Text { get; set; } = "";
}

public sealed class IndexState
{
    public string Repo { get; set; } = "";
    public string? LastSha { get; set; }
    public int LastSeq { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    public string? LastError { get; set; }
}

// "Made it" mark on the Shop page, one per release.
public sealed class ShopMark
{
    public long ReleaseId { get; set; }
    public bool Made { get; set; }
    public string By { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public string? ArchivedBy { get; set; }
}

// Which add-in version each person used last, from the X-Pdm-Client header.
public sealed class ClientSeen
{
    public string User { get; set; } = "";
    public string Client { get; set; } = "";
    public string Version { get; set; } = "";
    public DateTimeOffset LastSeen { get; set; }
}

// A web user's Gitea OAuth tokens, kept so the portal can check out and check in as that person.
// Both tokens are encrypted with the portal's Data Protection keys.
public sealed class UserToken
{
    public string Login { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public string? RefreshToken { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

// What a check out is for, and where it was made (web or addin). Keyed by the Gitea lock id.
public sealed class CheckoutNote
{
    public string Repo { get; set; } = "";
    public string LockId { get; set; } = "";
    public string Path { get; set; } = "";
    public string Owner { get; set; } = "";
    public string Source { get; set; } = "web";
    public string? Note { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

// Something one person should see: a request to check in, a broken check out, a finished release.
// A part someone asked to add to the library. An add-in in SOLIDWORKS turns the STEP file into a part.
public sealed class LibraryRequest
{
    public long Id { get; set; }
    public string Repo { get; set; } = "";
    public string Status { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string VendorPn { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string? Material { get; set; }
    public string? SourcePage { get; set; }
    public string? Url { get; set; }
    public string? FileName { get; set; }
    public long? FileSize { get; set; }
    public string? FileSha256 { get; set; }
    public string RequestedBy { get; set; } = "";
    public DateTimeOffset RequestedAt { get; set; }
    public string? ClaimedBy { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }
    public string? ResultPath { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
}

public sealed class Notification
{
    public long Id { get; set; }
    public string User { get; set; } = "";
    public string Type { get; set; } = "";
    public string From { get; set; } = "";
    public string Repo { get; set; } = "";
    public long? FileId { get; set; }
    public string? Path { get; set; }
    public string Text { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}
