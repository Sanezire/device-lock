using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace RemoteLock.App;

public partial class CallBanner : UserControl
{
    public CallBanner()
    {
        InitializeComponent();
        Spaced.SetText(LiveText, "LIVE");
        Update();
        Loaded += (_, _) =>
        {
            if (!System.Windows.SystemParameters.ClientAreaAnimation) return;
            Dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromSeconds(0.6))
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        };
    }

    private string _owner = LockAppearance.DefaultOwner;
    private bool _screen;

    public string Owner { set { _owner = value; Update(); } }

    /// <summary>True while the phone is viewing this screen rather than the camera.</summary>
    public bool Screen { set { _screen = value; Update(); } }

    private void Update()
    {
        Headline.Text = _screen ? $"{_owner} can see this screen and hear you" : $"{_owner} can see and hear you";
        Detail.Text = _screen ? "This screen and the microphone are being shared." : "This laptop's camera and microphone are live.";
    }
}
