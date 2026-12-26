using System.Diagnostics;
using System.Globalization;
using ArQ.UI.Core;

namespace ArQ.UI;

/// <summary>The ArQ UI window: model folder, text-to-image (T2I), edit (I2I) and API / MCP tabs (in this order), output.</summary>
public sealed class MainForm : Form, IArqBackend, IUpdateHost
{
    // ---- state ----
    readonly string settingsPath;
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
    readonly Label memNote = new() { AutoSize = true, MaximumSize = new Size(940, 0) };
    readonly ComboBox textEncoder = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    readonly ComboBox vae = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    readonly TabPage editTab = new();
    readonly TabPage t2iTab = new();
    readonly TabPage apiTab = new();
    TableLayoutPanel? root;
    int tabsRow = -1;
    // the last of the T2I / edit tabs (the API tab keeps it, so Generate and the memory note follow the work tab)
    bool editMode;

    // edit tab
    readonly ComboBox editModel = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    readonly TextBox sourcePath = new() { ReadOnly = true, Width = 420 };
    readonly Button sourceBrowse = new() { AutoSize = true };
    readonly PictureBox sourcePic = new() { Width = 96, Height = 96, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle };
    readonly ComboBox longSide = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    readonly Label editSize = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    readonly TextBox editPrompt = new() { Multiline = true, Height = 70, Width = 700, ScrollBars = ScrollBars.Vertical };
    readonly TextBox editNegative = new() { Multiline = true, Height = 44, Width = 700, ScrollBars = ScrollBars.Vertical };
    readonly Label editNegativeNote = new() { AutoSize = true };
    readonly LoraEditor editLoras = new() { Width = 700 };
    readonly NumericUpDown editSteps = new() { Minimum = 1, Maximum = 200, Width = 70 };
    readonly NumericUpDown editCount = new() { Minimum = 1, Maximum = 100, Width = 70 };
    readonly TextBox editSeed = new() { Width = 180 };

    // t2i tab
    readonly ComboBox t2iModel = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    readonly ComboBox aspect = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    readonly ComboBox t2iSize = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    readonly TextBox t2iPrompt = new() { Multiline = true, Height = 70, Width = 700, ScrollBars = ScrollBars.Vertical };
    readonly TextBox t2iNegative = new() { Multiline = true, Height = 44, Width = 700, ScrollBars = ScrollBars.Vertical };
    readonly Label t2iNegativeNote = new() { AutoSize = true };
    readonly LoraEditor t2iLoras = new() { Width = 700 };
    readonly NumericUpDown t2iSteps = new() { Minimum = 1, Maximum = 200, Width = 70 };
    readonly NumericUpDown t2iCount = new() { Minimum = 1, Maximum = 100, Width = 70 };
    readonly TextBox t2iSeed = new() { Width = 180 };

    // for both tabs: fast mode (the image changes a little)
    readonly CheckBox fast = new() { AutoSize = true };

    // for both tabs: the precision of the weights, and what the last image was made with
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
    // the made images: rows that wrap at the width of the box (the newest at the end), in a framed box seen from the start
    // that takes the rest of the window and scrolls up and down
    readonly Panel thumbsBox = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, BackColor = SystemColors.Window };
    readonly FlowLayoutPanel thumbs = new() { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true, FlowDirection = FlowDirection.LeftToRight };
    readonly Label thumbsEmpty = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText };
    int thumbsRow = -1;
    const int MaxThumbs = 60;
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

    public MainForm() : this(AppSettings.DefaultPath())
    {
    }

    /// <summary>With another settings file and another GitHub (the tests must not touch the user's, nor ask the real one).</summary>
    internal MainForm(string settingsFile, UpdateClient? releases = null)
    {
        settingsPath = settingsFile;
        s = AppSettings.Load(settingsPath);
        if (string.IsNullOrEmpty(s.Language))
            s.Language = Localizer.DefaultLanguage(CultureInfo.CurrentUICulture);
        if (string.IsNullOrEmpty(s.OutputFolder))
            s.OutputFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ArQ-UI");
        L = new Localizer(s.Language);
        engine = new EngineManager(AppContext.BaseDirectory);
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
        ClientSize = new Size(1000, 940);
        MinimumSize = new Size(900, 600);
        AutoScaleMode = AutoScaleMode.Dpi;
        BuildLayout();
        NameControls();
        WireEvents();
        LoadValues();
        ApplyTexts();
        L.Changed += () => ApplyTexts();
        engine.Exited += () => SafeInvoke(() =>
        {
            engineDetail = "";
            UpdateEngineInfo();
        });
        Resize += (_, _) => FitLabels();
        DpiChanged += (_, _) => FitLabels();
        Load += (_, _) => FitLabels();
        FitLabels();
        loading = false;
    }

    // wrap long labels at the window width (MaximumSize is not scaled with the DPI), then fit the tabs to them
    void FitLabels()
    {
        var width = Math.Max(300, ClientSize.Width - LogicalToDeviceUnits(60));
        foreach (var l in new[] { folderInfo, engineInfo, memNote, gpuInfo, ramInfo })
            l.MaximumSize = new Size(width, 0);
        updateBar.FitNote(width);
        var inTab = Math.Max(300, width - LogicalToDeviceUnits(40));
        foreach (var l in new[] { apiIntro, apiHelp, apiState })
            l.MaximumSize = new Size(inTab, 0);
        // as wide as the box above them
        foreach (var (note, box) in new[] { (editNegativeNote, editNegative), (t2iNegativeNote, t2iNegative) })
            note.MaximumSize = new Size(box.Width, 0);
        progress.Width = LogicalToDeviceUnits(240);
        FitStatus();
        FitThumbs();
        FitTabs();
    }

    /// <summary>The status sits between the progress bar and the buttons: it wraps before it reaches Stop, so a long
    /// text never runs under the buttons (called when the window, the DPI or the button words change).</summary>
    void FitStatus()
    {
        var row = runRow.Width > 0 ? runRow.Width : ClientSize.Width - LogicalToDeviceUnits(16);
        var others = progress.Width + progress.Margin.Horizontal + stop.Width + stop.Margin.Horizontal
            + generate.Width + generate.Margin.Horizontal + status.Margin.Horizontal + LogicalToDeviceUnits(4);
        var width = Math.Max(LogicalToDeviceUnits(80), row - others);
        if (status.MaximumSize.Width != width)
            status.MaximumSize = new Size(width, 0);
    }

    // the thumbnail size of the last FitThumbs (it changes with the window width and the DPI)
    int thumbSize;

    int ThumbSize => thumbSize > 0 ? thumbSize : LogicalToDeviceUnits(ThumbGrid.Target);

    bool thumbFitQueued;

    /// <summary>FitThumbs after the window has laid out the other rows (their heights decide the image row's).</summary>
    void QueueFitThumbs()
    {
        if (thumbFitQueued || closed || IsDisposed || !IsHandleCreated)
            return;
        thumbFitQueued = true;
        BeginInvoke(() =>
        {
            thumbFitQueued = false;
            if (!closed && !IsDisposed)
                FitThumbs();
        });
    }

    /// <summary>The image row takes the rest of the window below the other rows (at least one row of thumbnails; below
    /// that the window scrolls). In it, the thumbnails wrap: as many columns of about 136 (scaled with the DPI) as fit,
    /// and the width is shared out among them so the rows end at the right edge. When the rows do not fit, the box
    /// scrolls up and down, never sideways. Called when the window, the DPI, the other rows or the images change.</summary>
    void FitThumbs()
    {
        if (root == null || thumbsRow < 0)
            return;
        var target = LogicalToDeviceUnits(ThumbGrid.Target);
        var margin = LogicalToDeviceUnits(3);
        var border = thumbsBox.Height - thumbsBox.ClientSize.Height;

        // the row: what the other rows leave of the window
        var heights = root.GetRowHeights();
        if (thumbsRow < heights.Length)
        {
            var others = heights.Sum() - heights[thumbsRow];
            // one row of thumbnails at the least (there is no sideways scroll bar any more)
            var min = target + 2 * margin + border + thumbsBox.Margin.Vertical;
            var height = ThumbGrid.RowHeight(root.ClientSize.Height, root.Padding.Vertical, others, min);
            var style = root.RowStyles[thumbsRow];
            if (Math.Abs(style.Height - height) >= 1)
                style.Height = height;
        }

        // the thumbnails: the box's inside (it does not change with the scroll bar, so the layout does not flicker)
        var box = thumbsBox.ClientSize;
        var grid = ThumbGrid.Fit(box.Width, box.Height, thumbs.Controls.Count, target, margin,
            SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi));
        thumbSize = grid.Size;
        var cell = new Size(grid.Size, grid.Size);
        var cellMargin = new Padding(margin);
        thumbs.SuspendLayout();
        var padding = new Padding(grid.PadLeft, 0, grid.PadRight, 0);
        if (thumbs.Padding != padding)
            thumbs.Padding = padding;
        // the scroll bar is shown exactly when Fit decided so (also when the narrower rows would just fit)
        var minScroll = grid.Scroll ? new Size(0, Math.Max(grid.ContentHeight, box.Height + 1)) : Size.Empty;
        if (thumbs.AutoScrollMinSize != minScroll)
            thumbs.AutoScrollMinSize = minScroll;
        var pixels = ThumbGrid.ImagePixels(grid.Size);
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
    /// scroll; the window does). Called when the texts, the window size or the DPI change.</summary>
    void FitTabs()
    {
        if (root == null || tabsRow < 0)
            return;
        var inner = tabs.DisplayRectangle;
        var need = 0;
        foreach (TabPage p in tabs.TabPages)
            foreach (Control c in p.Controls)
                need = Math.Max(need, c.GetPreferredSize(new Size(Math.Max(1, inner.Width - p.Padding.Horizontal), 0)).Height
                    + c.Margin.Vertical + p.Padding.Vertical);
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

    static FlowLayoutPanel Stack(params Control[] cs)
    {
        var f = Row(cs);
        f.FlowDirection = FlowDirection.TopDown;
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
        // the window scrolls when it is too small; the tab pages do not
        var r = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(8), AutoScroll = true };
        // the column is the window's width (not the widest row's), so Generate stays at the right edge of what is seen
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

        // system
        var sys = Bind(new GroupBox { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8, 4, 8, 4) }, "systemGroup");
        var sysFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        sysFlow.Controls.AddRange([gpuInfo, ramInfo, engineInfo, updateBar]);
        sys.Controls.Add(sysFlow);
        Add(sys);

        // shared text encoder / VAE
        Add(Row(Bind(Caption(), "textEncoder"), textEncoder, Bind(Caption(), "vae"), vae));

        // tabs
        var e = Grid();
        AddRow(e, "model", editModel);
        AddRow(e, "sourceImage", Row(sourcePath, Bind(sourceBrowse, "browse"), sourcePic));
        AddRow(e, "longSide", Row(longSide, editSize));
        AddRow(e, "prompt", editPrompt);
        AddRow(e, "negativePrompt", Stack(editNegative, editNegativeNote));
        AddRow(e, "lora", editLoras);
        AddRow(e, "steps", Row(editSteps, Bind(Caption(), "count"), editCount, Bind(Caption(), "seed"), editSeed));
        editTab.Controls.Add(e);
        var t = Grid();
        AddRow(t, "model", t2iModel);
        AddRow(t, "size", Row(Bind(Caption(), "aspect"), aspect, t2iSize));
        AddRow(t, "prompt", t2iPrompt);
        AddRow(t, "negativePrompt", Stack(t2iNegative, t2iNegativeNote));
        AddRow(t, "lora", t2iLoras);
        AddRow(t, "steps", Row(t2iSteps, Bind(Caption(), "count"), t2iCount, Bind(Caption(), "seed"), t2iSeed));
        t2iTab.Controls.Add(t);

        // api / mcp
        var a = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(6) };
        a.Controls.Add(Bind(apiIntro, "apiGroup"));
        a.Controls.Add(Row(Bind(apiOn, "apiOpen"), Bind(Caption(), "port"), apiPort, apiAddress));
        a.Controls.Add(Row(Bind(Caption(), "apiKey"), apiKey, Bind(apiKeyCopy, "copy"), Bind(apiKeyNew, "newKey")));
        a.Controls.Add(Row(Bind(Caption(), "copySettings"), Bind(copyClaude, "copyClaude"), Bind(copyJson, "copyJson"), Bind(copyCodex, "copyCodex")));
        a.Controls.Add(apiHelp);
        a.Controls.Add(apiState);
        apiTab.Controls.Add(a);

        // the tabs from the left: text to image, edit, API / MCP (pages are found by object, not by index)
        foreach (var p in new[] { t2iTab, editTab, apiTab })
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
        Add(Bind(fast, "fast"));
        Add(Row(Bind(Caption(), "precision"), precision));
        Add(weightsNote);
        Add(memNote);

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

        // the made images: the last row takes the rest of the window (FitThumbs sets its height from the other rows,
        // which keep the height of what is in them); the hint shows until the first image comes (only one of the two
        // is shown, so the hint never hides behind the rows)
        thumbs.Visible = false;
        thumbsBox.Controls.Add(thumbs);
        thumbsBox.Controls.Add(Bind(thumbsEmpty, "thumbsEmpty"));
        Add(thumbsBox, SizeType.Absolute, 170);
        thumbsRow = r.RowCount - 1;
        // another row grew or shrank (a wrapped line, the tabs, the status): give the image row what is left
        r.Layout += (_, _) => QueueFitThumbs();
        thumbsBox.SizeChanged += (_, _) => QueueFitThumbs();
    }

    /// <summary>Control.Name is the UI Automation id (used to drive the window in tests on Windows).</summary>
    void NameControls()
    {
        modelFolder.Name = "modelFolder";
        modelBrowse.Name = "modelBrowse";
        language.Name = "language";
        folderInfo.Name = "folderInfo";
        gpuInfo.Name = "gpuInfo";
        ramInfo.Name = "ramInfo";
        engineInfo.Name = "engineInfo";
        memNote.Name = "memNote";
        textEncoder.Name = "textEncoder";
        vae.Name = "vae";
        tabs.Name = "tabs";
        editTab.Name = "editTab";
        t2iTab.Name = "t2iTab";
        apiTab.Name = "apiTab";
        editModel.Name = "editModel";
        sourcePath.Name = "sourcePath";
        sourceBrowse.Name = "sourceBrowse";
        longSide.Name = "longSide";
        editSize.Name = "editSize";
        editPrompt.Name = "editPrompt";
        editNegative.Name = "editNegative";
        editNegativeNote.Name = "editNegativeNote";
        editLoras.Name = "editLoras";
        editSteps.Name = "editSteps";
        editCount.Name = "editCount";
        editSeed.Name = "editSeed";
        t2iModel.Name = "t2iModel";
        aspect.Name = "aspect";
        t2iSize.Name = "t2iSize";
        t2iPrompt.Name = "t2iPrompt";
        t2iNegative.Name = "t2iNegative";
        t2iNegativeNote.Name = "t2iNegativeNote";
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
        fast.CheckedChanged += (_, _) =>
        {
            SaveSettings();
            UpdateMemNote();
        };
        precision.SelectedIndexChanged += (_, _) =>
        {
            SaveSettings();
            UpdateMemNote();
        };
        tabs.SelectedIndexChanged += (_, _) =>
        {
            if (tabs.SelectedTab == apiTab)
                return;
            editMode = tabs.SelectedTab != t2iTab;
            s.Tab = editMode ? "edit" : "t2i";
            FillShared();
            UpdateModelEnablement();
            UpdateMemNote();
        };
        editModel.SelectedIndexChanged += (_, _) => ModelChanged(edit: true);
        t2iModel.SelectedIndexChanged += (_, _) => ModelChanged(edit: false);
        foreach (var c in new[] { textEncoder, vae })
            c.SelectedIndexChanged += (_, _) =>
            {
                if (fillingShared)
                    return;
                KeepShared();
                UpdateMemNote();
            };
        foreach (var edit in new[] { false, true })
        {
            var tab = edit;
            LorasOf(tab).Changed += () =>
            {
                UpdateMemNote();
                UpdateNegativeNote(tab); // a Lightning LoRA changes the CFG
            };
            NegativeOf(tab).TextChanged += (_, _) => UpdateNegativeNote(tab);
            StepsOf(tab).ValueChanged += (_, _) => UpdateNegativeNote(tab); // so do few steps with 2.1
        }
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
        editPrompt.Text = s.Edit.Prompt;
        t2iPrompt.Text = s.T2I.Prompt;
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
        editMode = s.Tab == "edit";
        tabs.SelectedTab = editMode ? editTab : t2iTab;
        apiPort.Value = s.ApiPort;
        apiOn.Checked = s.ApiEnabled;
        apiKey.Text = s.ApiKey;
        if (!string.IsNullOrEmpty(s.Edit.SourceImage) && File.Exists(s.Edit.SourceImage))
            LoadSource(s.Edit.SourceImage, quiet: true);
        FillLongSides();
        FillT2ISizes(keep: true);
    }

    void SaveSettings()
    {
        if (loading)
            return;
        s.Edit.Model = (editModel.SelectedItem as ModelFile)?.Name ?? s.Edit.Model;
        s.T2I.Model = (t2iModel.SelectedItem as ModelFile)?.Name ?? s.T2I.Model;
        KeepShared();
        s.Edit.Prompt = editPrompt.Text;
        s.T2I.Prompt = t2iPrompt.Text;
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
        s.Tab = editMode ? "edit" : "t2i";
        s.Fast = fast.Checked;
        s.Precision = ChosenPrecision;
        s.ApiEnabled = apiOn.Checked;
        s.ApiPort = (int)apiPort.Value;
        try
        {
            s.Save(settingsPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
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
        UpdateHardwareInfo();
        UpdateEngineInfo();
        updateBar.ShowState();
        UpdateMemNote();
        UpdateNegativeNote(edit: true);
        UpdateNegativeNote(edit: false);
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
            : T("gpuInfo", gpu.Name, MemoryPlan.NominalGB(vramGiB), vramLimit, Sizes.RecommendedLongSide(maxPixels),
                Sizes.RecommendedT2I("1:1", maxPixels));
        gpuInfo.ForeColor = gpu == null ? Color.Firebrick : SystemColors.ControlText;
        ramInfo.Text = T("ramInfo", ramInstalled, ramLimit, F1(ramPlan?.AvailableGiB ?? 0), F1(MemoryPlan.OutsideLimitGiB));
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
        UpdateFolderInfo();
        UpdateMemNote();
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
        UpdateMemNote();
        UpdateNegativeNote(edit);
    }

    /// <summary>The line under the negative prompt: what an empty box does, and what a written one costs with the model and
    /// the LoRAs of the tab. It is always there, so the window does not move at the first letter.</summary>
    void UpdateNegativeNote(bool edit)
    {
        var note = edit ? editNegativeNote : t2iNegativeNote;
        if (ModelOf(edit) is not { } model)
        {
            note.Text = T("negativeEmpty");
            note.ForeColor = SystemColors.GrayText;
            return;
        }
        var r = new GenerationRequest
        {
            Mode = edit ? Mode.Edit : Mode.T2I, Model = model.Name, ModelIsCheckpoint = model.IsCheckpoint, Runtime = model.Runtime,
            Loras = LorasOf(edit).Value, Steps = (int)StepsOf(edit).Value, NegativePrompt = NegativeOf(edit).Text,
        };
        var written = WorkflowBuilder.HasNegative(r);
        var slower = WorkflowBuilder.NegativeRaisesCfg(r);
        note.Text = slower
            ? T(written ? "negativeSlower" : "negativeEmptySlower", WorkflowBuilder.NegativeCfg(r).ToString("0.#", CultureInfo.InvariantCulture))
              + (WorkflowBuilder.NegativeIsWeak(r) ? T("negativeWeak") : "")
            : T(written ? "negativeSame" : "negativeEmpty");
        note.ForeColor = written && slower ? Color.DarkOrange : SystemColors.GrayText;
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
        var aio = ModelOf(editMode) is { IsCheckpoint: true };
        textEncoder.Enabled = !aio;
        vae.Enabled = !aio;
    }

    (long Model, long Lora, long Step) SelectedBytes() => SelectedBytes(editMode);

    (long Model, long Lora, long Step) SelectedBytes(bool edit)
    {
        var model = (edit ? editModel : t2iModel).SelectedItem as ModelFile;
        long modelBytes = 0;
        if (model != null)
        {
            modelBytes = ModelScanner.LoadedBytes(model, fast.Checked);
            if (!model.IsCheckpoint)
                modelBytes += ((textEncoder.SelectedItem as ModelFile)?.Bytes ?? 0) + ((vae.SelectedItem as ModelFile)?.Bytes ?? 0);
        }
        var loraBytes = (edit ? editLoras : t2iLoras).Value.Sum(l => scan.Find(ModelKind.Lora, l.Name)?.Bytes ?? 0);
        return (modelBytes, loraBytes, model == null ? 0 : ModelScanner.StepBytes(model, fast.Checked));
    }

    void UpdateMemNote()
    {
        if (!hardwareKnown)
        {
            memNote.Text = "";
            return;
        }
        var (modelBytes, loraBytes, stepBytes) = SelectedBytes();
        if (modelBytes == 0)
        {
            memNote.Text = "";
            return;
        }
        var chosen = ChosenPrecision;
        var held = "";
        RamCheck c;
        if (ModelOf(editMode) is not { } model)
            c = MemoryPlan.CheckRam(modelBytes, loraBytes, ramLimit, stepBytes);
        else if (chosen == Precisions.Auto)
        {
            c = MemoryPlan.CheckRam(modelBytes, loraBytes, ramLimit, stepBytes);
            var small = ModelScanner.HeldStep(model, fast.Checked, "8bit").Bytes;
            if (MemoryPlan.Holds8Bit(stepBytes, small, ramLimit, model.Runtime))
            {
                memNote.Text = T("ramAuto8Bit", F1(c.StepGiB), c.LimitGiB, F1((small + loraBytes) / MemoryPlan.GiB));
                memNote.ForeColor = Color.DarkOrange;
                return;
            }
        }
        else
        {
            // the estimate counts the weights in the precision they will be held in
            var (bytes, bits) = ModelScanner.HeldStep(model, fast.Checked, chosen);
            c = MemoryPlan.CheckRam(modelBytes - stepBytes + bytes, loraBytes, ramLimit, bytes);
            if (bits < Precisions.Bits(chosen) || (bits < 16 && bytes == stepBytes))
                held = T("ramFileBits", bits) + " ";
            else if (bits < 16)
                held = T("ramPacked", bits, F1(bytes / MemoryPlan.GiB), F1(stepBytes / MemoryPlan.GiB)) + " ";
        }
        if (c.IsShort)
        {
            memNote.Text = held + T("ramShort", F1(c.ShortGiB), F1(c.StepGiB), c.LimitGiB, Math.Ceiling(c.ExtraSecondsPerStep).ToString(CultureInfo.InvariantCulture),
                MemoryPlan.DiskReadGBps.ToString(CultureInfo.InvariantCulture), c.NeededRamNoLoraGB, c.NeededRamWithLoraGB);
            memNote.ForeColor = Color.DarkOrange;
        }
        else if (c.TakesTurns)
        {
            memNote.Text = held + T("ramTurns", F1(c.WeightsGiB), F1(c.StepGiB), c.LimitGiB, c.NeededRamNoLoraGB, c.NeededRamWithLoraGB);
            memNote.ForeColor = SystemColors.GrayText;
        }
        else
        {
            memNote.Text = held + T("ramOk", F1(c.WeightsGiB), c.LimitGiB, c.NeededRamNoLoraGB, c.NeededRamWithLoraGB);
            memNote.ForeColor = SystemColors.GrayText;
        }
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
        UpdateMemNote();

        if (s.ApiEnabled)
            await ApplyApiAsync();
        await RestartEngineAsync();
    }

    /// <summary>The same for the models of a request (sd-server is started for it).</summary>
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
        if (string.IsNullOrEmpty(scan.Root) || (edit ? editModel : t2iModel).SelectedItem is not ModelFile model)
            return null;
        var (te, v) = SharedFor(model.Runtime);
        var checkpoint = model.IsCheckpoint;
        if (!checkpoint && (te == null || v == null))
            return null;
        return WorkflowBuilder.PreloadRequest(edit ? Mode.Edit : Mode.T2I, model.Name, checkpoint,
            checkpoint ? "" : te!.Name, checkpoint ? "" : v!.Name, model.Runtime, fast.Checked, ChosenPrecision);
    }

    /// <summary>Writes the preload body next to the engine log; null when there is nothing to preload.</summary>
    string? WritePreload(GenerationRequest? r)
    {
        try
        {
            var path = Path.Combine(engine.WorkDir, "preload.json");
            if (r == null)
            {
                File.Delete(path);
                return null;
            }
            Directory.CreateDirectory(engine.WorkDir);
            File.WriteAllText(path, WorkflowBuilder.PreloadBody(r).ToJsonString(WorkflowBuilder.Pretty));
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            engine.AddLog($"[ArQ UI] preload skipped: {e.Message}");
            return null;
        }
    }

    /// <summary>Stops the sd-server this app started and starts the one for the models of preload (left out: the open
    /// tab's). The one sd-server at a time is the runtime of those models.</summary>
    async Task RestartEngineAsync(GenerationRequest? preload = null)
    {
        preload ??= PreloadRequest();
        var runtime = preload?.Runtime ?? RuntimeOf(editMode);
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
        UpdateMemNote();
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
            var outDir = Path.Combine(engine.WorkDir, "output");
            var task = engine.StartAsync(runtime, s.EnginePort, scan.Root, outDir, ramLimit, vramLimit, preloadFile, statusProgress, CancellationToken.None);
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
                await RestartEngineAsync(PreloadRequest(r));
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

    sealed class UserError(string message) : Exception(message);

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
        var model = (edit ? editModel : t2iModel).SelectedItem as ModelFile ?? throw new UserError(T("errNoModel", KindName(edit ? ModelKind.EditModel : ModelKind.T2IModel)));
        var (te, v) = SharedFor(model.Runtime);
        var checkpoint = model.IsCheckpoint;
        if (!checkpoint && (te == null || v == null))
            throw new UserError(T("errNoModel", KindName(te == null ? ModelKind.TextEncoder : ModelKind.Vae, model.Runtime)));
        var prompt = (edit ? editPrompt : t2iPrompt).Text.Trim();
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
            SetStatus("statusDone", images.Count, s.OutputFolder);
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
        var p = new SyncProgress<GenerationProgress>(g => SafeInvoke(() => ShowProgress(g, prefix)));
        return await generator.RunAsync(r, s.OutputFolder, p, img => SafeInvoke(() => AddThumb(img)), ct);
    }

    void ShowProgress(GenerationProgress g, string prefix)
    {
        var stage = g.Job.Stage;
        var stageText = L.T("stage." + stage);
        if (stageText == "stage." + stage)
            stageText = T("stageOther");
        var step = g.Job.Unit == "steps" && g.Job.Total > 0 ? " " + T("progressStep", g.Job.Completed ?? 0, g.Job.Total) : "";
        // a long stage without counts (reading the weights from the disk) should not look stuck
        if (step.Length == 0 && g.Job.StageElapsedMs >= 5000)
            step = " " + T("progressSeconds", g.Job.StageElapsedMs / 1000);
        progressText = prefix + (g.Waiting ? T("progressWaiting") : T("progressImage", Math.Max(1, g.Index), g.Count) + " · " + stageText + step);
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

    void AddThumb(GeneratedImage img)
    {
        if (img.Weights != null)
        {
            lastPick = img.Weights;
            UpdateWeightsNote();
        }
        var pic = new PictureBox { Width = ThumbSize, Height = ThumbSize, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, Cursor = Cursors.Hand, Margin = new Padding(LogicalToDeviceUnits(3)) };
        SetThumbImage(pic, img, ThumbGrid.ImagePixels(ThumbSize));
        pic.Tag = img;
        tips.SetToolTip(pic, ThumbTip(img));
        pic.Click += (_, _) => ShowImage(img);
        // the first image takes the place of the hint
        thumbsEmpty.Visible = false;
        thumbs.Visible = true;
        // the newest at the end (the bottom row); past MaxThumbs the oldest (the first) goes
        thumbs.SuspendLayout();
        thumbs.Controls.Add(pic);
        while (thumbs.Controls.Count > MaxThumbs)
        {
            var oldest = thumbs.Controls[0];
            thumbs.Controls.Remove(oldest);
            // the tooltips would keep the thumbnail, and its image with it
            tips.SetToolTip(oldest, null);
            (oldest as PictureBox)?.Image?.Dispose();
            oldest.Dispose();
        }
        thumbs.ResumeLayout(true);
        // one more image may add a row and the scroll bar: lay the rows out again, then scroll down to the new one
        FitThumbs();
        thumbs.PerformLayout();
        thumbs.ScrollControlIntoView(pic);
        thumbs.AutoScrollPosition = new Point(0, thumbs.DisplayRectangle.Height);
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

    /// <summary>The made images as the thumbnails show them: the oldest first.</summary>
    List<GeneratedImage> MadeImages() => thumbs.Controls.Cast<Control>().Select(c => c.Tag).OfType<GeneratedImage>().ToList();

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
            ChosenPrecision);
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
