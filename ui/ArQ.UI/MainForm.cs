using System.Diagnostics;
using System.Globalization;
using ArQ.UI.Core;

namespace ArQ.UI;

/// <summary>The ArQ UI window: model folder, text-to-image (T2I), edit (I2I), video and API / MCP tabs (in this order) and
/// output at the left, the made images in a column at the right.</summary>
public sealed class MainForm : Form, IArqBackend, IUpdateHost
{
    // ---- state ----
    readonly DataFolder data;
    // where the version before kept its files; null in the tests
    readonly OldDataFolder? oldData;
    // the settings came from there
    readonly bool inherited;
    // why the settings could not be kept the last time
    string saveProblem = "";
    readonly AppSettings s;
    readonly Localizer L;
    readonly EngineManager engine;
    readonly Generator generator;
    readonly ApiHost api = new();
    // no image begins once an update is about to close the window, and the other way round
    readonly RunGate runs = new();
    readonly UpdateFolder updateFolder = new(AppContext.BaseDirectory);
    readonly UpdateSession updates;
    readonly UpdateBar updateBar;
    ScanResult scan = new();
    GpuInfo? gpu;
    double vramGiB;
    int vramLimit;
    int ramInstalled;
    int ramLimit;
    RamLimit? ramPlan;
    long maxPixels = MemoryPlan.Tiers[0].MaxPixels;
    bool hardwareKnown;
    CancellationTokenSource? runCts;
    bool closing;
    bool closed;
    bool restartPending;
    bool apiStarting;
    string engineDetail = "";
    string progressText = "";
    string statusKey = "statusIdle";
    object?[] statusArgs = [];
    bool statusError;
    FirewallState firewall = FirewallState.Unknown;
    string apiError = "";
    byte[]? sourceBytes;
    ImageSize? sourceSize;
    bool loading = true;
    // what the T2I / edit tab shows now: the LoRAs and sizes follow the runtime of its model, the steps its kind
    // (null until the models are listed)
    readonly Dictionary<bool, (QwenRuntime Runtime, StepProfile Steps)> shown = new()
    {
        [false] = (QwenRuntime.Qwen25xx, StepProfile.Qwen25xx), [true] = (QwenRuntime.Qwen25xx, StepProfile.Qwen25xx),
    };
    // the runtime whose text encoders and VAEs are listed
    QwenRuntime sharedRuntime = QwenRuntime.Qwen25xx;
    bool fillingShared;
    readonly List<(Control Control, string Key)> texts = [];

    // ---- controls ----
    readonly TextBox modelFolder = new() { ReadOnly = true, Width = 520 };
    readonly Button modelBrowse = new() { AutoSize = true };
    readonly ComboBox language = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    readonly Label folderInfo = new() { AutoSize = true, MaximumSize = new Size(940, 0) };
    readonly Label gpuInfo = new() { AutoSize = true };
    readonly Label ramInfo = new() { AutoSize = true };
    readonly Label engineInfo = new() { AutoSize = true, MaximumSize = new Size(940, 0) };
    // only there when the settings and logs cannot be kept
    readonly Label dataNote = new() { AutoSize = true, MaximumSize = new Size(940, 0), Visible = false, ForeColor = Color.Firebrick };
    readonly ComboBox textEncoder = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    readonly ComboBox vae = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    readonly TabPage editTab = new();
    readonly TabPage t2iTab = new();
    readonly TabPage videoPage = new();
    readonly TabPage apiTab = new();
    TableLayoutPanel? root;
    int tabsRow = -1;
    // how much of the height of the tabs is there because a prompt box was dragged higher
    int tabsDragged;
    // the lines about this PC: one below the other, or side by side when the rows stand close
    readonly FlowLayoutPanel system = new() { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    // the rows stand closer together (a low window), and the usual spaces of what is in them, in logical pixels
    bool tight;
    readonly Dictionary<Control, (Padding Margin, Padding Padding)> usualSpaces = [];
    bool arranging;
    bool layingOut;
    // the height the rows need with their usual spaces
    int need;
    // the inside of the window as it opened (empty before); another size is the user's own
    Size opened;
    // the last of the T2I / edit tabs (the API tab keeps it, so Generate follows the work tab)
    bool editMode;
    // the video tab is the work tab open last (editMode is then the one of the other two)
    bool videoMode;

    // edit tab
    readonly ComboBox editModel = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly TextBox sourcePath = new() { ReadOnly = true, Width = 420 };
    readonly Button sourceBrowse = new() { AutoSize = true };
    readonly PictureBox sourcePic = new() { Width = 84, Height = 84, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle };
    readonly ComboBox longSide = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    readonly Label editSize = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    readonly PromptBox editPromptBox = new("editPrompt");
    readonly TextBox editNegative = new() { Multiline = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, ScrollBars = ScrollBars.Vertical };
    readonly LoraEditor editLoras = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly NumericUpDown editSteps = new() { Minimum = 1, Maximum = 200, Width = 70 };
    readonly NumericUpDown editCount = new() { Minimum = 1, Maximum = 100, Width = 70 };
    readonly TextBox editSeed = new() { Width = 180 };

    // t2i tab
    readonly ComboBox t2iModel = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly ComboBox aspect = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    readonly ComboBox t2iSize = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    readonly PromptBox t2iPromptBox = new("t2iPrompt");
    readonly TextBox t2iNegative = new() { Multiline = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, ScrollBars = ScrollBars.Vertical };
    readonly LoraEditor t2iLoras = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly NumericUpDown t2iSteps = new() { Minimum = 1, Maximum = 200, Width = 70 };
    readonly NumericUpDown t2iCount = new() { Minimum = 1, Maximum = 100, Width = 70 };
    readonly TextBox t2iSeed = new() { Width = 180 };

    // video tab
    readonly VideoTab videoTab;

    // for the tabs of images: fast mode (the image changes a little)
    readonly CheckBox fast = new() { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 3, 24, 3) };

    // for the tabs of images: the precision of the weights, and what the last image was made with
    readonly ComboBox precision = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
    readonly Label weightsNote = new() { AutoSize = true, MaximumSize = new Size(940, 0), Visible = false };
    WeightsPick? lastPick;

    // bottom
    readonly TextBox outputFolder = new() { ReadOnly = true, Width = 520 };
    readonly Button outputBrowse = new() { AutoSize = true };
    readonly Button outputOpen = new() { AutoSize = true };
    readonly Button generate = new() { AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 11f, FontStyle.Bold), Padding = new Padding(12, 2, 12, 2) };
    readonly Button stop = new() { AutoSize = true, Enabled = false };
    readonly ProgressBar progress = new() { Height = 22, Width = 240, Anchor = AnchorStyles.Left };
    readonly Label status = new() { AutoSize = true, Anchor = AnchorStyles.Left, MaximumSize = new Size(470, 0) };
    // the run line: progress, status, then Stop and Generate at the right end
    readonly TableLayoutPanel runRow = new() { Dock = DockStyle.Fill, ColumnCount = 4, AutoSize = true, Margin = new Padding(0) };
    // the made images: one below the other (the newest at the end), in a framed column at the right that goes from the top
    // of the window to its bottom and scrolls up and down on its own
    readonly Panel thumbsColumn = new() { Dock = DockStyle.Right, Width = WindowPlan.ColumnWidth, Padding = new Padding(0, 8, 8, 8) };
    readonly Panel thumbsBox = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, BackColor = SystemColors.Window };
    readonly FlowLayoutPanel thumbs = new() { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = false, FlowDirection = FlowDirection.TopDown };
    readonly Label thumbsEmpty = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText };
    readonly ToolTip tips = new();

    // api tab
    readonly Label apiIntro = new() { AutoSize = true, MaximumSize = new Size(940, 0) };
    readonly CheckBox apiOn = new() { AutoSize = true };
    readonly NumericUpDown apiPort = new() { Minimum = 1024, Maximum = 65535, Width = 80 };
    readonly Label apiAddress = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    readonly TextBox apiKey = new() { ReadOnly = true, Width = 380 };
    readonly Button apiKeyCopy = new() { AutoSize = true };
    readonly Button apiKeyNew = new() { AutoSize = true };
    readonly Button copyClaude = new() { AutoSize = true };
    readonly Button copyJson = new() { AutoSize = true };
    readonly Button copyCodex = new() { AutoSize = true };
    readonly Label apiHelp = new() { AutoSize = true, MaximumSize = new Size(940, 0), ForeColor = SystemColors.GrayText };
    readonly Label apiState = new() { AutoSize = true, MaximumSize = new Size(940, 0) };

    public MainForm() : this(DataFolder.In(AppContext.BaseDirectory), oldData: OldDataFolder.Default())
    {
    }

    /// <summary>With another data folder and another GitHub (the tests must not touch the user's, nor ask the real one).</summary>
    internal MainForm(DataFolder data, UpdateClient? releases = null, OldDataFolder? oldData = null)
    {
        (this.data, this.oldData) = (data, oldData);
        (s, inherited) = AppSettings.Load(data, oldData);
        if (string.IsNullOrEmpty(s.Language))
            s.Language = Localizer.DefaultLanguage(CultureInfo.CurrentUICulture);
        if (string.IsNullOrEmpty(s.OutputFolder))
            s.OutputFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ArQ-UI");
        L = new Localizer(s.Language);
        videoTab = new VideoTab((key, args) => T(key, args));
        engine = new EngineManager(AppContext.BaseDirectory, data);
        updates = new UpdateSession(releases ?? new UpdateClient(), updateFolder, runs, this);
        updateBar = new UpdateBar(L, updates);
        generator = new Generator(async (r, ct) =>
        {
            if (!await EnsureEngineAsync(r))
                throw new EngineException(T("engineFailed", s.EnginePort, T(Runtimes.WordKey(r.Runtime))) + (engineDetail.Length > 0 ? " " + engineDetail : ""));
            ct.ThrowIfCancellationRequested();
            return SdServerClient.ForPort(engine.Port == 0 ? s.EnginePort : engine.Port);
        });

        Text = "ArQ UI";
        try
        {
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        }
        catch (Exception)
        {
        }
        StartPosition = FormStartPosition.CenterScreen;
        // the sizes in the code are for 96 DPI; PerformAutoScale makes them right for the DPI of the screen
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(WindowPlan.Width, 800);
        BuildLayout();
        NameControls();
        ResumeLayout(false);
        PerformAutoScale();
        WireEvents();
        LoadValues();
        ApplyTexts();
        L.Changed += () =>
        {
            ApplyTexts();
            GrowToContent();
        };
        engine.Exited += () => SafeInvoke(() =>
        {
            engineDetail = "";
            UpdateEngineInfo();
        });
        Resize += (_, _) =>
        {
            if (WindowState != FormWindowState.Minimized)
                Arrange(measure: false);
        };
        DpiChanged += (_, _) => SafeInvoke(() => BeginInvoke(() => Arrange(measure: true))); // after the window has scaled its parts
        Load += (_, _) => OpenAtContent();
        FitAll();
        loading = false;
    }

    // ================================================================ the size of the window

    /// <summary>The part of the screen a window may take (the tests put another one here).</summary>
    internal Func<Rectangle>? WorkingArea;

    Rectangle Work() => WorkingArea?.Invoke() ?? Screen.FromControl(this).WorkingArea;

    /// <summary>The window opens as high as its rows need, in the middle of the screen and never larger than it.</summary>
    internal void OpenAtContent()
    {
        var work = Work();
        MinimumSize = new Size(Math.Min(LogicalToDeviceUnits(WindowPlan.LeastWidth), work.Width), Math.Min(LogicalToDeviceUnits(WindowPlan.LeastHeight), work.Height));
        // the lines wrap at the width of the window, so it takes its width before the rows are measured
        Width = Math.Min(LogicalToDeviceUnits(WindowPlan.Width) + Frame.Width, work.Width);
        Arrange(measure: true);
        TakeSize(work);
        Bounds = WindowPlan.Centre(Size, work);
        opened = ClientSize;
    }

    /// <summary>What the window has around its inside.</summary>
    Size Frame => Size - ClientSize;

    Size Room(Rectangle work) => work.Size - Frame;

    void TakeSize(Rectangle work)
    {
        Size = WindowPlan.Open(Room(work), LogicalToDeviceUnits(WindowPlan.Width), need, 2 * Font.Height) + Frame;
        Arrange(measure: false);
    }

    /// <summary>More may have come into the rows (missing models, longer words): the window grows with them, unless the user
    /// has given it a size. measure: see Arrange.</summary>
    void GrowToContent(bool measure = true)
    {
        var asOpened = WindowState == FormWindowState.Normal && ClientSize == opened;
        Arrange(measure);
        if (!asOpened || need <= ClientSize.Height)
            return;
        var work = Work();
        if (ClientSize.Height >= Room(work).Height)
            return;
        TakeSize(work);
        Bounds = WindowPlan.Inside(Bounds, work);
        opened = ClientSize;
    }

    /// <summary>Fits everything to the size of the window. When the rows do not fit its height with their usual spaces they
    /// stand closer together, and only when that is not enough they scroll. measure: the rows may have changed while they
    /// stood close, so they are measured with their usual spaces again.</summary>
    void Arrange(bool measure)
    {
        if (arranging || root == null)
            return;
        arranging = true;
        try
        {
            if (measure)
                SetTight(false);
            FitAll();
            if (!tight)
                need = RowsHeight();
            if (WindowPlan.IsTight(ClientSize.Height, need) == tight)
                return;
            SetTight(!tight);
            FitAll();
            if (tight)
                return;
            // the usual spaces at another width than they were measured at
            need = RowsHeight();
            if (!WindowPlan.IsTight(ClientSize.Height, need))
                return;
            SetTight(true);
            FitAll();
        }
        finally
        {
            arranging = false;
        }
    }

    /// <summary>What a prompt box dragged higher adds is left out: for that the rows scroll.</summary>
    int RowsHeight() => root!.GetRowHeights()[..^1].Sum() + root.Padding.Vertical - tabsDragged;

    /// <summary>Takes most of the space above and below everything in the rows away, or gives it back, and puts the lines
    /// about this PC two and two.</summary>
    void SetTight(bool on)
    {
        if (tight == on)
            return;
        tight = on;
        Padding Scaled(Padding p) => new(LogicalToDeviceUnits(p.Left), LogicalToDeviceUnits(p.Top), LogicalToDeviceUnits(p.Right), LogicalToDeviceUnits(p.Bottom));
        Padding Logical(Padding p)
        {
            int L(int v) => (int)Math.Round(v * 96.0 / DeviceDpi);
            return new(L(p.Left), L(p.Top), L(p.Right), L(p.Bottom));
        }
        SuspendLayout();
        root!.SuspendLayout();
        system.FlowDirection = on ? FlowDirection.LeftToRight : FlowDirection.TopDown;
        system.WrapContents = on;
        if (on)
        {
            void Add(Control parent)
            {
                foreach (Control c in parent.Controls)
                {
                    usualSpaces[c] = (Logical(c.Margin), Logical(c.Padding));
                    if (c is TableLayoutPanel or FlowLayoutPanel or GroupBox or TabControl or TabPage)
                        Add(c);
                }
            }
            Add(root);
            foreach (var (c, (m, p)) in usualSpaces)
            {
                // a caption keeps a little more above it, to stay in line with the box beside it
                c.Margin = Scaled(new Padding(m.Left, m.Top > 5 ? 3 : Math.Min(m.Top, 1), m.Right, Math.Min(m.Bottom, 1)));
                if (c is TableLayoutPanel or FlowLayoutPanel or GroupBox)
                    c.Padding = Scaled(new Padding(p.Left, Math.Min(p.Top, 1), p.Right, Math.Min(p.Bottom, 1)));
            }
        }
        else
        {
            foreach (var (c, (m, p)) in usualSpaces)
            {
                c.Margin = Scaled(m);
                c.Padding = Scaled(p);
            }
            usualSpaces.Clear();
        }
        root.ResumeLayout(false);
        ResumeLayout(true);
        root.PerformLayout();
    }

    /// <summary>Wraps the long labels at the width they have (MaximumSize is not scaled with the DPI), then fits the heights.</summary>
    void FitAll()
    {
        thumbsColumn.Width = WindowPlan.Column(ClientSize.Width, LogicalToDeviceUnits(WindowPlan.LeastColumn), LogicalToDeviceUnits(WindowPlan.MostColumn));
        var width = Math.Max(300, ClientSize.Width - thumbsColumn.Width - LogicalToDeviceUnits(60));
        foreach (var l in new[] { folderInfo, weightsNote, dataNote, engineInfo, gpuInfo, ramInfo })
            l.MaximumSize = new Size(width, 0);
        updateBar.FitWidth(width);
        // without it the lines side by side are not given the height of a second line
        system.MaximumSize = tight ? new Size(width, 0) : Size.Empty;
        var inTab = Math.Max(300, width - LogicalToDeviceUnits(40));
        foreach (var l in new[] { apiIntro, apiHelp, apiState })
            l.MaximumSize = new Size(inTab, 0);
        progress.Width = LogicalToDeviceUnits(240);
        FitStatus();
        FitBoxes();
        FitTabs();
        FitThumbs();
        // after the rows got lower the empty last row keeps the old height, and the scroll bar with it: start it anew
        if (root!.VerticalScroll.Visible && RowsHeight() + tabsDragged <= root.Height)
        {
            layingOut = true;
            root.AutoScroll = false;
            root.AutoScroll = true;
            layingOut = false;
        }
    }

    /// <summary>The boxes of the tabs: as high as their lines and rows are.</summary>
    void FitBoxes()
    {
        editPromptBox.Fit();
        t2iPromptBox.Fit();
        videoTab.Fit(tabs.DisplayRectangle.Width);
        foreach (var n in new[] { editNegative, t2iNegative })
            n.Height = PromptBox.HeightOf(n, WindowPlan.NegativeLines);
        // a tab that has not been opened has no list to measure: the two look the same
        var rows = t2iLoras.Measure() ?? editLoras.Measure() ?? t2iLoras.Guess();
        editLoras.Fit(rows);
        t2iLoras.Fit(rows);
    }

    /// <summary>The status sits between the progress bar and the buttons: it wraps before it reaches Stop, so a long
    /// text never runs under the buttons (called when the window, the DPI or the button words change).</summary>
    void FitStatus()
    {
        var row = runRow.Width > 0 ? runRow.Width : ClientSize.Width - thumbsColumn.Width - LogicalToDeviceUnits(16);
        var others = progress.Width + progress.Margin.Horizontal + stop.Width + stop.Margin.Horizontal
            + generate.Width + generate.Margin.Horizontal + status.Margin.Horizontal + LogicalToDeviceUnits(4);
        var width = Math.Max(LogicalToDeviceUnits(80), row - others);
        if (status.MaximumSize.Width != width)
            status.MaximumSize = new Size(width, 0);
    }

    // the thumbnail size of the last FitThumbs (it changes with the window width and the DPI)
    int thumbSize;

    bool fitQueued;

    /// <summary>GrowToContent after the window has laid out its rows.</summary>
    void QueueFit()
    {
        if (fitQueued || closed || IsDisposed || !IsHandleCreated)
            return;
        fitQueued = true;
        BeginInvoke(() =>
        {
            fitQueued = false;
            if (!closed && !IsDisposed && WindowState != FormWindowState.Minimized)
                GrowToContent(measure: false);
        });
    }

    /// <summary>The thumbnails are as wide as the column and stand one below the other. When they do not fit, the column
    /// scrolls up and down, never sideways. Called when the window, the DPI or the images change.</summary>
    void FitThumbs()
    {
        var margin = LogicalToDeviceUnits(3);
        // the box's inside (it does not change with the scroll bar, so the layout does not flicker)
        var box = thumbsBox.ClientSize;
        var grid = ThumbColumn.Fit(box.Width, box.Height, thumbs.Controls.Count, margin, SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi));
        thumbSize = grid.Size;
        var cell = new Size(grid.Size, grid.Size);
        var cellMargin = new Padding(margin);
        thumbs.SuspendLayout();
        var padding = new Padding(grid.PadLeft, 0, grid.PadRight, 0);
        if (thumbs.Padding != padding)
            thumbs.Padding = padding;
        // the scroll bar is shown exactly when Fit decided so (also when the narrower thumbnails would just fit)
        var minScroll = grid.Scroll ? new Size(0, Math.Max(grid.ContentHeight, box.Height + 1)) : Size.Empty;
        if (thumbs.AutoScrollMinSize != minScroll)
            thumbs.AutoScrollMinSize = minScroll;
        var pixels = ThumbColumn.ImagePixels(grid.Size);
        foreach (Control c in thumbs.Controls)
        {
            if (c.Size != cell)
                c.Size = cell;
            if (c.Margin != cellMargin)
                c.Margin = cellMargin;
            // a wider window makes the thumbnails larger than their small copy: make a larger one
            // (not when the picture itself is that small: the copy is the whole picture already)
            if (c is PictureBox { Tag: GeneratedImage img } pic && pic.Image != null)
            {
                var have = Math.Max(pic.Image.Width, pic.Image.Height);
                if (have < grid.Size && have < Math.Max(img.Width, img.Height))
                    SetThumbImage(pic, img, pixels);
            }
        }
        thumbs.ResumeLayout(true);
    }

    static void SetThumbImage(PictureBox pic, GeneratedImage img, int pixels)
    {
        try
        {
            var old = pic.Image;
            pic.Image = ImageCodec.Thumbnail(img.Png, pixels);
            old?.Dispose();
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Make the tabs as tall as the tallest page needs, so no page scrolls or is cut (the pages do not
    /// scroll; the rows of the window do). Called when the texts, the window size or the DPI change.</summary>
    void FitTabs()
    {
        if (root == null || tabsRow < 0)
            return;
        var inner = tabs.DisplayRectangle;
        var pages = new List<WindowPlan.Page>();
        foreach (TabPage p in tabs.TabPages)
            foreach (Control c in p.Controls)
                pages.Add(new WindowPlan.Page(
                    c.GetPreferredSize(new Size(Math.Max(1, inner.Width - p.Padding.Horizontal), 0)).Height + c.Margin.Vertical + p.Padding.Vertical,
                    p == editTab ? editPromptBox.Dragged : p == t2iTab ? t2iPromptBox.Dragged : p == videoPage ? videoTab.Dragged : 0));
        var (need, dragged) = WindowPlan.Tabs(pages);
        tabsDragged = dragged;
        var height = need + Math.Max(0, tabs.Height - inner.Height) + LogicalToDeviceUnits(2);
        var style = root.RowStyles[tabsRow];
        if (Math.Abs(style.Height - height) >= 1)
            style.Height = height;
    }

    string T(string key, params object?[] args) => args.Length == 0 ? L.T(key) : L.T(key, args);

    T Bind<T>(T control, string key) where T : Control
    {
        texts.Add((control, key));
        return control;
    }

    void SafeInvoke(Action a)
    {
        if (closed || IsDisposed)
            return;
        try
        {
            if (InvokeRequired)
                BeginInvoke(a);
            else
                a();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    // ================================================================ layout

    static Label Caption() => new() { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 6, 3) };

    static FlowLayoutPanel Row(params Control[] cs)
    {
        var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0) };
        f.Controls.AddRange(cs);
        return f;
    }

    static TableLayoutPanel Grid()
    {
        // the page does not scroll: the grid takes its whole height and FitTabs makes the tabs tall enough
        var g = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6) };
        g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return g;
    }

    void AddRow(TableLayoutPanel g, string key, Control c)
    {
        g.RowCount++;
        g.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        g.Controls.Add(Bind(Caption(), key), 0, g.RowCount - 1);
        g.Controls.Add(c, 1, g.RowCount - 1);
    }

    void BuildLayout()
    {
        // the rows at the left scroll when the window is too low; the tab pages do not
        var r = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(8), AutoScroll = true };
        // the rows are as wide as their part of the window (not as the widest of them), so Generate stays at its right edge
        r.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root = r;
        Controls.Add(r);
        void Add(Control c, SizeType type = SizeType.AutoSize, float height = 0)
        {
            r.RowCount++;
            r.RowStyles.Add(new RowStyle(type, height));
            r.Controls.Add(c, 0, r.RowCount - 1);
        }

        // model folder + language
        var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, AutoSize = true };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        modelFolder.Dock = DockStyle.Fill;
        head.Controls.Add(Bind(Caption(), "modelFolder"), 0, 0);
        head.Controls.Add(modelFolder, 1, 0);
        head.Controls.Add(Bind(modelBrowse, "browse"), 2, 0);
        head.Controls.Add(Bind(Caption(), "language"), 3, 0);
        head.Controls.Add(language, 4, 0);
        foreach (var l in Localizer.Languages)
            language.Items.Add(Localizer.NativeNames[l]);
        Add(head);
        Add(folderInfo);
        Add(dataNote);

        // system
        var sys = Bind(new GroupBox { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8, 4, 8, 4) }, "systemGroup");
        system.Controls.AddRange([gpuInfo, ramInfo, engineInfo, updateBar]);
        sys.Controls.Add(system);
        Add(sys);

        // shared text encoder / VAE
        Add(Row(Bind(Caption(), "textEncoder"), textEncoder, Bind(Caption(), "vae"), vae));

        // tabs
        var e = Grid();
        AddRow(e, "model", editModel);
        AddRow(e, "sourceImage", Row(sourcePath, Bind(sourceBrowse, "browse")));
        AddRow(e, "longSide", Row(longSide, editSize));
        AddRow(e, "prompt", editPromptBox);
        AddRow(e, "negativePrompt", editNegative);
        AddRow(e, "lora", editLoras);
        AddRow(e, "steps", Row(editSteps, Bind(Caption(), "count"), editCount, Bind(Caption(), "seed"), editSeed));
        // the source image stands beside the first three rows, so it does not make one of them higher
        e.ColumnCount = 3;
        e.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (var row = 3; row < e.RowCount; row++)
            e.SetColumnSpan(e.GetControlFromPosition(1, row)!, 2);
        e.Controls.Add(sourcePic, 2, 0);
        e.SetRowSpan(sourcePic, 3);
        editTab.Controls.Add(e);
        var t = Grid();
        AddRow(t, "model", t2iModel);
        AddRow(t, "size", Row(Bind(Caption(), "aspect"), aspect, t2iSize));
        AddRow(t, "prompt", t2iPromptBox);
        AddRow(t, "negativePrompt", t2iNegative);
        AddRow(t, "lora", t2iLoras);
        AddRow(t, "steps", Row(t2iSteps, Bind(Caption(), "count"), t2iCount, Bind(Caption(), "seed"), t2iSeed));
        t2iTab.Controls.Add(t);
        videoPage.Controls.Add(videoTab);

        // api / mcp
        var a = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(6) };
        a.Controls.Add(Bind(apiIntro, "apiGroup"));
        a.Controls.Add(Row(Bind(apiOn, "apiOpen"), Bind(Caption(), "port"), apiPort, apiAddress));
        a.Controls.Add(Row(Bind(Caption(), "apiKey"), apiKey, Bind(apiKeyCopy, "copy"), Bind(apiKeyNew, "newKey")));
        a.Controls.Add(Row(Bind(Caption(), "copySettings"), Bind(copyClaude, "copyClaude"), Bind(copyJson, "copyJson"), Bind(copyCodex, "copyCodex")));
        a.Controls.Add(apiHelp);
        a.Controls.Add(apiState);
        apiTab.Controls.Add(a);

        // the tabs from the left: text to image, edit, video, API / MCP (pages are found by object, not by index)
        foreach (var p in new[] { t2iTab, editTab, videoPage, apiTab })
        {
            p.AutoScroll = false;
            p.UseVisualStyleBackColor = true;
            tabs.TabPages.Add(p);
            // a page whose content grows (longer words, a wrapped line) makes the tabs taller
            foreach (Control c in p.Controls)
                c.SizeChanged += (_, _) => FitTabs();
        }
        Add(tabs, SizeType.Absolute, 380);
        tabsRow = r.RowCount - 1;
        tabs.SizeChanged += (_, _) => FitTabs();
        Add(Row(Bind(fast, "fast"), Bind(Caption(), "precision"), precision));
        Add(weightsNote);

        // output + generate
        var outRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, AutoSize = true };
        outRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        outRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        outRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        outRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        outputFolder.Dock = DockStyle.Fill;
        outRow.Controls.Add(Bind(Caption(), "outputFolder"), 0, 0);
        outRow.Controls.Add(outputFolder, 1, 0);
        outRow.Controls.Add(Bind(outputBrowse, "browse"), 2, 0);
        outRow.Controls.Add(Bind(outputOpen, "open"), 3, 0);
        Add(outRow);

        // one line: from the left the progress bar and the status; Stop and then Generate at the right end
        // (the status column takes the rest of the line, so the buttons stay right when the window is resized)
        runRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        runRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        runRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        runRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        stop.Anchor = AnchorStyles.Right;
        generate.Anchor = AnchorStyles.Right;
        runRow.Controls.Add(progress, 0, 0);
        runRow.Controls.Add(status, 1, 0);
        runRow.Controls.Add(Bind(stop, "stop"), 2, 0);
        runRow.Controls.Add(Bind(generate, "generate"), 3, 0);
        foreach (var c in new Control[] { runRow, stop, generate })
            c.SizeChanged += (_, _) => FitStatus();
        Add(runRow);

        // a last row without anything in it takes what is left when the window is higher than its rows
        r.RowCount++;
        r.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        // a row grew or shrank (a wrapped line, a new one, the tabs, the status)
        r.Layout += (_, _) =>
        {
            if (!layingOut)
                QueueFit();
        };

        // the made images, in their own column; the hint shows until the first image comes (only one of the two is shown,
        // so the hint never hides behind them)
        thumbs.Visible = false;
        thumbsBox.Controls.Add(thumbs);
        thumbsBox.Controls.Add(Bind(thumbsEmpty, "thumbsEmpty"));
        thumbsBox.SizeChanged += (_, _) => QueueFit();
        thumbsColumn.Controls.Add(thumbsBox);
        Controls.Add(thumbsColumn);
    }

    /// <summary>Control.Name is the UI Automation id (used to drive the window in tests on Windows).</summary>
    void NameControls()
    {
        modelFolder.Name = "modelFolder";
        modelBrowse.Name = "modelBrowse";
        language.Name = "language";
        folderInfo.Name = "folderInfo";
        dataNote.Name = "dataNote";
        gpuInfo.Name = "gpuInfo";
        ramInfo.Name = "ramInfo";
        engineInfo.Name = "engineInfo";
        textEncoder.Name = "textEncoder";
        vae.Name = "vae";
        tabs.Name = "tabs";
        editTab.Name = "editTab";
        t2iTab.Name = "t2iTab";
        videoPage.Name = "videoTab";
        apiTab.Name = "apiTab";
        editModel.Name = "editModel";
        sourcePath.Name = "sourcePath";
        sourceBrowse.Name = "sourceBrowse";
        longSide.Name = "longSide";
        editSize.Name = "editSize";
        editNegative.Name = "editNegative";
        editLoras.Name = "editLoras";
        editSteps.Name = "editSteps";
        editCount.Name = "editCount";
        editSeed.Name = "editSeed";
        t2iModel.Name = "t2iModel";
        aspect.Name = "aspect";
        t2iSize.Name = "t2iSize";
        t2iNegative.Name = "t2iNegative";
        t2iLoras.Name = "t2iLoras";
        t2iSteps.Name = "t2iSteps";
        t2iCount.Name = "t2iCount";
        t2iSeed.Name = "t2iSeed";
        fast.Name = "fast";
        precision.Name = "precision";
        weightsNote.Name = "weightsNote";
        outputFolder.Name = "outputFolder";
        outputBrowse.Name = "outputBrowse";
        outputOpen.Name = "outputOpen";
        generate.Name = "generate";
        stop.Name = "stop";
        progress.Name = "progress";
        status.Name = "status";
        thumbs.Name = "thumbs";
        thumbsBox.Name = "thumbsBox";
        thumbsEmpty.Name = "thumbsEmpty";
        sourcePic.Name = "sourcePic";
        system.Name = "system";
        thumbsColumn.Name = "thumbsColumn";
        apiIntro.Name = "apiIntro";
        apiOn.Name = "apiOn";
        apiPort.Name = "apiPort";
        apiAddress.Name = "apiAddress";
        apiKey.Name = "apiKey";
        apiKeyCopy.Name = "apiKeyCopy";
        apiKeyNew.Name = "apiKeyNew";
        copyClaude.Name = "copyClaude";
        copyJson.Name = "copyJson";
        copyCodex.Name = "copyCodex";
        apiHelp.Name = "apiHelp";
        apiState.Name = "apiState";
    }

    // ================================================================ events

    void WireEvents()
    {
        Shown += async (_, _) =>
        {
            FinishUpdate();
            _ = MoveDataAsync();
            await StartupAsync();
        };
        FormClosing += OnClosing;
        language.SelectedIndexChanged += (_, _) =>
        {
            if (language.SelectedIndex < 0)
                return;
            s.Language = Localizer.Languages[language.SelectedIndex];
            L.Language = s.Language;
            SaveSettings();
        };
        modelBrowse.Click += (_, _) => ChooseModelFolder();
        sourceBrowse.Click += (_, _) => ChooseSource();
        outputBrowse.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { SelectedPath = s.OutputFolder, UseDescriptionForTitle = true, Description = T("outputFolder") };
            if (d.ShowDialog(this) == DialogResult.OK)
            {
                s.OutputFolder = d.SelectedPath;
                outputFolder.Text = d.SelectedPath;
                SaveSettings();
            }
        };
        outputOpen.Click += (_, _) =>
        {
            Directory.CreateDirectory(s.OutputFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{s.OutputFolder}\"") { UseShellExecute = true });
        };
        generate.Click += async (_, _) => await GenerateAsync();
        stop.Click += (_, _) =>
        {
            runCts?.Cancel();
            stop.Enabled = false;
            SetStatus("statusStopping");
        };
        fast.CheckedChanged += (_, _) => SaveSettings();
        precision.SelectedIndexChanged += (_, _) => SaveSettings();
        tabs.SelectedIndexChanged += (_, _) =>
        {
            if (tabs.SelectedTab == apiTab)
                return;
            videoMode = tabs.SelectedTab == videoPage;
            if (!videoMode)
                editMode = tabs.SelectedTab == editTab;
            s.Tab = WorkTab;
            FillShared();
            UpdateModelEnablement();
        };
        videoTab.Changed += SaveSettings;
        videoTab.Grew += FitTabs;
        videoTab.BadImage += path => SetError("errImage", path);
        editModel.SelectedIndexChanged += (_, _) => ModelChanged(edit: true);
        t2iModel.SelectedIndexChanged += (_, _) => ModelChanged(edit: false);
        foreach (var c in new[] { textEncoder, vae })
            c.SelectedIndexChanged += (_, _) =>
            {
                if (!fillingShared)
                    KeepShared();
            };
        foreach (var p in new[] { editPromptBox, t2iPromptBox })
            p.HeightDragged += FitTabs;
        foreach (var l in new[] { editLoras, t2iLoras })
            l.ListReady += QueueFit;
        longSide.SelectedIndexChanged += (_, _) => UpdateEditSize();
        aspect.SelectedIndexChanged += (_, _) =>
        {
            if (!loading)
                FillT2ISizes(keep: false);
        };
        apiOn.CheckedChanged += async (_, _) =>
        {
            if (loading)
                return;
            s.ApiEnabled = apiOn.Checked;
            SaveSettings();
            await ApplyApiAsync();
        };
        apiPort.ValueChanged += async (_, _) =>
        {
            if (loading)
                return;
            s.ApiPort = (int)apiPort.Value;
            SaveSettings();
            if (api.Running)
                await ApplyApiAsync();
            UpdateApiTexts();
        };
        apiKeyCopy.Click += (_, _) => CopyText(s.ApiKey);
        apiKeyNew.Click += (_, _) =>
        {
            if (MessageBox.Show(this, T("newKeyConfirm"), "ArQ UI", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;
            s.ApiKey = AppSettings.NewKey();
            apiKey.Text = s.ApiKey;
            SaveSettings();
        };
        copyClaude.Click += (_, _) => CopyText(AgentConfig.ClaudeCode(McpUrl(), s.ApiKey));
        copyJson.Click += (_, _) => CopyText(AgentConfig.Json(McpUrl(), s.ApiKey));
        copyCodex.Click += (_, _) => CopyText(AgentConfig.Codex(McpUrl(), s.ApiKey));
    }

    void CopyText(string text)
    {
        try
        {
            Clipboard.SetText(text);
            SetStatus("copied");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
        }
    }

    string LanHost() => AgentConfig.LanAddresses().FirstOrDefault() ?? "127.0.0.1";

    string McpUrl() => AgentConfig.McpUrl(LanHost(), s.ApiPort);

    // ================================================================ values

    void LoadValues()
    {
        language.SelectedIndex = Math.Max(0, Array.IndexOf(Localizer.Languages, L.Language));
        modelFolder.Text = s.ModelFolder;
        outputFolder.Text = s.OutputFolder;
        editPromptBox.Box.Text = s.Edit.Prompt;
        t2iPromptBox.Box.Text = s.T2I.Prompt;
        editNegative.Text = s.Edit.NegativePrompt;
        t2iNegative.Text = s.T2I.NegativePrompt;
        foreach (var edit in new[] { false, true })
        {
            LorasOf(edit).Value = TabOf(edit).LorasOf(shown[edit].Runtime);
            StepsOf(edit).Value = Math.Clamp(TabOf(edit).StepsOf(shown[edit].Steps), 1, 200);
        }
        editCount.Value = Math.Clamp(s.Edit.Count, 1, 100);
        t2iCount.Value = Math.Clamp(s.T2I.Count, 1, 100);
        editSeed.Text = s.Edit.Seed;
        t2iSeed.Text = s.T2I.Seed;
        foreach (var a in Sizes.T2I)
            aspect.Items.Add(a.Aspect);
        aspect.SelectedIndex = Math.Max(0, Array.FindIndex(Sizes.T2I, a => a.Aspect == s.T2I.Aspect));
        fast.Checked = s.Fast;
        foreach (var p in Precisions.All)
            precision.Items.Add(new Choice<string>(p, () => T(Precisions.WordKey(p))));
        precision.SelectedIndex = Array.IndexOf(Precisions.All, s.Precision);
        videoTab.Load(s.Video);
        videoMode = s.Tab == "video";
        editMode = s.Tab == "edit";
        tabs.SelectedTab = videoMode ? videoPage : editMode ? editTab : t2iTab;
        apiPort.Value = s.ApiPort;
        apiOn.Checked = s.ApiEnabled;
        apiKey.Text = s.ApiKey;
        if (!string.IsNullOrEmpty(s.Edit.SourceImage) && File.Exists(s.Edit.SourceImage))
            LoadSource(s.Edit.SourceImage, quiet: true);
        FillLongSides();
        FillT2ISizes(keep: true);
    }

    string WorkTab => videoMode ? "video" : editMode ? "edit" : "t2i";

    void SaveSettings()
    {
        if (loading)
            return;
        s.Edit.Model = (editModel.SelectedItem as ModelFile)?.Name ?? s.Edit.Model;
        s.T2I.Model = (t2iModel.SelectedItem as ModelFile)?.Name ?? s.T2I.Model;
        KeepShared();
        s.Edit.Prompt = editPromptBox.Box.Text;
        s.T2I.Prompt = t2iPromptBox.Box.Text;
        s.Edit.NegativePrompt = editNegative.Text;
        s.T2I.NegativePrompt = t2iNegative.Text;
        KeepTab(edit: true);
        KeepTab(edit: false);
        s.Edit.Count = (int)editCount.Value;
        s.T2I.Count = (int)t2iCount.Value;
        s.Edit.Seed = editSeed.Text.Trim();
        s.T2I.Seed = t2iSeed.Text.Trim();
        if (longSide.SelectedItem is Choice<int> ls)
            s.Edit.LongSide = ls.Value;
        s.T2I.Aspect = aspect.SelectedItem as string ?? "1:1";
        if (t2iSize.SelectedItem is Choice<ImageSize> sz)
            s.T2I.Size = $"{sz.Value.Width}x{sz.Value.Height}";
        videoTab.Keep(s.Video);
        s.Tab = WorkTab;
        s.Fast = fast.Checked;
        s.Precision = ChosenPrecision;
        s.ApiEnabled = apiOn.Checked;
        s.ApiPort = (int)apiPort.Value;
        WriteSettings();
    }

    void WriteSettings()
    {
        try
        {
            s.Save(data.Settings);
            saveProblem = "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            saveProblem = e.Message;
        }
        UpdateDataNote();
    }

    /// <summary>Says that the settings and logs are not kept, and why. Making images goes on without them.</summary>
    void UpdateDataNote()
    {
        var problem = data.CanWrite ? saveProblem : data.Problem;
        var text = problem.Length > 0 ? T("dataNotKept", data.Root, problem) : "";
        if (dataNote.Text == text)
            return;
        dataNote.Text = text;
        dataNote.Visible = text.Length > 0;
        QueueFit();
    }

    /// <summary>Once the window is open: writes the settings of the version before to the data folder and deletes its files
    /// where they were, and the cache sd-server had there. Not before an update is over: when it goes back to that version,
    /// that one needs them.</summary>
    async Task MoveDataAsync()
    {
        if (oldData == null)
            return;
        if (inherited && data.CanWrite && !File.Exists(data.Settings))
            WriteSettings();
        await updates.Before;
        if (!updateFolder.Exists)
            await Task.Run(() => oldData.CleanUp(data));
    }

    /// <summary>A combo item whose label is made again when the language changes.</summary>
    sealed class Choice<TV>(TV value, Func<string> label)
    {
        public TV Value { get; } = value;
        public override string ToString() => label();
    }

    string RecommendedTag() => T("recommendedMax");

    void FillLongSides()
    {
        var keep = longSide.SelectedItem is Choice<int> c ? c.Value : s.Edit.LongSide;
        var rec = Sizes.RecommendedLongSide(maxPixels);
        longSide.BeginUpdate();
        longSide.Items.Clear();
        foreach (var l in Sizes.LongSides)
        {
            var value = l;
            longSide.Items.Add(new Choice<int>(value, () => value == Sizes.RecommendedLongSide(maxPixels) ? $"{value} {RecommendedTag()}" : value.ToString(CultureInfo.InvariantCulture)));
        }
        var want = keep > 0 && Sizes.LongSides.Contains(keep) ? keep : rec;
        longSide.SelectedIndex = Array.IndexOf(Sizes.LongSides, want);
        longSide.EndUpdate();
        UpdateEditSize();
    }

    void FillT2ISizes(bool keep)
    {
        var a = aspect.SelectedItem as string ?? "1:1";
        ImageSize? want = null;
        if (keep && t2iSize.SelectedItem is Choice<ImageSize> cur)
            want = cur.Value;
        else if (keep && ImageSize.TryParse(s.T2I.Size, out var saved))
            want = saved;
        var runtime = shown[false].Runtime;
        var sizes = Sizes.Aspect(a, runtime).Sizes;
        if (want == null || !sizes.Contains(want))
            want = Sizes.RecommendedT2I(a, maxPixels, runtime);
        t2iSize.BeginUpdate();
        t2iSize.Items.Clear();
        foreach (var sz in sizes)
        {
            var value = sz;
            var asp = a;
            t2iSize.Items.Add(new Choice<ImageSize>(value, () => value == Sizes.RecommendedT2I(asp, maxPixels, runtime) ? $"{value} {RecommendedTag()}" : value.ToString()));
        }
        t2iSize.SelectedIndex = Array.IndexOf(sizes, want);
        t2iSize.EndUpdate();
    }

    /// <summary>Re-reads the labels of the combo items (after a language change) and keeps the selection.</summary>
    string ChosenPrecision => (precision.SelectedItem as Choice<string>)?.Value ?? s.Precision;

    static void RelabelCombo(ComboBox c)
    {
        var items = c.Items.Cast<object>().ToArray();
        var sel = c.SelectedIndex;
        c.BeginUpdate();
        c.Items.Clear();
        c.Items.AddRange(items);
        c.SelectedIndex = sel;
        c.EndUpdate();
    }

    void UpdateEditSize()
    {
        if (longSide.SelectedItem is not Choice<int> ls)
            return;
        editSize.Text = sourceSize == null
            ? T("editSizeNoSource")
            : T("editSize", Sizes.EditOutput(sourceSize.Width, sourceSize.Height, ls.Value, shown[true].Runtime), sourceSize);
    }

    // ================================================================ texts

    void ApplyTexts()
    {
        foreach (var (c, key) in texts)
            c.Text = T(key);
        editTab.Text = T("tabEdit");
        t2iTab.Text = T("tabT2I");
        videoPage.Text = T("tabVideo");
        videoTab.ApplyTexts();
        apiTab.Text = T("tabApi");
        editLoras.SetTexts(T("loraName"), T("loraWeight"), T("loraAdd"), T("loraRemove"));
        t2iLoras.SetTexts(T("loraName"), T("loraWeight"), T("loraAdd"), T("loraRemove"));
        tips.SetToolTip(fast, T("fastTip"));
        tips.SetToolTip(precision, T("precisionTip"));
        RelabelCombo(precision);
        UpdateWeightsNote();
        editSeed.PlaceholderText = T("seedRandom");
        t2iSeed.PlaceholderText = T("seedRandom");
        RelabelCombo(longSide);
        RelabelCombo(t2iSize);
        UpdateEditSize();
        UpdateFolderInfo();
        UpdateDataNote();
        UpdateHardwareInfo();
        UpdateEngineInfo();
        updateBar.ShowState();
        UpdateApiTexts();
        RenderStatus();
        RetipThumbs();
        FitTabs();
    }

    void SetStatus(string key, params object?[] args) => SetStatusCore(key, false, args);

    void SetError(string key, params object?[] args) => SetStatusCore(key, true, args);

    void SetStatusCore(string key, bool error, object?[] args)
    {
        statusKey = key;
        statusArgs = args;
        statusError = error;
        RenderStatus();
    }

    void RenderStatus()
    {
        status.Text = (progressText.Length > 0 && runCts != null ? progressText + "  " : "") + T(statusKey, statusArgs);
        status.ForeColor = statusError ? Color.Firebrick : SystemColors.ControlText;
    }

    string KindName(ModelKind k, QwenRuntime runtime = QwenRuntime.Qwen25xx) => T("kind" + k + (runtime == QwenRuntime.Qwen21 ? "21" : ""));

    string FolderPath(string folder) =>
        string.IsNullOrEmpty(scan.Root) ? Path.Combine("Data", "Models", folder) : Path.Combine(scan.Root, folder);

    void UpdateFolderInfo()
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(s.ModelFolder))
            lines.Add(T("folderNone"));
        else if (scan.Layout == FolderLayout.None)
            lines.Add(T("folderNotModels"));
        else
            lines.Add(T(scan.Layout == FolderLayout.StabilityMatrix ? "folderSm" : "folderComfy", scan.Root,
                scan.T2IModels.Count, scan.EditModels.Count, scan.Loras.Count));
        foreach (var m in scan.Missing)
            lines.Add(T("missingModel", KindName(m.Kind, m.Runtime), m.ExampleFile, FolderPath(m.Folder)));
        if (scan.Missing.Count > 0 || string.IsNullOrEmpty(s.ModelFolder))
            lines.Add(T("missingHint"));
        folderInfo.Text = string.Join(Environment.NewLine, lines);
        folderInfo.ForeColor = scan.Missing.Count > 0 ? Color.DarkOrange : SystemColors.ControlText;
    }

    void UpdateHardwareInfo()
    {
        if (!hardwareKnown)
        {
            gpuInfo.Text = T("gpuChecking");
            ramInfo.Text = "";
            return;
        }
        gpuInfo.Text = gpu == null
            ? T("gpuNone")
            : T("gpuInfo", gpu.Name, MemoryPlan.NominalGB(vramGiB), vramLimit, Sizes.RecommendedLongSide(maxPixels));
        gpuInfo.ForeColor = gpu == null ? Color.Firebrick : SystemColors.ControlText;
        ramInfo.Text = T("ramInfo", ramInstalled, ramLimit);
    }

    void UpdateEngineInfo()
    {
        var (key, color) = engine.State switch
        {
            EngineState.Starting => ("engineStarting", SystemColors.ControlText),
            EngineState.Ready => ("engineReady", Color.ForestGreen),
            EngineState.External => ("engineExternal", Color.ForestGreen),
            EngineState.Failed => ("engineFailed", Color.Firebrick),
            _ => (engine.ExePath == null ? "engineMissing" : "engineNotStarted", SystemColors.GrayText),
        };
        engineInfo.Text = T(key, engine.Port == 0 ? s.EnginePort : engine.Port, T(Runtimes.WordKey(engine.Runtime))) + (engineDetail.Length > 0 ? "  " + engineDetail : "");
        engineInfo.ForeColor = color;
    }

    void UpdateApiTexts()
    {
        apiAddress.Text = T("apiAddress", McpUrl().Replace("/mcp", "", StringComparison.Ordinal));
        apiHelp.Text = T("apiHelp");
        var lines = new List<string>();
        if (apiError.Length > 0)
            lines.Add(apiError);
        else if (api.Running)
            lines.Add(T("apiRunning", s.ApiPort));
        else
            lines.Add(T("apiClosed"));
        if (api.Running && firewall is FirewallState.Blocked)
            lines.Add(T("firewallBlocked"));
        else if (api.Running && firewall is FirewallState.NoRule)
            lines.Add(T("firewallNoRule"));
        apiState.Text = string.Join(Environment.NewLine, lines);
        apiState.ForeColor = apiError.Length > 0 || firewall == FirewallState.Blocked ? Color.Firebrick
            : firewall == FirewallState.NoRule && api.Running ? Color.DarkOrange : SystemColors.ControlText;
    }

    // ================================================================ models

    void ChooseModelFolder()
    {
        using var d = new FolderBrowserDialog { UseDescriptionForTitle = true, Description = T("modelFolderPick"), SelectedPath = s.ModelFolder };
        if (d.ShowDialog(this) != DialogResult.OK)
            return;
        s.ModelFolder = d.SelectedPath;
        modelFolder.Text = d.SelectedPath;
        SaveSettings();
        _ = RescanAsync(restartEngine: true);
    }

    async Task RescanAsync(bool restartEngine)
    {
        var folder = s.ModelFolder;
        folderInfo.Text = T("scanning");
        var result = string.IsNullOrEmpty(folder) ? new ScanResult() : await Task.Run(() => ModelScanner.Scan(folder));
        if (folder != s.ModelFolder)
            return;
        scan = result;
        FillModelCombos();
        videoTab.SetFiles(scan);
        UpdateFolderInfo();
        GrowToContent();
        if (restartEngine && engine.Owns && !string.Equals(engine.ModelRoot, scan.Root, StringComparison.OrdinalIgnoreCase))
        {
            if (runCts != null || generator.Busy)
                restartPending = true;
            else
                await RestartEngineAsync();
        }
        else if (restartEngine && engine.State == EngineState.External)
        {
            engineDetail = T("engineExternalFolder");
            UpdateEngineInfo();
        }
    }

    static void FillCombo(ComboBox c, IEnumerable<ModelFile> files, string saved)
    {
        var keep = (c.SelectedItem as ModelFile)?.Name ?? saved;
        c.BeginUpdate();
        c.Items.Clear();
        foreach (var f in files)
            c.Items.Add(f);
        var i = c.Items.Cast<ModelFile>().ToList().FindIndex(f => string.Equals(f.Name, keep, StringComparison.OrdinalIgnoreCase));
        c.SelectedIndex = i >= 0 ? i : c.Items.Count > 0 ? 0 : -1;
        c.EndUpdate();
    }

    void FillModelCombos()
    {
        FillCombo(editModel, scan.EditModels, s.Edit.Model);
        FillCombo(t2iModel, scan.T2IModels, s.T2I.Model);
        ShowTab(edit: true);
        ShowTab(edit: false);
        foreach (var edit in new[] { false, true })
            LorasOf(edit).SetAvailable(scan.Loras.Where(l => l.Fits(shown[edit].Runtime)).Select(l => l.Name).ToList());
        FillShared(force: true);
        UpdateModelEnablement();
    }

    // ---- the two runtimes: Qwen-Image 25xx and 2.1 have their own text encoders, VAEs, LoRAs, sizes and steps

    TabSettings TabOf(bool edit) => edit ? s.Edit : s.T2I;

    LoraEditor LorasOf(bool edit) => edit ? editLoras : t2iLoras;

    TextBox NegativeOf(bool edit) => edit ? editNegative : t2iNegative;

    NumericUpDown StepsOf(bool edit) => edit ? editSteps : t2iSteps;

    ModelFile? ModelOf(bool edit) => (edit ? editModel : t2iModel).SelectedItem as ModelFile;

    QwenRuntime RuntimeOf(bool edit) => ModelOf(edit)?.Runtime ?? shown[edit].Runtime;

    /// <summary>Keeps the LoRAs and the steps of a tab under the kind of model they were set for.</summary>
    void KeepTab(bool edit)
    {
        TabOf(edit).SetLoras(shown[edit].Runtime, LorasOf(edit).Value);
        TabOf(edit).SetSteps(shown[edit].Steps, (int)StepsOf(edit).Value);
    }

    /// <summary>Shows the LoRAs, the steps and the sizes that go with the tab's model (when its kind changed).</summary>
    void ShowTab(bool edit)
    {
        if (ModelOf(edit) is not { } model)
            return;
        var now = (model.Runtime, Runtimes.Profile(model));
        var before = shown[edit];
        if (now == before)
            return;
        KeepTab(edit);
        shown[edit] = now;
        StepsOf(edit).Value = Math.Clamp(TabOf(edit).StepsOf(now.Item2), 1, 200);
        if (now.Runtime == before.Runtime)
            return;
        LorasOf(edit).Value = TabOf(edit).LorasOf(now.Runtime);
        LorasOf(edit).SetAvailable(scan.Loras.Where(l => l.Fits(now.Runtime)).Select(l => l.Name).ToList());
        if (edit)
            UpdateEditSize();
        else
            FillT2ISizes(keep: true);
    }

    void ModelChanged(bool edit)
    {
        ShowTab(edit);
        FillShared();
        UpdateModelEnablement();
    }

    void KeepShared()
    {
        var te = (textEncoder.SelectedItem as ModelFile)?.Name;
        var v = (vae.SelectedItem as ModelFile)?.Name;
        if (sharedRuntime == QwenRuntime.Qwen21)
            (s.TextEncoder21, s.Vae21) = (te ?? s.TextEncoder21, v ?? s.Vae21);
        else
            (s.TextEncoder, s.Vae) = (te ?? s.TextEncoder, v ?? s.Vae);
    }

    /// <summary>Lists the text encoders and VAEs that go with the open tab's model.</summary>
    void FillShared(bool force = false)
    {
        var runtime = RuntimeOf(editMode);
        if (runtime == sharedRuntime && !force)
            return;
        KeepShared();
        sharedRuntime = runtime;
        fillingShared = true;
        try
        {
            textEncoder.Items.Clear();
            vae.Items.Clear();
            var is21 = runtime == QwenRuntime.Qwen21;
            FillCombo(textEncoder, scan.TextEncoders.Where(m => m.Runtime == runtime), is21 ? s.TextEncoder21 : s.TextEncoder);
            FillCombo(vae, scan.Vaes.Where(m => m.Runtime == runtime), is21 ? s.Vae21 : s.Vae);
        }
        finally
        {
            fillingShared = false;
        }
        KeepShared();
    }

    /// <summary>The text encoder and VAE chosen for a runtime (the lists show those of the open tab only).</summary>
    (ModelFile? TextEncoder, ModelFile? Vae) SharedFor(QwenRuntime runtime)
    {
        ModelFile? Pick(ModelKind kind, List<ModelFile> list, string name) =>
            scan.Find(kind, name) is { } m && m.Runtime == runtime ? m : list.FirstOrDefault(f => f.Runtime == runtime);
        var is21 = runtime == QwenRuntime.Qwen21;
        return (Pick(ModelKind.TextEncoder, scan.TextEncoders, is21 ? s.TextEncoder21 : s.TextEncoder),
            Pick(ModelKind.Vae, scan.Vaes, is21 ? s.Vae21 : s.Vae));
    }

    void UpdateModelEnablement()
    {
        // a video takes its own files as they are
        var own = videoMode || ModelOf(editMode) is { IsCheckpoint: true };
        textEncoder.Enabled = !own;
        vae.Enabled = !own;
        fast.Enabled = !videoMode;
        precision.Enabled = !videoMode;
    }

    /// <summary>The precision sd-server held the weights of the last image in, and why.</summary>
    void UpdateWeightsNote()
    {
        weightsNote.Visible = lastPick != null;
        if (lastPick is { } p)
        {
            weightsNote.Text = T(p.WordKey, p.Bits, F1(p.NeedGiB), F1(p.HeldGiB), F1(p.RoomGiB));
            weightsNote.ForeColor = p.Reason == "memory_short" ? Color.DarkOrange : SystemColors.GrayText;
        }
    }

    static string F1(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);

    void ChooseSource()
    {
        using var d = new OpenFileDialog { Filter = T("imageFilter") + "|*.png;*.jpg;*.jpeg;*.webp;*.bmp", Title = T("sourceImage") };
        if (d.ShowDialog(this) == DialogResult.OK)
            LoadSource(d.FileName, quiet: false);
    }

    void LoadSource(string path, bool quiet)
    {
        try
        {
            // a phone photo is stored on its side with an EXIF orientation that sd.cpp does not read: turn it upright
            // here, so the size, the small picture, what is sent and the image window all see it the way it is shown
            var (bytes, upright) = ExifOrientation.Upright(File.ReadAllBytes(path), ImageCodec.Turn);
            var size = upright ?? throw new InvalidDataException();
            sourceBytes = bytes;
            sourceSize = size;
            sourcePath.Text = path;
            s.Edit.SourceImage = path;
            var old = sourcePic.Image;
            try
            {
                sourcePic.Image = ImageCodec.Thumbnail(bytes, 192);
            }
            catch (Exception)
            {
                sourcePic.Image = null;
            }
            old?.Dispose();
            UpdateEditSize();
        }
        catch (Exception) when (quiet)
        {
        }
        catch (Exception)
        {
            SetError("errImage", path);
        }
    }

    // ================================================================ startup / engine

    async Task StartupAsync()
    {
        outputFolder.Text = s.OutputFolder;
        await RescanAsync(restartEngine: false);
        engineDetail = "";
        UpdateEngineInfo();

        // GPU and memory → the limits (never asked from the user)
        var (found, _) = await engine.ListDevicesAsync();
        gpu = found ?? Hardware.IntelGpuFromRegistry();
        vramGiB = gpu?.VramGiB ?? 0;
        vramLimit = MemoryPlan.VramLimitGiB(vramGiB);
        ramInstalled = Hardware.InstalledRamGB();
        MeasureRam();
        maxPixels = MemoryPlan.RecommendedMaxPixels(vramGiB);
        hardwareKnown = true;
        loading = true;
        FillLongSides();
        FillT2ISizes(keep: true);
        loading = false;
        UpdateHardwareInfo();
        GrowToContent();

        if (s.ApiEnabled)
            await ApplyApiAsync();
        await RestartEngineAsync();
    }

    /// <summary>The preload for the models of an image request (sd-server is started for it).</summary>
    static GenerationRequest PreloadRequest(GenerationRequest r) =>
        WorkflowBuilder.PreloadRequest(r.Mode, r.Model, r.ModelIsCheckpoint, r.TextEncoder, r.Vae, r.Runtime, r.Fast, r.Precision);

    /// <summary>--max-ram from the memory free right now (before sd-server starts, after our old one has stopped).</summary>
    void MeasureRam()
    {
        ramPlan = MemoryPlan.RamLimitGiB(Hardware.AvailableRamGiB());
        ramLimit = ramPlan.LimitGiB;
    }

    /// <summary>The models of the open tab as a workflow for sd-server --arq-preload: sd-server reads their weights up to
    /// --max-ram as soon as it starts. Null when the tab has no complete model set.</summary>
    GenerationRequest? PreloadRequest()
    {
        var edit = editMode;
        // the models of a video take turns in the memory: there is nothing to read ahead
        if (videoMode || string.IsNullOrEmpty(scan.Root) || (edit ? editModel : t2iModel).SelectedItem is not ModelFile model)
            return null;
        var (te, v) = SharedFor(model.Runtime);
        var checkpoint = model.IsCheckpoint;
        if (!checkpoint && (te == null || v == null))
            return null;
        return WorkflowBuilder.PreloadRequest(edit ? Mode.Edit : Mode.T2I, model.Name, checkpoint,
            checkpoint ? "" : te!.Name, checkpoint ? "" : v!.Name, model.Runtime, fast.Checked, ChosenPrecision);
    }

    /// <summary>Writes the preload body to the data folder; null when there is nothing to preload.</summary>
    string? WritePreload(GenerationRequest? r)
    {
        try
        {
            var path = data.Preload;
            if (r == null)
            {
                File.Delete(path);
                return null;
            }
            File.WriteAllText(path, WorkflowBuilder.PreloadBody(r).ToJsonString(WorkflowBuilder.Pretty));
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            engine.AddLog($"[ArQ UI] preload skipped: {e.Message}");
            return null;
        }
    }

    /// <summary>Stops the sd-server this app started and starts the one for a request (left out: for the open tab). The one
    /// sd-server at a time is the runtime of its models; the 2.1 one also makes the videos.</summary>
    async Task RestartEngineAsync(GenerationRequest? request = null)
    {
        var preload = request == null ? PreloadRequest() : request.Mode == Mode.Video ? null : PreloadRequest(request);
        var runtime = request?.Runtime ?? preload?.Runtime ?? (videoMode ? QwenRuntime.Qwen21 : RuntimeOf(editMode));
        restartPending = false;
        var stopped = engine.Stop();
        engineDetail = "";
        UpdateEngineInfo();
        if (engine.ExePath == null)
        {
            UpdateEngineInfo();
            return;
        }
        if (stopped)
            await Task.Delay(1500); // Windows hands the stopped sd-server's pages back to the free list
        MeasureRam();
        vramLimit = MemoryPlan.VramLimitGiB(vramGiB, runtime);
        UpdateHardwareInfo();
        engine.AddLog(string.Create(CultureInfo.InvariantCulture,
            $"[ArQ UI] free RAM {ramPlan!.AvailableGiB:0.0} GiB -> --max-ram {ramLimit}"));
        var preloadFile = WritePreload(preload);
        progress.Style = ProgressBarStyle.Marquee;
        var statusProgress = new Progress<string>(line =>
        {
            engineDetail = line.Length > 120 ? line[..120] + "…" : line;
            UpdateEngineInfo();
        });
        try
        {
            var task = engine.StartAsync(runtime, s.EnginePort, scan.Root, ramLimit, vramLimit, preloadFile, statusProgress, CancellationToken.None);
            UpdateEngineInfo();
            await task;
            engineDetail = "";
        }
        catch (EngineException e)
        {
            engineDetail = e.Message.Split(Environment.NewLine).LastOrDefault(l => l.Trim().Length > 0) ?? "";
        }
        finally
        {
            progress.Style = ProgressBarStyle.Blocks;
            UpdateEngineInfo();
        }
    }

    /// <summary>The sd-server for a request, at its turn in the queue: the running one when it is of the request's runtime
    /// (or was started elsewhere, which ArQ UI never stops), else ours is stopped and the other one started.</summary>
    async Task<bool> EnsureEngineAsync(GenerationRequest r)
    {
        bool Fits() => engine.State == EngineState.External || engine.State == EngineState.Ready && engine.Runtime == r.Runtime;
        for (var i = 0; i < 400 && engine.State == EngineState.Starting; i++)
            await Task.Delay(500);
        if (Fits() && await SdServerClient.ForPort(engine.Port).IsAliveAsync())
            return true;
        var tcs = new TaskCompletionSource();
        SafeInvoke(async () =>
        {
            try
            {
                await RestartEngineAsync(r);
            }
            finally
            {
                tcs.TrySetResult();
            }
        });
        await tcs.Task;
        return Fits();
    }

    // ================================================================ generate

    long? ParseSeed(TextBox box)
    {
        var text = box.Text.Trim();
        if (text.Length == 0)
            return null;
        if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed) || seed < 0)
            throw new UserError(T("errSeed"));
        return seed;
    }

    GenerationRequest BuildRequest()
    {
        var edit = editMode;
        if (string.IsNullOrEmpty(scan.Root))
            throw new UserError(T("errNoFolder"));
        if (videoMode)
            return videoTab.BuildRequest(ParseSeed);
        var model = (edit ? editModel : t2iModel).SelectedItem as ModelFile ?? throw new UserError(T("errNoModel", KindName(edit ? ModelKind.EditModel : ModelKind.T2IModel)));
        var (te, v) = SharedFor(model.Runtime);
        var checkpoint = model.IsCheckpoint;
        if (!checkpoint && (te == null || v == null))
            throw new UserError(T("errNoModel", KindName(te == null ? ModelKind.TextEncoder : ModelKind.Vae, model.Runtime)));
        var prompt = (edit ? editPromptBox : t2iPromptBox).Box.Text.Trim();
        if (prompt.Length == 0)
            throw new UserError(T("errNoPrompt"));
        ImageSize size;
        if (edit)
        {
            if (sourceBytes == null || sourceSize == null)
                throw new UserError(T("errNoSource"));
            size = Sizes.FromLongSide(sourceSize.Width, sourceSize.Height, ((Choice<int>)longSide.SelectedItem!).Value, model.Runtime);
        }
        else
            size = ((Choice<ImageSize>)t2iSize.SelectedItem!).Value;
        return new GenerationRequest
        {
            Mode = edit ? Mode.Edit : Mode.T2I,
            Prompt = prompt,
            NegativePrompt = NegativeOf(edit).Text.Trim(),
            Loras = (edit ? editLoras : t2iLoras).Value,
            Steps = (int)(edit ? editSteps : t2iSteps).Value,
            Count = (int)(edit ? editCount : t2iCount).Value,
            Seed = ParseSeed(edit ? editSeed : t2iSeed),
            Width = size.Width,
            Height = size.Height,
            SourceImage = edit ? sourceBytes : null,
            SourcePath = edit ? sourcePath.Text : "",
            Model = model.Name,
            ModelIsCheckpoint = checkpoint,
            Runtime = model.Runtime,
            TextEncoder = checkpoint ? "" : te!.Name,
            Vae = checkpoint ? "" : v!.Name,
            Fast = fast.Checked,
            Precision = ChosenPrecision,
        };
    }

    async Task GenerateAsync()
    {
        if (runCts != null || runs.Closed)
            return;
        GenerationRequest r;
        try
        {
            r = BuildRequest();
        }
        catch (UserError e)
        {
            SetStatusCore("raw", true, [e.Message]);
            return;
        }
        SaveSettings();
        runCts = new CancellationTokenSource();
        generate.Enabled = false;
        stop.Enabled = true;
        progress.Value = 0;
        progressText = "";
        SetStatus("statusPreparing");
        try
        {
            var images = await RunGeneratorAsync(r, "", runCts.Token);
            progressText = "";
            SetStatus(r.Mode == Mode.Video ? "videoDone" : "statusDone", images.Count, s.OutputFolder);
        }
        catch (OperationCanceledException)
        {
            progressText = "";
            SetStatus("statusStopped");
        }
        catch (WorkflowRejectedException e)
        {
            progressText = "";
            SetStatusCore("errRejected", true, [e.Message + (e.Problems.Count > 0 ? " / " + string.Join(" / ", e.Problems) : "")]);
        }
        catch (EngineException e)
        {
            progressText = "";
            ShowEngineError(e);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or ArgumentException)
        {
            progressText = "";
            SetStatusCore("errEngine", true, [e.Message]);
        }
        finally
        {
            runCts.Dispose();
            runCts = null;
            generate.Enabled = true;
            stop.Enabled = false;
            progress.Value = 0;
            if (restartPending)
                await RestartEngineAsync();
            else if (engine.State == EngineState.Failed)
                await RestartEngineAsync();
        }
    }

    void ShowEngineError(EngineException e)
    {
        var oom = e.OutOfDeviceMemory || EngineLaunch.IsOutOfDeviceMemory(engine.Tail(60));
        if (oom)
            SetError("errVram");
        else if (EngineLaunch.IsDeviceLost(e.Message) || EngineLaunch.IsDeviceLost(engine.Tail(60)))
        {
            restartPending = true; // an sd-server that survived it cannot use the GPU any more
            SetError("errDeviceLost");
        }
        else if (engine.State == EngineState.Failed)
            SetError("errEngineStopped", e.Message);
        else
            SetError("errEngine", e.Message);
    }

    /// <summary>Runs on the shared queue and shows the progress and the images in the window (also for API runs).</summary>
    async Task<List<GeneratedImage>> RunGeneratorAsync(GenerationRequest r, string prefix, CancellationToken ct)
    {
        using var run = runs.Enter();
        var clock = Stopwatch.StartNew();
        var index = -1;
        var p = new SyncProgress<GenerationProgress>(g =>
        {
            if (g.Waiting || g.Index != index)
                clock.Restart(); // each video has its own time
            index = g.Index;
            var elapsed = clock.Elapsed;
            SafeInvoke(() => ShowProgress(g, prefix, r, elapsed));
        });
        return await generator.RunAsync(r, s.OutputFolder, p, img => SafeInvoke(() => AddThumb(img)), ct);
    }

    void ShowProgress(GenerationProgress g, string prefix, GenerationRequest r, TimeSpan elapsed)
    {
        if (r.Video is { } v)
        {
            var job = g.Job;
            // the steps of the two models of a pair are counted on; the other stages say only what they do
            if (job.Unit == "steps" && job.Total > 0)
                g = g with { Job = job with { Completed = VideoTime.StepsDone(v.Way, r.Steps, job.Pass, job.Completed ?? 0), Total = r.Steps } };
            var about = VideoTime.Estimate(v.Way, new ImageSize(r.Width, r.Height), v.Frames, r.Steps, r.Fast) * s.Video.Pace;
            if (!g.Waiting)
                prefix += T("videoClock", Clock(elapsed), Clock(about)) + " · ";
        }
        var stage = g.Job.Stage;
        var stageText = L.T("stage." + stage);
        if (stageText == "stage." + stage)
            stageText = T("stageOther");
        var step = g.Job.Unit == "steps" && g.Job.Total > 0 ? " " + T("progressStep", g.Job.Completed ?? 0, g.Job.Total) : "";
        // a long stage without counts (reading the weights from the disk) should not look stuck
        if (step.Length == 0 && g.Job.StageElapsedMs >= 5000)
            step = " " + T("progressSeconds", g.Job.StageElapsedMs / 1000);
        progressText = prefix + (g.Waiting ? T("progressWaiting") : T(r.Video != null ? "progressVideo" : "progressImage", Math.Max(1, g.Index), g.Count) + " · " + stageText + step);
        if (g.Job.Unit == "steps" && g.Job.Total > 0)
        {
            var total = g.Count * 100;
            var done = (Math.Max(1, g.Index) - 1) * 100 + 100 * (g.Job.Completed ?? 0) / g.Job.Total.Value;
            progress.Value = Math.Clamp(done * 100 / total, 0, 100);
        }
        statusKey = "statusRunning";
        statusArgs = [];
        statusError = false;
        RenderStatus();
    }

    static string Clock(TimeSpan t) => string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalMinutes}:{t.Seconds:00}");

    void AddThumb(GeneratedImage img)
    {
        if (img.Video is { } v)
        {
            s.Video.Pace = VideoTime.Learn(s.Video.Pace, VideoTime.Estimate(v.Way, new ImageSize(img.Width, img.Height), v.Frames, img.Steps, img.Fast), img.Elapsed);
            videoTab.SetPace(s.Video.Pace);
            SaveSettings();
        }
        if (img.Weights != null && img.Video == null)
        {
            lastPick = img.Weights;
            UpdateWeightsNote();
        }
        var pic = new PictureBox { Width = thumbSize, Height = thumbSize, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, Cursor = Cursors.Hand, Margin = new Padding(LogicalToDeviceUnits(3)) };
        SetThumbImage(pic, img, ThumbColumn.ImagePixels(thumbSize));
        pic.Tag = img;
        tips.SetToolTip(pic, ThumbTip(img));
        if (img.Video != null)
            pic.Paint += PaintPlayMark;
        pic.Click += (_, _) =>
        {
            if (img.Video == null)
                ShowImage(img);
            else
                ShowVideo(img);
        };
        // the first image takes the place of the hint
        thumbsEmpty.Visible = false;
        thumbs.Visible = true;
        // the newest at the end (the bottom); past ThumbColumn.MaxImages the oldest (the first) goes
        thumbs.SuspendLayout();
        thumbs.Controls.Add(pic);
        while (thumbs.Controls.Count > ThumbColumn.MaxImages)
        {
            var oldest = thumbs.Controls[0];
            thumbs.Controls.Remove(oldest);
            // the tooltips would keep the thumbnail, and its image with it
            tips.SetToolTip(oldest, null);
            (oldest as PictureBox)?.Image?.Dispose();
            oldest.Dispose();
        }
        thumbs.ResumeLayout(true);
        // one more image may bring the scroll bar: lay them out again, then scroll down to the new one
        FitThumbs();
        thumbs.PerformLayout();
        thumbs.ScrollControlIntoView(pic);
        thumbs.AutoScrollPosition = new Point(0, thumbs.DisplayRectangle.Height);
    }

    /// <summary>A triangle in a circle on the first frame of a video.</summary>
    void PaintPlayMark(object? sender, PaintEventArgs e)
    {
        var box = ((Control)sender!).ClientSize;
        var r = Math.Max(10, Math.Min(box.Width, box.Height) / 8);
        var (x, y) = (box.Width / 2, box.Height / 2);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var ground = new SolidBrush(Color.FromArgb(150, Color.Black));
        e.Graphics.FillEllipse(ground, x - r, y - r, 2 * r, 2 * r);
        e.Graphics.FillPolygon(Brushes.White, new Point[] { new(x - r * 2 / 5, y - r / 2), new(x - r * 2 / 5, y + r / 2), new(x + r * 3 / 5, y) });
    }

    void ShowVideo(GeneratedImage v)
    {
        var words = T("viewerPrompt", v.Prompt) + (v.NegativePrompt.Length > 0 ? Environment.NewLine + T("viewerNegative", v.NegativePrompt) : "");
        var player = new VideoPlayer(v, new VideoPlayer.Texts(T("videoTitle"), words,
            T("videoInfo", Duration(v.Elapsed), v.Width, v.Height, v.Video!.Frames, v.Video.Fps, v.Steps, v.Seed),
            T("videoPlay"), T("videoPause"), T("videoOpen"), T("viewerClose"), T("videoCannotPlay")));
        player.FormClosed += (_, _) => player.Dispose();
        player.ShowOver(this);
    }

    /// <summary>The tooltip of a thumbnail: the file name and how long it took.</summary>
    string ThumbTip(GeneratedImage img) => T("thumbTip", Path.GetFileName(img.Path), Duration(img.Elapsed));

    string Duration(TimeSpan t) => t.TotalSeconds < 60
        ? T("durationSeconds", t.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture))
        : T("durationMinutes", (int)t.TotalMinutes, t.Seconds);

    void RetipThumbs()
    {
        foreach (Control c in thumbs.Controls)
            if (c.Tag is GeneratedImage img)
                tips.SetToolTip(c, ThumbTip(img));
    }

    /// <summary>The made images as the thumbnails show them: the oldest first (a video has its own window).</summary>
    List<GeneratedImage> MadeImages() => thumbs.Controls.Cast<Control>().Select(c => c.Tag).OfType<GeneratedImage>().Where(i => i.Video == null).ToList();

    /// <summary>The window over this one (a see-through ground, the pictures and words not see-through): for an edit
    /// the result alone, the source and the result side by side, or both under a sliding divider (the way picked last
    /// is kept in the settings); for T2I the result. It goes on to the other images in the order of the thumbnails. Its button
    /// opens the file in the Windows image viewer.</summary>
    void ShowImage(GeneratedImage img)
    {
        var modes = CompareView.Modes.ToDictionary(m => m, m => T(CompareView.WordKey(m)));
        var viewer = new ImageViewer(img, MadeImages, new ImageViewer.Texts(
            T("viewerTitle"), T("viewerSource"), T("viewerResult"),
            i => T("viewerPrompt", i.Prompt) + (i.NegativePrompt.Length > 0 ? Environment.NewLine + T("viewerNegative", i.NegativePrompt) : ""),
            i => T("viewerInfo", Duration(i.Elapsed), i.Width, i.Height, i.Steps, i.Seed),
            T("viewerOpen"), T("viewerClose"), T("viewerNoImage"), T("viewerCompare"), modes, T("viewerSlideHint"),
            T("viewerPrevious"), T("viewerNext")),
            CompareView.Parse(s.ViewerCompare));
        viewer.CompareChanged += mode =>
        {
            s.ViewerCompare = CompareView.Key(mode);
            SaveSettings();
        };
        viewer.ShowOver(this);
    }

    // ================================================================ API / MCP

    async Task ApplyApiAsync()
    {
        if (apiStarting)
            return;
        apiStarting = true;
        try
        {
            apiError = "";
            firewall = FirewallState.Unknown;
            await api.StopAsync();
            if (apiOn.Checked)
            {
                try
                {
                    await api.StartAsync(s.ApiPort, lan: true, () => s.ApiKey, this);
                }
                catch (IOException e)
                {
                    apiError = T("apiPortBusy", s.ApiPort, e.Message);
                }
                catch (Exception e) when (e is System.Net.Sockets.SocketException or InvalidOperationException)
                {
                    apiError = T("apiPortBusy", s.ApiPort, e.Message);
                }
            }
            UpdateApiTexts();
            if (api.Running)
            {
                // Windows asks about the firewall the first time the app listens on the LAN; look a little later
                var exe = Environment.ProcessPath ?? "";
                firewall = await Task.Run(() => Firewall.Check(exe, s.ApiPort));
                UpdateApiTexts();
                await Task.Delay(8000);
                if (api.Running)
                {
                    firewall = await Task.Run(() => Firewall.Check(exe, s.ApiPort));
                    UpdateApiTexts();
                }
            }
        }
        finally
        {
            apiStarting = false;
        }
    }

    ApiContext IArqBackend.Context()
    {
        ApiContext? c = null;
        VideoSettings Video()
        {
            var v = new VideoSettings();
            videoTab.Keep(v);
            return v;
        }
        void Read() => c = new ApiContext(scan,
            (editModel.SelectedItem as ModelFile)?.Name ?? "",
            (t2iModel.SelectedItem as ModelFile)?.Name ?? "",
            SharedFor(QwenRuntime.Qwen25xx).TextEncoder?.Name ?? "",
            SharedFor(QwenRuntime.Qwen25xx).Vae?.Name ?? "",
            (int)editSteps.Value,
            (int)t2iSteps.Value,
            maxPixels,
            SharedFor(QwenRuntime.Qwen21).TextEncoder?.Name ?? "",
            SharedFor(QwenRuntime.Qwen21).Vae?.Name ?? "",
            fast.Checked,
            ChosenPrecision,
            Video());
        if (InvokeRequired)
            Invoke(Read);
        else
            Read();
        return c!;
    }

    Task<List<GeneratedImage>> IArqBackend.GenerateAsync(GenerationRequest request, CancellationToken ct) =>
        RunGeneratorAsync(request, "API: ", ct);

    (byte[] Bytes, string MimeType) IArqBackend.Preview(byte[] png) => ImageCodec.Preview(png);

    byte[] IArqBackend.Turn(byte[] image, int orientation) => ImageCodec.Turn(image, orientation);

    // ================================================================ update

    /// <summary>What the last update came to, read before the window was made.</summary>
    internal void ShowUpdateOutcome(UpdateOutcome? last) => updateBar.ShowOutcome(last);

    /// <summary>The window is open: the updater need not go back to the version before, and what it left can go.</summary>
    void FinishUpdate()
    {
        if (!updateFolder.Exists)
            return;
        UpdateStart.SayStarted(updateFolder);
        updates.Before = UpdateStart.CleanUpAsync(updateFolder, Program.UpdaterRuns, CancellationToken.None);
    }

    List<ProcessRef> IUpdateHost.Processes()
    {
        using var self = Process.GetCurrentProcess();
        List<ProcessRef> all = [ProcessRef.Of(self)];
        if (engine.OwnProcess is { } own)
            all.Add(own);
        return all;
    }

    void IUpdateHost.StartUpdater(UpdateFolder folder) => Program.StartUpdater(folder);

    void IUpdateHost.Close() => Close();

    // ================================================================ closing

    async void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (closed)
            return;
        e.Cancel = true;
        if (closing)
            return;
        closing = true;
        SaveSettings();
        Enabled = false;
        SetStatus("statusClosing");
        runCts?.Cancel();
        await updates.StopAsync(TimeSpan.FromSeconds(5));
        try
        {
            await api.StopAsync();
        }
        catch (Exception)
        {
        }
        engine.Dispose();
        closed = true;
        Close();
    }
}
