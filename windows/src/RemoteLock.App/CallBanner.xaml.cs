using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace RemoteLock.App;

public partial class CallBanner : UserControl
{
    public CallBanner()
    {
        InitializeComponent();
        Spaced.SetText(LiveText, "LIVE");
        Owner = LockAppearance.DefaultOwner;
        Loaded += (_, _) =>
        {
            if (!System.Windows.SystemParameters.ClientAreaAnimation) return;
            Dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromSeconds(0.6))
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        };
    }

    public string Owner { set => Headline.Text = $"{value} can see and hear you"; }
}
