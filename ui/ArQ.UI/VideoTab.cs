using System.Globalization;
using ArQ.UI.Core;

namespace ArQ.UI;

/// <summary>Something the user has to choose or write first; the message is in the window's language.</summary>
sealed class UserError(string message) : Exception(message);

/// <summary>The video tab: a prompt and, if wanted, an image to start from are all it needs. The model, the length and the
/// size are short lists; the rest is folded away. It says how long the video will take before it is made.</summary>
sealed class VideoTab : TableLayoutPanel
{
    readonly Func<string, object?[], string> translate;
    readonly List<(Control Control, string Key)> texts = [];
    readonly List<Control> details = [];

    readonly PromptBox prompt = new("videoPrompt");
    readonly TextBox imagePath = new() { Name = "videoImage", ReadOnly = true, Width = 330 };
    readonly Button imageBrowse = new() { Name = "videoImageBrowse", AutoSize = true };
    readonly Button imageClear = new() { Name = "videoImageClear", AutoSize = true };
    readonly PictureBox picture = new() { Name = "videoPicture", Width = 84, Height = 84, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle };
    readonly ComboBox way = List("videoWay", 330);
    readonly ComboBox seconds = List("videoSeconds", 80);
    readonly ComboBox size = List("videoSize", 110);
    readonly ComboBox shape = List("videoShape", 110);
    readonly Label shapeCaption = Caption();
    readonly Label outcome = new() { Name = "videoOutcome", AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false };
    readonly CheckBox fast = new() { Name = "videoFast", AutoSize = true, Anchor = AnchorStyles.Left };
    readonly ToolTip tips = new() { AutoPopDelay = 30000 };
    readonly Label missing = new() { Name = "videoMissing", AutoSize = true, ForeColor = Color.DarkOrange, Visible = false, UseMnemonic = false };
    readonly CheckBox more = new() { Name = "videoDetails", AutoSize = true, Appearance = Appearance.Button, FlatStyle = FlatStyle.System };
    readonly TextBox negative = new() { Name = "videoNegative", Multiline = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, ScrollBars = ScrollBars.Vertical };
    readonly NumericUpDown count = new() { Name = "videoCount", Minimum = 1, Maximum = 100, Width = 70 };
    readonly TextBox seed = new() { Name = "videoSeed", Width = 180 };

    ScanResult scan = new();
    byte[]? imageBytes;
    ImageSize? imageSize;
    double pace = 1;
    bool filling;

    /// <summary>A choice was changed: the settings should be kept.</summary>
    public event Action? Changed;

    /// <summary>The tab needs another height.</summary>
    public event Action? Grew;

    /// <summary>A picked file is not an image.</summary>
    public event Action<string>? BadImage;

    public VideoTab(Func<string, object?[], string> translate)
    {
        this.translate = translate;
        Name = "videoRows";
        Dock = DockStyle.Top;
        ColumnCount = 3;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(6);
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        texts.Add((shapeCaption, "videoShape"));
        AddRow("videoImage", Row(imagePath, Bind(imageBrowse, "browse"), Bind(imageClear, "videoImageClear")));
        AddRow("model", Row(way)); // straight in the table, the list stays cut at the width of its first layout above 100%
        AddRow("videoSeconds", Row(seconds, Bind(Caption(), "size"), size, shapeCaption, shape));
        AddRow("videoTime", outcome);
        AddRow(null, Bind(fast, "videoFast"));
        AddRow(null, missing);
        AddRow("prompt", prompt);
        AddRow(null, Bind(more, "videoDetails"));
        details.AddRange(AddRow("negativePrompt", negative));
        details.AddRange(AddRow("videoCount", Row(count, Bind(Caption(), "seed"), seed)));
        // the start image stands beside the first rows
        foreach (var c in Controls.Cast<Control>().Where(c => GetColumn(c) == 1 && GetRow(c) >= 4))
            SetColumnSpan(c, 2);
        Controls.Add(picture, 2, 0);
        SetRowSpan(picture, 4);

        foreach (var w in Videos.Ways)
            way.Items.Add(new Choice<VideoWay>(w, () => T("videoWay_" + Videos.Key(w))));
        foreach (var n in Videos.Seconds)
            seconds.Items.Add(new Choice<int>(n, () => T("videoSecondsOf", n)));
        foreach (var v in Enum.GetValues<VideoSize>())
            size.Items.Add(new Choice<VideoSize>(v, () => T("videoSize_" + Videos.Key(v))));
        foreach (var v in Enum.GetValues<VideoShape>())
            shape.Items.Add(new Choice<VideoShape>(v, () => T("videoShape_" + Videos.Key(v).Replace(':', 'x'))));

        imageBrowse.Click += (_, _) => Browse();
        imageClear.Click += (_, _) =>
        {
            Clear();
            Changed?.Invoke();
        };
        prompt.HeightDragged += () => Grew?.Invoke();
        more.CheckedChanged += (_, _) =>
        {
            ShowDetails();
            if (!filling)
                Changed?.Invoke();
        };
        foreach (var c in new[] { way, seconds, size, shape })
            c.SelectedIndexChanged += (_, _) =>
            {
                if (filling)
                    return;
                ShowOutcome();
                Changed?.Invoke();
            };
        fast.CheckedChanged += (_, _) =>
        {
            if (filling)
                return;
            ShowOutcome();
            Changed?.Invoke();
        };
        count.ValueChanged += (_, _) => ShowOutcome();
        ShowDetails();
    }

    string T(string key, params object?[] args) => translate(key, args);

    static ComboBox List(string name, int width) => new() { Name = name, DropDownStyle = ComboBoxStyle.DropDownList, Width = width };

    static Label Caption() => new() { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 6, 3) };

    static FlowLayoutPanel Row(params Control[] cs)
    {
        var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0) };
        f.Controls.AddRange(cs);
        return f;
    }

    TC Bind<TC>(TC control, string key) where TC : Control
    {
        texts.Add((control, key));
        return control;
    }

    Control[] AddRow(string? key, Control c)
    {
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowCount = RowStyles.Count;
        Controls.Add(c, 1, RowCount - 1);
        if (key == null)
            return [c];
        var caption = Bind(Caption(), key);
        Controls.Add(caption, 0, RowCount - 1);
        return [caption, c];
    }

    sealed class Choice<TV>(TV value, Func<string> label)
    {
        public TV Value { get; } = value;
        public override string ToString() => label();
    }

    static TV Chosen<TV>(ComboBox c) => ((Choice<TV>)c.SelectedItem!).Value;

    static void Choose<TV>(ComboBox c, TV value) =>
        c.SelectedIndex = Math.Max(0, c.Items.Cast<Choice<TV>>().ToList().FindIndex(i => EqualityComparer<TV>.Default.Equals(i.Value, value)));

    // ---- values

    public void Load(VideoSettings v)
    {
        filling = true;
        prompt.Box.Text = v.Prompt;
        negative.Text = v.NegativePrompt;
        Choose(way, Videos.ParseWay(v.Way) ?? Videos.DefaultWay);
        Choose(seconds, v.Seconds);
        Choose(size, Videos.ParseSize(v.Size) ?? Videos.DefaultSize);
        Choose(shape, Videos.ParseShape(v.Shape) ?? VideoShape.Wide);
        count.Value = Math.Clamp(v.Count, 1, 100);
        seed.Text = v.Seed;
        fast.Checked = v.Fast;
        more.Checked = v.Details;
        pace = v.Pace;
        if (v.SourceImage.Length > 0 && File.Exists(v.SourceImage))
            Open(v.SourceImage, quiet: true);
        filling = false;
        ShowOutcome();
    }

    public void Keep(VideoSettings v)
    {
        v.Prompt = prompt.Box.Text;
        v.NegativePrompt = negative.Text;
        v.SourceImage = imagePath.Text;
        v.Way = Videos.Key(Chosen<VideoWay>(way));
        v.Seconds = Chosen<int>(seconds);
        v.Size = Videos.Key(Chosen<VideoSize>(size));
        v.Shape = Videos.Key(Chosen<VideoShape>(shape));
        v.Count = (int)count.Value;
        v.Seed = seed.Text.Trim();
        v.Fast = fast.Checked;
        v.Details = more.Checked;
    }

    /// <summary>The Wan files that were found in the model folder.</summary>
    public void SetFiles(ScanResult found)
    {
        scan = found;
        ShowOutcome();
    }

    /// <summary>How fast this PC was (VideoSettings.Pace).</summary>
    public void SetPace(double value)
    {
        pace = value;
        ShowOutcome();
    }

    public void ApplyTexts()
    {
        filling = true;
        foreach (var (c, key) in texts)
            c.Text = T(key);
        imagePath.PlaceholderText = T("videoImageNone");
        seed.PlaceholderText = T("seedRandom");
        tips.SetToolTip(fast, T("videoFastTip"));
        foreach (var c in new[] { way, seconds, size, shape })
        {
            var (items, at) = (c.Items.Cast<object>().ToArray(), c.SelectedIndex);
            c.Items.Clear();
            c.Items.AddRange(items);
            c.SelectedIndex = at;
        }
        filling = false;
        ShowOutcome();
    }

    public int Dragged => prompt.Dragged;

    /// <summary>Fits the boxes to the font and the long lines to the width of the tab.</summary>
    public void Fit(int width)
    {
        prompt.Fit();
        negative.Height = PromptBox.HeightOf(negative, WindowPlan.NegativeLines);
        outcome.MaximumSize = new Size(Math.Max(200, width - LogicalToDeviceUnits(230)), 0);
        missing.MaximumSize = new Size(Math.Max(200, width - LogicalToDeviceUnits(120)), 0);
    }

    void ShowDetails()
    {
        foreach (var c in details)
            c.Visible = more.Checked;
        Grew?.Invoke();
    }

    ImageSize Output() => imageSize == null
        ? Videos.Size(Chosen<VideoWay>(way), Chosen<VideoSize>(size), Chosen<VideoShape>(shape))
        : Videos.SizeFor(Chosen<VideoWay>(way), Chosen<VideoSize>(size), imageSize);

    /// <summary>Says what will come out and how long it takes, and which files are missing for it.</summary>
    void ShowOutcome()
    {
        if (filling || way.SelectedIndex < 0 || seconds.SelectedIndex < 0 || size.SelectedIndex < 0 || shape.SelectedIndex < 0)
            return;
        var w = Chosen<VideoWay>(way);
        // a video from an image has the shape of the image
        shape.Visible = shapeCaption.Visible = imageBytes == null;
        negative.Enabled = Videos.UsesNegative(w);
        negative.PlaceholderText = T(negative.Enabled ? "videoNegativeOwn" : "videoNegativeUnused");
        var made = Output();
        var frames = Videos.Frames(w, Chosen<int>(seconds));
        var time = VideoTime.Estimate(w, made, frames, Videos.Steps(w), fast.Checked) * pace * (int)count.Value;
        outcome.Text = T("videoOutcome", MinutesText(time), made, Videos.Fps(w));
        if (fast.Checked && Videos.Skipped(w, Videos.Steps(w)) == 0)
            outcome.Text += Environment.NewLine + T("videoFastNoSkip");
        var lacks = scan.Video.Needs(w, imageBytes != null).Where(f => f.Found == null).ToList();
        missing.Text = lacks.Count == 0 ? "" : T("videoMissing", string.Join(Environment.NewLine, lacks.Select(f => $"{ModelScanner.FolderFor(scan.Layout, f.Kind)}: {f.ExampleFile}")));
        missing.Visible = lacks.Count > 0;
        Grew?.Invoke();
    }

    /// <summary>"about 7 minutes": an estimate is not told in seconds.</summary>
    string MinutesText(TimeSpan t) => t.TotalMinutes < 60
        ? T("videoMinutes", Math.Max(1, (int)Math.Ceiling(t.TotalMinutes)))
        : T("videoHours", (t.TotalHours).ToString("0.0", CultureInfo.InvariantCulture));

    // ---- the image it starts from

    void Browse()
    {
        using var d = new OpenFileDialog { Filter = T("imageFilter") + "|*.png;*.jpg;*.jpeg;*.webp;*.bmp", Title = T("videoImage") };
        if (d.ShowDialog(FindForm()) != DialogResult.OK)
            return;
        Open(d.FileName, quiet: false);
        Changed?.Invoke();
    }

    internal void Open(string path, bool quiet)
    {
        try
        {
            // upright, as the edit tab does
            var (bytes, upright) = ExifOrientation.Upright(File.ReadAllBytes(path), ImageCodec.Turn);
            (imageBytes, imageSize) = (bytes, upright ?? throw new InvalidDataException());
            imagePath.Text = path;
            ShowPicture(bytes);
        }
        catch (Exception)
        {
            if (!quiet)
                BadImage?.Invoke(path);
        }
        ShowOutcome();
    }

    void Clear()
    {
        (imageBytes, imageSize) = (null, null);
        imagePath.Text = "";
        ShowPicture(null);
        ShowOutcome();
    }

    void ShowPicture(byte[]? bytes)
    {
        var old = picture.Image;
        try
        {
            picture.Image = bytes == null ? null : ImageCodec.Thumbnail(bytes, 192);
        }
        catch (Exception)
        {
            picture.Image = null; // GDI+ cannot read every WebP; sd-server can
        }
        old?.Dispose();
    }

    // ---- the request

    public GenerationRequest BuildRequest(Func<TextBox, long?> parseSeed)
    {
        var w = Chosen<VideoWay>(way);
        var set = scan.Video.Find(w, imageBytes != null) ?? throw new UserError(T("videoErrFiles"));
        var words = prompt.Box.Text.Trim();
        if (words.Length == 0)
            words = imageBytes != null ? Videos.ImagePrompt : throw new UserError(T("videoErrNoPrompt"));
        return Videos.Request(set, words, negative.Text.Trim(), Output(), Chosen<int>(seconds), imageBytes, imagePath.Text, parseSeed(seed), (int)count.Value, fast: fast.Checked);
    }
}
