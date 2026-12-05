using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

public sealed class CashForm : Form
{
    private readonly TextBox root = ReadOnlyBox();
    private readonly TextBox image = ReadOnlyBox();
    private readonly ComboBox slots = DropDown();
    private readonly AmountField[] fields = {
        new AmountField("jason", "杰森随身现金", 2712),
        new AmountField("lucia", "露西亚随身现金", 3456),
        new AmountField("checking", "共享银行活期", 8765)
    };
    private readonly Label destination = Caption("");
    private readonly ToolTip hints = new ToolTip();
    private readonly Button browseRoot = ActionButton("选择目录…");
    private readonly Button browseImage = ActionButton("选择文件…");
    private readonly Button locate = ActionButton("自动定位");
    private readonly Button refresh = ActionButton("刷新列表");
    private readonly Button create = ActionButton("保存资金修改");
    private readonly Button pinSlot = ActionButton("固定刚保存的槽");
    private readonly Button viewBackup = ActionButton("查看本次备份");
    private readonly Button openBackup = ActionButton("打开覆盖前备份");
    private readonly Button backups = ActionButton("备份还原…");
    private readonly Button compatibility = ActionButton("检查存档兼容性");
    private readonly Button inventory = ActionButton("背包与任务…");
    private readonly Button updates = ActionButton("检查更新");
    private readonly Button fixedAmounts = ActionButton("固定测试值");
    private readonly Button zeroAmounts = ActionButton("全零");
    private readonly Button maxAmounts = ActionButton("本档上限");
    private readonly Button resetAmounts = ActionButton("用当前值");
    private readonly Timer debounce = new Timer { Interval = 1000 };
    private FileSystemWatcher watcher;
    private readonly Dictionary<string, Dictionary<string, int>> drafts =
        new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, int> draft = new Dictionary<string, int>();
    private string editingSlot;
    private readonly TextBox status = ReadOnlyBox();
    private readonly TextBox output = ReadOnlyBox();
    private readonly Button copy = ActionButton("复制路径");
    private bool busy;
    private string nextKey;
    private Dictionary<string, object> nextTarget;
    private string pin = "";
    private string resultRoot;
    private string writtenHash;
    private string backupName;
    private string backupPath;

    private sealed class AmountField
    {
        public readonly string Key;
        public readonly string Name;
        public readonly int TestAmount;
        public readonly Label Current = Caption("—");
        public readonly Label Range = Caption("—");
        public readonly NumericUpDown Input = new NumericUpDown {
            Minimum = 0, Maximum = 20000, ThousandsSeparator = true,
            Width = 150, Anchor = AnchorStyles.Left, TextAlign = HorizontalAlignment.Right
        };
        public int Original;
        public int Limit;
        public bool Editable;
        public AmountField(string key, string name, int testAmount)
        {
            Key = key;
            Name = name;
            TestAmount = testAmount;
            Input.AccessibleName = name + "目标金额";
        }
    }

    internal sealed class Slot
    {
        public string Path;
        public string Label;
        public long Time;
        public string Hash;
        public string Id;
        public override string ToString() { return Label; }
    }

    public CashForm()
    {
        Text = "GTA VI 存档资金工具 v" + ReleaseUpdater.Current.ToString(3);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        Font = new Font("Microsoft YaHei UI", 10F);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(700, 600);
        ClientSize = new Size(810, 630);

        var page = new TableLayoutPanel {
            Dock = DockStyle.Fill, Padding = new Padding(20, 14, 20, 12),
            ColumnCount = 3, RowCount = 10, AutoScroll = true
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int i = 0; i < page.RowCount; i++)
            page.RowStyles.Add(new RowStyle(i == 8 ? SizeType.Percent : SizeType.AutoSize, i == 8 ? 100 : 0));
        Controls.Add(page);
        var heading = Caption("剧情存档资金");
        heading.Font = new Font(Font.FontFamily, 15F, FontStyle.Bold);
        Span(page, heading, 0, 0, 2);
        updates.Anchor = AnchorStyles.Right;
        page.Controls.Add(updates, 2, 0);
        Row(page, 1, "存档根目录", root, browseRoot);
        Row(page, 2, "存档格式参考", image, browseImage);
        var tools = Buttons(locate, refresh, compatibility, inventory);
        Span(page, tools, 1, 3, 2);
        Row(page, 4, "来源存档", slots, pinSlot);
        var funds = new TableLayoutPanel {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, RowCount = fields.Length + 2,
            Margin = new Padding(0, 12, 0, 8)
        };
        foreach (int weight in new[] { 26, 19, 28, 27 })
            funds.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, weight));
        string[] headings = { "资金项目", "当前金额", "目标金额", "可设置范围（美元）" };
        for (int i = 0; i < headings.Length; i++) funds.Controls.Add(Caption(headings[i]), i, 0);
        for (int i = 0; i < fields.Length; i++) {
            var field = fields[i];
            funds.Controls.Add(Caption(field.Name), 0, i + 1);
            funds.Controls.Add(field.Current, 1, i + 1);
            funds.Controls.Add(field.Input, 2, i + 1);
            funds.Controls.Add(field.Range, 3, i + 1);
        }
        Span(funds, Buttons(Caption("金额预设"), fixedAmounts, zeroAmounts, maxAmounts, resetAmounts), 0, fields.Length + 1, 4);
        Span(page, funds, 0, 5, 3);
        Span(page, destination, 0, 6, 3);
        destination.MaximumSize = new Size(ClientSize.Width - 60, 0);
        ClientSizeChanged += delegate { destination.MaximumSize = new Size(Math.Max(320, ClientSize.Width - 60), 0); };
        Span(page, Buttons(create, backups, viewBackup, openBackup), 0, 7, 3);
        status.Multiline = true;
        status.Dock = DockStyle.Fill;
        status.ScrollBars = ScrollBars.Vertical;
        status.BorderStyle = BorderStyle.None;
        status.BackColor = SystemColors.Control;
        status.Margin = new Padding(3, 12, 3, 4);
        status.MinimumSize = new Size(0, 46);
        Span(page, status, 0, 8, 3);
        Row(page, 9, "最近保存的位置", output, copy);

        browseRoot.Click += async delegate {
            using (var dlg = new FolderBrowserDialog()) {
                dlg.Description = "选择包含各个存档槽的目录";
                dlg.ShowNewFolderButton = false;
                if (Directory.Exists(root.Text)) dlg.SelectedPath = root.Text;
                if (dlg.ShowDialog(this) == DialogResult.OK) {
                    root.Text = dlg.SelectedPath;
                    await LoadSlots(false);
                }
            }
        };
        browseImage.Click += async delegate {
            using (var dlg = new OpenFileDialog()) {
                dlg.Title = "选择同版本存档格式参考";
                dlg.Filter = "格式参考 (*.bin;*.exe)|*.bin;*.exe|存档格式数据 (*.bin)|*.bin|同版本主程序 (*.exe)|*.exe";
                if (File.Exists(image.Text)) {
                    dlg.InitialDirectory = Path.GetDirectoryName(image.Text);
                    dlg.FileName = Path.GetFileName(image.Text);
                }
                if (dlg.ShowDialog(this) == DialogResult.OK) {
                    image.Text = dlg.FileName;
                    await LoadSlots(false);
                }
            }
        };
        locate.Click += async delegate { root.Clear(); image.Clear(); await LoadSlots(false); };
        refresh.Click += async delegate { await LoadSlots(true); };
        debounce.Tick += async delegate {
            if (busy) return;
            debounce.Stop();
            await LoadSlots(true);
        };
        slots.SelectedIndexChanged += async delegate { if (!busy) await InspectSlot(); };
        create.Click += async delegate { await CreateSlot(); };
        pinSlot.Click += async delegate { await SetTestSlot(); };
        backups.Click += async delegate { await RestoreBackup(); };
        viewBackup.Click += async delegate { await RestoreBackup(backupName); };
        compatibility.Click += async delegate { await CheckCompatibility(); };
        inventory.Click += async delegate { await OpenInventory(); };
        updates.Click += async delegate { await CheckForUpdate(); };
        fixedAmounts.Click += delegate { FillAmounts(f => f.TestAmount); };
        zeroAmounts.Click += delegate { FillAmounts(f => 0); };
        maxAmounts.Click += delegate { FillAmounts(f => f.Limit); };
        resetAmounts.Click += delegate {
            draft.Clear();
            foreach (var f in fields) f.Input.Value = Math.Max(0, Math.Min(f.Limit, f.Original));
            status.Text = "已用当前金额替换本槽草稿。";
        };
        hints.SetToolTip(pinSlot, "先保存一次，将刚生成的手动档固定为后续的写入位置。");
        hints.SetToolTip(inventory, "对比背包和任务，或将资金与随身物品合并保存。");
        hints.SetToolTip(fixedAmounts, "杰森 $2,712、露西亚 $3,456、共享活期 $8,765");
        openBackup.Click += delegate {
            try {
                using (Process.Start(new ProcessStartInfo(backupPath) { UseShellExecute = true })) { }
            } catch (Exception ex) { status.Text = ex.Message; }
        };
        copy.Click += delegate {
            if (output.TextLength == 0) return;
            try { Clipboard.SetText(output.Text); status.Text = "已复制存档路径。"; }
            catch (System.Runtime.InteropServices.ExternalException) {
                output.Focus(); output.SelectAll(); status.Text = "路径已选中，可按 Ctrl+C 复制。";
            }
        };
        FormClosing += delegate(object sender, FormClosingEventArgs e) {
            if (busy && e.CloseReason == CloseReason.UserClosing) {
                e.Cancel = true;
                status.Text = "正在处理存档，完成后即可关闭窗口。";
            }
        };
        Shown += async delegate {
            string updateError = Environment.GetEnvironmentVariable("GTA6_FUNDS_UPDATE_ERROR");
            Environment.SetEnvironmentVariable("GTA6_FUNDS_UPDATE_ERROR", null);
            await LoadSlots(false);
            if (!String.IsNullOrEmpty(updateError)) status.Text = "更新未完成。" + updateError;
        };
        SetBusy(false);
    }

    private static Label Caption(string value)
    {
        return new Label { Text = value, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 6) };
    }

    private static Button ActionButton(string value)
    {
        return new Button { Text = value, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(5, 1, 5, 1) };
    }

    private static TextBox ReadOnlyBox()
    {
        return new TextBox { ReadOnly = true, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    }

    private static ComboBox DropDown()
    {
        return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    }

    private static FlowLayoutPanel Buttons(params Control[] children)
    {
        var line = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, WrapContents = false };
        line.Controls.AddRange(children);
        return line;
    }

    private static void Span(TableLayoutPanel page, Control control, int col, int row, int width)
    {
        page.Controls.Add(control, col, row);
        page.SetColumnSpan(control, width);
    }

    private static void Row(TableLayoutPanel page, int row, string label, Control value, Control action)
    {
        page.Controls.Add(Caption(label), 0, row);
        Span(page, value, 1, row, action == null ? 2 : 1);
        if (action != null) page.Controls.Add(action, 2, row);
    }

    private void SetBusy(bool value)
    {
        busy = value;
        browseRoot.Enabled = browseImage.Enabled = locate.Enabled = refresh.Enabled = !busy;
        slots.Enabled = !busy && slots.Items.Count > 0;
        foreach (var field in fields) field.Input.Enabled = !busy && field.Editable;
        create.Enabled = !busy && nextKey != null && Array.Exists(fields, f => f.Editable);
        bool sameRoot = String.Equals(root.Text, resultRoot, StringComparison.OrdinalIgnoreCase);
        pinSlot.Enabled = !busy && nextTarget != null && (pin.Length > 0 || (sameRoot && !String.IsNullOrEmpty(writtenHash)));
        pinSlot.Text = pin.Length > 0 ? "解除固定" : "固定刚保存的槽";
        resetAmounts.Enabled = !busy && slots.SelectedItem != null;
        fixedAmounts.Enabled = zeroAmounts.Enabled = maxAmounts.Enabled = !busy && Array.Exists(fields, f => f.Editable);
        updates.Enabled = !busy;
        viewBackup.Visible = sameRoot && !String.IsNullOrEmpty(backupName);
        openBackup.Visible = sameRoot && !String.IsNullOrEmpty(backupPath);
        viewBackup.Enabled = openBackup.Enabled = !busy;
        backups.Enabled = compatibility.Enabled = !busy && Directory.Exists(root.Text);
        inventory.Enabled = !busy && slots.SelectedItem != null;
        copy.Enabled = !busy && output.TextLength > 0;
        UseWaitCursor = busy;
    }

    private void ClearWallet()
    {
        foreach (var field in fields) {
            field.Editable = false;
            field.Input.Value = 0;
            field.Current.Text = field.Range.Text = "—";
            hints.SetToolTip(field.Current, null);
        }
    }

    private Dictionary<string, object> Arguments()
    {
        return new Dictionary<string, object> { { "root", root.Text }, { "image", image.Text } };
    }

    internal static string GetText(Dictionary<string, object> value, string key)
    {
        object field;
        return value.TryGetValue(key, out field) ? Convert.ToString(field, CultureInfo.InvariantCulture) : "";
    }

    private void Watch(string directory)
    {
        if (watcher != null && String.Equals(watcher.Path, directory, StringComparison.OrdinalIgnoreCase)) return;
        if (watcher != null) { watcher.Dispose(); watcher = null; }
        debounce.Stop();
        if (!Directory.Exists(directory)) return;
        watcher = new FileSystemWatcher(directory) {
            IncludeSubdirectories = true, SynchronizingObject = this,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
        };
        watcher.Created += SlotChanged; watcher.Changed += SlotChanged; watcher.Deleted += SlotChanged;
        watcher.Renamed += delegate(object sender, RenamedEventArgs e) {
            if (IsSlotPath(e.OldName) || IsSlotPath(e.Name)) ScheduleRefresh();
        };
        watcher.Error += delegate { ScheduleRefresh(); };
        watcher.EnableRaisingEvents = true;
    }

    private static bool IsSlotPath(string name)
    {
        return name != null && Regex.IsMatch(name, @"^SARC00(?:0[0-9]|1[0-5])~[0-9a-f]{16}(?:[\\/]|$)", RegexOptions.IgnoreCase);
    }

    private void SlotChanged(object sender, FileSystemEventArgs e)
    {
        if (IsSlotPath(e.Name)) ScheduleRefresh();
    }

    private void ScheduleRefresh()
    {
        if (IsDisposed || Disposing) return;
        debounce.Stop(); debounce.Start();
    }

    private void RememberInput()
    {
        foreach (var f in fields) if (f.Editable) {
            int amount = Decimal.ToInt32(f.Input.Value);
            if (amount == f.Original) draft.Remove(f.Key); else draft[f.Key] = amount;
        }
    }

    private void BindDraft(Slot slot)
    {
        editingSlot = slot.Id;
        string key = Path.Combine(root.Text, slot.Id);
        if (!drafts.TryGetValue(key, out draft)) drafts[key] = draft = new Dictionary<string, int>();
    }

    private void FillAmounts(Func<AmountField, int> preset)
    {
        foreach (var f in fields) if (f.Editable && preset(f) > f.Limit) {
            status.Text = f.Name + "的本档上限是 $" + f.Limit.ToString("N0") + "，此组测试金额超出范围。";
            return;
        }
        foreach (var f in fields) if (f.Editable) f.Input.Value = preset(f);
        RememberInput();
        status.Text = "已填入可修改项目的目标金额。核对后可点「保存资金修改」。";
    }

    private async Task LoadSlots(bool preserve)
    {
        if (busy) return;
        RememberInput();
        if (!preserve) { ClearWallet(); Watch(root.Text); }
        SetBusy(true);
        try { await RefreshSlots(null, preserve); }
        catch (Exception ex) { nextKey = null; status.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task RefreshSlots(string preferred, bool preserve = false)
    {
        var previous = slots.SelectedItem as Slot;
        string previousKey = nextKey, previousPreview = destination.Text;
        if (!preserve) {
            draft = new Dictionary<string, int>(); editingSlot = null;
            nextTarget = null; nextKey = null; pin = "";
            status.Text = "正在查找剧情存档…";
        }
        var args = Arguments();
        var result = await Task.Run(() => Runner.Call("list", args));
        root.Text = GetText(result, "root");
        Watch(root.Text);
        image.Text = GetText(result, "image");
        if (resultRoot != null && !String.Equals(resultRoot, root.Text, StringComparison.OrdinalIgnoreCase)) {
            resultRoot = writtenHash = backupName = backupPath = null;
            output.Clear();
        }
        pin = GetText(result, "pin");
        nextTarget = (Dictionary<string, object>)result["next"];
        nextKey = GetText(nextTarget, "error").Length == 0 ? GetText(nextTarget, "key") : null;
        var found = new List<Slot>();
        foreach (Dictionary<string, object> raw in (IEnumerable)result["slots"]) {
            long unix;
            long.TryParse(GetText(raw, "savedUnixSeconds"), out unix);
            string date = unix > 0 && unix < 253402214400L
                ? new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(unix).ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                : "";
            found.Add(new Slot { Id = GetText(raw, "slot"), Time = unix, Path = GetText(raw, "slotDir"), Hash = GetText(raw, "hash"),
                Label = GetText(raw, "slot") + "    " + GetText(raw, "title") + "    " + date });
        }
        found.Sort((a,b) => b.Time.CompareTo(a.Time));
        slots.BeginUpdate();
        try {
            slots.Items.Clear();
            slots.Items.AddRange(found.ToArray());
            int ix = preserve && editingSlot != null ? found.FindIndex(s => s.Id == editingSlot)
                : Math.Max(0, found.FindIndex(s => String.Equals(s.Path, preferred, StringComparison.OrdinalIgnoreCase)));
            slots.SelectedIndex = found.Count == 0 ? -1 : ix;
        } finally { slots.EndUpdate(); }
        var selected = slots.SelectedItem as Slot;
        ShowDestination(selected);
        if (selected == null) {
            ClearWallet();
            foreach (var field in fields) if (draft.ContainsKey(field.Key)) {
                field.Input.Maximum = Math.Max(field.Input.Maximum, draft[field.Key]);
                field.Input.Value = draft[field.Key];
            }
            var notes = new List<string>();
            foreach (Dictionary<string, object> item in (IEnumerable)result["issues"])
                notes.Add(GetText(item, "slot") + " " + GetText(item, "reason"));
            status.Text = notes.Count > 0 ? String.Join("\r\n", notes) : editingSlot == null
                ? "这个目录中没有找到剧情存档。" : editingSlot + " 暂时不可读，已保留待改金额。";
            return;
        }
        BindDraft(selected);
        bool sourceChanged = previous == null || previous.Hash != selected.Hash || previous.Path != selected.Path;
        if (preserve && !sourceChanged && Array.Exists(fields, f => f.Editable)) {
            if (previousKey != nextKey) status.Text = "保存位置已更新。此前：" + previousPreview + " 当前：" + destination.Text;
            return;
        }
        ClearWallet();
        await ReadSelectedWallets();
        if (preserve && draft.Count > 0) status.Text = selected.Id + " 已重新读取，待改金额已保留。请核对当前金额和保存位置。\r\n" + status.Text;
    }

    private async Task InspectSlot()
    {
        if (busy) return;
        RememberInput();
        var selected = slots.SelectedItem as Slot;
        if (selected != null) BindDraft(selected);
        ShowDestination(selected);
        SetBusy(true);
        ClearWallet();
        try { await ReadSelectedWallets(); }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    private void ShowDestination(Slot source)
    {
        if (nextTarget == null) { destination.Text = ""; return; }
        if (nextKey == null) { destination.Text = GetText(nextTarget, "error"); return; }
        string target = GetText(nextTarget, "slot");
        string kind = pin.Length > 0 ? "固定测试槽" : nextTarget.ContainsKey("previousTitle") ? "最旧手动槽" : "空手动槽";
        destination.Text = "来源 " + (source == null ? "—" : source.Id) + " → " + kind + " " + target;
        if (nextTarget.ContainsKey("previousTitle"))
            destination.Text += "\r\n覆盖前将备份「" + GetText(nextTarget, "previousTitle") + "」  " +
                BackupDialog.Date(nextTarget, "previousSavedUnixSeconds");
        if (Convert.ToBoolean(nextTarget["needsReview"]))
            destination.Text += nextTarget.ContainsKey("previousTitle") ? "  ·  固定槽已变化，请核对后保存。" : "  ·  原档已移走，保存时可确认重建。";
    }

    private async Task SetTestSlot()
    {
        if (busy) return;
        RememberInput();
        bool clear = pin.Length > 0;
        var args = Arguments();
        args["expectedPin"] = pin;
        args["clear"] = clear;
        if (!clear) { args["slotDir"] = output.Text; args["expectedSourceHash"] = writtenHash; }
        SetBusy(true);
        try {
            await Task.Run(() => Runner.Call("setTestSlot", args));
            await RefreshSlots(null, true);
            status.Text = clear ? "已恢复普通保存。" : "后续测试将写入这个固定手动槽。";
        } catch (Exception ex) { status.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    private void ShowResult(Dictionary<string, object> result)
    {
        resultRoot = root.Text;
        output.Text = GetText(result, "path");
        output.SelectionStart = output.TextLength;
        writtenHash = GetText(result, "hash");
        backupPath = GetText(result, "backupPath");
        backupName = GetText(result, "backupName");
    }

    private async Task ReadSelectedWallets()
    {
        var selected = slots.SelectedItem as Slot;
        if (selected == null) return;
        status.Text = "正在读取存档资金…";
        var args = Arguments();
        args["slotDir"] = selected.Path;
        args["expectedSourceHash"] = selected.Hash;
        var result = await Task.Run(() => Runner.Call("inspect", args));
        var wallets = (Dictionary<string, object>)result["wallets"];
        var notes = new List<string>();
        foreach (var field in fields) {
            var wallet = (Dictionary<string, object>)wallets[field.Key];
            string reason = GetText(wallet, "reason");
            hints.SetToolTip(field.Current, reason);
            if (!String.IsNullOrWhiteSpace(reason)) notes.Add(field.Name + "：" + reason);
            bool hasCash = wallet["cash"] != null;
            field.Original = hasCash ? Convert.ToInt32(wallet["cash"]) : 0;
            field.Current.Text = hasCash ? "$" + field.Original.ToString("N0") : "—";
            int max = field.Key == "checking" ? Convert.ToInt32(wallet["max"]) : 20000;
            field.Editable = hasCash && Convert.ToBoolean(wallet["available"]);
            field.Limit = max;
            int wanted;
            if (!draft.TryGetValue(field.Key, out wanted)) wanted = Math.Max(0, Math.Min(max, field.Original));
            field.Input.Maximum = Math.Max(max, wanted);
            field.Input.Value = wanted;
            field.Range.Text = field.Editable ? "$0 – $" + max.ToString("N0") : "不可修改";
        }
        status.Text = notes.Count == 0 ? "可同时修改多项金额，点击保存后写入同一份手动档。" : String.Join("\r\n", notes);
    }

    private async Task CreateSlot()
    {
        var selected = slots.SelectedItem as Slot;
        if (busy || selected == null || nextKey == null) return;
        var amounts = new Dictionary<string, int>();
        var changes = new List<string>();
        foreach (var field in fields) {
            int value = Decimal.ToInt32(field.Input.Value);
            if ((draft.ContainsKey(field.Key) && !field.Editable) || (field.Editable && value > field.Limit)) {
                status.Text = field.Name + "的待改金额超出当前存档支持的范围，请调整金额或重新选择来源档。";
                return;
            }
            if (field.Editable && value != field.Original) {
                amounts.Add(field.Key, value);
                changes.Add(field.Name + " $" + field.Original.ToString("N0") + " → $" + value.ToString("N0"));
            }
        }
        if (amounts.Count == 0) { status.Text = "请先在目标金额栏修改至少一项。"; return; }
        RememberInput();
        var args = Arguments();
        args["slotDir"] = selected.Path;
        args["amounts"] = amounts;
        args["expectedSourceHash"] = selected.Hash;
        args["expectedDestination"] = nextKey;
        args["expectedPin"] = pin;
        string problem = null;
        SetBusy(true);
        try {
            if (Convert.ToBoolean(nextTarget["needsReview"])) {
                if (MessageBox.Show(this, destination.Text + "\r\n将本次资金修改写到这个位置吗？",
                    "核对固定测试槽", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) { status.Text = "已保留草稿。"; return; }
                args["reviewedDestination"] = nextKey;
            }
            status.Text = "正在生成并校验手动存档…";
            var result = await Task.Run(() => Runner.Call("create", args));
            draft.Clear();
            ShowResult(result);
            string message = "已保存到 " + GetText(result, "slot") + "。" + String.Join("，", changes) + "。";
            if (backupPath.Length > 0) message += "\r\n已备份覆盖前的「" + GetText(result, "previousTitle") + "」。";
            if (result.ContainsKey("pinWarning")) message += "\r\n" + GetText(result, "pinWarning");
            try { await RefreshSlots(output.Text); }
            catch (Exception ex) { message += "\r\n刷新列表时遇到问题：" + ex.Message; }
            status.Text = message;
        }
        catch (Exception ex) { problem = ex.Message; }
        finally { SetBusy(false); }
        if (problem != null) {
            await LoadSlots(true);
            status.Text = problem + (nextKey == null ? "\r\n" + status.Text : "");
        }
    }

    private async Task RestoreBackup(string thisBackup = null)
    {
        if (busy) return;
        RememberInput();
        var args = Arguments();
        if (thisBackup != null) args["name"] = thisBackup;
        SetBusy(true);
        try {
            var result = await Task.Run(() => Runner.Call("backups", args));
            args.Remove("name");
            using (var dialog = new BackupDialog((IEnumerable)result["rows"], args, thisBackup != null)) {
                var answer = dialog.ShowDialog(this);
                await dialog.PendingPreview;
                if (answer != DialogResult.OK) return;
                var row = dialog.Selection;
                args["scope"] = row["scope"];
                args["name"] = row["name"];
                args["expectedDestination"] = row["targetKey"];
            }
            status.Text = "正在校验备份并还原原槽…";
            var restored = await Task.Run(() => Runner.Call("restore", args));
            ShowResult(restored);
            string message = restored.ContainsKey("alreadyRestored") ? "原槽已是所选备份。" :
                "已还原 " + GetText(restored, "slot") + "「" + GetText(restored, "title") + "」。";
            if (backupPath.Length > 0) message += "还原前的进度已备份。";
            try { await RefreshSlots(output.Text); }
            catch (Exception ex) { message += "\r\n" + ex.Message; }
            status.Text = message;
        }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task OpenInventory()
    {
        if (busy || slots.SelectedItem == null) return;
        RememberInput();
        SetBusy(true);
        try {
            var available = slots.Items.Cast<Slot>().ToArray();
            var initial = new Dictionary<string, Dictionary<string, int>>();
            foreach (var slot in available) {
                Dictionary<string, int> values;
                if (drafts.TryGetValue(Path.Combine(root.Text, slot.Id), out values))
                    initial[slot.Hash] = new Dictionary<string, int>(values);
            }
            using (var dialog = new InventoryDialog(available, (Slot)slots.SelectedItem,
                Arguments(), pin, nextTarget, initial)) {
                UseWaitCursor = false;
                dialog.ShowDialog(this);
                if (dialog.Saved != null) {
                    drafts.Remove(Path.Combine(root.Text, dialog.SavedSourceId));
                    ShowResult(dialog.Saved);
                }
                if (dialog.Saved != null || dialog.PinChanged) {
                    await RefreshSlots(dialog.Saved == null ? null : output.Text, dialog.Saved == null);
                    status.Text = dialog.Message;
                    if (dialog.Saved != null && backupName.Length > 0) status.Text += "\r\n可点「查看本次备份」还原覆盖前的存档。";
                }
            }
        } catch (Exception ex) { status.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task CheckCompatibility()
    {
        if (busy) return;
        var args = Arguments();
        var selected = slots.SelectedItem as Slot;
        if (selected != null) { args["slotDir"] = selected.Path; args["expectedSourceHash"] = selected.Hash; }
        SetBusy(true);
        status.Text = "正在 D 盘副本上分别试写三项金额，再同时试写并回读…";
        try {
            var report = await Task.Run(() => Runner.Call("compatibility", args));
            var lines = new List<string> { Convert.ToBoolean(report["passed"]) ? "所选存档兼容检查通过。" : "存档兼容检查发现问题。" };
            foreach (Dictionary<string, object> item in (IEnumerable)report["checks"])
                lines.Add((Convert.ToBoolean(item["ok"]) ? "通过 · " : "未通过 · ") + GetText(item, "name") + "  " + GetText(item, "detail"));
            foreach (Dictionary<string, object> item in (IEnumerable)report["issues"])
                lines.Add(GetText(item, "slot") + "  " + GetText(item, "reason"));
            status.Text = String.Join("\r\n", lines);
        }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task CheckForUpdate()
    {
        if (busy) return;
        RememberInput();
        SetBusy(true);
        bool restart = false;
        try {
            status.Text = "正在查询 GitHub 正式版…";
            Version latest = await Task.Run(() => ReleaseUpdater.Latest());
            if (latest <= ReleaseUpdater.Current) {
                status.Text = latest == ReleaseUpdater.Current ? "当前已是最新正式版 v" + latest.ToString(3) + "。" :
                    "当前版本 v" + ReleaseUpdater.Current.ToString(3) + "，GitHub 正式版 v" + latest.ToString(3) + "。";
                return;
            }
            string question = "发现 v" + latest.ToString(3) + "。下载、校验后将重启并替换当前程序。";
            if (drafts.Values.Any(values => values.Count > 0)) question += "\r\n本次打开的槽位中有尚未保存的目标金额。";
            if (MessageBox.Show(this, question + "\r\n现在安装吗？", "更新资金工具", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) {
                status.Text = "已取消安装。"; return;
            }
            status.Text = "正在下载并校验 v" + latest.ToString(3) + "…";
            string target = Application.ExecutablePath;
            await Task.Run(() => ReleaseUpdater.Install(target, latest));
            restart = true;
        } catch (Exception ex) { status.Text = "更新未完成。" + ex.Message; }
        finally { SetBusy(false); }
        if (restart) Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) {
            if (watcher != null) watcher.Dispose();
            debounce.Dispose();
            hints.Dispose();
        }
        base.Dispose(disposing);
    }
}
