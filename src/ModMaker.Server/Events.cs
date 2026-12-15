using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

namespace ModMaker;

/// <summary>Fan-out of server events (e.g. "mesh came back from Blender") to connected UI tabs over SSE.</summary>
public class EventHub
{
    private readonly ConcurrentDictionary<Guid, Channel<string>> _subscribers = new();

    /// <summary>For parts of the app itself that act on an event (live fitting pushes a fit that came back).</summary>
    public event Action<string, object>? Published;

    public void Publish(string type, object data)
    {
        Published?.Invoke(type, data);
        var json = JsonSerializer.Serialize(new { type, data }, Json.Options).ReplaceLineEndings("");
        foreach (var ch in _subscribers.Values) ch.Writer.TryWrite(json);
    }

    public async Task Stream(HttpContext ctx)
    {
        ctx.Response.Headers.ContentType = "text/event-stream";
        ctx.Response.Headers.CacheControl = "no-cache";
        var id = Guid.NewGuid();
        var channel = Channel.CreateUnbounded<string>();
        _subscribers[id] = channel;
        try
        {
            await ctx.Response.WriteAsync(": connected\n\n", ctx.RequestAborted);
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            // A stream that says nothing never notices that its reader has gone, and one that never ends holds
            // its connection for good: through a proxy with a limit of connections per app (the portal: 32)
            // abandoned streams filled every slot and the app could no longer be reached. So: a keep-alive line
            // every 20 seconds (writing to a dead connection ends it), and every stream ends after three minutes;
            // the page's EventSource connects again by itself.
            var ends = DateTime.UtcNow.AddMinutes(3);
            while (DateTime.UtcNow < ends)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                wait.CancelAfter(TimeSpan.FromSeconds(20));
                try
                {
                    if (!await channel.Reader.WaitToReadAsync(wait.Token)) break;
                    while (channel.Reader.TryRead(out var msg))
                        await ctx.Response.WriteAsync($"data: {msg}\n\n", ctx.RequestAborted);
                }
                catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested)
                {
                    await ctx.Response.WriteAsync(": still here\n\n", ctx.RequestAborted);
                }
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
        }
        catch (OperationCanceledException)
        {
            // client went away
        }
        catch (IOException)
        {
            // client went away while a line was being written
        }
        finally
        {
            _subscribers.TryRemove(id, out _);
        }
    }
}
