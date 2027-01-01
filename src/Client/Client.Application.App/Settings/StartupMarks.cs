namespace Client.Application.Settings;

/// <summary>
/// What the user has already answered before the application loads. Each answer is a small file of its own in the
/// data folder: the database is still closed at that moment, and may be locked with a password.
/// </summary>
public sealed class StartupMarks(string directory)
{
    public bool Exists(string name) => File.Exists(GetPath(name));

    /// <returns>The saved text; null when there is none or it cannot be read.</returns>
    public string? Read(string name)
    {
        try
        {
            return File.Exists(GetPath(name)) ? File.ReadAllText(GetPath(name)).Trim() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The same as no answer: the user is asked once more
            return null;
        }
    }

    public async Task SaveAsync(string name, string text)
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(GetPath(name), text);
    }

    private string GetPath(string name) => Path.Combine(directory, name);
}
