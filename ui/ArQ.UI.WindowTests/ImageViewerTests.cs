using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using ArQ.UI.Core;

namespace ArQ.UI.WindowTests;

/// <summary>Closing the image window in every way: both of its windows go, the clean-up runs once and the main window
/// stays. (Closing it used to overflow the stack, which ends the whole test run.) And going to the images before and
/// after with the round arrows and the left and right keys.</summary>
public class ImageViewerTests
{
    [Theory]
    [InlineData("close button")]
    [InlineData("open button")]
    [InlineData("focus lost")]
    [InlineData("close window")]
    [InlineData("ground closed")]
    [InlineData("main window closed")]
    public void EveryWayOfClosingCleansUpOnce(string way) => OnWindowThread(() =>
    {
        using var main = new Form { ShowInTaskbar = false };
        main.Show();
        for (var round = 0; round < 3 && !main.IsDisposed; round++)
        {
            var (viewer, ground) = Open(main);
            int viewerGone = 0, groundGone = 0;
            viewer.Disposed += (_, _) => viewerGone++;
            ground.Disposed += (_, _) => groundGone++;
            // also after going to another image, with an arrow shown
            if (round > 0)
            {
                PressKey(viewer, Keys.Right);
                Mouse(viewer, 0.01);
                Assert.True(Arrow(viewer, -1).Visible);
            }

            switch (way)
            {
                case "close button":
                    Press((Button)viewer.Controls.Find("viewerClose", true).Single());
                    break;
                case "open button":
                    // the file is missing: nothing is opened, the window closes all the same
                    Press((Button)viewer.Controls.Find("viewerOpen", true).Single());
                    break;
                case "focus lost":
                    Raise(viewer, "OnDeactivate");
                    break;
                case "close window":
                    viewer.Close();
                    break;
                case "ground closed":
                    ground.Close();
                    break;
                case "main window closed":
                    main.Close();
                    break;
            }
            Application.DoEvents();

            Assert.True(viewer.IsDisposed);
            Assert.True(ground.IsDisposed);
            Assert.Equal(1, viewerGone);
            Assert.Equal(1, groundGone);
            Assert.Equal(way == "main window closed", main.IsDisposed);
            Assert.Equal(way != "main window closed", main.Visible);
        }
    });

    [Fact]
    public void SwitchingTheViewKeepsTheWindowOpen() => OnWindowThread(() =>
    {
        using var main = new Form { ShowInTaskbar = false };
        main.Show();
        var (viewer, _) = Open(main);
        var picked = new List<CompareMode>();
        viewer.CompareChanged += picked.Add;
        foreach (var mode in new[] { CompareMode.Slide, CompareMode.Single, CompareMode.SideBySide })
        {
            ((RadioButton)viewer.Controls.Find(CompareView.ButtonName(mode), true).Single()).Checked = true;
            Application.DoEvents();
            Assert.All(CompareView.Parts(mode, hasSource: true).Where(n => n.StartsWith("viewer", StringComparison.Ordinal)),
                n => Assert.Single(viewer.Controls.Find(n, true)));
        }
        Assert.Equal([CompareMode.Slide, CompareMode.Single, CompareMode.SideBySide], picked);
        Assert.False(viewer.IsDisposed);
        viewer.Close();
        Assert.True(viewer.IsDisposed);
    });

    [Fact]
    public void ArrowsComeUpOnlyNearASideWithAnImageThatWay() => OnWindowThread(() =>
    {
        using var main = new Form { ShowInTaskbar = false };
        main.Show();
        var (viewer, _) = Open(main, [Edit("a"), T2I("b"), Edit("c")]);
        void Check(bool left, bool right)
        {
            Mouse(viewer, 0.01);
            Assert.Equal((left, false), (Arrow(viewer, -1).Visible, Arrow(viewer, 1).Visible));
            Mouse(viewer, 0.5);
            Assert.Equal((false, false), (Arrow(viewer, -1).Visible, Arrow(viewer, 1).Visible));
            Mouse(viewer, 0.99);
            Assert.Equal((false, right), (Arrow(viewer, -1).Visible, Arrow(viewer, 1).Visible));
            Mouse(viewer, 1.5);
            Assert.Equal((false, false), (Arrow(viewer, -1).Visible, Arrow(viewer, 1).Visible));
        }

        Check(left: false, right: true);
        PressKey(viewer, Keys.Right);
        Check(left: true, right: true);
        PressKey(viewer, Keys.Right);
        Check(left: true, right: false);

        // pressing an arrow goes there; at the end it goes away under the mouse
        Mouse(viewer, 0.01);
        Raise(Arrow(viewer, -1), "OnClick");
        Assert.Equal("b.png", Shown(viewer));
        Assert.True(Arrow(viewer, -1).Visible);
        Raise(Arrow(viewer, -1), "OnClick");
        Assert.Equal("a.png", Shown(viewer));
        Assert.False(Arrow(viewer, -1).Visible);
        Raise(Arrow(viewer, -1), "OnClick");
        Assert.Equal("a.png", Shown(viewer));

        // the timer does the same without being asked
        viewer.Pointer = () => At(viewer, 0.99);
        Wait(() => Arrow(viewer, 1).Visible);
        viewer.Pointer = () => At(viewer, 0.5);
        Wait(() => !Arrow(viewer, 1).Visible);
        viewer.Close();
    });

    [Fact]
    public void OneImageAloneHasNowhereToGo() => OnWindowThread(() =>
    {
        using var main = new Form { ShowInTaskbar = false };
        main.Show();
        var (viewer, _) = Open(main, [Edit("a")]);
        foreach (var x in new[] { 0.01, 0.99 })
        {
            Mouse(viewer, x);
            Assert.False(Arrow(viewer, -1).Visible || Arrow(viewer, 1).Visible);
        }
        foreach (var key in new[] { Keys.Left, Keys.Right })
            PressKey(viewer, key);
        Assert.Equal("a.png", Shown(viewer));
        Assert.False(viewer.IsDisposed);
        viewer.Close();
    });

    /// <summary>The keys go to the next image and never change the way to compare, also right after its button was
    /// pressed (it has the focus then); the words, the source and the file to open are the new image's.</summary>
    [Theory]
    [InlineData(CompareMode.Single)]
    [InlineData(CompareMode.SideBySide)]
    [InlineData(CompareMode.Slide)]
    public void KeysGoOnAndKeepTheWayToCompare(CompareMode mode) => OnWindowThread(() =>
    {
        using var main = new Form { ShowInTaskbar = false };
        main.Show();
        var (viewer, _) = Open(main, [Edit("a"), T2I("b"), Edit("c"), Edit("d")]);
        var button = (RadioButton)viewer.Controls.Find(CompareView.ButtonName(mode), true).Single();
        Raise(button, "OnClick");
        Application.DoEvents();
        Assert.True(button.Checked);
        var picked = 0;
        viewer.CompareChanged += _ => picked++;

        foreach (var (key, name) in new[]
            { (Keys.Right, "b"), (Keys.Right, "c"), (Keys.Right, "d"), (Keys.Right, "d"), (Keys.Left, "c"), (Keys.Left, "b"), (Keys.Left, "a"), (Keys.Left, "a") })
        {
            // as when the button has the focus: the key message goes to it
            PressKey(viewer, key, button.Visible ? button : null);
            Assert.Equal(name + ".png", Shown(viewer));
            Assert.Equal("prompt " + name, viewer.Controls.Find("viewerPrompt", true).Single().Text);
            Assert.Equal("info " + name, viewer.Controls.Find("viewerInfo", true).Single().Text);
            Assert.EndsWith(name + ".png", viewer.Controls.Find("viewerResultCaption", true).Single().Text);
            var parts = CompareView.Parts(mode, hasSource: name != "b");
            foreach (var part in new[] { "viewerSourceCaption", "viewerSource", "viewerResult", "viewerSlider" })
                Assert.Equal(parts.Contains(part) ? 1 : 0, viewer.Controls.Find(part, true).Length);
            Assert.Equal(name != "b", viewer.Controls.Find("viewerCompare", true).Single().Visible);
            if (parts.Contains("viewerSourceCaption"))
                Assert.EndsWith("source-" + name + ".png", viewer.Controls.Find("viewerSourceCaption", true).Single().Text);
            Assert.True(button.Checked);
        }
        Assert.Equal(0, picked);
        viewer.Close();
    });

    [Fact]
    public void ImagesAddedAndDroppedWhileOpenCount() => OnWindowThread(() =>
    {
        using var main = new Form { ShowInTaskbar = false };
        main.Show();
        var images = new List<GeneratedImage> { Edit("a") };
        var (viewer, _) = Open(main, images);
        Mouse(viewer, 0.99);
        Assert.False(Arrow(viewer, 1).Visible);
        // made while the mouse rests at the side: the arrow comes up by itself
        images.Add(Edit("b"));
        Wait(() => Arrow(viewer, 1).Visible);
        // the shown one is dropped as the oldest
        images.RemoveAt(0);
        Mouse(viewer, 0.01);
        Assert.False(Arrow(viewer, -1).Visible);
        PressKey(viewer, Keys.Left);
        Assert.Equal("a.png", Shown(viewer));
        PressKey(viewer, Keys.Right);
        Assert.Equal("b.png", Shown(viewer));
        // nothing left before it, and nothing at all
        PressKey(viewer, Keys.Left);
        Assert.Equal("b.png", Shown(viewer));
        images.Clear();
        PressKey(viewer, Keys.Left);
        PressKey(viewer, Keys.Right);
        Assert.Equal("b.png", Shown(viewer));
        viewer.Close();
    });

    [Fact]
    public void DividerGoesToBothEndsWithNoArrowInTheWay() => OnWindowThread(() =>
    {
        using var main = new Form { ShowInTaskbar = false };
        main.Show();
        // wide pictures fill the frame from side to side
        var (viewer, _) = Open(main, [Edit("a", 640, 200), Edit("b", 640, 200), Edit("c", 640, 200)], CompareMode.Slide);
        PressKey(viewer, Keys.Right);
        var slider = viewer.Controls.Find("viewerSlider", true).Single();
        double Split() => (double)slider.GetType().GetProperty("Split")!.GetValue(slider)!;
        var y = slider.Height / 2;
        SendMessage(slider.Handle, 0x0201, 1, Pack(slider.Width / 2, y));
        foreach (var (x, end) in new[] { (0, 0.0), (slider.Width, 1.0) })
        {
            SendMessage(slider.Handle, 0x0200, 1, Pack(x, y));
            Assert.Equal(end, Split(), 2);
            // no arrow during the drag
            Mouse(viewer, end == 0 ? 0.01 : 0.99);
            Assert.False(Arrow(viewer, -1).Visible || Arrow(viewer, 1).Visible);
        }
        SendMessage(slider.Handle, 0x0202, 0, Pack(slider.Width, y));
        // after it the arrows are back, beside the slider and not over it
        foreach (var step in new[] { -1, 1 })
        {
            Mouse(viewer, step < 0 ? 0.01 : 0.99);
            var arrow = Arrow(viewer, step);
            Assert.True(arrow.Visible);
            Assert.False(arrow.Bounds.IntersectsWith(viewer.RectangleToClient(slider.RectangleToScreen(slider.ClientRectangle))));
            Assert.True(viewer.ClientRectangle.Contains(arrow.Bounds));
        }
        viewer.Close();
    });

    /// <summary>Hundreds of steps keep no picture, control or handle of the images left behind.</summary>
    [Fact]
    public void GoingOnAndOnKeepsNothing() => OnWindowThread(() =>
    {
        using var main = new Form { ShowInTaskbar = false };
        main.Show();
        var (viewer, _) = Open(main, [Edit("a", 1024, 1024), Edit("b", 1024, 1024), T2I("c")], CompareMode.Slide);
        var old = new List<WeakReference>();
        long memory = 0;
        int gdi = 0, user = 0;
        for (var i = 0; i < 150; i++)
        {
            var before = (Image)Field(viewer, "resultImage")!;
            Remember(old, viewer);
            PressKey(viewer, i % 4 < 2 ? Keys.Right : Keys.Left);
            Assert.Throws<ArgumentException>(() => before.Width);
            if (i is 29 or 149)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                using var self = System.Diagnostics.Process.GetCurrentProcess();
                if (i == 29)
                    (memory, gdi, user) = (self.PrivateMemorySize64, GetGuiResources(self.Handle, 0), GetGuiResources(self.Handle, 1));
                else
                {
                    Assert.InRange(self.PrivateMemorySize64, 0, memory + 40L * 1024 * 1024);
                    Assert.InRange(GetGuiResources(self.Handle, 0), 0, gdi + 20);
                    Assert.InRange(GetGuiResources(self.Handle, 1), 0, user + 20);
                }
            }
        }
        // the last few may still be held by the message loop
        Assert.InRange(old.Count(w => w.IsAlive), 0, 4);
        viewer.Close();
    });

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void Remember(List<WeakReference> old, ImageViewer viewer) => old.Add(new WeakReference(Field(viewer, "pictures")));

    static object? Field(ImageViewer viewer, string name) =>
        typeof(ImageViewer).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(viewer);

    static string Shown(ImageViewer viewer) => Path.GetFileName(((GeneratedImage)Field(viewer, "image")!).Path);

    static Control Arrow(ImageViewer viewer, int step) =>
        viewer.Controls.Find(step < 0 ? "viewerPrevious" : "viewerNext", true).Single();

    /// <summary>A place on the screen: across the window as a share of its width, half-way down.</summary>
    static Point At(ImageViewer viewer, double across) =>
        viewer.PointToScreen(new Point((int)(viewer.ClientSize.Width * across), viewer.ClientSize.Height / 2));

    /// <summary>Puts the mouse there, as far as the window knows, and has it look.</summary>
    static void Mouse(ImageViewer viewer, double across)
    {
        viewer.Pointer = () => At(viewer, across);
        typeof(ImageViewer).GetMethod("UpdateArrows", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(viewer, null);
    }

    static void Wait(Func<bool> done)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(watch.ElapsedMilliseconds < 5000, "timed out");
            Thread.Sleep(10);
            Application.DoEvents();
        }
    }

    /// <summary>A key through the message loop, to the control that has the focus (given, as a test window may have none).</summary>
    static void PressKey(ImageViewer viewer, Keys key, Control? focused = null)
    {
        var to = focused ?? viewer.Controls.Find("viewerOpen", true).Single();
        PostMessage(to.Handle, 0x0100, (nint)key, 1);
        PostMessage(to.Handle, 0x0101, (nint)key, unchecked((nint)0xC0000001));
        Application.DoEvents();
    }

    static nint Pack(int x, int y) => (y << 16) | (x & 0xFFFF);

    static GeneratedImage Edit(string name, int width = 64, int height = 48) => T2I(name, width, height) with
    {
        Mode = Mode.Edit, SourcePath = "source-" + name + ".png", SourceImage = Png(height, width),
    };

    static GeneratedImage T2I(string name, int width = 64, int height = 48) =>
        new(Path.Combine(Path.GetTempPath(), "arqui-missing", name + ".png"), 1, width, height, 8, Png(width, height)) { Prompt = name };

    // the same owners as ImageViewer.ShowOver; Form.Show(owner) itself needs a desktop somebody is logged on to
    static (ImageViewer Viewer, Form Ground) Open(Form main, List<GeneratedImage>? images = null, CompareMode mode = CompareMode.SideBySide)
    {
        images ??= [Edit("a"), Edit("b")];
        var modes = CompareView.Modes.ToDictionary(m => m, m => m.ToString());
        var texts = new ImageViewer.Texts("title", "source", "result", i => "prompt " + i.Prompt, i => "info " + i.Prompt,
            "open", "close", "no image", "compare", modes, "hint", "previous", "next");
        var viewer = new ImageViewer(images[0], () => images, texts, mode) { Pointer = () => new Point(-9999, -9999) };
        var ground = (Form)typeof(ImageViewer).GetField("backdrop", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(viewer)!;
        ground.Owner = main;
        ground.Visible = true;
        viewer.Owner = ground;
        viewer.Visible = true;
        viewer.Size = ground.Size = new Size(900, 700);
        Assert.True(viewer.Visible);
        return (viewer, ground);
    }

    static byte[] Png(int width, int height)
    {
        using var bmp = new Bitmap(width, height);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    // the mouse messages of a real click: the button clicks in the middle of its mouse-up and goes on after it (system
    // buttons only: WinForms' own controls ask Windows which window is under the mouse, which needs a desktop; Raise their
    // OnClick)
    static void Press(Button button)
    {
        SendMessage(button.Handle, 0x0201, 1, 0x00050005);
        SendMessage(button.Handle, 0x0202, 0, 0x00050005);
    }

    [DllImport("user32", EntryPoint = "SendMessageW")]
    static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    [DllImport("user32", EntryPoint = "PostMessageW")]
    static extern bool PostMessage(nint window, int message, nint wParam, nint lParam);

    [DllImport("user32")]
    static extern int GetGuiResources(nint process, int kind);

    static void Raise(Control control, string method) =>
        control.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance, [typeof(EventArgs)])!.Invoke(control, [EventArgs.Empty]);

    /// <summary>Windows want a single-threaded apartment; an assertion that fails there fails the test.</summary>
    internal static void OnWindowThread(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            // an error inside a window procedure fails the test too (no dialog)
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, threadScope: true);
            try
            {
                test();
            }
            catch (Exception e)
            {
                error = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
    }
}
