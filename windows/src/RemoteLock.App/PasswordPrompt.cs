using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RemoteLock.Core;

namespace RemoteLock.App;

public static class PasswordPrompt
{
    /// <summary>Asks for the lock password (or recovery code) before a sensitive action.</summary>
    public static bool Confirm(PasswordService passwords, string question, Window? owner = null)
    {
        var box = new PasswordBox { MaxLength = 128 };
        var error = Dialog.Message("", 8);
        error.SetResourceReference(TextBlock.ForegroundProperty, "RedText");
        var ok = Dialog.Button("CONTINUE", red: true);
        ok.IsDefault = true;
        ok.HorizontalAlignment = HorizontalAlignment.Right;
        ok.Margin = new Thickness(0, 8, 0, 0);
        var body = new StackPanel();
        body.Children.Add(Dialog.Message(question));
        body.Children.Add(Dialog.Label("Password or recovery code"));
        body.Children.Add(box);
        body.Children.Add(error);
        body.Children.Add(ok);

        var window = Dialog.Create("Confirm it's you", body, owner, 380);
        ok.Click += (_, _) =>
        {
            if (passwords.Verify(box.Password)) window.DialogResult = true;
            else { error.Text = "That password is not right."; box.Clear(); }
        };
        window.Loaded += (_, _) => box.Focus();
        return window.ShowDialog() == true;
    }

    /// <summary>Sets or changes the password. Returns the new recovery code, or null if cancelled.</summary>
    public static string? SetPassword(PasswordService passwords, Window? owner)
    {
        var first = !passwords.IsConfigured;
        var current = new PasswordBox { MaxLength = 128 };
        var next = new PasswordBox { MaxLength = 128 };
        var repeat = new PasswordBox { MaxLength = 128 };
        var error = Dialog.Message("", 8);
        error.SetResourceReference(TextBlock.ForegroundProperty, "RedText");
        var save = Dialog.Button("SAVE PASSWORD", red: true);
        save.IsDefault = true;
        save.HorizontalAlignment = HorizontalAlignment.Right;
        save.Margin = new Thickness(0, 8, 0, 0);

        var body = new StackPanel();
        if (!first)
        {
            body.Children.Add(Dialog.Label("Current password or recovery code"));
            body.Children.Add(current);
        }
        body.Children.Add(Dialog.Label($"New password (at least {PasswordService.MinimumLength} characters)"));
        body.Children.Add(next);
        body.Children.Add(Dialog.Label("Repeat new password"));
        body.Children.Add(repeat);
        body.Children.Add(Dialog.Message("Pressing Windows + L and signing in also releases the lock, so give your Windows account a password or PIN.", 12));
        body.Children.Add(error);
        body.Children.Add(save);

        string? code = null;
        var window = Dialog.Create(first ? "Set a lock password" : "Change lock password", body, owner, 420);
        save.Click += (_, _) =>
        {
            if (!first && !passwords.Verify(current.Password)) { error.Text = "The current password is not right."; return; }
            if (next.Password != repeat.Password) { error.Text = "The new passwords don't match."; return; }
            try { code = passwords.SetPassword(next.Password); }
            catch (ArgumentException e) { error.Text = e.Message; return; }
            window.DialogResult = true;
        };
        window.Loaded += (_, _) => (first ? next : current).Focus();
        if (window.ShowDialog() != true || code is null) return null;
        ShowRecoveryCode(code, owner);
        return code;
    }

    private static void ShowRecoveryCode(string code, Window? owner)
    {
        var text = new TextBox
        {
            Text = code, IsReadOnly = true, FontSize = 24, FontFamily = new FontFamily("Consolas"),
            TextAlignment = TextAlignment.Center, MinHeight = 52, Margin = new Thickness(0, 16, 0, 16),
        };
        var done = Dialog.Button("I SAVED IT", red: true);
        done.IsDefault = true;
        done.HorizontalAlignment = HorizontalAlignment.Right;
        var body = new StackPanel();
        body.Children.Add(Dialog.Message("Write down this recovery code and keep it away from the laptop. It unlocks the lock screen if you forget the password, and it is shown only once."));
        body.Children.Add(text);
        body.Children.Add(done);
        var window = Dialog.Create("Recovery code", body, owner, 440);
        done.Click += (_, _) => window.Close();
        window.ShowDialog();
    }
}
