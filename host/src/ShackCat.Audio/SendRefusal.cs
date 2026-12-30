using System.Text.Json;

namespace ShackCat.Audio;

/// <summary>Why the ShackCat won't take this computer's transmit audio.</summary>
/// <param name="Message">For the user, as a whole sentence without a full stop.</param>
/// <param name="Sender">The program or computer that is already sending, as the start of a sentence, or null if that isn't the reason.</param>
public sealed record SendRefusal(string Message, string? Sender = null)
{
    internal static readonly SendRefusal Locked = new("Transmit is locked on the Pi");
    internal static readonly SendRefusal ReceiveOnly = new("The Pi's dashboard has set this computer to receive only");

    private static readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };

    /// <param name="sender">The other computer, or null if it isn't known.</param>
    internal static SendRefusal OccupiedBy(string? sender)
    {
        sender ??= "Another program or computer";
        return new SendRefusal($"{sender} is already sending transmit audio, and only one can at a time. Turn off sending there first", sender);
    }

    /// <summary>
    /// Asks the ShackCat whether it would take the audio. A refused WebSocket costs several exceptions,
    /// and under a debugger each one stops the whole program for a moment, which breaks up the receive
    /// audio if it happens every second. These questions cost none.
    /// </summary>
    /// <returns>Null if nothing stands in the way, or if the ShackCat didn't say.</returns>
    internal static async Task<SendRefusal?> AskAsync(string server, CancellationToken stop)
    {
        try
        {
            using JsonDocument? status = await GetAsync($"http://{server}/status", stop).ConfigureAwait(false);
            if (status is not null && status.RootElement.GetProperty("transmit").GetProperty("enabled").ValueKind == JsonValueKind.False)
            {
                return Locked;
            }

            using JsonDocument? dashboard = await GetAsync($"http://{server}/api/dashboard", stop).ConfigureAwait(false);
            if (dashboard is not null && FindInComputers(dashboard.RootElement.GetProperty("computers")) is SendRefusal refusal)
            {
                return refusal;
            }

            bool taken = status is not null
                && status.RootElement.GetProperty("transmitAudio").GetProperty("connected").ValueKind == JsonValueKind.True;
            return taken ? OccupiedBy(null) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException
            or KeyNotFoundException or InvalidOperationException)
        {
            // Then connecting shows what is wrong.
            return null;
        }
    }

    private static SendRefusal? FindInComputers(JsonElement computers)
    {
        SendRefusal? occupied = null;
        foreach (JsonElement computer in computers.EnumerateArray())
        {
            bool thisOne = computer.GetProperty("you").GetBoolean();
            if (thisOne && computer.GetProperty("level").GetString() != "Full")
            {
                return ReceiveOnly;
            }

            if (computer.GetProperty("connections").EnumerateArray().Any(connection =>
                connection.GetProperty("purpose").GetString() == "Transmit audio"))
            {
                occupied = OccupiedBy(thisOne ? "Another program on this computer" : computer.GetProperty("name").GetString());
            }
        }

        return occupied;
    }

    private static async Task<JsonDocument?> GetAsync(string address, CancellationToken stop)
    {
        using HttpResponseMessage response = await _http.GetAsync(address, stop).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(stop).ConfigureAwait(false))
            : null;
    }
}
