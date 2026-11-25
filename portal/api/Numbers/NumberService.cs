using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Portal.Data;
using Pdm.Portal.Events;
using Pdm.Portal.Indexing;

namespace Pdm.Portal.Numbers;

public sealed class PortalProblem(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed class NumberService(PortalDb db, IOptions<PortalOptions> options, EventHub hub)
{
    private const int MaxSeq = 9999;

    public static async Task<VaultSettings?> LatestSettings(PortalDb db, string repo, CancellationToken ct)
    {
        var row = await db.Settings.Where(s => s.Repo == repo).OrderByDescending(s => s.Seq).FirstOrDefaultAsync(ct);
        return row == null ? null : VaultSettings.Parse(row.Json.RootElement);
    }

    public static Regex NumberPattern(VaultSettings s)
    {
        var p = Regex.Escape(s.Format)
            .Replace(@"\{team}", @"(?<team>\d+)").Replace("{team}", @"(?<team>\d+)")
            .Replace(@"\{yy}", @"(?<yy>\d{2})").Replace("{yy}", @"(?<yy>\d{2})")
            .Replace(@"\{sub}", @"(?<sub>[A-Za-z0-9]+)").Replace("{sub}", @"(?<sub>[A-Za-z0-9]+)")
            .Replace(@"\{seq4}", @"(?<seq>\d{4})").Replace("{seq4}", @"(?<seq>\d{4})");
        return new Regex("^" + p + "$", RegexOptions.CultureInvariant);
    }

    public static (int Season, string Sub, int Seq)? Parse(VaultSettings s, string number)
    {
        var m = NumberPattern(s).Match(number);
        if (!m.Success) return null;
        var yy = int.Parse(m.Groups["yy"].Value);
        var season = s.Season / 100 * 100 + yy;
        return (season, m.Groups["sub"].Value.ToUpperInvariant(), int.Parse(m.Groups["seq"].Value));
    }

    // Picks the sequence number. Assemblies: next free multiple of step. Parts: next free after the newest assembly.
    public static int Pick(string kind, int step, IReadOnlySet<int> taken)
    {
        if (kind == "assembly")
        {
            for (var s = step; s <= MaxSeq; s += step)
                if (!taken.Contains(s)) return s;
            throw new PortalProblem(409, "There are no assembly numbers left in this subsystem.");
        }
        var anchor = taken.Where(t => t % step == 0).DefaultIfEmpty(0).Max();
        for (var pass = 0; pass < 2; pass++)
        {
            for (var s = pass == 0 ? anchor + 1 : 1; s <= MaxSeq; s++)
                if (s % step != 0 && !taken.Contains(s)) return s;
        }
        throw new PortalProblem(409, "There are no part numbers left in this subsystem.");
    }

    public async Task<NumberReservation> Reserve(string user, string subsystem, string kind, string? description, CancellationToken ct, int? expectedSeason = null)
    {
        var repo = options.Value.VaultRepo;
        kind = (kind ?? "").Trim().ToLowerInvariant();
        if (kind == "drawing") throw new PortalProblem(400, "A drawing uses the number of its part or assembly.");
        if (kind is not ("part" or "assembly")) throw new PortalProblem(400, "Kind must be part or assembly.");
        var settings = await LatestSettings(db, repo, ct)
            ?? throw new PortalProblem(503, "The portal has not read the vault settings yet. Try again in a minute.");
        var sub = settings.Subsystems.FirstOrDefault(x => x.Code.Equals(subsystem?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new PortalProblem(400, $"There is no subsystem called {subsystem}. Pick one from the list.");
        var season = settings.Season;
        if (expectedSeason is int expected && expected != season)
            throw new PortalProblem(409, $"The active season is now {season}. Get latest and create the file again.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // One statement makes the row if needed and locks it until the transaction ends.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO number_counters (season, subsystem, last_issued_at) VALUES ({season}, {sub.Code}, now()) ON CONFLICT (season, subsystem) DO UPDATE SET last_issued_at = now()", ct);

        var taken = (await db.Reservations
            .Where(r => r.Season == season && r.Subsystem == sub.Code && r.ReleasedAt == null)
            .Select(r => r.Seq).ToListAsync(ct)).ToHashSet();
        var seq = Pick(kind, settings.AssemblyStep, taken);
        var res = new NumberReservation
        {
            Number = settings.FormatNumber(sub.Code, seq), Season = season, Subsystem = sub.Code, Seq = seq, Kind = kind,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            ReservedBy = user, ReservedAt = DateTimeOffset.UtcNow,
        };
        db.Reservations.Add(res);
        ActivityLog.Add(db, "number", user, repo, $"{user} got number {res.Number} for a new {kind}.", number: res.Number);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        hub.Publish(new PortalEvent("number", repo, user, null, res.Number, $"{user} got {res.Number}"));
        return res;
    }

    // Called by the indexer when a file with this number shows up.
    public static async Task MarkUsed(PortalDb db, VaultSettings s, string number, long fileId, string author,
        DateTimeOffset when, CancellationToken ct)
    {
        var res = await db.Reservations.FirstOrDefaultAsync(r => r.Number == number && r.ReleasedAt == null, ct);
        if (res != null)
        {
            if (res.UsedAt == null) { res.UsedAt = when; res.UsedByFileId = fileId; await db.SaveChangesAsync(ct); }
            return;
        }
        if (Parse(s, number) is not { } p) return;
        db.Reservations.Add(new NumberReservation
        {
            Number = number, Season = p.Season, Subsystem = p.Sub, Seq = p.Seq, Kind = "part",
            ReservedBy = author, ReservedAt = when, UsedAt = when, UsedByFileId = fileId,
        });
        await db.SaveChangesAsync(ct);
    }

    // Gives back numbers nobody used within reserveDays.
    public static async Task<int> ExpireUnused(PortalDb db, string repo, DateTimeOffset now, CancellationToken ct)
    {
        var days = (await LatestSettings(db, repo, ct))?.ReserveDays ?? 7;
        var cutoff = now.AddDays(-days);
        return await db.Reservations
            .Where(r => r.UsedAt == null && r.ReleasedAt == null && r.ReservedAt < cutoff)
            .ExecuteUpdateAsync(x => x.SetProperty(r => r.ReleasedAt, now), ct);
    }
}
