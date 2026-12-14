using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScuLan101.Server;

/// <summary>What a signed-in person may do. Only administrators exist so far.</summary>
internal enum Role
{
    Administrator,
}

/// <summary>One person who can sign in. The file holds a list, so more can be added later.</summary>
internal sealed record Account(string Name, Role Role, string PasswordHash);

/// <summary>
/// Sign-in for the dashboard. Accounts are kept in a file that only the Pi's user can read,
/// with salted password hashes. Until the first password is set, setting it needs a code
/// that only the server's log shows, so that nobody else on the network can claim it.
/// </summary>
internal sealed class Accounts
{
    public const string Administrator = "admin";
    public const int MinimumLength = 8;

    private const int MaximumLength = 200;
    private const int Iterations = 210_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;
    private const int FailuresAllowed = 5;

    private static readonly TimeSpan _failureWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _sessionLength = TimeSpan.FromHours(12);
    private static readonly JsonSerializerOptions _json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly ILogger<Accounts> _logger;
    private readonly Lock _lock = new();
    private readonly List<Account> _accounts = [];
    private readonly Dictionary<string, (string Name, DateTimeOffset Expires)> _sessions = [];
    private readonly Dictionary<IPAddress, (int Count, DateTimeOffset Last)> _failures = [];
    private readonly string _setupCode = RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ23456789", 8);

    public Accounts(ServerSettings settings, ILogger<Accounts> logger)
    {
        _path = Path.Combine(settings.DataFolder, "users.json");
        _logger = logger;
        try
        {
            if (File.Exists(_path))
            {
                _accounts = JsonSerializer.Deserialize<List<Account>>(File.ReadAllText(_path), _json) ?? [];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogError("The dashboard's accounts could not be read: {Message}", ex.Message);
        }

        if (SetupNeeded)
        {
            _logger.LogWarning("No dashboard password is set. The code for setting one is {Code}", _setupCode);
        }
    }

    public bool SetupNeeded
    {
        get
        {
            lock (_lock)
            {
                return _accounts.Count == 0;
            }
        }
    }

    /// <summary>Returns a session token, or null and the reason.</summary>
    public string? SignIn(string name, string password, IPAddress from, out string? problem)
    {
        lock (_lock)
        {
            problem = CheckPassword(name, password, from);
            return problem is null ? StartSession(name) : null;
        }
    }

    /// <summary>Sets the first password, with the set-up code. Returns a session token, or null and the reason.</summary>
    public string? SetFirstPassword(string code, string password, IPAddress from, out string? problem)
    {
        lock (_lock)
        {
            problem = _accounts.Count > 0 ? "a password is already set"
                : WaitNeeded(from) ?? (CryptographicOperations.FixedTimeEquals(
                    SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code.Trim().ToUpperInvariant())),
                    SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_setupCode))) ? null : Fail(from, "wrong set-up code"))
                ?? Save(Administrator, Role.Administrator, password);
            return problem is null ? StartSession(Administrator) : null;
        }
    }

    /// <summary>Changes a password and signs everyone else out. Returns a new session token, or null and the reason.</summary>
    public string? ChangePassword(string name, string oldPassword, string newPassword, IPAddress from, out string? problem)
    {
        lock (_lock)
        {
            Account? account = Find(name);
            problem = CheckPassword(name, oldPassword, from) ?? Save(name, account!.Role, newPassword);
            if (problem is not null)
            {
                return null;
            }

            foreach (string token in _sessions.Where(pair => pair.Value.Name == name).Select(pair => pair.Key).ToArray())
            {
                _sessions.Remove(token);
            }

            return StartSession(name);
        }
    }

    public void SignOut(string token)
    {
        lock (_lock)
        {
            _sessions.Remove(token);
        }
    }

    /// <summary>The account signed in with this token, or null. Use keeps the session alive.</summary>
    public Account? Who(string? token)
    {
        lock (_lock)
        {
            if (token is null || !_sessions.TryGetValue(token, out (string Name, DateTimeOffset Expires) session))
            {
                return null;
            }

            if (session.Expires < DateTimeOffset.UtcNow)
            {
                _sessions.Remove(token);
                return null;
            }

            _sessions[token] = (session.Name, DateTimeOffset.UtcNow + _sessionLength);
            return Find(session.Name);
        }
    }

    private Account? Find(string name)
    {
        return _accounts.Find(account => account.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private string StartSession(string name)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (string old in _sessions.Where(pair => pair.Value.Expires < now).Select(pair => pair.Key).ToArray())
        {
            _sessions.Remove(old);
        }

        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _sessions[token] = (name, now + _sessionLength);
        return token;
    }

    private string? CheckPassword(string name, string password, IPAddress from)
    {
        if (WaitNeeded(from) is string wait)
        {
            return wait;
        }

        if (password.Length > MaximumLength || Find(name) is not Account account || !Matches(password, account.PasswordHash))
        {
            return Fail(from, "wrong password");
        }

        _failures.Remove(from);
        return null;
    }

    private string? WaitNeeded(IPAddress from)
    {
        if (!_failures.TryGetValue(from, out (int Count, DateTimeOffset Last) failure))
        {
            return null;
        }

        if (DateTimeOffset.UtcNow - failure.Last > _failureWait)
        {
            _failures.Remove(from);
            return null;
        }

        return failure.Count >= FailuresAllowed ? "too many wrong attempts, wait a minute" : null;
    }

    private string Fail(IPAddress from, string reason)
    {
        _failures[from] = (_failures.GetValueOrDefault(from).Count + 1, DateTimeOffset.UtcNow);
        _logger.LogWarning("Dashboard sign-in from {Address}: {Reason}", from, reason);
        return reason;
    }

    private string? Save(string name, Role role, string password)
    {
        if (password.Length is < MinimumLength or > MaximumLength)
        {
            return $"the password needs at least {MinimumLength} characters";
        }

        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        Account changed = new(name, role, $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}");
        List<Account> all = [.. _accounts.Where(account => account.Name != name), changed];
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string temporary = _path + ".new";
            File.Delete(temporary);
            FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (StreamWriter writer = new(temporary, options))
            {
                writer.Write(JsonSerializer.Serialize(all, _json));
            }

            File.Move(temporary, _path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError("The dashboard's accounts could not be saved: {Message}", ex.Message);
            return "the password could not be saved on the Pi";
        }

        _accounts.Clear();
        _accounts.AddRange(all);
        _logger.LogInformation("Dashboard password set for {Name}", name);
        return null;
    }

    private static bool Matches(string password, string stored)
    {
        string[] parts = stored.Split('.');
        if (parts.Length != 3 || !int.TryParse(parts[0], out int iterations) || iterations < 1)
        {
            return false;
        }

        byte[] expected = Convert.FromBase64String(parts[2]);
        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(parts[1]), iterations,
            HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
