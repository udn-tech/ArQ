using System.Diagnostics;
using System.Drawing.Drawing2D;
using ArQ.UI.Core;

namespace ArQ.UI;

/// <summary>The window over the main one for a made image. It is two windows of the same size: behind, a see-through
/// ground (the dark ground and the frame line, Opacity 0.94); in front, the content (pictures, words and buttons, not
/// see-through) whose own ground is cut out with TransparencyKey so the ground behind shows. For an edit it shows the
/// result alone, the source and the result side by side, or both in one frame under a sliding divider (the switch is
/// above the pictures); for T2I the result alone. Then the prompt, the time and the settings. The left and right keys, or
/// the round arrow that comes up when the mouse is near a side, go to the image made before or after it in the same
/// window. Esc, a click outside (not on the ground behind) or Close shuts both; Open shows the file in the Windows
/// image viewer.</summary>
public sealed class ImageViewer : Form
{
    /// <summary>The words, already in the window's language. Prompt and Info are made for each image shown.</summary>
    public sealed record Texts(
        string Title, string Source, string Result, Func<GeneratedImage, string> Prompt, Func<GeneratedImage, string> Info,
        string Open, string Close, string NoImage, string Compare, IReadOnlyDictionary<CompareMode, string> Modes,
        string SlideHint, string Previous, string Next);

    /// <summary>The ground of the window behind.</summary>
    internal static readonly Color Ground = Color.FromArgb(28, 28, 30);

    /// <summary>The cut-out colour of the front window: a hair off the ground, so the edges of the words (blended with it
    /// by ClearType) look the same as on the ground and nothing that is meant to be seen has exactly this colour.</summary>
    static readonly Color Key = Color.FromArgb(29, 28, 30);

    /// <summary>The ground under a picture that does not fill its frame, in the sliding view.</summary>
    static readonly Color PictureGround = Color.FromArgb(18, 18, 20);

    readonly Func<IReadOnlyList<GeneratedImage>> images;
    readonly Texts texts;
    readonly Backdrop backdrop;
    readonly TableLayoutPanel layout;
    readonly FlowLayoutPanel compareBar;
    readonly Label prompt;
    readonly Label info;
    readonly Button open;
    readonly StepArrow previous;
    readonly StepArrow next;
    readonly ToolTip tips = new();
    // looks where the mouse is: the cut-out ground lets it through to the window behind, and nothing tells when it leaves
    // both windows, so the mouse events of the controls are not enough
    readonly System.Windows.Forms.Timer mouseWatch = new() { Interval = 50 };
    // the image shown now, and its pictures (owned by this window)
    GeneratedImage image;
    Image? sourceImage;
    Image? resultImage;
    TableLayoutPanel? pictures;
    CompareSlider? slider;
    CompareMode mode;
    // where the sliding divider is, as a share of the picture's width (kept when the window changes size or the view)
    double split = 0.5;
    bool closing;
    // the clean-up (this window, its images, the ground) has begun: it runs once
    bool tidied;

    /// <summary>The user picked another way to compare (to keep in the settings).</summary>
    public event Action<CompareMode>? CompareChanged;

    /// <summary>Where the mouse is on the screen (a test puts its own here).</summary>
    internal Func<Point> Pointer = () => Cursor.Position;

    /// <summary>images gives the made images as they are now, oldest first (it is asked every time, as images are added
    /// and the oldest dropped while this window is open).</summary>
    public ImageViewer(GeneratedImage image, Func<IReadOnlyList<GeneratedImage>> images, Texts texts, CompareMode mode)
    {
        this.image = image;
        this.images = images;
        this.texts = texts;
        this.mode = mode;
        Name = "imageViewer";
        Text = texts.Title;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Key;
        TransparencyKey = Key;
        ForeColor = Color.Gainsboro;
        // one pixel left for the frame line of the window behind
        Padding = new Padding(1);
        AutoScaleMode = AutoScaleMode.Dpi;
        backdrop = new Backdrop { Text = texts.Title };

        layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12), BackColor = Key };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);

        // the switch: radio buttons that look like buttons, above the pictures (hidden unless the image is an edit)
        compareBar = new FlowLayoutPanel { Name = "viewerCompare", AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8), BackColor = Key };
        compareBar.Controls.Add(new Label { AutoSize = true, Text = texts.Compare, ForeColor = Color.Silver, Margin = new Padding(3, 7, 8, 3), UseMnemonic = false });
        foreach (var m in CompareView.Modes)
        {
            var button = new RadioButton
            {
                Name = CompareView.ButtonName(m), Appearance = Appearance.Button, AutoSize = true, Text = texts.Modes[m],
                FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(48, 48, 52),
                TextAlign = ContentAlignment.MiddleCenter, Padding = new Padding(8, 1, 8, 1), Margin = new Padding(0, 0, 4, 0),
                UseMnemonic = false, Checked = m == mode,
            };
            button.FlatAppearance.BorderColor = Color.FromArgb(96, 96, 102);
            button.FlatAppearance.CheckedBackColor = Color.FromArgb(0, 92, 170);
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(64, 64, 70);
            var picked = m;
            button.CheckedChanged += (_, _) =>
            {
                if (button.Checked && picked != this.mode)
                {
                    this.mode = picked;
                    ShowPictures();
                    CompareChanged?.Invoke(picked);
                }
            };
            compareBar.Controls.Add(button);
        }
        layout.Controls.Add(compareBar, 0, 0);

        prompt = new Label { Name = "viewerPrompt", AutoSize = true, ForeColor = Color.White, Margin = new Padding(3, 10, 3, 3), UseMnemonic = false };
        info = new Label { Name = "viewerInfo", AutoSize = true, ForeColor = Color.Silver, Margin = new Padding(3, 4, 3, 3), UseMnemonic = false };
        layout.Controls.Add(prompt, 0, 2);
        layout.Controls.Add(info, 0, 3);

        open = new Button { Name = "viewerOpen", AutoSize = true, Text = texts.Open, FlatStyle = FlatStyle.System, Anchor = AnchorStyles.Right };
        var close = new Button { Name = "viewerClose", AutoSize = true, Text = texts.Close, FlatStyle = FlatStyle.System, Anchor = AnchorStyles.Right };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0), BackColor = Key };
        buttons.Controls.AddRange([close, open]);
        layout.Controls.Add(buttons, 0, 4);
        // not in the click itself: a system button clicks in the middle of its mouse-up and then goes on using itself, which
        // fails when the window (and the button) is already gone
        open.Click += (_, _) => Later(OpenInViewer);
        close.Click += (_, _) => Later(Close);
        CancelButton = close;
        AcceptButton = open;

        // the round arrows, in front of the layout and in the free space beside the pictures
        previous = new StepArrow(-1) { Name = "viewerPrevious", AccessibleName = texts.Previous, BackColor = Key, Visible = false };
        next = new StepArrow(1) { Name = "viewerNext", AccessibleName = texts.Next, BackColor = Key, Visible = false };
        foreach (var arrow in new[] { previous, next })
        {
            Controls.Add(arrow);
            arrow.BringToFront();
            tips.SetToolTip(arrow, arrow.AccessibleName);
            arrow.Click += (_, _) => Go(arrow.Step);
        }
        mouseWatch.Tick += (_, _) => UpdateArrows();

        ShowImage(image);

        // wrap the long lines at the window width; the ground behind follows the window
        Resize += (_, _) =>
        {
            var width = Math.Max(200, ClientSize.Width - LogicalToDeviceUnits(40));
            prompt.MaximumSize = new Size(width, 0);
            info.MaximumSize = new Size(width, 0);
            FollowBackdrop();
        };
        Move += (_, _) => FollowBackdrop();

        // Esc is the Close button (CancelButton); a click outside (on the main window or elsewhere) closes it too.
        // A click that falls through the cut-out ground lands on the window behind: that is still inside, so the
        // focus comes back here and nothing closes.
        Deactivate += (_, _) => CloseLater();
        backdrop.Activated += (_, _) => BackLater();
        backdrop.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
                Close();
            else if (StepOf(e.KeyData) is var step and not 0)
                Go(step);
        };
        backdrop.FormClosing += (_, _) =>
        {
            if (!closing)
                CloseLater(always: true);
        };
        // the ground can also go first (Alt+F4 on it, the main window closing)
        backdrop.Disposed += (_, _) => Dispose();
    }

    /// <summary>Shows the ground behind and this window over owner (most of its size, on its screen).</summary>
    public void ShowOver(Form owner)
    {
        var area = owner.Bounds;
        var screen = Screen.FromRectangle(area).WorkingArea;
        var w = Math.Min(screen.Width, Math.Max(owner.LogicalToDeviceUnits(600), area.Width * 9 / 10));
        var h = Math.Min(screen.Height, Math.Max(owner.LogicalToDeviceUnits(420), area.Height * 8 / 10));
        var x = Math.Clamp(area.Left + (area.Width - w) / 2, screen.Left, screen.Right - w);
        var y = Math.Clamp(area.Top + (area.Height - h) / 2, screen.Top, screen.Bottom - h);
        var bounds = new Rectangle(x, y, w, h);
        backdrop.Bounds = bounds;
        Bounds = bounds;
        backdrop.Show(owner);
        // owned by the ground, so it always stays in front of it
        Show(backdrop);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // the size set before the window was made may have been scaled for the DPI: take the ground's again
        if (Bounds != backdrop.Bounds)
            Bounds = backdrop.Bounds;
        mouseWatch.Start();
    }

    /// <summary>The left and right keys go to the image before or after, whichever control has the focus. They are taken
    /// here, before the controls see them: the radio buttons of the switch would change the way to compare.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (StepOf(keyData) is var step and not 0)
        {
            Go(step);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    static int StepOf(Keys keyData) => keyData switch
    {
        Keys.Left => -1,
        Keys.Right => 1,
        _ => 0,
    };

    /// <summary>Shows the image before (-1) or after (+1) this one, if there is one.</summary>
    void Go(int step)
    {
        if (closing || IsDisposed || ViewerSteps.Neighbour(images(), image, step) is not { } to)
            return;
        ShowImage(to);
        UpdateArrows();
    }

    /// <summary>Puts an image into the window: its pictures, words and file. The way to compare, and where the divider is,
    /// stay (also past a T2I image, which has nothing to compare with).</summary>
    void ShowImage(GeneratedImage to)
    {
        var (oldSource, oldResult) = (sourceImage, resultImage);
        image = to;
        resultImage = TryLoad(to.Png);
        sourceImage = to.SourceImage == null ? null : TryLoad(to.SourceImage);

        layout.SuspendLayout();
        var hasSwitch = CompareView.ShowsSwitch(to.SourceImage != null);
        // the focus must not stay in the switch when it goes
        if (!hasSwitch && compareBar.Contains(ActiveControl))
            ActiveControl = open;
        compareBar.Visible = hasSwitch;
        prompt.Text = texts.Prompt(to);
        info.Text = texts.Info(to);
        ShowPictures();
        layout.ResumeLayout(true);

        // no control shows them any more
        oldSource?.Dispose();
        oldResult?.Dispose();
    }

    /// <summary>The part of the window with the pictures, over the whole width.</summary>
    Rectangle PicturesBand() => pictures == null
        ? Rectangle.Empty
        : new Rectangle(0, layout.Top + pictures.Top, ClientSize.Width, pictures.Height);

    void PlaceArrows()
    {
        if (pictures == null)
            return;
        var size = LogicalToDeviceUnits(ViewerSteps.ArrowSize);
        foreach (var arrow in new[] { previous, next })
            arrow.Bounds = ViewerSteps.Arrow(PicturesBand(), layout.Left + pictures.Left, ClientSize.Height, size, arrow.Step);
    }

    /// <summary>Shows the arrow of the side the mouse is near, if there is an image that way, and hides the other. The
    /// images are looked up every time, so a new one or a dropped one counts at once.</summary>
    void UpdateArrows()
    {
        if (closing || IsDisposed || !IsHandleCreated)
            return;
        // not while the divider is dragged
        var side = slider is { Dragging: true }
            ? 0
            : ViewerSteps.Side(PicturesBand(), PointToClient(Pointer()), LogicalToDeviceUnits(ViewerSteps.Zone));
        if (side != 0 && ViewerSteps.Neighbour(images(), image, side) == null)
            side = 0;
        previous.Visible = side < 0;
        next.Visible = side > 0;
    }

    void FollowBackdrop()
    {
        if (!backdrop.IsDisposed && backdrop.Bounds != Bounds)
            backdrop.Bounds = Bounds;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        closing = true;
        base.OnFormClosing(e);
    }

    /// <summary>Runs a from the message loop, unless the window is closing by then.</summary>
    void Later(Action a)
    {
        if (closing || IsDisposed || !IsHandleCreated)
            return;
        try
        {
            BeginInvoke(() =>
            {
                if (!closing && !IsDisposed)
                    a();
            });
        }
        catch (InvalidOperationException)
        {
        }
    }

    void CloseLater(bool always = false) => Later(() =>
    {
        // the focus went to the ground behind (a click through the cut-out): stay open
        if (always || (ActiveForm != this && ActiveForm != backdrop))
            Close();
    });

    void BackLater() => Later(Activate);

    static Image? TryLoad(byte[] bytes)
    {
        try
        {
            return ImageCodec.Load(bytes);
        }
        catch (Exception)
        {
            // GDI+ cannot read every source (WebP)
            return null;
        }
    }

    /// <summary>(Re)builds the pictures for the current way to compare, with the controls CompareView.Parts names.</summary>
    void ShowPictures()
    {
        var withSource = image.SourceImage != null;
        var parts = CompareView.Parts(mode, withSource);
        var sourceCaption = texts.Source + (image.SourcePath.Length > 0 ? "  " + Path.GetFileName(image.SourcePath) : "");
        var resultCaption = texts.Result + "  " + Path.GetFileName(image.Path);

        // the free space at both sides is for the arrows
        var gutter = LogicalToDeviceUnits(ViewerSteps.Gutter);
        var p = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, Margin = new Padding(gutter, 0, gutter, 0), BackColor = Key };
        p.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        p.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var columns = parts.Contains("viewerSource") || parts.Contains("viewerSlider") ? 2 : 1;
        p.ColumnCount = columns;
        for (var i = 0; i < columns; i++)
            p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));

        var oldSlider = slider;
        slider = null;
        if (parts.Contains("viewerSlider"))
        {
            // both captions over the one frame: the source at the left, the result at the right (as the divider splits)
            p.Controls.Add(Caption("viewerSourceCaption", sourceCaption, ContentAlignment.MiddleLeft), 0, 0);
            p.Controls.Add(Caption("viewerResultCaption", resultCaption, ContentAlignment.MiddleRight), 1, 0);
            slider = new CompareSlider(sourceImage, resultImage, texts.NoImage) { Name = "viewerSlider", Dock = DockStyle.Fill, Margin = new Padding(3), BackColor = Key, Split = split };
            slider.SplitChanged += v => split = v;
            tips.SetToolTip(slider, texts.SlideHint);
            p.Controls.Add(slider, 0, 1);
            p.SetColumnSpan(slider, 2);
        }
        else
        {
            var column = 0;
            if (parts.Contains("viewerSource"))
            {
                p.Controls.Add(Caption("viewerSourceCaption", sourceCaption, ContentAlignment.MiddleLeft), column, 0);
                p.Controls.Add(Picture("viewerSource", sourceImage), column++, 1);
            }
            p.Controls.Add(Caption("viewerResultCaption", resultCaption, ContentAlignment.MiddleLeft), column, 0);
            p.Controls.Add(Picture("viewerResult", resultImage), column, 1);
        }

        SuspendLayout();
        var old = pictures;
        if (old != null)
            layout.Controls.Remove(old);
        pictures = p;
        p.LocationChanged += (_, _) => PlaceArrows();
        p.SizeChanged += (_, _) => PlaceArrows();
        layout.Controls.Add(p, 0, 1);
        ResumeLayout(true);
        // the tooltips would keep the old slider, and what it holds, until this window closes
        if (oldSlider != null)
            tips.SetToolTip(oldSlider, null);
        // the images are kept (owned by this window); only the controls go
        old?.Dispose();
    }

    Label Caption(string name, string text, ContentAlignment align) => new()
    {
        Name = name, AutoSize = false, Dock = DockStyle.Fill, Height = Font.Height + 6, Text = text, TextAlign = align,
        ForeColor = Color.Silver, UseMnemonic = false, AutoEllipsis = true, Margin = new Padding(3, 0, 3, 4),
    };

    Control Picture(string name, Image? img)
    {
        // the frame around a picture that does not fill it is the see-through ground too
        var pic = new PictureBox { Name = name, Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Key, Margin = new Padding(3), Image = img };
        if (img == null)
            pic.Controls.Add(new Label { Text = texts.NoImage, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.Silver });
        return pic;
    }

    void OpenInViewer()
    {
        try
        {
            Process.Start(new ProcessStartInfo(image.Path) { UseShellExecute = true });
        }
        catch (Exception)
        {
        }
        if (!closing)
            Close();
    }

    /// <summary>The one place that cleans up, for every way of closing (WinForms disposes a closed window). The ground is
    /// disposed, never closed: it owns this window, and closing an owner raises OnFormClosed of the windows it owns, so
    /// a Close of the ground from there came back here without end and overflowed the stack.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (tidied)
                return;
            tidied = closing = true;
            mouseWatch.Dispose();
        }
        // this window first, then the ground: the focus goes back to the main window, the ground's owner
        base.Dispose(disposing);
        if (disposing)
        {
            // the picture boxes do not dispose their images
            sourceImage?.Dispose();
            resultImage?.Dispose();
            tips.Dispose();
            backdrop.Dispose();
        }
    }

    /// <summary>The see-through ground behind the image window: the dark ground and the frame line.</summary>
    sealed class Backdrop : Form
    {
        bool tidied;

        public Backdrop()
        {
            Name = "imageViewerBackdrop";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Opacity = 0.94;
            BackColor = Ground;
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        // showing the ground does not take the focus from the main window or the image window
        protected override bool ShowWithoutActivation => true;

        protected override void Dispose(bool disposing)
        {
            // when the ground goes first, WinForms disposes the window it owns in here, which disposes the ground: once
            if (disposing)
            {
                if (tidied)
                    return;
                tidied = true;
            }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(Color.FromArgb(90, 90, 96));
            e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }
    }

    /// <summary>A round button with an arrowhead. It never takes the focus. Its corners are the cut-out colour, so only the
    /// circle is seen (and pressed), with a smooth edge.</summary>
    sealed class StepArrow : Control
    {
        bool hot;

        /// <summary>-1 to the image before (left), +1 to the one after (right).</summary>
        public int Step { get; }

        public StepArrow(int step)
        {
            Step = step;
            AccessibleRole = AccessibleRole.PushButton;
            Cursor = Cursors.Hand;
            TabStop = false;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            // quick presses are single clicks, all of them
            SetStyle(ControlStyles.Selectable | ControlStyles.StandardDoubleClick, false);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hot = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hot = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var line = Math.Max(1f, Width / 28f);
            var circle = new RectangleF(line, line, Width - 1 - 2 * line, Height - 1 - 2 * line);
            using (var fill = new SolidBrush(hot ? Color.FromArgb(0, 92, 170) : Color.FromArgb(58, 58, 64)))
                g.FillEllipse(fill, circle);
            using (var edge = new Pen(Color.FromArgb(200, 200, 206), line))
                g.DrawEllipse(edge, circle);
            var (cx, cy, a) = ((Width - 1) / 2f, (Height - 1) / 2f, Width / 6f);
            using var pen = new Pen(Color.White, 2 * line) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            // the tip to the side it goes to
            g.DrawLines(pen, [new PointF(cx - Step * a / 2, cy - a), new PointF(cx + Step * a / 2, cy), new PointF(cx - Step * a / 2, cy + a)]);
        }
    }

    /// <summary>The source and the result in one frame (the result's, CompareView.Fit), with a divider dragged left and
    /// right: the source left of it, the result right of it. A source of another size is fitted into the same frame.
    /// The divider is kept as a share of the frame, so it stays put when the window changes size.</summary>
    sealed class CompareSlider : Control
    {
        readonly Image? source;
        readonly Image? result;
        readonly string noImage;
        // the two pictures scaled to the frame once (redrawn only when the frame changes), so dragging stays smooth
        Bitmap? scaledSource;
        Bitmap? scaledResult;
        Size scaledFor;
        bool dragging;

        public bool Dragging => dragging;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public double Split { get; set; } = 0.5;

        public event Action<double>? SplitChanged;

        public CompareSlider(Image? source, Image? result, string noImage)
        {
            this.source = source;
            this.result = result;
            this.noImage = noImage;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.SizeWE;
        }

        Rectangle Frame()
        {
            var frameImage = result ?? source;
            return frameImage == null ? Rectangle.Empty : CompareView.Fit(ClientRectangle, frameImage.Size);
        }

        void Rescale(Rectangle frame)
        {
            if (scaledFor == frame.Size && (scaledResult != null || result == null))
                return;
            scaledSource?.Dispose();
            scaledResult?.Dispose();
            scaledSource = scaledResult = null;
            scaledFor = frame.Size;
            if (frame.Width <= 0 || frame.Height <= 0)
                return;
            scaledResult = result == null ? null : Scaled(result, frame.Size, frame.Size);
            // the source keeps its own ratio inside the frame (centred), on the dark picture ground
            if (source != null)
            {
                var inner = CompareView.Fit(new Rectangle(Point.Empty, frame.Size), source.Size);
                scaledSource = Scaled(source, frame.Size, inner.Size, inner.Location);
            }
        }

        static Bitmap Scaled(Image img, Size canvas, Size size, Point at = default)
        {
            var bmp = new Bitmap(canvas.Width, canvas.Height);
            using var g = Graphics.FromImage(bmp);
            g.Clear(PictureGround);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(img, new Rectangle(at, size));
            return bmp;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var frame = Frame();
            if (frame.Width <= 0 || frame.Height <= 0)
            {
                TextRenderer.DrawText(g, noImage, Font, ClientRectangle, Color.Silver, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            Rescale(frame);
            var x = CompareView.DividerX(frame, Split);
            // the result right of the divider, the source left of it
            if (scaledResult != null)
                g.DrawImage(scaledResult, Rectangle.FromLTRB(x, frame.Top, frame.Right, frame.Bottom),
                    Rectangle.FromLTRB(x - frame.Left, 0, frame.Width, frame.Height), GraphicsUnit.Pixel);
            if (scaledSource != null)
                g.DrawImage(scaledSource, Rectangle.FromLTRB(frame.Left, frame.Top, x, frame.Bottom),
                    Rectangle.FromLTRB(0, 0, x - frame.Left, frame.Height), GraphicsUnit.Pixel);
            else
                using (var b = new SolidBrush(PictureGround))
                    g.FillRectangle(b, Rectangle.FromLTRB(frame.Left, frame.Top, x, frame.Bottom));

            // the divider: a light line with a dark edge and a round grip in the middle (kept inside at both ends)
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var line = Math.Max(2, LogicalToDeviceUnits(2));
            var r = LogicalToDeviceUnits(14);
            var lx = Math.Clamp(x, frame.Left + line / 2, frame.Right - (line + 1) / 2);
            using (var dark = new Pen(Color.FromArgb(160, 0, 0, 0), line + 2))
                g.DrawLine(dark, lx, frame.Top, lx, frame.Bottom - 1);
            using (var light = new Pen(Color.White, line))
                g.DrawLine(light, lx, frame.Top, lx, frame.Bottom - 1);
            var cx = Math.Clamp(lx, frame.Left + r, Math.Max(frame.Left + r, frame.Right - r));
            var cy = frame.Top + frame.Height / 2;
            var grip = new Rectangle(cx - r, cy - r, 2 * r, 2 * r);
            using (var fill = new SolidBrush(Color.FromArgb(220, 30, 30, 34)))
                g.FillEllipse(fill, grip);
            using (var edge = new Pen(Color.White, Math.Max(1, line / 2)))
                g.DrawEllipse(edge, grip);
            // ◀ ▶
            var a = r / 2;
            using var arrow = new SolidBrush(Color.White);
            g.FillPolygon(arrow, [new Point(cx - a - 2, cy), new Point(cx - 2, cy - a), new Point(cx - 2, cy + a)]);
            g.FillPolygon(arrow, [new Point(cx + a + 2, cy), new Point(cx + 2, cy - a), new Point(cx + 2, cy + a)]);
        }

        void MoveTo(int x)
        {
            var frame = Frame();
            if (frame.Width <= 0)
                return;
            var v = CompareView.SplitAt(frame, x);
            if (v == Split)
                return;
            Split = v;
            Invalidate();
            SplitChanged?.Invoke(v);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left)
                return;
            // the control keeps the mouse while the button is down, so the drag goes on outside it and stops at the ends
            dragging = true;
            MoveTo(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging)
                MoveTo(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            dragging = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
                dragging = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                scaledSource?.Dispose();
                scaledResult?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
