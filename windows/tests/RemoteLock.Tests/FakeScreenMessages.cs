using RemoteLock.Core;

sealed class FakeScreenMessages : IScreenMessages
{
    public readonly List<(string Text, bool Keep, bool Sound, bool OnLockScreen)> Shown = [];
    public int Cleared;
    public void Show(string text, bool keep, bool sound, bool onLockScreen) => Shown.Add((text, keep, sound, onLockScreen));
    public void Clear() => Cleared++;
}
