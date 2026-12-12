namespace RemoteLock.Core;

/// <summary>Sleep, restart and shut down, asked for by a paired phone (signed like unlock).</summary>
public interface IPowerControl
{
    /// <param name="action">"sleep", "restart" or "shutdown".</param>
    /// <returns>An error to show, or null when it's under way.</returns>
    string? Request(string action, string requestedBy);
}

public static class PowerActions
{
    public static readonly string[] All = ["sleep", "restart", "shutdown"];

    public static string Activity(string action) => action switch
    {
        "sleep" => "Put to sleep from phone",
        "restart" => "Restarted from phone",
        _ => "Shut down from phone",
    };
}
