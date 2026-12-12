using RemoteLock.Core;

sealed class FakePhotos : IPhotoStore
{
    public readonly Dictionary<string, byte[]> Files = [];
    public byte[]? Read(string id) => Files.GetValueOrDefault(id);
    public void Delete(string id) => Files.Remove(id);
}
