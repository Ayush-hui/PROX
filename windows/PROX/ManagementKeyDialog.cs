using System.Drawing.Drawing2D;

namespace Prox;

internal sealed class ManagementKeyDialog : Form
{
    private static readonly Color Ink = Color.FromArgb(234, 234, 234);
    private static readonly Color Muted = Color.FromArgb(181, 181, 181);
    private static readonly Color Divider = Color.FromArgb(48, 48, 48);
    private static readonly Color Surface = Color.FromArgb(17, 17, 17);
    private static readonly Color FocusBorder = Color.FromArgb(140, 174, 255);
    private readonly TextBox input;
    private readonly Button cancel = new() { DialogResult = DialogResult.Cancel };
    private readonly Font bodyFont = new("Segoe UI", 10);
    private readonly Font headingFont = new("Segoe UI", 22, FontStyle.Bold);

    public ManagementKeyDialog(Icon? icon)
    {
        Text = "Set up PROX";
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        ForeColor = Ink;
        Font = bodyFont;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(598, 430);

        var card = new RoundedPanel(45, Surface) { Bounds = new Rectangle(18, 18, 562, 394) };
        var heading = Label("Create a management key", Ink, 80, 470, 52);
        heading.Font = headingFont;
        var field = new RoundedPanel(20, Color.Black) { Bounds = new Rectangle(46, 165, 470, 44), BackColor = Surface };
        input = new TextBox
        {
            BorderStyle = BorderStyle.None, BackColor = Color.Black, ForeColor = Ink,
            UseSystemPasswordChar = true, AccessibleName = "Management key",
            AccessibleDescription = "16 to 70 characters. Use letters, numbers, or symbols, alone or mixed.",
            Bounds = new Rectangle(16, 12, 438, 22),
        };
        input.GotFocus += (_, _) => field.SetFocused(true);
        input.LostFocus += (_, _) => field.SetFocused(false);
        field.Click += (_, _) => input.Focus();
        field.Controls.Add(input);

        var rules = Label("16–70 characters. Use letters, numbers, or symbols, alone or mixed.", Muted, 211, 470, 30);
        var guidance = new RoundedPanel(36, Color.Black) { Bounds = new Rectangle(24, 243, 514, 101), BackColor = Surface };
        guidance.Controls.AddRange([
            Point("You’ll need this key to sign in to PROX.", 16),
            Point("Keep the management key somewhere safe.", 43),
            Point("You can ask your AI agent to generate random text locally.", 70),
        ]);

        var start = new Button
        {
            Text = "Start PROX", DialogResult = DialogResult.OK, Enabled = false,
            FlatStyle = FlatStyle.Flat, BackColor = Ink, ForeColor = Color.Black,
            Bounds = new Rectangle(214, 350, 134, 40), UseVisualStyleBackColor = false,
        };
        start.FlatAppearance.BorderSize = 0;
        start.Paint += (_, args) =>
        {
            if (!start.Focused) return;
            args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var focus = RoundedPath(Rectangle.Inflate(start.ClientRectangle, -2, -2), 18);
            using var pen = new Pen(Color.Black, 2);
            args.Graphics.DrawPath(pen, focus);
        };
        start.Resize += (_, _) => ApplyButtonRegion(start);
        ApplyButtonRegion(start);
        input.TextChanged += (_, _) => start.Enabled = IsValid(input.Text);
        card.Controls.AddRange([heading, field, rules, guidance, start]);
        Controls.Add(card);
        AcceptButton = start;
        CancelButton = cancel;
        ActiveControl = input;
    }

    public string Key => input.Text;

    internal static bool IsValid(string value) => value.Length is >= 16 and <= 70 &&
        value.All(character => character is >= '!' and <= '~');

    private static Label Label(string text, Color color, int top, int width, int height) => new()
    {
        Text = text, BackColor = Color.Transparent, ForeColor = color, TextAlign = ContentAlignment.MiddleCenter,
        Bounds = new Rectangle(46, top, width, height),
    };

    private static Label Point(string text, int top) => new()
    {
        Text = $"•  {text}", BackColor = Color.Transparent, ForeColor = Ink, TextAlign = ContentAlignment.MiddleLeft,
        Bounds = new Rectangle(22, top, 470, 23),
    };

    private static void ApplyButtonRegion(Control button)
    {
        var oldRegion = button.Region;
        using var path = RoundedPath(button.ClientRectangle, 20 * button.DeviceDpi / 96f);
        button.Region = new Region(path);
        oldRegion?.Dispose();
    }

    private static GraphicsPath RoundedPath(Rectangle rect, float radius)
    {
        var diameter = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        var path = new GraphicsPath();
        var arc = new RectangleF(rect.X, rect.Y, diameter, diameter);
        path.AddArc(arc, 180, 90);
        arc.X = rect.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = rect.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = rect.X;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            bodyFont.Dispose();
            headingFont.Dispose();
            cancel.Dispose();
        }
    }

    private sealed class RoundedPanel(int radius, Color fill) : Panel
    {
        private bool focused;

        public void SetFocused(bool value)
        {
            focused = value;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var face = new Rectangle(1, 1, Width - 2, Height - 2);
            using var path = RoundedPath(face, radius * DeviceDpi / 96f);
            using var brush = new SolidBrush(fill);
            using var pen = new Pen(focused ? FocusBorder : Divider, focused ? 2 : 1);
            args.Graphics.FillPath(brush, path);
            args.Graphics.DrawPath(pen, path);
        }
    }
}
