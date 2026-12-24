using System.Globalization;
using ArQ.UI.Core;

namespace ArQ.UI;

/// <summary>The LoRA list of a tab: pick one from the LoRA folder, add it with a weight, change the weight, remove it.</summary>
public sealed class LoraEditor : UserControl
{
    readonly ListView list = new() { View = View.Details, FullRowSelect = true, HideSelection = false, Height = 84, Dock = DockStyle.Top, MultiSelect = false };
    readonly ColumnHeader colName = new() { Width = 360 };
    readonly ColumnHeader colWeight = new() { Width = 70, TextAlign = HorizontalAlignment.Right };
    readonly ComboBox pick = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    readonly NumericUpDown weight = new() { DecimalPlaces = 2, Increment = 0.05m, Minimum = -2m, Maximum = 2m, Value = 1m, Width = 70 };
    readonly Button add = new() { AutoSize = true };
    readonly Button remove = new() { AutoSize = true };
    readonly Label weightLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(8, 6, 2, 0) };
    bool syncing;

    public event Action? Changed;

    public LoraEditor()
    {
        list.Columns.AddRange([colName, colWeight]);
        list.Name = "loraList";
        pick.Name = "loraPick";
        weight.Name = "loraWeight";
        add.Name = "loraAdd";
        remove.Name = "loraRemove";
        var row = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        row.Controls.AddRange([pick, weightLabel, weight, add, remove]);
        Controls.Add(row);
        Controls.Add(list);
        list.BringToFront();
        Height = list.Height + 34;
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
