using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class BackupDialog : Form
{
    public Dictionary<string, object> Selection { get; private set; }
    public Task PendingPreview { get; private set; }
    private readonly Dictionary<string, object> source;
    private readonly ListView list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, AccessibleName = "可还原的存档备份" };
    private readonly Button restore = new Button { Text = "还原到原槽", AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
    private readonly Label preview = new Label { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 8) };
    private readonly Label[,] values = new Label[4,2];
    private readonly ListView items = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = false, AccessibleName = "还原后的物品差异" };
    private int generation;

    private static string Value(Dictionary<string, object> row, string key)
    {
        object value;
        return row.TryGetValue(key, out value) ? Convert.ToString(value) : "";
    }

    internal static string Date(Dictionary<string, object> row, string key)
    {
        long seconds;
        return Int64.TryParse(Value(row, key), out seconds) && seconds > 0 && seconds < 253402214400L
            ? new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : "—";
    }

    public BackupDialog(IEnumerable rows, Dictionary<string, object> args, bool showThisBackup = false)
    {
        source = args;
        PendingPreview = Task.FromResult(0);
        Text = "还原手动存档";
        Font = new Font("Microsoft YaHei UI", 10F);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(870, 615);
        MinimumSize = new Size(720, 520);
        MinimizeBox = false;
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 5 };
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        foreach (var col in new[] { "原槽位", "原标题", "原存档时间", "备份时间" }) list.Columns.Add(col);
        foreach (Dictionary<string, object> row in rows) {
            var item = new ListViewItem(new[] { Value(row, "slot"), Value(row, "title"), Date(row, "savedUnixSeconds"), Date(row, "backedUpAt") });
            item.Tag = row;
            list.Items.Add(item);
        }
        list.Columns[0].Width = 95; list.Columns[1].Width = 250;
        list.Columns[2].Width = list.Columns[3].Width = 175;
        preview.Text = list.Items.Count == 0 ? "这个存档目录还没有覆盖前备份。" : "选择要还原的备份。";
        var table = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, RowCount = 5, ColumnCount = 3 };
        foreach (var col in new[] { 30, 35, 35 }) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, col));
        string[] headings = { "项目", "当前槽位", "所选备份" };
        string[] names = { "杰森随身现金", "露西亚随身现金", "共享银行活期", "剧情完成度" };
        for (int col = 0; col < 3; col++) table.Controls.Add(Cell(headings[col]), col, 0);
        for (int row = 0; row < names.Length; row++) {
            table.Controls.Add(Cell(names[row]), 0, row + 1);
            for (int col = 0; col < 2; col++) {
                var value = Cell("—");
                value.AccessibleName = headings[col + 1] + names[row];
                values[row,col] = value;
                table.Controls.Add(value, col + 1, row + 1);
            }
        }
        var close = new Button { Text = "关闭", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(close); buttons.Controls.Add(restore);
        foreach (string col in new[] { "角色", "物品", "当前数量", "还原后数量", "物品叠编号" }) items.Columns.Add(col);
        int[] widths = { 80, 190, 95, 110, 220 };
        for (int i = 0; i < widths.Length; i++) items.Columns[i].Width = widths[i];
        var itemGroup = new GroupBox { Text = "背包物品变化", Dock = DockStyle.Fill };
        itemGroup.Controls.Add(items);
        page.Controls.Add(list, 0, 0); page.Controls.Add(table, 0, 1);
        page.Controls.Add(itemGroup, 0, 2); page.Controls.Add(preview, 0, 3); page.Controls.Add(buttons, 0, 4);
        Controls.Add(page);
        list.SelectedIndexChanged += delegate {
            generation++;
            restore.Enabled = false;
            Selection = null;
            items.Items.Clear();
            foreach (var cell in values) cell.Text = "—";
            preview.Text = list.SelectedItems.Count == 0 ? "选择要还原的备份。" : "正在读取当前槽位和所选备份…";
            if (PendingPreview.IsCompleted) PendingPreview = ReadSelection();
        };
        CancelButton = close;
        if (showThisBackup && list.Items.Count == 1) Shown += delegate {
            list.Items[0].Selected = true;
            list.Items[0].Focused = true;
            list.Select();
        };
    }

    private static Label Cell(string text)
    {
        return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(4) };
    }

    private void ShowValues(int col, Dictionary<string, object> save, string missing)
    {
        if (save == null) { for (int i = 0; i < 4; i++) values[i,col].Text = missing; return; }
        var wallets = (Dictionary<string, object>)save["wallets"];
        var keys = new[] { "jason", "lucia", "checking" };
        for (int i = 0; i < keys.Length; i++) {
            var wallet = (Dictionary<string, object>)wallets[keys[i]];
            values[i,col].Text = wallet["cash"] == null ? "未知" : "$" + Convert.ToInt64(wallet["cash"]).ToString("N0");
        }
        var percent = save["completionPercent"];
        values[3,col].Text = percent == null ? "未知" : Convert.ToDouble(percent, CultureInfo.InvariantCulture).ToString("0.##") + "%";
    }

    private async Task ReadSelection()
    {
        while (Visible && list.SelectedItems.Count == 1) {
            int request = generation;
            var row = (Dictionary<string, object>)list.SelectedItems[0].Tag;
            if (Value(row, "error").Length > 0) { preview.Text = Value(row, "error"); return; }
            var args = new Dictionary<string, object>(source) { { "scope", row["scope"] }, { "name", row["name"] } };
            try {
                var result = await Task.Run(() => Runner.Call("previewBackup", args));
                if (!Visible || IsDisposed) return;
                if (request != generation) continue;
                string problem = Value(result, "currentError");
                ShowValues(0, result["current"] as Dictionary<string, object>, problem.Length > 0 ? "无法读取" : "空槽");
                ShowValues(1, (Dictionary<string, object>)result["backup"], "未知");
                preview.Text = "还原到 " + Value(row, "slot") + "，当前为「" + Value(result, "currentTitle") + "」。已有进度会先备份。";
                string itemError = Value(result, "itemError");
                if (itemError.Length > 0) preview.Text += "\r\n物品差异无法读取。" + itemError;
                else {
                    var changes = ((IEnumerable)result["itemChanges"]).Cast<Dictionary<string, object>>()
                        .OrderBy(r => Value(r, "actor")).ThenBy(r => Value(r, "name").Length == 0);
                    items.BeginUpdate();
                    try {
                        foreach (var change in changes) {
                            string name = Value(change, "name");
                            items.Items.Add(new ListViewItem(new[] { Value(change, "actor") == "jason" ? "杰森" : "露西亚",
                                name.Length == 0 ? Value(change, "item") : name,
                                change["before"] == null ? "无此叠" : Value(change, "before"),
                                change["after"] == null ? "无此叠" : Value(change, "after"), Value(change, "guid") }));
                        }
                    } finally { items.EndUpdate(); }
                    if (items.Items.Count == 0) preview.Text += "　背包数量相同。";
                }
                if (problem.Length > 0) preview.Text += "\r\n当前槽位：" + problem;
                if (Value(row, "scope") == "legacy") preview.Text += "\r\n旧版备份未记录来源目录。本次还原位置为 " + source["root"];
                Selection = new Dictionary<string, object>(row);
                Selection["targetKey"] = result["targetKey"];
                restore.Enabled = true;
            } catch (Exception ex) {
                if (!Visible || IsDisposed) return;
                if (request != generation) continue;
                preview.Text = ex.Message;
            }
            return;
        }
    }
}
