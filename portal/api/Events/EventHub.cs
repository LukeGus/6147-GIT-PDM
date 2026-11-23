using System.Threading.Channels;
using Pdm.Portal.Data;

namespace Pdm.Portal.Events;

// One live event. Type is lock, push, release, revise, number or ping.
public sealed record PortalEvent(string Type, string Repo, string? User, string? Path, string? Number, string? Text, object? Data = null)
{
    public DateTimeOffset Time { get; init; } = DateTimeOffset.UtcNow;
}

// Fans events out to every open /api/events stream. In memory, one process.
public sealed class EventHub
{
    private readonly Lock _gate = new();
    private readonly List<Channel<PortalEvent>> _clients = new();

    public int ClientCount { get { lock (_gate) return _clients.Count; } }

    public Channel<PortalEvent> Subscribe()
    {
        var ch = Channel.CreateBounded<PortalEvent>(new BoundedChannelOptions(200)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        lock (_gate) _clients.Add(ch);
        return ch;
    }

    public void Unsubscribe(Channel<PortalEvent> ch)
    {
        lock (_gate) _clients.Remove(ch);
        ch.Writer.TryComplete();
    }

    public void Publish(PortalEvent e)
    {
        Channel<PortalEvent>[] all;
        lock (_gate) all = _clients.ToArray();
        foreach (var ch in all) ch.Writer.TryWrite(e);
    }
}

public static class ActivityLog
{
    public static Activity Add(PortalDb db, string type, string user, string repo, string text,
        long? fileId = null, string? number = null, string? path = null, string? commit = null)
    {
        var a = new Activity
        {
            Time = DateTimeOffset.UtcNow, Type = type, User = user, Repo = repo, Text = text,
            FileId = fileId, Number = number, Path = path, CommitSha = commit,
        };
        db.Activities.Add(a);
        return a;
    }
}
