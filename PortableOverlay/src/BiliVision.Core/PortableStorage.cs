namespace BiliVision.Core;

public static class PortableStorage
{
    public static string Root { get; } = Path.Combine(AppContext.BaseDirectory, "Data");

    public static void EnsureWritable()
    {
        Directory.CreateDirectory(Root);
        using var file = new FileStream(Path.Combine(Root, $"{Guid.NewGuid():N}.tmp"),
            FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        file.WriteByte(0);
    }
}
