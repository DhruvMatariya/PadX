using System.Reflection;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace PadX.Setup;

internal sealed class SetupWizard : Form
{
    private static readonly bool HighContrast = SystemInformation.HighContrast;
    private static readonly Color Canvas = HighContrast ? SystemColors.Window : Color.FromArgb(36, 36, 38);
    private static readonly Color Surface = HighContrast ? SystemColors.Control : Color.FromArgb(46, 46, 48);
    private static readonly Color Ink = HighContrast ? SystemColors.WindowText : Color.FromArgb(245, 245, 247);
    private static readonly Color Muted = HighContrast ? Ink : Color.FromArgb(179, 182, 192);
    private static readonly Color Accent = HighContrast ? SystemColors.Highlight : Color.FromArgb(92, 186, 255);

    private readonly Label heading;
    private readonly Label description;
    private readonly Label status;
    private readonly Label percent;
    private readonly CheckBox shortcut;
    private readonly Button primary;
    private readonly ProgressTrack progress;
    private readonly ToolTip tooltips = new();
    private readonly Icon mark;
    private readonly Bitmap brandImage;
    private readonly Panel options;
    private readonly Button cancel;
    private readonly Font bodyFont = new("Segoe UI", 9.5f);
    private readonly Font headingFont = new("Segoe UI", 16, FontStyle.Bold);
    private readonly Font symbolFont = new("Segoe MDL2 Assets", 10);
    private readonly Panel footer;
    private bool working;
    private bool finished;

    public SetupWizard(string root, bool removing, bool createShortcut,
        Action<bool, Action<int, string>> maintain, Action launch)
    {
        // Scale the entire control tree together once all design-time bounds are set.
        SuspendLayout();
        var action = removing ? "Uninstall" : "Install";
        Text = $"PadX Setup — {action}";
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(590, 415);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Canvas;
        ForeColor = Ink;
        Font = bodyFont;
        var assembly = typeof(SetupWizard).Assembly;
        using var iconStream = assembly.GetManifestResourceStream("PadX.ico")!;
        using var icon = new Icon(iconStream);
        mark = (Icon)icon.Clone();
        Icon = mark;
        using var imageStream = assembly.GetManifestResourceStream("PadX.png")!;
        using var image = Image.FromStream(imageStream);
        brandImage = new Bitmap(image);

        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var divider = HighContrast ? Ink : Color.FromArgb(66, 66, 69);
        var hero = new Panel { BackColor = Surface, Bounds = new Rectangle(0, 0, 590, 90) };
        var brand = new PictureBox { Image = brandImage, SizeMode = PictureBoxSizeMode.Zoom,
            Bounds = new Rectangle(22, 18, 54, 54), AccessibleName = "PadX" };
        heading = TextLabel(action + " PadX", new Rectangle(88, 12, 480, 32), Ink);
        heading.Font = headingFont;
        description = TextLabel($"Version {version}   ·   For this Windows account",
            new Rectangle(90, 46, 478, 24), Muted);
        hero.Controls.AddRange([brand, heading, description,
            new Panel { BackColor = divider, Bounds = new Rectangle(0, 89, 590, 1) }]);

        options = new Panel { Bounds = new Rectangle(22, 105, 546, 233) };
        options.Controls.Add(TextLabel(removing
            ? "Setup will remove PadX, the gesture reader and their shortcuts."
            : "Setup will install PadX and the gesture reader for your account.",
            new Rectangle(0, 0, 546, 24), Ink));
        var pathLabel = removing ? "Installation folder" : "Destination folder";
        options.Controls.Add(TextLabel(pathLabel, new Rectangle(0, 39, 546, 22), Ink));
        var field = new Panel { BackColor = Surface, Bounds = new Rectangle(2, 66, 542, 32) };
        var location = new TextBox
        {
            Text = root, ReadOnly = true, BorderStyle = BorderStyle.None,
            AccessibleName = pathLabel, BackColor = Surface, ForeColor = Ink,
            Bounds = new Rectangle(9, 7, 524, 20)
        };
        tooltips.SetToolTip(location, root);
        field.Controls.Add(location);
        options.Controls.Add(field);
        shortcut = new ShortcutCheckBox
        {
            Text = "Create a desktop shortcut", Bounds = new Rectangle(3, 110, 535, 24),
            Visible = !removing, Checked = createShortcut, ForeColor = Ink
        };
        options.Controls.Add(shortcut);
        if (removing)
            options.Controls.Add(TextLabel("You can reinstall PadX later.", new Rectangle(0, 110, 540, 24), Muted));

        var notice = new Panel { BackColor = Surface, Bounds = new Rectangle(2, 150, 542, 66) };
        var info = TextLabel("\uE946", new Rectangle(9, 8, 24, 24), Accent);
        var check = TextLabel("\uE73E", new Rectangle(9, 34, 24, 24),
            HighContrast ? Ink : Color.FromArgb(141, 214, 168));
        info.Font = check.Font = symbolFont;
        notice.Controls.AddRange([info, check,
            TextLabel(removing
                ? "Save any changes first. Uninstalling will stop PadX gestures."
                : "If PadX is running, save your changes. Setup will close the app.",
                new Rectangle(34, 8, 500, 24), Ink),
            TextLabel(removing
                ? "Your settings and presets will stay on this PC for future use."
                : "PadX will open automatically after installation.",
                new Rectangle(34, 34, 500, 24), Ink)]);
        options.Controls.Add(notice);

        status = TextLabel("", new Rectangle(24, 112, 480, 24), Muted);
        status.AutoEllipsis = true;
        percent = TextLabel("", new Rectangle(507, 112, 59, 24), Ink);
        percent.TextAlign = ContentAlignment.MiddleRight;
        progress = new ProgressTrack { Bounds = new Rectangle(24, 146, 542, 6), AccessibleName = "Setup progress" };
        status.Visible = percent.Visible = progress.Visible = false;
        footer = new Panel { Bounds = new Rectangle(0, 338, 590, 77) };
        cancel = new Button
        {
            Text = "Cancel", Bounds = new Rectangle(476, 21, 90, 34), FlatStyle = FlatStyle.Flat,
            BackColor = Surface, ForeColor = Ink, UseVisualStyleBackColor = false
        };
        cancel.FlatAppearance.BorderColor = divider;
        cancel.Click += (_, _) => Close();
        primary = new Button
        {
            Text = action, Bounds = new Rectangle(362, 21, 104, 34), FlatStyle = FlatStyle.Flat,
            BackColor = removing && !HighContrast ? Color.FromArgb(255, 145, 139) : Accent,
            ForeColor = HighContrast ? SystemColors.HighlightText : Color.FromArgb(10, 20, 31),
            UseVisualStyleBackColor = false
        };
        primary.FlatAppearance.BorderSize = 0;
        primary.FlatAppearance.MouseOverBackColor = HighContrast ? Accent :
            removing ? Color.FromArgb(255, 166, 160) : Color.FromArgb(130, 203, 255);
        footer.Controls.AddRange([new Panel { BackColor = divider, Bounds = new Rectangle(24, 0, 542, 1) },
            TextLabel($"v{version}  ·  Setup Wizard", new Rectangle(21, 21, 315, 34), Muted), primary, cancel]);
        Controls.AddRange([hero, options, status, percent, progress, footer]);
        CancelButton = cancel;
        AcceptButton = removing ? cancel : primary;
        ResumeLayout(true);
        ActiveControl = removing ? cancel : primary;

        primary.Click += (_, _) =>
        {
            if (finished)
            {
                Close();
                return;
            }
            working = true;
            primary.Enabled = shortcut.Enabled = cancel.Enabled = false;
            CancelButton = null;
            AcceptButton = null;
            heading.Text = removing ? "Removing PadX" : "Installing PadX";
            SuspendLayout();
            options.Visible = false;
            status.Visible = percent.Visible = progress.Visible = true;
            footer.Top = progress.Bottom + LogicalToDeviceUnits(26);
            ClientSize = new Size(ClientSize.Width, footer.Bottom);
            ResumeLayout();
            primary.Text = removing ? "Removing…" : "Working…";
            ReportProgress(0, removing ? "Preparing removal…" : "Preparing setup…");
            bool desktop = shortcut.Checked;
            var worker = new Thread(() =>
            {
                try
                {
                    maintain(desktop, (value, message) => Invoke(() => ReportProgress(value, message)));
                    Invoke(() =>
                    {
                        ShowCompletion(removing);
                        if (removing) return;
                        try
                        {
                            launch();
                            description.Text = "PadX has launched. You can close setup.";
                        }
                        catch (Exception error)
                        {
                            description.Text = "PadX could not open. Launch it from the Start menu.";
                            tooltips.SetToolTip(description, error.Message);
                        }
                    });
                }
                catch (Exception error)
                {
                    Invoke(() =>
                    {
                        MessageBox.Show(this, error.Message, "PadX maintenance", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        working = false;
                        Close();
                    });
                }
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!HighContrast)
        {
            int enabled = 1;
            DwmSetWindowAttribute(Handle, 20, in enabled, sizeof(int));
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        e.Cancel |= working;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            tooltips.Dispose();
            brandImage.Dispose();
            mark.Dispose();
            bodyFont.Dispose();
            headingFont.Dispose();
        }
    }

    private static Label TextLabel(string text, Rectangle bounds, Color color) =>
        new() { UseMnemonic = false, Text = text, Bounds = bounds, ForeColor = color, TextAlign = ContentAlignment.MiddleLeft };

    private void ReportProgress(int value, string message)
    {
        status.Text = message;
        tooltips.SetToolTip(status, message);
        percent.Text = $"{value}%";
        progress.SetProgress(value);
    }

    private void ShowCompletion(bool removing)
    {
        ReportProgress(100, "Complete");
        working = false;
        finished = true;
        heading.Text = removing ? "PadX removed" : "PadX is ready";
        description.Text = removing ? "Your settings and presets were kept." : "Opening PadX…";
        cancel.Visible = false;
        primary.Left = cancel.Right - primary.Width;
        status.Text = removing ? "Uninstall complete" : "Installation complete";
        tooltips.SetToolTip(status, status.Text);
        primary.Text = "Done";
        primary.BackColor = Accent;
        primary.FlatAppearance.MouseOverBackColor = HighContrast ? Accent : Color.FromArgb(130, 203, 255);
        primary.Enabled = true;
        AcceptButton = primary;
        primary.Focus();
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);

    private sealed class ShortcutCheckBox : CheckBox
    {
        public ShortcutCheckBox()
        {
            // Paint the matching solid surface before the translucent check mark.
            BackColor = Canvas;
            DoubleBuffered = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (SystemInformation.HighContrast)
            {
                base.OnPaint(e);
                return;
            }

            var g = e.Graphics;
            g.Clear(BackColor);
            var state = g.Save();
            float scale = DeviceDpi / 96f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(scale, Height / 2f - 8 * scale);
            g.ScaleTransform(scale, scale);
            bool hover = Enabled && ClientRectangle.Contains(PointToClient(MousePosition));
            Color tint = !Enabled ? Muted : Checked ? Accent : hover ? Ink : Muted;
            var box = new RectangleF(0, 0, 16, 16);
            var radius = new SizeF(4, 4);
            using var outline = new Pen(tint, 1.2f);
            using var wash = new SolidBrush(Color.FromArgb((Checked ? 36 : 0) + (hover ? 24 : 0), tint));
            g.FillRoundedRectangle(wash, box, radius);
            g.DrawRoundedRectangle(outline, box, radius);
            if (Checked)
            {
                using var tick = new Pen(tint, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(tick, new PointF[] { new(4, 8), new(7, 11), new(12, 5) });
            }
            g.Restore(state);
            int inset = LogicalToDeviceUnits(26);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(inset, 0, Width - inset, Height),
                Enabled ? ForeColor : Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, ClientRectangle, Ink, Canvas);
        }
    }

    private sealed class ProgressTrack : Control
    {
        private readonly System.Windows.Forms.Timer timer = new() { Interval = 15 };
        private readonly Stopwatch clock = new();
        private float start;
        private float displayed;
        private float target;

        public ProgressTrack()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.ProgressBar;
            timer.Tick += (_, _) =>
            {
                float position = Math.Min(1f, (float)clock.Elapsed.TotalMilliseconds / 160);
                displayed = start + (target - start) * (1 - MathF.Pow(1 - position, 3));
                Invalidate();
                if (position >= 1)
                    timer.Stop();
            };
        }

        public void SetProgress(int percent)
        {
            if (target == percent)
                return;
            target = Math.Clamp(percent, 0, 100);
            start = displayed;
            if (HighContrast || !SystemInformation.IsMenuAnimationEnabled || percent == 100)
            {
                timer.Stop();
                displayed = target;
                Invalidate();
                return;
            }
            clock.Restart();
            timer.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var rail = new SolidBrush(HighContrast ? SystemColors.ControlDark : Color.FromArgb(55, 57, 65));
            using var fill = new SolidBrush(Accent);
            PaintPill(graphics, rail, ClientSize.Width, ClientSize.Height);
            PaintPill(graphics, fill, ClientSize.Width * displayed / 100, ClientSize.Height);
        }

        private static void PaintPill(Graphics graphics, Brush brush, float width, float height)
        {
            if (width <= 0 || height <= 0)
                return;
            if (width <= height)
            {
                graphics.FillEllipse(brush, 0, 0, width, height);
                return;
            }
            using var outline = new GraphicsPath();
            outline.AddArc(0, 0, height, height, 90, 180);
            outline.AddArc(width - height, 0, height, height, 270, 180);
            outline.CloseFigure();
            graphics.FillPath(brush, outline);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
