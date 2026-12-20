using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScuLan101.Client;

/// <summary>
/// Named copies of all the settings, one for each place the client is used from. They are
/// kept in a file of this Windows user's, so each computer has its own.
/// </summary>
internal sealed class ClientProfiles
{
    public const int Count = 4;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _path;
    private Profile?[] _slots = new Profile?[Count];

    public ClientProfiles(string path)
    {
        _path = path;
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SCU-LAN101", "client-profiles.json");

    /// <summary>The profile in a slot, or null if it's empty.</summary>
    public Profile? this[int slot] => _slots[slot];

    /// <summary>Reads the file. If it can't be understood, it is set aside and every slot is empty.</summary>
    public void Load()
    {
        _slots = new Profile?[Count];
        if (!File.Exists(_path))
        {
            return;
        }

        try
        {
            Profile?[] saved = JsonSerializer.Deserialize<Profile?[]>(File.ReadAllText(_path), _json) ?? [];
            for (int slot = 0; slot < Math.Min(saved.Length, Count); slot++)
            {
                _slots[slot] = saved[slot] is { Name: not null, Settings: not null } ? saved[slot] : null;
            }
        }
        catch (JsonException)
        {
            File.Move(_path, $"{_path}.{DateTime.Now:yyyyMMdd-HHmmss}.bad", true);
            throw;
        }
    }

    public void Save(int slot, string name, ClientSettings settings)
    {
        Profile?[] slots = [.. _slots];
        slots[slot] = new Profile(name, settings.ToJson());
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

        // Replaced in one step, so that a crash can't leave half a file.
        string unfinished = _path + ".new";
        File.WriteAllText(unfinished, JsonSerializer.Serialize(slots, _json));
        File.Move(unfinished, _path, true);
        _slots = slots;
    }

    internal sealed record Profile(string Name, JsonObject Settings);
}
