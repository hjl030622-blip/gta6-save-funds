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
    private readonly ComboBox first = Picker("对照存档 A"), second = Picker("来源存档 B");
    private readonly Button compare = new Button { Text = "读取并对比", AutoSize = true };
    private readonly Button fix = new Button { Text = "将 B 固定为测试槽", AutoSize = true };
    private readonly Button write = new Button { Text = "保存全部修改", AutoSize = true };
    private readonly Label mission = LabelFor(""), note = LabelFor(""), target = LabelFor("");
    private readonly TableLayoutPanel editor = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4 };
    private readonly TabPage comparison = new TabPage("背包差异");
    private readonly Dictionary<string, Dictionary<string, int>> drafts;
    private readonly List<EditField> fields = new List<EditField>();
    private string loadedHash;
    private readonly DataGridView grid = new DataGridView {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.AllCells,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, AccessibleName = "背包数量差异"
    };
    internal Dictionary<string, object> Saved { get; private set; }
    internal bool PinChanged { get; private set; }
    internal string Message { get; private set; }
    internal string SavedSourceId { get; private set; }

    private sealed class EditField
    {
        public string Key, Name;
        public int Current, Limit;
        public Dictionary<string, object> Stack;
        public NumericUpDown Input;
        public bool Changed { get { return Input.Value != Current; } }
    }

    internal InventoryDialog(CashForm.Slot[] slots, CashForm.Slot selected, Dictionary<string, object> args,
        string currentPin, Dictionary<string, object> destination, Dictionary<string, Dictionary<string, int>> initialDrafts)
    {
        common = args; pin = currentPin; next = destination;
        drafts = initialDrafts;
        Text = "背包与任务";
        Font = new Font("Microsoft YaHei UI", 10F);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(740, 545); ClientSize = new Size(950, 620);
        var page = new TableLayoutPanel {
            Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 6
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
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var editPage = new TabPage("资金与物品") { Padding = new Padding(8), AutoScroll = true };
        foreach (int weight in new[] { 30, 20, 25, 25 }) editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, weight));
        editPage.Controls.Add(editor); comparison.Controls.Add(grid);
        tabs.TabPages.Add(editPage); tabs.TabPages.Add(comparison);
        Wide(page, tabs, 4);
        foreach (string name in new[] { "角色", "物品", "A 数量", "B 数量", "物品编号", "物品叠编号", "容器编号", "容器槽位" })
            grid.Columns.Add(name, name);
        Wide(page, Flow(write, fix, target), 5);
        first.Items.AddRange(slots); second.Items.AddRange(slots);
        int index = Array.IndexOf(slots, selected);
        first.SelectedIndex = index + 1 < slots.Length ? index + 1 : Math.Max(0, index - 1);
        second.SelectedItem = selected;
        first.SelectedIndexChanged += delegate { InvalidateReport(); };
        second.SelectedIndexChanged += delegate { InvalidateReport(); };
        compare.Click += async delegate { await Compare(); };
        fix.Click += async delegate { await PinSecond(); };
        write.Click += async delegate { await SaveChanges(); };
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
        if (loadedHash != null) drafts[loadedHash] = fields.Where(f => f.Changed)
            .ToDictionary(f => f.Key, f => Decimal.ToInt32(f.Input.Value));
        loadedHash = null;
        fields.Clear();
        while (editor.Controls.Count > 0) editor.Controls[0].Dispose();
        editor.RowCount = 0;
        grid.Rows.Clear(); comparison.Text = "背包差异"; mission.Text = "";
        note.Text = "选择存档后点「读取并对比」。"; EnableActions();
    }
    private void EnableActions()
    {
        var b = second.SelectedItem as CashForm.Slot;
        string error = CashForm.GetText(next, "error");
        bool fixedSlot = !String.IsNullOrEmpty(pin);
        bool hasItems = fields.Any(f => f.Stack != null && f.Changed);
        bool invalid = fields.Any(f => f.Input.Value > f.Limit);
        string mode = fixedSlot ? "固定测试槽 " : next.ContainsKey("previousTitle") ? "最旧手动槽 " : "空手动槽 ";
        target.Text = invalid ? "目标值超出本档范围，请调整后再保存。" : hasItems && !fixedSlot ? "保存物品前需固定一个手动槽。" :
            error.Length > 0 ? error : "写入" + mode + CashForm.GetText(next, "slot") + "　" + CashForm.GetText(next, "previousTitle");
        first.Enabled = second.Enabled = compare.Enabled = !busy;
        fix.Visible = !fixedSlot;
        fix.Enabled = !busy && b != null && b.Id != "SARC0015";
        editor.Enabled = !busy;
        write.Enabled = !busy && !invalid && loadedHash != null && b != null && loadedHash == b.Hash &&
            (!hasItems || fixedSlot) && error.Length == 0 && fields.Any(f => f.Changed);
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

    private void AddField(string key, string name, string unit, int? current, int min, int max,
        Dictionary<string, object> stack = null)
    {
        int row = editor.RowCount++;
        editor.Controls.Add(LabelFor(name), 0, row);
        editor.Controls.Add(LabelFor(current.HasValue ? current.Value.ToString("N0") + unit : "—"), 1, row);
        if (!current.HasValue) { editor.Controls.Add(LabelFor("本档不可修改"), 2, row); return; }
        Dictionary<string, int> draft;
        int wanted;
        if (!drafts.TryGetValue(loadedHash, out draft) || !draft.TryGetValue(key, out wanted)) wanted = current.Value;
        var input = new NumericUpDown { AccessibleName = name + "目标值", Minimum = min, Maximum = Math.Max(max, wanted),
            Value = wanted, ThousandsSeparator = true, Width = 135, TextAlign = HorizontalAlignment.Right };
        fields.Add(new EditField { Key = key, Name = name, Current = current.Value, Limit = max, Stack = stack, Input = input });
        editor.Controls.Add(input, 2, row);
        editor.Controls.Add(LabelFor(min.ToString("N0") + " – " + max.ToString("N0") + unit), 3, row);
        input.ValueChanged += delegate { EnableActions(); };
    }

    private void ShowEditor(Dictionary<string, object> result)
    {
        loadedHash = ((CashForm.Slot)second.SelectedItem).Hash;
        editor.SuspendLayout();
        try {
            string[] titles = { "项目", "B 当前值", "目标值", "本档测试范围" };
            editor.RowCount = 1;
            for (int i = 0; i < titles.Length; i++) editor.Controls.Add(LabelFor(titles[i]), i, 0);
            var wallets = (Dictionary<string, object>)result["wallets"];
            foreach (string key in new[] { "jason", "lucia", "checking" }) {
                var w = (Dictionary<string, object>)wallets[key];
                bool available = Convert.ToBoolean(w["available"]) && w["cash"] != null;
                AddField(key, key == "checking" ? "共享银行活期" : ActorName(key) + "随身现金", " 美元",
                    available ? (int?)Convert.ToInt32(w["cash"]) : null, 0,
                    key == "checking" ? Convert.ToInt32(w["max"]) : 20000);
            }
            var pockets = ((IEnumerable)result["editable"]).Cast<Dictionary<string, object>>().ToList();
            foreach (var r in pockets.OrderBy(v => CashForm.GetText(v, "actor")).ThenBy(v => CashForm.GetText(v, "name"))) {
                string actor = CashForm.GetText(r, "actor"), name = CashForm.GetText(r, "name");
                AddField(actor + "/" + r["item"], ActorName(actor) + " · " + name, name == "香烟" ? " 支" : " 个",
                    Convert.ToInt32(r["quantity"]), Convert.ToInt32(r["min"]), Convert.ToInt32(r["max"]), r);
            }
            if (pockets.Count == 0) {
                var empty = LabelFor("B 中没有可修改的随身香烟或 Zombix。");
                editor.Controls.Add(empty, 0, editor.RowCount++); editor.SetColumnSpan(empty, 4);
            }
        } finally { editor.ResumeLayout(); }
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
            comparison.Text = "背包差异（" + grid.Rows.Count + "）";
            ShowEditor(result);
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
    private async Task SaveChanges()
    {
        var b = (CashForm.Slot)second.SelectedItem;
        if (!write.Enabled || b == null || b.Hash != loadedHash) return;
        var amounts = new Dictionary<string, int>();
        var items = new List<Dictionary<string, object>>();
        var changes = new List<string>();
        foreach (var f in fields.Where(f => f.Changed)) {
            int value = Decimal.ToInt32(f.Input.Value);
            changes.Add(f.Name + "　" + f.Current.ToString("N0") + " → " + value.ToString("N0"));
            if (f.Stack == null) { amounts.Add(f.Key, value); continue; }
            var row = f.Stack;
            items.Add(new Dictionary<string, object> { { "actor", row["actor"] }, { "item", row["item"] },
                { "guid", row["guid"] }, { "parent", row["parent"] }, { "before", f.Current }, { "quantity", value } });
        }
        string change = String.Join("\r\n", changes);
        string preview = "来源 " + b.Id + "\r\n" + change + "\r\n" + target.Text;
        if (Convert.ToBoolean(next["needsReview"])) preview += "\r\n固定槽内容有变化，请核对标题与存档时间 " + BackupDialog.Date(next, "previousSavedUnixSeconds");
        if (MessageBox.Show(this, preview, "确认本次存档修改", MessageBoxButtons.OKCancel,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        var args = ArgumentsB();
        args["expectedPin"] = pin; args["expectedDestination"] = next["key"]; args["reviewedDestination"] = next["key"];
        if (amounts.Count > 0) args["amounts"] = amounts;
        if (items.Count > 0) args["items"] = items;
        busy = true; EnableActions(); note.Text = "正在写入并回读…";
        try {
            Saved = await Task.Run(() => Runner.Call("create", args));
            SavedSourceId = b.Id;
            Message = "已保存到 " + CashForm.GetText(Saved, "slot") + "。\r\n" + change;
            if (Saved.ContainsKey("pinWarning")) Message += "\r\n" + CashForm.GetText(Saved, "pinWarning");
        } catch (Exception ex) { note.Text = ex.Message; }
        finally { busy = false; EnableActions(); }
        if (Saved != null) Close();
    }
}
