using ArQ.UI.Core;

namespace ArQ.UI;

/// <summary>A prompt box of five lines. Its lower edge can be dragged down to make it higher, and up again.</summary>
sealed class PromptBox : Panel
{
    readonly Panel edge = new() { Dock = DockStyle.Bottom, Height = 7, Cursor = Cursors.SizeNS };
    // in logical pixels, so it stays right when the window goes to a screen with another DPI
    double extra;
    (int MouseY, int Extra)? drag;

    public TextBox Box { get; } = new() { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };

    /// <summary>How much higher than five lines it is now.</summary>
    public int Dragged => (int)Math.Round(extra * DeviceDpi / 96);

    /// <summary>The height changed by dragging.</summary>
    public event Action? HeightDragged;

    public PromptBox(string name)
    {
        Box.Name = name;
        edge.Name = name + "Edge";
        Anchor = AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(Box);
        Controls.Add(edge);
        edge.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                drag = (edge.PointToScreen(e.Location).Y, Dragged);
        };
        edge.MouseMove += (_, e) =>
        {
            if (drag is not { } d)
                return;
            // the edge moves under the mouse, so the mouse is followed on the screen
            var now = WindowPlan.Dragged(d.Extra, edge.PointToScreen(e.Location).Y - d.MouseY);
            if (now == Dragged)
                return;
            extra = now * 96.0 / DeviceDpi;
            Fit();
            HeightDragged?.Invoke();
        };
        edge.MouseUp += (_, _) => drag = null;
        edge.MouseCaptureChanged += (_, _) => drag = null;
        edge.Paint += (_, e) =>
        {
            var line = new Size(LogicalToDeviceUnits(36), Math.Max(1, LogicalToDeviceUnits(2)));
            e.Graphics.FillRectangle(SystemBrushes.ControlDark, (edge.Width - line.Width) / 2, (edge.Height - line.Height) / 2, line.Width, line.Height);
        };
        edge.Resize += (_, _) => edge.Invalidate();
    }

    /// <summary>Takes the height for the font it has now.</summary>
    public void Fit()
    {
        edge.Height = LogicalToDeviceUnits(7);
        Height = HeightOf(Box, WindowPlan.PromptLines) + edge.Height + Dragged;
    }

    /// <summary>The height of a text box that shows this many lines whole. Windows draws a line up to a pixel higher than
    /// Font.Height at some DPIs, so the line is measured.</summary>
    public static int HeightOf(TextBox box, int lines)
    {
        var line = Math.Max(box.Font.Height, TextRenderer.MeasureText("Ag", box.Font).Height);
        return WindowPlan.BoxHeight(lines, line, box.PreferredHeight - box.Font.Height + line);
    }
}
