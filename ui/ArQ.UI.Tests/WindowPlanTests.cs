using System.Drawing;
using ArQ.UI.Core;

namespace ArQ.UI.Tests;

public class WindowPlanTests
{
    static readonly Rectangle Work = new(0, 0, 1920, 1032);

    [Fact]
    public void ABoxHasWholeLines()
    {
        // a line of 15 in a box of 23: the border and the space take 8
        Assert.Equal(5 * 15 + 8, WindowPlan.BoxHeight(WindowPlan.PromptLines, 15, 23));
        Assert.Equal(3 * 15 + 8, WindowPlan.BoxHeight(WindowPlan.NegativeLines, 15, 23));
        Assert.Equal(23, WindowPlan.BoxHeight(1, 15, 23));
    }

    [Fact]
    public void TheListHasThreeWholeRows()
    {
        Assert.Equal(3, WindowPlan.LoraRows);
        Assert.Equal(24 + 3 * 19 + 4, WindowPlan.ListHeight(24, 19, 4));
    }

    [Theory]
    [InlineData(0, 40, 40)]
    [InlineData(40, 25, 65)]
    [InlineData(40, -25, 15)]
    [InlineData(40, -41, 0)]
    [InlineData(0, -500, 0)]
    public void ABoxIsNeverDraggedUnderItsLines(int before, int dy, int after) => Assert.Equal(after, WindowPlan.Dragged(before, dy));

    [Fact]
    public void TheTabsTakeTheHighestPage()
    {
        Assert.Equal((430, 0), WindowPlan.Tabs([new(400, 0), new(430, 0), new(200, 0)]));
        // dragged by 100, but only 70 of it make the tabs higher
        Assert.Equal((500, 70), WindowPlan.Tabs([new(500, 100), new(430, 0), new(200, 0)]));
        // dragged, but the other page is still the highest
        Assert.Equal((430, 0), WindowPlan.Tabs([new(420, 20), new(430, 0), new(200, 0)]));
        Assert.Equal((530, 100), WindowPlan.Tabs([new(500, 100), new(530, 100), new(200, 0)]));
    }

    [Fact]
    public void TheColumnGrowsWithTheWindow()
    {
        int At(int width) => WindowPlan.Column(width, WindowPlan.LeastColumn, WindowPlan.MostColumn);
        Assert.Equal(WindowPlan.ColumnWidth, At(WindowPlan.Width));
        Assert.InRange(At(WindowPlan.LeastWidth), WindowPlan.LeastColumn, WindowPlan.ColumnWidth - 1);
        Assert.Equal(WindowPlan.LeastColumn, At(500));
        Assert.Equal(WindowPlan.MostColumn, At(3840));
        // the rows never lose width when the window gets wider
        for (var width = WindowPlan.LeastWidth; width < 4000; width++)
            Assert.True(width + 1 - At(width + 1) >= width - At(width));
    }

    [Fact]
    public void TheWindowOpensAsHighAsItsRows() =>
        Assert.Equal(new Size(1200, 790), WindowPlan.Open(new Size(1904, 993), 1200, 760, 30));

    [Theory]
    [InlineData(993, 970, 993)] // no room for all of the spare
    [InlineData(993, 993, 993)]
    [InlineData(993, 1100, 993)]
    public void TheWindowIsNeverHigherThanItsRoom(int room, int need, int height) =>
        Assert.Equal(height, WindowPlan.Open(new Size(1904, room), 1200, need, 30).Height);

    [Fact]
    public void RowsThatDoNotFitGetAllTheRoom()
    {
        Assert.Equal(new Size(1350, 689), WindowPlan.Open(new Size(1350, 689), 1200, 760, 30));
        Assert.Equal(new Size(1008, 900), WindowPlan.Open(new Size(1008, 900), 1200, 870, 30));
    }

    [Fact]
    public void TheRowsStandCloseOnlyWhenTheyDoNotFit()
    {
        Assert.False(WindowPlan.IsTight(760, 760));
        Assert.True(WindowPlan.IsTight(759, 760));
    }

    [Fact]
    public void TheWindowOpensInTheMiddle()
    {
        Assert.Equal(new Rectangle(352, 101, 1216, 830), WindowPlan.Centre(new Size(1216, 830), Work));
        // the taskbar at the left or the top, or a screen left of the main one
        Assert.Equal(new Rectangle(-1868, 51, 1216, 830), WindowPlan.Centre(new Size(1216, 830), new Rectangle(-2220, -50, 1920, 1032)));
    }

    [Theory]
    [InlineData(100, 50, 100, 50)]
    [InlineData(900, 300, 704, 202)]
    [InlineData(-30, -30, 0, 0)]
    public void TheWindowIsMovedInsideTheScreen(int x, int y, int toX, int toY) =>
        Assert.Equal(new Rectangle(toX, toY, 1216, 830), WindowPlan.Inside(new Rectangle(x, y, 1216, 830), Work));

    [Fact]
    public void AWindowLargerThanTheScreenKeepsItsUpperLeftCorner() =>
        Assert.Equal(new Point(0, 0), WindowPlan.Inside(new Rectangle(-20, 40, 2000, 1100), Work).Location);
}
