using OpenPhonos.UPnP;

namespace SonoLyrics;

// Subscription requests can take seconds or fail behind a firewall. Keep them
// off the read path and serialize replacement/cleanup separately from polling.
internal sealed class SonosEvents(Action changed) : IAsyncDisposable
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

    public bool Ready => current?.Ready == true;

    public void Watch(Service transport, Service topology, Service? rendering)
    {
        lock (gate)
        {
            if (closed) return;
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
                await Unsubscribe(old.Transport);
                await Unsubscribe(old.Topology);
                if (old.Rendering != null) await Unsubscribe(old.Rendering);
            }
            if (next == null || next != current) return;
            try
            {
                await next.Transport.SubscribeAsync(Listener.MinimumTimeout, "SonoLyricsAV", Notify);
                if (next == current && next.Transport.IsSubscribed)
                    await next.Topology.SubscribeAsync(Listener.MinimumTimeout, "SonoLyricsZone", Notify);
                if (next == current && next.Rendering != null)
                    await next.Rendering.SubscribeAsync(Listener.MinimumTimeout, "SonoLyricsVolume", Notify);
            }
            catch (Exception) { /* Keep polling until all requested callbacks arrive. */ }
        });
    }

    private async Task Unsubscribe(Service service)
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
