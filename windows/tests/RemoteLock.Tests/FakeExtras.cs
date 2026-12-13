using RemoteLock.Core;

sealed class FakeInfo : ILaptopInfo
{
    public LaptopStats Read() => new(78, true, "HomeNet", 3600, 100L << 30, 500L << 30);
}

sealed class FakeShots : IScreenshots
{
    public int Taken;
    public Task<Screenshot?> CaptureAsync()
    {
        Taken++;
        return Task.FromResult<Screenshot?>(new Screenshot([0xFF, 0xD8, 0xFF, 0xD9], 1920, 1080));
    }
}
