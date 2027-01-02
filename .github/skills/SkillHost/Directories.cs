namespace Ignixa.Skills;

public static class Directories
{
    /// <summary>Deletes the directory if it exists, and creates it empty.</summary>
    public static void Reset(string path)
    {
        Delete(path);
        Directory.CreateDirectory(path);
    }

    public static void Delete(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
