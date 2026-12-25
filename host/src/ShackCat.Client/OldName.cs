namespace ShackCat.Client;

/// <summary>
/// Brings this Windows user's settings over from the project's old name, SCU-LAN101, used
/// until 2026-12-25. The old ones are only copied, so the old version still works. This can
/// go once every computer has run it.
/// </summary>
internal static class OldName
{
    private const string OldPrefix = "SCULAN101_";
    private const string NewPrefix = "SHACKCAT_";

    /// <summary>Does nothing if there is anything under the new name already.</summary>
    public static void BringSettings()
    {
        BringVariables(EnvironmentVariableTarget.User);
        BringProfiles(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SCU-LAN101", "client-profiles.json"),
            ClientProfiles.DefaultPath);
    }

    internal static void BringVariables(EnvironmentVariableTarget target)
    {
        List<string> names = [.. Environment.GetEnvironmentVariables(target).Keys.Cast<string>()];
        if (names.Exists(name => name.StartsWith(NewPrefix, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        foreach (string name in names.Where(name => name.StartsWith(OldPrefix, StringComparison.OrdinalIgnoreCase)))
        {
            string newName = NewPrefix + name[OldPrefix.Length..];
            string? value = Environment.GetEnvironmentVariable(name, target);
            Environment.SetEnvironmentVariable(newName, value, target);
            // This program was started before the variable existed, so it needs its own copy.
            Environment.SetEnvironmentVariable(newName, value);
        }
    }

    internal static void BringProfiles(string oldPath, string newPath)
    {
        if (File.Exists(oldPath) && !File.Exists(newPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(newPath)!);
            File.Copy(oldPath, newPath);
        }
    }
}
