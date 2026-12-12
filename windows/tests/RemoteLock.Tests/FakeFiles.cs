using RemoteLock.Core;

sealed class FakeFiles : IFileInbox
{
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "iraac-files-" + Guid.NewGuid().ToString("N"));
    public List<(string Path, long Bytes, string From)> Got { get; } = [];
    public void Received(string path, long bytes, string from) => Got.Add((path, bytes, from));
}
