using System.Diagnostics;
using System.Runtime.InteropServices;
using ArQ.UI.Core;

namespace ArQ.UI;

/// <summary>The window of a made video: it plays over and over until it is paused or closed. Windows plays it (Media
/// Foundation, mfplay.dll). Where that cannot, the first frame is shown, and the button opens the file in the app Windows has
/// for videos.</summary>
sealed class VideoPlayer : Form
{
    /// <summary>The words, already in the window's language.</summary>
    public sealed record Texts(string Title, string Prompt, string Info, string Play, string Pause, string Open, string Close, string CannotPlay);

    readonly GeneratedImage video;
    readonly Texts texts;
    // Windows draws the video into it
    readonly Panel screen = new() { Name = "videoScreen", Dock = DockStyle.Fill, BackColor = Color.Black };
    readonly PictureBox poster = new() { Name = "videoPoster", Dock = DockStyle.Fill, BackColor = Color.Black, SizeMode = PictureBoxSizeMode.Zoom, Visible = false };
    readonly Button play = new() { Name = "videoPlay", AutoSize = true };
    readonly Label note = new() { Name = "videoNote", AutoSize = true, ForeColor = Color.Firebrick, Visible = false, UseMnemonic = false };
    readonly Label prompt = new() { Name = "videoPrompt", AutoSize = true, UseMnemonic = false };
    readonly Label info = new() { Name = "videoInfo", AutoSize = true, ForeColor = SystemColors.GrayText, UseMnemonic = false };
    IPlayer? player;
    PlayerEvents? events;

    public VideoPlayer(GeneratedImage video, Texts texts)
    {
        (this.video, this.texts) = (video, texts);
        Name = "videoPlayer";
        Text = texts.Title;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;

        var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(8) };
        rows.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (var i = 0; i < 4; i++)
            rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var frame = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6) };
        frame.Controls.AddRange([poster, screen]);
        prompt.Text = texts.Prompt;
        info.Text = texts.Info;
        note.Text = texts.CannotPlay;
        play.Text = texts.Pause;
        var open = new Button { Name = "videoOpen", AutoSize = true, Text = texts.Open };
        var close = new Button { Name = "videoClose", AutoSize = true, Text = texts.Close };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
        buttons.Controls.AddRange([close, open, play]);
        rows.Controls.Add(frame, 0, 0);
        rows.Controls.Add(note, 0, 1);
        rows.Controls.Add(prompt, 0, 2);
        rows.Controls.Add(info, 0, 3);
        rows.Controls.Add(buttons, 0, 4);
        Controls.Add(rows);

        play.Click += (_, _) => Toggle();
        open.Click += (_, _) => OpenFile();
        close.Click += (_, _) => Close();
        CancelButton = close;
        screen.Click += (_, _) => Toggle();
        screen.Resize += (_, _) => player?.UpdateVideo();
        screen.Paint += (_, _) => player?.UpdateVideo();
        rows.SizeChanged += (_, _) => prompt.MaximumSize = note.MaximumSize = info.MaximumSize = new Size(Math.Max(100, rows.ClientSize.Width - rows.Padding.Horizontal - 6), 0);
        Shown += (_, _) => Start();
    }

    /// <summary>Whether it plays now, and whether Windows could play it at all (for the tests).</summary>
    internal bool Playing { get; private set; }

    internal bool CannotPlay => note.Visible;

    /// <summary>Why Windows cannot play it (an HRESULT), 0 when it can.</summary>
    internal int Failure { get; private set; }

    /// <summary>Opens over owner, as large as the video and never larger than most of the screen.</summary>
    public void ShowOver(Form owner)
    {
        var work = Screen.FromControl(owner).WorkingArea;
        var around = new Size(16, 150) * (owner.DeviceDpi / 96f);
        var most = new Size(work.Width * 9 / 10 - (int)around.Width, work.Height * 85 / 100 - (int)around.Height);
        var scale = Math.Min(1.0, Math.Min(most.Width / (double)video.Width, most.Height / (double)video.Height));
        ClientSize = new Size(Math.Max((int)(420 * owner.DeviceDpi / 96f), (int)(video.Width * scale) + (int)around.Width), (int)(video.Height * scale) + (int)around.Height);
        Show(owner);
    }

    void Start()
    {
        try
        {
            events = new PlayerEvents(Happened);
            Marshal.ThrowExceptionForHR(MFPCreateMediaPlayer(video.Path, true, 0, events, screen.Handle, out player));
            Playing = true;
        }
        catch (Exception e) when (e is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            Failure = e.HResult;
            ShowPoster();
        }
    }

    // on the thread of the window: mfplay sends its events there
    void Happened(int type, int result)
    {
        const int error = 10, ended = 11;
        if (IsDisposed || player == null)
            return;
        if (type == error || result < 0)
        {
            Failure = result;
            ShowPoster();
        }
        else if (type == ended)
            player.Play(); // from the beginning again
    }

    void ShowPoster()
    {
        Shut();
        Playing = false;
        play.Enabled = false;
        note.Visible = true;
        screen.Visible = false;
        poster.Visible = true;
        try
        {
            poster.Image ??= ImageCodec.Load(video.Png);
        }
        catch (ArgumentException)
        {
        }
    }

    void Toggle()
    {
        if (player == null)
            return;
        if (Playing)
            player.Pause();
        else
            player.Play();
        Playing = !Playing;
        play.Text = Playing ? texts.Pause : texts.Play;
    }

    void OpenFile()
    {
        try
        {
            if (Playing)
                Toggle();
            Process.Start(new ProcessStartInfo(video.Path) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            note.Text = e.Message;
            note.Visible = true;
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != Keys.Space)
            return base.ProcessCmdKey(ref msg, keyData);
        Toggle();
        return true;
    }

    void Shut()
    {
        var p = player;
        player = null;
        if (p == null)
            return;
        p.Shutdown();
        Marshal.FinalReleaseComObject(p);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Shut();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Shut();
            poster.Image?.Dispose();
        }
        base.Dispose(disposing);
    }

    // ---- mfplay.dll

    [DllImport("mfplay.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int MFPCreateMediaPlayer(string url, [MarshalAs(UnmanagedType.Bool)] bool start, int options, IPlayerEvents events, IntPtr window, out IPlayer player);

    /// <summary>IMFPMediaPlayer, in the order of mfplay.h. Only the named ones are called.</summary>
    [ComImport, Guid("A714590A-58AF-430a-85BF-44F5EC838D85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPlayer
    {
        [PreserveSig] int Play();
        [PreserveSig] int Pause();
        [PreserveSig] int Stop();
        [PreserveSig] int FrameStep();
        void SetPosition();
        void GetPosition();
        void GetDuration();
        void SetRate();
        void GetRate();
        void GetSupportedRates();
        void GetState();
        void CreateMediaItemFromURL();
        void CreateMediaItemFromObject();
        void SetMediaItem();
        void ClearMediaItem();
        void GetMediaItem();
        void GetVolume();
        void SetVolume();
        void GetBalance();
        void SetBalance();
        void GetMute();
        void SetMute();
        void GetNativeVideoSize();
        void GetIdealVideoSize();
        void SetVideoSourceRect();
        void GetVideoSourceRect();
        void SetAspectRatioMode();
        void GetAspectRatioMode();
        void GetVideoWindow();
        [PreserveSig] int UpdateVideo();
        void SetBorderColor();
        void GetBorderColor();
        void InsertEffect();
        void RemoveEffect();
        void RemoveAllEffects();
        [PreserveSig] int Shutdown();
    }

    [ComImport, Guid("766C8FFB-5FDB-4fea-A28D-B912996F51BD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPlayerEvents
    {
        [PreserveSig] void OnMediaPlayerEvent(IntPtr header);
    }

    [ComVisible(true)]
    sealed class PlayerEvents(Action<int, int> happened) : IPlayerEvents
    {
        // MFP_EVENT_HEADER begins with the type and the HRESULT
        public void OnMediaPlayerEvent(IntPtr header) => happened(Marshal.ReadInt32(header), Marshal.ReadInt32(header, 4));
    }
}
