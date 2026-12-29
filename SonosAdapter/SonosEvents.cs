using OpenPhonos.UPnP;

namespace SonoLyrics;

// Subscription requests can take seconds or fail behind a firewall. Keep them
// off the read path and serialize replacement/cleanup separately from polling.
internal class SonosEvents(Action changed) : IAsyncDisposable
{
    private sealed class Binding(Service transport, Service topology, Service? rendering)
    {
        public readonly Service? Rendering = rendering;
        public readonly Service Transport = transport, Topology = topology;
        public volatile bool TransportSeen, TopologySeen, RenderingSeen;
        public bool Ready => TransportSeen && TopologySeen && Transport.IsSubscribed && Topology.IsSubscribed &&
            (Rendering == null || RenderingSeen && Rendering.IsSubscribed);
    }

    private readonly object gate = new();
    private volatile Binding? current;
    private Task pending = Task.CompletedTask;
    private long retryAt;
    private bool closed;
    private string? selectedRoom;

    public bool Ready => current?.Ready == true;

    public void SelectRoom(string id)
    {
        lock (gate)
        {
            selectedRoom = id;
            if (current != null) Replace(null);
        }
    }

    public void Watch(string room, Service transport, Service topology, Service? rendering, CancellationToken token)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (closed || (selectedRoom != null && selectedRoom != room)) return;
            var old = current;
            if (old?.Transport == transport && old.Topology == topology && old.Rendering == rendering &&
                (old.Ready || !pending.IsCompleted || Environment.TickCount64 < retryAt)) return;
            retryAt = Environment.TickCount64 + 60000;
            Replace(new(transport, topology, rendering));
        }
    }

    public void Reset()
    {
        lock (gate) if (current != null) Replace(null);
    }

    private void Replace(Binding? next)
    {
        var old = current;
        current = next;
        var prior = pending;
        pending = Task.Run(async () =>
        {
            await prior;
            if (old != null)
            {
                await Task.WhenAll(Unsubscribe(old.Transport), Unsubscribe(old.Topology),
                    old.Rendering == null ? Task.CompletedTask : Unsubscribe(old.Rendering));
            }
            if (next == null || next != current) return;
            try
            {
                if (!await Subscribe(next.Transport, "SonoLyricsAV") || next != current) return;
                if (!await Subscribe(next.Topology, "SonoLyricsZone") || next != current) return;
                if (next.Rendering != null) await Subscribe(next.Rendering, "SonoLyricsVolume");
            }
            catch (Exception) { /* Keep polling until all requested callbacks arrive. */ }
        });
    }

    protected virtual async Task<bool> Subscribe(Service service, string name)
    {
        await service.SubscribeAsync(Listener.MinimumTimeout, name, Notify);
        return service.IsSubscribed;
    }

    protected virtual async Task Unsubscribe(Service service)
    {
        try { await service.UnsubscribeAsync(Notify); }
        catch (Exception) { /* Device may already be unreachable. */ }
    }

    private Task Notify(Service sender, EventSubscriptionArgs args)
    {
        var binding = current;
        if (binding == null) return Task.CompletedTask;
        if (sender == binding.Transport && args.Items.ContainsKey("LastChange"))
            binding.TransportSeen = true;
        else if (sender == binding.Topology && args.Items.ContainsKey("ZoneGroupState"))
            binding.TopologySeen = true;
        else if (sender == binding.Rendering && args.Items.ContainsKey("LastChange"))
            binding.RenderingSeen = true;
        else return Task.CompletedTask;
        // Never use notification data as playback state. Re-read the selected coordinator.
        changed();
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            closed = true;
            if (current != null) Replace(null);
            return new(pending);
        }
    }
}
