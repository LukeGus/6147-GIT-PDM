using System.Threading.Channels;
using Microsoft.Extensions.Options;
using Pdm.Portal.Data;
using Pdm.Portal.Locks;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Indexing;

// Webhooks drop a repo name here. The worker indexes it, then refreshes locks.
public sealed class IndexQueue
{
    private readonly Channel<string> _ch = Channel.CreateUnbounded<string>();
    public void Enqueue(string repo) => _ch.Writer.TryWrite(repo);
    public ChannelReader<string> Reader => _ch.Reader;
}

public sealed class IndexWorker(IndexQueue queue, Indexer indexer, IServiceScopeFactory scopes, IOptions<PortalOptions> options,
    ILogger<IndexWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var o = options.Value;
        foreach (var r in o.Repos) queue.Enqueue(r);
        var safety = TimeSpan.FromSeconds(Math.Max(30, o.IndexSafetySeconds));
        while (!stop.IsCancellationRequested)
        {
            var repos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                cts.CancelAfter(safety);
                try
                {
                    repos.Add(await queue.Reader.ReadAsync(cts.Token));
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                {
                    foreach (var r in o.Repos) repos.Add(r);
                }
            }
            while (queue.Reader.TryRead(out var more)) repos.Add(more);
            foreach (var repo in repos)
            {
                try
                {
                    var res = await indexer.Run(o.CanonicalRepo(repo), false, stop);
                    if (res.Commits > 0) log.LogInformation("Indexed {Count} commit(s) in {Repo}", res.Commits, repo);
                    if (res.Error == "repo not found") continue;
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<LockService>().Refresh(o.CanonicalRepo(repo), stop);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning(ex, "Index or lock refresh of {Repo} failed", repo);
                }
            }
        }
    }
}

public sealed class LockPoller(IServiceScopeFactory scopes, IOptions<PortalOptions> options, ILogger<LockPoller> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.Value.LockPollSeconds)));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<LockService>().RefreshAll(stop);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Lock poll failed");
            }
        } while (await timer.WaitForNextTickAsync(stop));
    }
}

public sealed class ReservationJanitor(IServiceScopeFactory scopes, IOptions<PortalOptions> options, ILogger<ReservationJanitor> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
                var n = await NumberService.ExpireUnused(db, options.Value.VaultRepo, DateTimeOffset.UtcNow, stop);
                if (n > 0) log.LogInformation("Gave back {Count} unused part number(s)", n);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Number clean up failed");
            }
        } while (await timer.WaitForNextTickAsync(stop));
    }
}
