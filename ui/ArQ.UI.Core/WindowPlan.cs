using System.Drawing;

namespace ArQ.UI.Core;

/// <summary>How large the main window opens, and how high the boxes in it are. The window (ArQ.UI.MainForm) measures its
/// rows and does what this says. Everything is in device pixels; the constants are logical (the window scales them with
/// the DPI).</summary>
public static class WindowPlan
{
    /// <summary>The lines of a prompt box before it is dragged higher, and the least it can be dragged back to.</summary>
    public const int PromptLines = 5;

    /// <summary>The lines of a negative prompt box.</summary>
    public const int NegativeLines = 3;

    /// <summary>The rows a LoRA list shows whole, below its header. With more it scrolls.</summary>
    public const int LoraRows = 3;

    /// <summary>The width the window opens with: the rows at the left and the made images at the right.</summary>
    public const int Width = RowsWidth + ColumnWidth;

    public const int RowsWidth = 950;

    /// <summary>The column of the made images when the window opens. It gets wider with the window, up to MostColumn.</summary>
    public const int ColumnWidth = 250;
    public const int LeastColumn = 200;
    public const int MostColumn = 360;

    /// <summary>The narrowest window: the rows are not cut yet, in either language.</summary>
    public const int LeastWidth = 1060;
    public const int LeastHeight = 600;

    /// <summary>The height of a text box that shows this many lines whole. oneLine is the height of a box of one line
    /// (its line, the border and the space around the text).</summary>
    public static int BoxHeight(int lines, int lineHeight, int oneLine) => oneLine + (lines - 1) * lineHeight;

    /// <summary>How much higher than its least height a box is after its lower edge was dragged by dy (up: negative).</summary>
    public static int Dragged(int extraAtStart, int dy) => Math.Max(0, extraAtStart + dy);

    /// <summary>The height of a list that shows LoraRows rows whole below its header.</summary>
    public static int ListHeight(int header, int row, int border) => header + LoraRows * row + border;

    /// <summary>One page of the tabs: the height it needs now, and how much of that comes from a prompt box dragged higher.</summary>
    public readonly record struct Page(int Need, int Dragged);

    /// <summary>The height all pages fit in, and how much of it is there only because a prompt box was dragged higher.</summary>
    public static (int Height, int Dragged) Tabs(IReadOnlyCollection<Page> pages)
    {
        var height = pages.Max(p => p.Need);
        return (height, height - pages.Max(p => p.Need - p.Dragged));
    }

    /// <summary>The width of the column of the made images: its share of the window.</summary>
    public static int Column(int clientWidth, int least, int most) => Math.Clamp(clientWidth * ColumnWidth / Width, least, most);

    /// <summary>Whether the rows stand closer together: when they do not fit the height with their usual spaces.</summary>
    public static bool IsTight(int clientHeight, int need) => clientHeight < need;

    /// <summary>The inside of the window when it opens. room is the largest inside that keeps the whole window in the
    /// working area, need the height of the rows with their usual spaces and spare a little more, for a line that comes
    /// later. When the rows do not fit, the window takes all the room.</summary>
    public static Size Open(Size room, int width, int need, int spare) =>
        room.Height >= need ? new Size(Math.Min(width, room.Width), Math.Min(need + spare, room.Height)) : room;

    /// <summary>The window in the middle of the working area.</summary>
    public static Rectangle Centre(Size window, Rectangle work) =>
        Inside(new Rectangle(work.X + (work.Width - window.Width) / 2, work.Y + (work.Height - window.Height) / 2, window.Width, window.Height), work);

    /// <summary>The window moved as little as it takes to be inside the working area (its upper left corner always is).</summary>
    public static Rectangle Inside(Rectangle window, Rectangle work) => window with
    {
        X = Math.Max(work.Left, Math.Min(window.X, work.Right - window.Width)),
        Y = Math.Max(work.Top, Math.Min(window.Y, work.Bottom - window.Height)),
    };
}
