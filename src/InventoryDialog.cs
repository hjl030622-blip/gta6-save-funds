using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class InventoryDialog : Form
{
    private readonly Dictionary<string, object> common;
    private string pin;
    private Dictionary<string, object> next;
    private bool busy;
    private readonly ComboBox first = Picker("对照存档 A"), second = Picker("来源存档 B"), actor = Picker("香烟所属角色");
    private readonly Button compare = new Button { Text = "读取并对比", AutoSize = true };
    private readonly Button fix = new Button { Text = "将 B 固定为测试槽", AutoSize = true };
    private readonly Button write = new Button { Text = "保存到固定测试槽", AutoSize = true };
    private readonly NumericUpDown amount = new NumericUpDown { Minimum = 1, Maximum = 40, Width = 60, AccessibleName = "目标香烟数量" };
    private readonly Label mission = LabelFor(""), note = LabelFor(""), current = LabelFor(""), target = LabelFor("");
    private readonly DataGridView grid = new DataGridView {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.AllCells,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, AccessibleName = "背包数量差异"
    };
    internal Dictionary<string, object> Saved { get; private set; }
    internal bool PinChanged { get; private set; }
    internal string Message { get; private set; }

    private sealed class Pocket
    {
        public Dictionary<string, object> Data;
        public override string ToString() { return ActorName(CashForm.GetText(Data, "actor")); }
    }

    internal InventoryDialog(CashForm.Slot[] slots, CashForm.Slot selected, Dictionary<string, object> args,
        string currentPin, Dictionary<string, object> destination)
    {
        common = args; pin = currentPin; next = destination;
        Text = "背包与任务";
        Font = new Font("Microsoft YaHei UI", 10F);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(740, 500); ClientSize = new Size(950, 590);
        var page = new TableLayoutPanel {
            Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 8
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < page.RowCount; i++) page.RowStyles.Add(
            new RowStyle(i == 4 ? SizeType.Percent : SizeType.AutoSize, i == 4 ? 100 : 0));
        Controls.Add(page);
        page.Controls.Add(LabelFor("对照存档 A"), 0, 0); page.Controls.Add(first, 1, 0);
        page.Controls.Add(LabelFor("来源存档 B"), 0, 1); page.Controls.Add(second, 1, 1);
        Wide(page, Flow(compare, note), 2);
        Wide(page, mission, 3);
        Wide(page, grid, 4);
        foreach (string name in new[] { "角色", "物品", "A 数量", "B 数量", "物品编号", "物品叠编号", "容器编号", "容器槽位" })
            grid.Columns.Add(name, name);
        Wide(page, Flow(LabelFor("修改 B 的随身香烟"), actor, current, LabelFor("目标数量"), amount, write), 5);
        Wide(page, Flow(target, fix), 6);
        first.Items.AddRange(slots); second.Items.AddRange(slots);
        int index = Array.IndexOf(slots, selected);
        first.SelectedIndex = index + 1 < slots.Length ? index + 1 : Math.Max(0, index - 1);
        second.SelectedItem = selected;
        first.SelectedIndexChanged += delegate { InvalidateReport(); };
        second.SelectedIndexChanged += delegate { InvalidateReport(); };
        actor.SelectedIndexChanged += delegate {
            var row = actor.SelectedItem as Pocket;
            current.Text = row == null ? "" : "当前 " + row.Data["quantity"] + " 支";
            if (row != null) amount.Value = Convert.ToDecimal(row.Data["quantity"]);
            EnableActions();
        };
        amount.ValueChanged += delegate { EnableActions(); };
        compare.Click += async delegate { await Compare(); };
        fix.Click += async delegate { await PinSecond(); };
        write.Click += async delegate { await SaveItem(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e) { if (busy) e.Cancel = true; };
        Shown += async delegate { await Compare(); };
        EnableActions();
    }

    private static string ActorName(string who) { return who == "jason" ? "杰森" : "露西亚"; }
    private static ComboBox Picker(string name)
    {
        return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill,
            Width = 88, AccessibleName = name };
    }
    private static Label LabelFor(string text)
    {
        return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 5, 5) };
    }
    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        panel.Controls.AddRange(controls);
        return panel;
    }
    private static void Wide(TableLayoutPanel page, Control child, int row)
    {
        page.Controls.Add(child, 0, row); page.SetColumnSpan(child, 2);
    }
    private void InvalidateReport()
    {
        grid.Rows.Clear(); actor.Items.Clear(); current.Text = ""; mission.Text = "";
        note.Text = "选择存档后点「读取并对比」。"; EnableActions();
    }
    private void EnableActions()
    {
        var b = second.SelectedItem as CashForm.Slot;
        var row = actor.SelectedItem as Pocket;
        string error = CashForm.GetText(next, "error");
        bool fixedSlot = !String.IsNullOrEmpty(pin);
        target.Text = !fixedSlot ? "物品测试需要固定一个手动槽。" : error.Length > 0 ? error :
            "写入固定测试槽 " + CashForm.GetText(next, "slot") + "　" + CashForm.GetText(next, "previousTitle");
        first.Enabled = second.Enabled = compare.Enabled = !busy;
        fix.Visible = !fixedSlot;
        fix.Enabled = !busy && b != null && b.Id != "SARC0015";
        actor.Enabled = amount.Enabled = !busy && row != null;
        write.Enabled = !busy && row != null && fixedSlot && error.Length == 0 &&
            amount.Value != Convert.ToDecimal(row.Data["quantity"]);
        UseWaitCursor = busy;
    }
    private Dictionary<string, object> ArgumentsB()
    {
        var b = (CashForm.Slot)second.SelectedItem;
        return new Dictionary<string, object>(common) { { "slotDir", b.Path }, { "expectedSourceHash", b.Hash } };
    }
    private static string State(Dictionary<string, object> entry)
    {
        switch (CashForm.GetText(entry, "state")) {
            case "completed": return "已完成";
            case "unrecorded": return "未见完成记录";
            default: return "记录待核对";
        }
    }
    private async Task Compare()
    {
        if (busy) return;
        InvalidateReport(); busy = true; EnableActions(); note.Text = "正在读取两份存档…";
        try {
            var a = (CashForm.Slot)first.SelectedItem;
            var args = ArgumentsB(); args["firstDir"] = a.Path; args["firstHash"] = a.Hash;
            var result = await Task.Run(() => Runner.Call("compare", args));
            var ma = (Dictionary<string, object>)result["missionA"];
            var mb = (Dictionary<string, object>)result["missionB"];
            mission.Text = "剧情任务　" + CashForm.GetText(mb, "name") + "　　A " + State(ma) + "　→　B " + State(mb);
            foreach (Dictionary<string, object> r in (IEnumerable)result["changes"]) {
                string name = CashForm.GetText(r, "name");
                grid.Rows.Add(ActorName(CashForm.GetText(r, "actor")), name.Length == 0 ? "未命名物品" : name,
                    r["before"] ?? "无此叠", r["after"] ?? "无此叠", r["item"], r["guid"], r["parent"], r["slot"]);
            }
            foreach (Dictionary<string, object> r in (IEnumerable)result["editable"]) actor.Items.Add(new Pocket { Data = r });
            if (actor.Items.Count != 0) actor.SelectedIndex = 0;
            else current.Text = "B 中未找到可修改的香烟叠";
            note.Text = grid.Rows.Count == 0 ? "两份存档的背包数量相同。" : "共有 " + grid.Rows.Count + " 叠发生变化。";
        } catch (Exception ex) { InvalidateReport(); note.Text = ex.Message; }
        finally { busy = false; EnableActions(); }
    }
    private async Task PinSecond()
    {
        var b = (CashForm.Slot)second.SelectedItem;
        if (MessageBox.Show(this, "将以下手动档设为写入位置？下次写入时将先备份该槽。\r\n" + b.Label,
            "固定测试槽", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        var args = ArgumentsB(); args["expectedPin"] = pin;
        busy = true; EnableActions();
        try {
            var result = await Task.Run(() => Runner.Call("setTestSlot", args));
            PinChanged = true; pin = CashForm.GetText(result, "pin");
            var list = await Task.Run(() => Runner.Call("list", common));
            next = (Dictionary<string, object>)list["next"]; pin = CashForm.GetText(list, "pin");
            Message = "已固定手动测试槽 " + b.Id + "。"; note.Text = Message;
        } catch (Exception ex) { note.Text = ex.Message; if (PinChanged) next = new Dictionary<string, object> { { "error", "请重新打开背包窗口核对固定槽。" } }; }
        finally { busy = false; EnableActions(); }
    }
    private async Task SaveItem()
    {
        var row = ((Pocket)actor.SelectedItem).Data;
        var b = (CashForm.Slot)second.SelectedItem;
        string change = ActorName(CashForm.GetText(row, "actor")) + "香烟 " + row["quantity"] + " → " + amount.Value + " 支";
        string preview = "来源 " + b.Id + "　" + change + "\r\n" + target.Text;
        if (Convert.ToBoolean(next["needsReview"])) preview += "\r\n固定槽内容有变化，请核对标题与存档时间 " + BackupDialog.Date(next, "previousSavedUnixSeconds");
        if (MessageBox.Show(this, preview, "确认物品测试存档", MessageBoxButtons.OKCancel,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        var args = ArgumentsB();
        args["expectedPin"] = pin; args["expectedDestination"] = next["key"]; args["reviewedDestination"] = next["key"];
        args["item"] = new Dictionary<string, object> { { "actor", row["actor"] }, { "guid", row["guid"] },
            { "parent", row["parent"] }, { "before", row["quantity"] }, { "quantity", Decimal.ToInt32(amount.Value) } };
        busy = true; EnableActions(); note.Text = "正在写入并回读…";
        try {
            Saved = await Task.Run(() => Runner.Call("createItem", args));
            Message = "已保存到 " + CashForm.GetText(Saved, "slot") + "。" + change + "。";
            if (Saved.ContainsKey("pinWarning")) Message += "\r\n" + CashForm.GetText(Saved, "pinWarning");
        } catch (Exception ex) { note.Text = ex.Message; }
        finally { busy = false; EnableActions(); }
        if (Saved != null) Close();
    }
}
