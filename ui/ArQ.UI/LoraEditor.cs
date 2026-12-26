using System.Globalization;
using System.Runtime.InteropServices;
using ArQ.UI.Core;

namespace ArQ.UI;

/// <summary>The LoRA list of a tab: pick one from the LoRA folder, add it with a weight, change the weight, remove it.</summary>
public sealed class LoraEditor : UserControl
{
    readonly ListView list = new() { View = View.Details, FullRowSelect = true, HideSelection = false, Dock = DockStyle.Top, MultiSelect = false };
    readonly ColumnHeader colName = new();
    readonly ColumnHeader colWeight = new() { TextAlign = HorizontalAlignment.Right };
    readonly ComboBox pick = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    readonly NumericUpDown weight = new() { DecimalPlaces = 2, Increment = 0.05m, Minimum = -2m, Maximum = 2m, Value = 1m, Width = 70 };
    readonly Button add = new() { AutoSize = true };
    readonly Button remove = new() { AutoSize = true };
    readonly Label weightLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(8, 6, 2, 0) };
    readonly FlowLayoutPanel row = new() { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
    bool syncing;

    public event Action? Changed;

    /// <summary>The list is there, so its rows can be measured.</summary>
    public event Action? ListReady;

    public LoraEditor()
    {
        list.Columns.AddRange([colName, colWeight]);
        list.Name = "loraList";
        pick.Name = "loraPick";
        weight.Name = "loraWeight";
        add.Name = "loraAdd";
        remove.Name = "loraRemove";
        row.Controls.AddRange([pick, weightLabel, weight, add, remove]);
        Controls.Add(row);
        Controls.Add(list);
        list.BringToFront();
        list.HandleCreated += (_, _) => ListReady?.Invoke();
        list.SizeChanged += (_, _) => FitColumns();
        add.Click += (_, _) => AddPicked();
        remove.Click += (_, _) =>
        {
            foreach (ListViewItem it in list.SelectedItems)
                list.Items.Remove(it);
            Changed?.Invoke();
        };
        list.SelectedIndexChanged += (_, _) =>
        {
            if (list.SelectedItems.Count == 0)
                return;
            syncing = true;
            weight.Value = Math.Clamp((decimal)(double)list.SelectedItems[0].Tag!, weight.Minimum, weight.Maximum);
            syncing = false;
        };
        weight.ValueChanged += (_, _) =>
        {
            if (syncing || list.SelectedItems.Count == 0)
                return;
            var it = list.SelectedItems[0];
            it.Tag = (double)weight.Value;
            it.SubItems[1].Text = ((double)weight.Value).ToString("0.00", CultureInfo.InvariantCulture);
            Changed?.Invoke();
        };
    }

    const int LvmGetHeader = 0x101F;

    [StructLayout(LayoutKind.Sequential)]
    struct Box
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32", EntryPoint = "SendMessageW")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);

    [DllImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetWindowRect(IntPtr window, out Box box);

    /// <summary>The heights of the header and of a row as Windows draws them; null while the list is not there yet
    /// (a tab that has not been opened).</summary>
    public (int Header, int Row)? Measure()
    {
        if (!list.IsHandleCreated || !GetWindowRect(SendMessage(list.Handle, LvmGetHeader, 0, 0), out var header))
            return null;
        // an empty list has no row to measure
        var sample = list.Items.Count == 0 ? list.Items.Add("") : null;
        var height = list.GetItemRect(0).Height;
        sample?.Remove();
        return (header.Bottom - header.Top, height);
    }

    /// <summary>A little more than Measure would give.</summary>
    public (int Header, int Row) Guess() => (Font.Height + LogicalToDeviceUnits(10), Font.Height + LogicalToDeviceUnits(4));

    /// <summary>Takes the height of the line with the buttons and of a list that shows its rows whole.</summary>
    public void Fit((int Header, int Row) heights)
    {
        list.Height = WindowPlan.ListHeight(heights.Header, heights.Row, 2 * SystemInformation.Border3DSize.Height);
        Height = row.GetPreferredSize(Size.Empty).Height + list.Height;
        FitColumns();
    }

    /// <summary>The names take the width. The scroll bar has its place from the start, so the list never scrolls sideways.</summary>
    void FitColumns()
    {
        colWeight.Width = LogicalToDeviceUnits(70);
        colName.Width = Math.Max(LogicalToDeviceUnits(100), list.Width - colWeight.Width - SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi)
            - 2 * SystemInformation.Border3DSize.Width);
    }

    public void SetTexts(string name, string weightText, string addText, string removeText)
    {
        colName.Text = name;
        colWeight.Text = weightText;
        weightLabel.Text = weightText;
        add.Text = addText;
        remove.Text = removeText;
    }

    /// <summary>The LoRAs that can be added (the Qwen ones in the LoRA folder).</summary>
    public void SetAvailable(IEnumerable<string> names)
    {
        var keep = pick.SelectedItem as string;
        pick.Items.Clear();
        foreach (var n in names)
            pick.Items.Add(n);
        if (keep != null && pick.Items.Contains(keep))
            pick.SelectedItem = keep;
        else if (pick.Items.Count > 0)
            pick.SelectedIndex = 0;
        add.Enabled = pick.Items.Count > 0;
    }

    void AddPicked()
    {
        if (pick.SelectedItem is not string name)
            return;
        foreach (ListViewItem it in list.Items)
            if (it.Text == name)
                return;
        Add(new LoraChoice(name, (double)weight.Value));
        Changed?.Invoke();
    }

    void Add(LoraChoice l)
    {
        var it = new ListViewItem([l.Name, l.Weight.ToString("0.00", CultureInfo.InvariantCulture)]) { Tag = l.Weight };
        list.Items.Add(it);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public List<LoraChoice> Value
    {
        get => list.Items.Cast<ListViewItem>().Select(i => new LoraChoice(i.Text, (double)i.Tag!)).ToList();
        set
        {
            list.Items.Clear();
            foreach (var l in value)
                Add(l);
        }
    }
}
