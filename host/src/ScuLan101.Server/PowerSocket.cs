using TapoCSharp;

namespace ScuLan101.Server;

/// <summary>The one mains socket that feeds the radio's power supply.</summary>
internal interface IPowerSocket
{
    /// <summary>Whether the socket is on. Throws when the socket can't be reached.</summary>
    Task<bool> IsOnAsync(CancellationToken cancel);

    /// <summary>Switches the socket. Throws when the socket can't be reached or refuses.</summary>
    Task SwitchAsync(bool on, CancellationToken cancel);
}

/// <summary>
/// One socket of a TP-Link Tapo power strip such as the P304M, found by the name set in the Tapo app,
/// through TapoCSharp (third_party/tapo-csharp). Only that socket is ever switched, never the strip.
/// </summary>
/// <remarks>
/// The library isn't safe to use from two threads at once (the KLAP cipher counts its requests), so one
/// request runs at a time. It doesn't log in again by itself: after a failure this logs in once more
/// and tries again.
/// </remarks>
internal sealed class TapoPowerSocket : IPowerSocket, IDisposable
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(5);

    private readonly ApiClient _client;
    private readonly string _host;
    private readonly string _socketName;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private PowerStripHandler? _strip;

    public TapoPowerSocket(string user, string password, string host, string socketName)
    {
        _client = new ApiClient(user, password, _timeout);
        _host = host;
        _socketName = socketName;
    }

    public async Task<bool> IsOnAsync(CancellationToken cancel)
    {
        return await RunAsync(async strip => (await strip.GetSocketAsync(_socketName)).DeviceOn, cancel);
    }

    public async Task SwitchAsync(bool on, CancellationToken cancel)
    {
        await RunAsync(async strip =>
        {
            PowerStripSocket socket = await strip.GetSocketAsync(_socketName);
            await (on ? socket.OnAsync() : socket.OffAsync());
            return true;
        }, cancel);
    }

    public void Dispose()
    {
        _client.Dispose();
        _oneAtATime.Dispose();
    }

    private async Task<T> RunAsync<T>(Func<PowerStripHandler, Task<T>> request, CancellationToken cancel)
    {
        await _oneAtATime.WaitAsync(cancel);
        try
        {
            try
            {
                return await AttemptAsync(request, cancel);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancel.IsCancellationRequested)
            {
                // The session may have expired, or the strip restarted: log in again and try once more.
                _strip = null;
                return await AttemptAsync(request, cancel);
            }
        }
        catch
        {
            _strip = null;
            throw;
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private async Task<T> AttemptAsync<T>(Func<PowerStripHandler, Task<T>> request, CancellationToken cancel)
    {
        _strip ??= await _client.P304Async(_host).WaitAsync(_timeout, cancel);
        return await request(_strip).WaitAsync(_timeout, cancel);
    }
}
