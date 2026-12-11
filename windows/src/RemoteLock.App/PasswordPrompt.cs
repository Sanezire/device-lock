using System.Windows;
using System.Windows.Controls;
using RemoteLock.Core;

namespace RemoteLock.App;

public static class PasswordPrompt
{
    public static bool Confirm(PasswordService passwords, string question)
    {
        var box = new PasswordBox { MaxLength = 128 };
        var error = new TextBlock { Margin = new Thickness(0, 8, 0, 8), MinHeight = 20 };
        var ok = new Button { Content = "Continue", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        ok.SetResourceReference(FrameworkElement.StyleProperty, "Primary");
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(box);
        panel.Children.Add(error);
        panel.Children.Add(ok);

        var window = new Window
        {
            Title = "RemoteLock", Content = panel, Width = 380, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };
        window.SetResourceReference(FrameworkElement.StyleProperty, "PageWindow");
        ok.Click += (_, _) =>
        {
            if (passwords.Verify(box.Password)) window.DialogResult = true;
            else { error.Text = "That password is not right."; box.Clear(); }
        };
        window.Loaded += (_, _) => box.Focus();
        return window.ShowDialog() == true;
    }
}
