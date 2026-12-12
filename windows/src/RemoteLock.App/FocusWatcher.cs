using System.Diagnostics;
using System.Windows.Automation;

namespace RemoteLock.App;

/// <summary>
/// Notices when a text field gets keyboard focus (UI Automation), so the phone can bring up its keyboard.
/// Some apps (games, custom-drawn programs) don't report their fields; the phone has a keyboard button for those.
/// </summary>
public sealed class FocusWatcher : IDisposable
{
    /// <summary>(editable, field name, app name), raised on a background thread when it changes.</summary>
    public event Action<bool, string, string>? Changed;

    private readonly AutomationFocusChangedEventHandler _handler;
    private string _last = "";
    private bool _running;

    public FocusWatcher() => _handler = (sender, _) => Report(sender as AutomationElement);

    public void Start()
    {
        if (_running) return;
        _running = true;
        // UI Automation calls can block for a while on a busy app, so stay off the UI thread.
        Task.Run(() =>
        {
            try
            {
                Automation.AddAutomationFocusChangedEventHandler(_handler);
                Report(AutomationElement.FocusedElement);
            }
            catch (Exception e) { Log.Error("Text field detection unavailable", e); }
        });
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _last = "";
        Task.Run(() =>
        {
            try { Automation.RemoveAutomationFocusChangedEventHandler(_handler); }
            catch (Exception e) { Log.Error("Text field detection stop failed", e); }
        });
    }

    private void Report(AutomationElement? element)
    {
        if (!_running || element is null) return;
        try
        {
            var current = element.Current;
            var editable = IsEditable(element, current);
            var field = editable ? Describe(current) : "";
            var app = editable ? AppName(current.ProcessId) : "";
            var key = $"{editable}|{field}|{app}";
            if (key == _last) return;
            _last = key;
            Changed?.Invoke(editable, field, app);
        }
        catch (ElementNotAvailableException) { }
        catch (Exception e) { Log.Error("Reading the focused field failed", e); }
    }

    private static bool IsEditable(AutomationElement element, AutomationElement.AutomationElementInformation current)
    {
        if (!current.IsKeyboardFocusable && !current.HasKeyboardFocus) return false;
        var type = current.ControlType;
        if (type != ControlType.Edit && type != ControlType.Document && type != ControlType.ComboBox) return false;
        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
            return !((ValuePattern)value).Current.IsReadOnly;
        // A document without a value (Word, rich editors) counts if it takes text.
        if (type == ControlType.Edit) return true;
        return type == ControlType.Document && element.TryGetCurrentPattern(TextPattern.Pattern, out _);
    }

    private static string Describe(AutomationElement.AutomationElementInformation current)
    {
        if (current.IsPassword) return "a password field";
        var name = current.Name?.Trim();
        if (string.IsNullOrEmpty(name)) return "a text field";
        return name.Length > 40 ? name[..40] + "…" : name;
    }

    private static string AppName(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            var description = process.MainModule?.FileVersionInfo.FileDescription;
            return string.IsNullOrWhiteSpace(description) ? process.ProcessName : description.Trim();
        }
        catch (Exception) { return ""; }
    }

    public void Dispose() => Stop();
}
