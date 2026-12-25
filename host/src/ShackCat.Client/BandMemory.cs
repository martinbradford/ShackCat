using System.Text.Json;

namespace ShackCat.Client;

/// <summary>
/// Where each receiver last was on each band. The radio's own memory for this can't be used: its
/// CAT command for a band has no place for a receiver, and works on whichever one is selected on
/// the radio. Swapping that over and back makes the radio's screen flicker.
/// </summary>
/// <remarks>Kept in a file of this Windows user's. Any thread may use it.</remarks>
internal sealed class BandMemory
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _path;
    private readonly Lock _lock = new();
    private readonly Dictionary<RadioBand, ReceiverState> _main = [];
    private readonly Dictionary<RadioBand, ReceiverState> _sub = [];
    private bool _changed;

    /// <summary>Reads the file. One that is missing or can't be understood counts as empty.</summary>
    public BandMemory(string path)
    {
        _path = path;
        try
        {
            if (JsonSerializer.Deserialize<Saved>(File.ReadAllText(path), _json) is Saved saved)
            {
                Load(saved.Main, _main);
                Load(saved.Sub, _sub);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // It fills up again with use.
        }
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShackCat", "band-memory.json");

    /// <summary>Where the receiver last was on a band, or the band's usual starting point.</summary>
    public ReceiverState Recall(bool sub, RadioBand band)
    {
        lock (_lock)
        {
            return (sub ? _sub : _main).GetValueOrDefault(band, band.Start);
        }
    }

    public void Remember(bool sub, ReceiverState state)
    {
        if (RadioMode.Of(state.Mode) is null)
        {
            return;
        }

        RadioBand band = RadioBand.Of(state.Hertz);
        Dictionary<RadioBand, ReceiverState> places = sub ? _sub : _main;
        lock (_lock)
        {
            if (places.GetValueOrDefault(band) != state)
            {
                places[band] = state;
                _changed = true;
            }
        }
    }

    /// <summary>Writes the file if anything has changed. If that fails, the next call tries again.</summary>
    public void Save()
    {
        lock (_lock)
        {
            if (!_changed)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

                // Replaced in one step, so that a crash can't leave half a file.
                string unfinished = _path + ".new";
                File.WriteAllText(unfinished, JsonSerializer.Serialize(new Saved(ToSave(_main), ToSave(_sub)), _json));
                File.Move(unfinished, _path, true);
                _changed = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not worth interrupting anyone for.
            }
        }
    }

    private static void Load(Dictionary<string, Place>? saved, Dictionary<RadioBand, ReceiverState> places)
    {
        foreach ((string name, Place place) in saved ?? [])
        {
            // The file can be edited by hand, and a later version may draw the bands differently.
            if (place is not null && RadioMode.All.FirstOrDefault(mode => mode.Name == place.Mode) is RadioMode mode
                && place.Hertz is >= RadioTuner.MinimumHertz and <= RadioTuner.MaximumHertz && RadioBand.Of(place.Hertz) is RadioBand band && band.Name == name)
            {
                places[band] = new ReceiverState(place.Hertz, mode.Code);
            }
        }
    }

    private static Dictionary<string, Place> ToSave(Dictionary<RadioBand, ReceiverState> places)
    {
        return places.ToDictionary(place => place.Key.Name, place => new Place(place.Value.Hertz, RadioMode.Of(place.Value.Mode)!.Name));
    }

    private sealed record Saved(Dictionary<string, Place>? Main, Dictionary<string, Place>? Sub);

    private sealed record Place(long Hertz, string Mode);
}
