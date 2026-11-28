using System;
using System.Collections.Generic;
using System.Linq;

namespace Frc6147.Pdm.Core.Vault
{
    // What a student sees for a file, in order of importance. Icons and words match docs/UI.md.
    public enum StatusKind
    {
        UpToDate,
        NotDownloaded,
        Released,
        Revising,
        OutOfDate,
        DeletedOnServer,
        Modified,
        New,
        CheckedOutByMe,
        WaitingToCheckIn,
        CheckedOutByOther,
    }

    public sealed class LockInfo
    {
        public string Id { get; set; } = "";
        public string Path { get; set; } = "";
        public string Owner { get; set; } = "";
        public string OwnerName { get; set; }
        public string DisplayOwner => string.IsNullOrWhiteSpace(OwnerName) ? Owner : OwnerName;
        public DateTimeOffset LockedAt { get; set; }
    }

    public sealed class FileStatus
    {
        public string Path { get; set; } = "";
        public bool Exists { get; set; }
        public bool Tracked { get; set; }
        public bool Lockable { get; set; }
        public bool NotDownloaded { get; set; }
        public bool Modified { get; set; }
        public bool New { get; set; }
        public bool DeletedLocally { get; set; }
        public bool OutOfDate { get; set; }
        public bool NewOnServer { get; set; }
        public bool DeletedOnServer { get; set; }
        public LockInfo Lock { get; set; }
        public bool LockMine { get; set; }
        public bool Queued { get; set; }
        public string PortalState { get; set; }
        public string Revision { get; set; }
        public string Number { get; set; }
        public string Description { get; set; }
        public long? PortalId { get; set; }

        public string Name => VaultPaths.FileName(Path);

        // Locked or listed, but never downloaded here (for example new on the server).
        public bool NotOnThisPc => !Exists && !DeletedLocally;

        public string Notice(bool isOpen, VaultRules rules, IList<string> picked, DateTimeOffset now)
        {
            if (isOpen && (DeletedOnServer || OutOfDate))
                return Name + (DeletedOnServer ? " was deleted on the server." : " has a newer version on the server.");
            if (Lock == null || LockMine || Lock.LockedAt == default || now - Lock.LockedAt < TimeSpan.FromDays(3) ||
                VaultPaths.Kind(Path) != "assembly" || rules?.SubsystemFor(Path) == null) return null;
            if (picked.Count > 0 && !picked.Any(p => Path.StartsWith(p.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))) return null;
            return Lock.DisplayOwner + " has had " + Name + " checked out for at least 3 days.";
        }

        public StatusKind Kind
        {
            get
            {
                if (Lock != null && !LockMine) return StatusKind.CheckedOutByOther;
                if (Queued) return StatusKind.WaitingToCheckIn;
                if (Lock != null && LockMine) return StatusKind.CheckedOutByMe;
                if (New) return StatusKind.New;
                if (Modified || DeletedLocally) return StatusKind.Modified;
                if (DeletedOnServer) return StatusKind.DeletedOnServer;
                if (OutOfDate || NewOnServer) return StatusKind.OutOfDate;
                if (PortalState == "Revising") return StatusKind.Revising;
                if (PortalState == "Released") return StatusKind.Released;
                if (NotDownloaded) return StatusKind.NotDownloaded;
                return StatusKind.UpToDate;
            }
        }

        // The words from docs/UI.md, with the person's name where it has one.
        public string Words
        {
            get
            {
                switch (Kind)
                {
                    case StatusKind.CheckedOutByOther: return Lock.DisplayOwner + " has this checked out";
                    case StatusKind.WaitingToCheckIn: return "Waiting to check in";
                    case StatusKind.CheckedOutByMe: return Modified ? "Checked out by you, changed" : "Checked out by you";
                    case StatusKind.New: return "New, not checked in";
                    case StatusKind.Modified: return "Changed, not checked in";
                    case StatusKind.DeletedOnServer: return "Deleted on the server";
                    case StatusKind.OutOfDate: return "Newer version on the server";
                    case StatusKind.Revising: return "Being revised";
                    case StatusKind.Released: return string.IsNullOrEmpty(Revision) ? "Released" : "Released, rev " + Revision;
                    case StatusKind.NotDownloaded: return "Not downloaded";
                    default: return "Up to date";
                }
            }
        }
    }
}
