using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Prox;

internal sealed class StartupIndicator : Control
{
    private const uint GetClientAreaAnimation = 0x1042;
    private const double CycleMs = 1200;
    private const double RiseAndFallMs = 540;
    private const double DotDelayMs = 140;

    private readonly System.Windows.Forms.Timer timer = new() { Interval = 16 };
    private readonly Stopwatch clock = new();

    internal StartupIndicator()
    {
        BackColor = Color.Black;
        DoubleBuffered = true;
        ResizeRedraw = true;
        AccessibleName = "Starting CLIProxyAPI";
        AccessibleRole = AccessibleRole.ProgressBar;
        timer.Tick += (_, _) => Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs args)
    {
        base.OnVisibleChanged(args);
        RefreshAnimation();
    }

    internal void RefreshAnimation()
    {
        if (Disposing || IsDisposed) return;

        if (Visible && SystemParametersInfo(GetClientAreaAnimation, 0, out bool enabled, 0) && enabled)
        {
            if (!timer.Enabled)
            {
                clock.Restart();
                timer.Start();
            }
        }
        else
        {
            timer.Stop();
            clock.Reset();
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        base.OnPaint(args);
        args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        float scale = DeviceDpi / 96f;
        float radius = 3 * scale;
        double elapsed = clock.Elapsed.TotalMilliseconds % CycleMs;
        for (int dot = 0; dot < 3; dot++)
        {
            double phase = (elapsed + CycleMs - dot * DotDelayMs) % CycleMs;
            double lift = phase < RiseAndFallMs ? Math.Sin(Math.PI * phase / RiseAndFallMs) : 0;
            float x = ClientSize.Width / 2f + (dot - 1) * 12 * scale;
            float y = ClientSize.Height / 2f - (float)(lift * lift) * 4 * scale;
            args.Graphics.FillEllipse(Brushes.LightGray, x - radius, y - radius, radius * 2, radius * 2);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, [MarshalAs(UnmanagedType.Bool)] out bool value, uint flags);
}
