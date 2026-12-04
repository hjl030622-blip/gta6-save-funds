using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

internal sealed class BackupDialog : Form
{
    public Dictionary<string, object> Selection { get; private set; }

    private static string Value(Dictionary<string, object> row, string key)
    {
        object value;
        return row.TryGetValue(key, out value) ? Convert.ToString(value) : "";
    }

    private static string Date(Dictionary<string, object> row, string key)
    {
        long seconds;
        return Int64.TryParse(Value(row, key), out seconds) && seconds > 0 && seconds < 253402214400L
            ? new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : "—";
    }

    public BackupDialog(IEnumerable rows, string directory)
    {
        Text = "还原手动存档";
        Font = new Font("Microsoft YaHei UI", 10F);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(800, 390);
        MinimumSize = new Size(650, 320);
        MinimizeBox = false;
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            MultiSelect = false, HideSelection = false, AccessibleName = "可还原的存档备份" };
        foreach (var col in new[] { "原槽位", "原标题", "原存档时间", "备份时间" }) list.Columns.Add(col);
        foreach (Dictionary<string, object> row in rows) {
            var item = new ListViewItem(new[] { Value(row, "slot"), Value(row, "title"), Date(row, "savedUnixSeconds"), Date(row, "backedUpAt") });
            item.Tag = row;
            list.Items.Add(item);
        }
        list.Columns[0].Width = 95; list.Columns[1].Width = 250;
        list.Columns[2].Width = list.Columns[3].Width = 175;
        var preview = new Label { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 10, 0, 10),
            Text = list.Items.Count == 0 ? "这个存档目录还没有覆盖前备份。" : "选择要还原的备份。" };
        var restore = new Button { Text = "还原到原槽", AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
        var close = new Button { Text = "关闭", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(close); buttons.Controls.Add(restore);
        page.Controls.Add(list, 0, 0); page.Controls.Add(preview, 0, 1); page.Controls.Add(buttons, 0, 2);
        Controls.Add(page);
        list.SelectedIndexChanged += delegate {
            Selection = list.SelectedItems.Count == 1 ? (Dictionary<string, object>)list.SelectedItems[0].Tag : null;
            restore.Enabled = Selection != null && Value(Selection, "error").Length == 0;
            if (Selection == null) { preview.Text = "选择要还原的备份。"; return; }
            preview.Text = restore.Enabled ? "还原到 " + Value(Selection, "slot") + "，当前为「" + Value(Selection, "currentTitle") +
                "」。已有进度会先备份。" : Value(Selection, "error");
            if (Value(Selection, "scope") == "legacy") preview.Text += "\r\n旧版备份未记录来源目录。本次还原位置为 " + directory;
        };
        CancelButton = close;
    }
}
