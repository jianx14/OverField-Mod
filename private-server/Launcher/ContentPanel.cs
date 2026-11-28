using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace OverFieldLauncher {
    // All edits are made on detached JSON dictionaries. Unknown keys survive form edits.
    internal sealed class ContentPanel : UserControl {
        readonly OperationsService service;
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024, RecursionLimit = 128 };
        readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        readonly ListBox notices = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        readonly ListBox activities = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        readonly TableLayoutPanel noticeForm = FormTable(), activityForm = FormTable();
        readonly DataGridView paragraphs = new DataGridView();
        readonly TextBox advanced = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, AcceptsTab = true };
        readonly TextBox result = new TextBox { Dock = DockStyle.Bottom, Height = 100, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Color.White };
        readonly Label state = new Label { Dock = DockStyle.Top, Height = 28, Text = "正在准备内容编辑器…", AutoEllipsis = true };
        readonly FlowLayoutPanel toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        readonly Dictionary<string, Control> noticeFields = new Dictionary<string, Control>();
        readonly Dictionary<string, Control> activityFields = new Dictionary<string, Control>();
        readonly Dictionary<int, string> activityNames = new Dictionary<int, string>();
        readonly ComboBox activityId = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        Dictionary<string, object> document = new Dictionary<string, object>();
        List<Dictionary<string, object>> noticeData = new List<Dictionary<string, object>>(), activityData = new List<Dictionary<string, object>>();
        Dictionary<string, object> selectedNotice, selectedActivity;
        bool filling, busy, dirty, advancedDirty, closing, started, cancelPublish;
        Form host;

        internal bool Busy { get { return busy; } }

        internal ContentPanel(OperationsService service) {
            if (service == null) throw new ArgumentNullException("service");
            this.service = service;
            Dock = DockStyle.Fill;
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.FromArgb(245, 247, 251);
            Padding = new Padding(10);
            Controls.Add(tabs); Controls.Add(result); Controls.Add(state); Controls.Add(toolbar);
            AddButton(toolbar, "重新加载", async delegate { if (AllowReplace()) await LoadServer(); });
            AddButton(toolbar, "打开草稿", async delegate { await OpenDraft(); });
            AddButton(toolbar, "保存草稿", async delegate { await SaveDraft(); });
            AddButton(toolbar, "校验内容", async delegate { await Send(false); });
            AddButton(toolbar, "校验并发布…", async delegate { await Send(true); });
            BuildNotice(); BuildActivity();
            var raw = new TabPage("高级 JSON（保留完整字段）");
            var rawTools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            AddButton(rawTools, "应用 JSON 到表单", delegate { TryApplyAdvanced(); });
            AddButton(rawTools, "从表单刷新 JSON", delegate {
                if (advancedDirty && MessageBox.Show(this, "放弃尚未应用的 JSON 修改？", "高级编辑", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                if (CommitForms()) RefreshAdvanced();
            });
            raw.Controls.Add(advanced); raw.Controls.Add(rawTools); tabs.TabPages.Add(raw);
            advanced.TextChanged += delegate { if (!filling) { advancedDirty = true; MarkDirty(); } };
            tabs.Selecting += delegate(object sender, TabControlCancelEventArgs e) {
                if (filling || busy) return;
                if (tabs.SelectedTab == raw && advancedDirty && !ResolveAdvanced()) { e.Cancel = true; return; }
                if (!CommitForms()) { e.Cancel = true; return; }
                if (e.TabPage == raw) RefreshAdvanced();
            };
            Load += async delegate {
                if (started) return; started = true;
                host = FindForm(); if (host != null) host.FormClosing += HostClosing;
                await LoadServer();
            };
        }

        static TableLayoutPanel FormTable() {
            var p = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(8) };
            p.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
            p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); return p;
        }
        static void AddButton(Control parent, string text, EventHandler action) {
            var b = new Button { Text = text, AutoSize = true, Height = 32, BackColor = Color.White, Margin = new Padding(3) };
            b.Click += action; parent.Controls.Add(b);
        }
        Control Field(TableLayoutPanel table, Dictionary<string, Control> fields, string key, string label, bool check) {
            Control control = check ? (Control)new CheckBox { AutoSize = true } : new TextBox { Dock = DockStyle.Fill };
            fields.Add(key, control); AddRow(table, label, control);
            if (check) ((CheckBox)control).CheckedChanged += delegate { if (!filling) MarkDirty(); };
            else control.TextChanged += delegate { if (!filling) MarkDirty(); };
            return control;
        }
        static void AddRow(TableLayoutPanel p, string label, Control value) {
            int r = p.RowCount++; p.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            p.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 6, 3, 6) }, 0, r);
            value.Margin = new Padding(3, 4, 3, 4); p.Controls.Add(value, 1, r);
        }
        TabPage ListPage(string title, ListBox list, Control editor, EventHandler add, EventHandler remove) {
            var page = new TabPage(title);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 73));
            var left = new Panel { Dock = DockStyle.Fill, MinimumSize = new Size(135, 0) };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
            AddButton(buttons, "新增", add); AddButton(buttons, "删除 / 撤下", remove);
            left.Controls.Add(list); left.Controls.Add(buttons);
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true }; scroll.Controls.Add(editor);
            layout.Controls.Add(left, 0, 0); layout.Controls.Add(scroll, 1, 0); page.Controls.Add(layout); tabs.TabPages.Add(page); return page;
        }
        void BuildNotice() {
            Field(noticeForm, noticeFields, "title", "公告标题", false);
            Field(noticeForm, noticeFields, "noticeId", "公告 ID（正整数）", false);
            Field(noticeForm, noticeFields, "type", "类型 type（整数）", false);
            Field(noticeForm, noticeFields, "orderId", "排序 orderId", false);
            Field(noticeForm, noticeFields, "oriNoticeId", "原公告 oriNoticeId", false);
            Field(noticeForm, noticeFields, "startTime", "开始（Unix 秒，0 不限）", false);
            Field(noticeForm, noticeFields, "endTime", "结束（Unix 秒，0 不限）", false);
            Field(noticeForm, noticeFields, "lastUpdTime", "更新（Unix 秒）", false);
            Field(noticeForm, noticeFields, "imageUrl", "公告图片 URL", false);
            Field(noticeForm, noticeFields, "imageHeight", "图片高度（整数）", false);
            Field(noticeForm, noticeFields, "jumpType", "跳转类型（整数）", false);
            Field(noticeForm, noticeFields, "jumpValue", "跳转目标", false);
            Field(noticeForm, noticeFields, "beforeLoginPopup", "登录前弹窗", true);
            Field(noticeForm, noticeFields, "afterLoginPopup", "登录后弹窗", true);
            Field(noticeForm, noticeFields, "refreshRedPoint", "刷新红点", true);
            paragraphs.Dock = DockStyle.Fill; paragraphs.Height = 240; paragraphs.AutoGenerateColumns = false;
            paragraphs.AllowUserToAddRows = true; paragraphs.AllowUserToDeleteRows = true;
            paragraphs.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            paragraphs.RowHeadersWidth = 25; paragraphs.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            paragraphs.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            foreach (string name in new[] { "orderId", "text", "imageUrl", "imageHeight" }) {
                var col = new DataGridViewTextBoxColumn { Name = name, HeaderText = name == "text" ? "正文（Shift+Enter 换行）" : name, SortMode = DataGridViewColumnSortMode.NotSortable };
                if (name == "text") col.FillWeight = 240;
                paragraphs.Columns.Add(col);
            }
            paragraphs.CellValueChanged += delegate { if (!filling) MarkDirty(); };
            paragraphs.RowsRemoved += delegate { if (!filling) MarkDirty(); };
            AddRow(noticeForm, "正文多段（末行新增）", paragraphs);
            ListPage("公告", notices, noticeForm, delegate { Guard(delegate {
                var n = new Dictionary<string, object> { { "noticeId", NextNoticeId() }, { "title", "新公告" }, { "type", 1 }, { "orderId", noticeData.Count + 1 }, { "startTime", 0 }, { "endTime", 0 }, { "content", new object[0] } };
                noticeData.Add(n); RefreshLists(n, selectedActivity); MarkDirty();
            }); }, delegate { Remove(true); });
            notices.SelectedIndexChanged += delegate {
                if (filling) return;
                var next = Selected(notices);
                if (!CommitForms()) { SelectAgain(notices, selectedNotice); return; }
                selectedNotice = next; FillNotice();
            };
        }
        void BuildActivity() {
            AddRow(activityForm, "活动（来自资源表）", activityId); activityFields.Add("activityId", activityId);
            activityId.SelectedIndexChanged += delegate { if (!filling) MarkDirty(); };
            Field(activityForm, activityFields, "enabled", "启用此活动", true);
            Field(activityForm, activityFields, "startTime", "开始（Unix 秒，0 不限）", false);
            Field(activityForm, activityFields, "endTime", "结束（Unix 秒，0 不限）", false);
            AddRow(activityForm, "说明", new Label { AutoSize = true, MaximumSize = new Size(500, 0), Text = "活动 ID 必须存在于公开 Activity 资源表。关闭启用或删除仅在发布后生效。所有时间均为 UTC Unix 秒，0 的含义由服务端校验。" });
            ListPage("活动", activities, activityForm, delegate { Guard(delegate {
                foreach (int id in activityNames.Keys) {
                    if (activityData.Exists(delegate(Dictionary<string, object> existing) { return Value(existing, "activityId") == id.ToString(CultureInfo.InvariantCulture); })) continue;
                    var a = new Dictionary<string, object> { { "activityId", id }, { "enabled", true }, { "startTime", 0 }, { "endTime", 0 } };
                    activityData.Add(a); RefreshLists(selectedNotice, a); MarkDirty(); return;
                }
                throw new InvalidOperationException("没有可新增的合法活动 ID，请检查活动资源表。");
            }); }, delegate { Remove(false); });
            activities.SelectedIndexChanged += delegate {
                if (filling) return; var next = Selected(activities);
                if (!CommitForms()) { SelectAgain(activities, selectedActivity); return; }
                selectedActivity = next; FillActivity();
            };
        }
        sealed class Item {
            internal Dictionary<string, object> Data; internal string Label;
            public override string ToString() { return Label; }
        }
        sealed class Choice {
            internal int Id; internal string Name;
            public override string ToString() { return Id + " · " + Name; }
        }
        static string Value(Dictionary<string, object> d, string key) {
            object v; return d != null && d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
        }
        static Dictionary<string, object> Selected(ListBox list) { var i = list.SelectedItem as Item; return i == null ? null : i.Data; }
        void SelectAgain(ListBox list, Dictionary<string, object> d) {
            filling = true; try { for (int i = 0; i < list.Items.Count; i++) if (((Item)list.Items[i]).Data == d) list.SelectedIndex = i; } finally { filling = false; }
        }
        void RefreshLists(Dictionary<string, object> n, Dictionary<string, object> a) {
            filling = true;
            try {
                notices.Items.Clear(); activities.Items.Clear();
                foreach (var row in noticeData) notices.Items.Add(new Item { Data = row, Label = Value(row, "noticeId") + " · " + Value(row, "title") });
                foreach (var row in activityData) { string name; int id; int.TryParse(Value(row, "activityId"), out id); activityNames.TryGetValue(id, out name); activities.Items.Add(new Item { Data = row, Label = Value(row, "activityId") + " · " + (name ?? "资源表中未找到") + (Value(row, "enabled").Equals("True", StringComparison.OrdinalIgnoreCase) ? " [启用]" : " [停用]") }); }
                selectedNotice = n != null && noticeData.Contains(n) ? n : (noticeData.Count == 0 ? null : noticeData[0]);
                selectedActivity = a != null && activityData.Contains(a) ? a : (activityData.Count == 0 ? null : activityData[0]);
                for (int i = 0; i < notices.Items.Count; i++) if (((Item)notices.Items[i]).Data == selectedNotice) notices.SelectedIndex = i;
                for (int i = 0; i < activities.Items.Count; i++) if (((Item)activities.Items[i]).Data == selectedActivity) activities.SelectedIndex = i;
            } finally { filling = false; }
            FillNotice(); FillActivity();
        }
        void FillFields(Dictionary<string, Control> fields, Dictionary<string, object> data) {
            foreach (var pair in fields) {
                pair.Value.Enabled = data != null;
                var check = pair.Value as CheckBox;
                if (check != null) check.Checked = Value(data, pair.Key).Equals("True", StringComparison.OrdinalIgnoreCase);
                else if (!(pair.Value is ComboBox)) pair.Value.Text = Value(data, pair.Key);
                pair.Value.Tag = check != null ? (object)check.Checked : pair.Value.Text;
            }
        }
        void FillNotice() {
            filling = true;
            try {
                FillFields(noticeFields, selectedNotice); paragraphs.Rows.Clear(); paragraphs.Enabled = selectedNotice != null;
                if (selectedNotice != null) foreach (var p in Rows(selectedNotice, "content")) {
                    int i = paragraphs.Rows.Add(Value(p, "orderId"), Value(p, "text"), Value(p, "imageUrl"), Value(p, "imageHeight")); paragraphs.Rows[i].Tag = p;
                }
            } finally { filling = false; }
        }
        void FillActivity() {
            filling = true;
            try {
                FillFields(activityFields, selectedActivity); activityId.Items.Clear(); activityId.SelectedIndex = -1;
                foreach (var pair in activityNames) activityId.Items.Add(new Choice { Id = pair.Key, Name = pair.Value });
                int selected; int.TryParse(Value(selectedActivity, "activityId"), out selected);
                for (int i = 0; i < activityId.Items.Count; i++) if (((Choice)activityId.Items[i]).Id == selected) activityId.SelectedIndex = i;
                if (selectedActivity != null && activityId.SelectedIndex < 0) { activityId.Items.Add(new Choice { Id = selected, Name = "未在资源表中找到（发布前需修正）" }); activityId.SelectedIndex = activityId.Items.Count - 1; }
            } finally { filling = false; }
        }
        static List<Dictionary<string, object>> Rows(Dictionary<string, object> d, string key) {
            object value; var rows = new List<Dictionary<string, object>>();
            if (!d.TryGetValue(key, out value) || value == null) return rows;
            var array = value as IEnumerable;
            if (array == null || value is string || value is IDictionary) throw new FormatException(key + " 必须为数组。");
            foreach (object item in array) { var row = item as Dictionary<string, object>; if (row == null) throw new FormatException(key + " 中存在非对象条目。"); rows.Add(row); }
            return rows;
        }
        Dictionary<string, object> Copy(Dictionary<string, object> d) { return json.DeserializeObject(json.Serialize(d)) as Dictionary<string, object>; }
        void ReadFields(Dictionary<string, Control> fields, Dictionary<string, object> target) {
            foreach (var pair in fields) {
                if (pair.Value is ComboBox) continue;
                var check = pair.Value as CheckBox;
                if (check != null) { if (!Object.Equals(check.Checked, pair.Value.Tag)) target[pair.Key] = check.Checked; continue; }
                string text = pair.Value.Text;
                if (Object.Equals(text, pair.Value.Tag)) continue;
                if (pair.Key == "title" || pair.Key == "imageUrl" || pair.Key == "jumpValue") target[pair.Key] = text;
                else { long number; if (!Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) throw new FormatException(pair.Key + " 必须填写整数；时间为 Unix 秒。"); target[pair.Key] = number; }
            }
        }
        bool CommitForms() {
            try {
                paragraphs.EndEdit();
                Dictionary<string, object> n = null, a = null;
                if (selectedNotice != null) {
                    n = Copy(selectedNotice); ReadFields(noticeFields, n);
                    var parts = new List<Dictionary<string, object>>();
                    foreach (DataGridViewRow row in paragraphs.Rows) {
                        if (row.IsNewRow) continue;
                        var original = row.Tag as Dictionary<string, object>; var part = original == null ? new Dictionary<string, object>() : Copy(original);
                        foreach (DataGridViewColumn col in paragraphs.Columns) {
                            string text = Convert.ToString(row.Cells[col.Index].Value, CultureInfo.InvariantCulture) ?? "";
                            if (text == Value(part, col.Name)) continue;
                            if (col.Name == "text" || col.Name == "imageUrl") part[col.Name] = text;
                            else { long number; if (!Int64.TryParse(text, out number)) throw new FormatException("正文 " + col.Name + " 必须为整数。"); part[col.Name] = number; }
                        }
                        parts.Add(part);
                    }
                    n["content"] = parts;
                }
                if (selectedActivity != null) { a = Copy(selectedActivity); ReadFields(activityFields, a); var c = activityId.SelectedItem as Choice; if (c != null) a["activityId"] = c.Id; }
                if (n != null) { selectedNotice.Clear(); foreach (var pair in n) selectedNotice.Add(pair.Key, pair.Value); }
                if (a != null) { selectedActivity.Clear(); foreach (var pair in a) selectedActivity.Add(pair.Key, pair.Value); }
                document["notices"] = noticeData; document["activities"] = activityData;
                return true;
            } catch (Exception ex) { ShowResult("未提交编辑：" + ex.Message); return false; }
        }
        int NextNoticeId() { int id = 900001; while (noticeData.Exists(delegate(Dictionary<string, object> n) { return Value(n, "noticeId") == id.ToString(); })) id++; return id; }
        void Remove(bool notice) {
            Guard(delegate {
                var row = notice ? selectedNotice : selectedActivity; if (row == null) return;
                if (MessageBox.Show(this, "删除后将在下次发布时撤下此条目。当前仅修改草稿，确认删除？", "撤下提示", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                if (notice) noticeData.Remove(row); else activityData.Remove(row);
                RefreshLists(notice ? null : selectedNotice, notice ? selectedActivity : null); MarkDirty();
            });
        }
        void Guard(Action action) { if (busy || !ResolveAdvanced() || !CommitForms()) return; try { action(); } catch (Exception ex) { ShowResult(ex.Message); } }
        void Install(Dictionary<string, object> data) {
            if (data == null) throw new FormatException("内容根节点必须是 JSON 对象。");
            var n = Rows(data, "notices"); var a = Rows(data, "activities");
            // Validate paragraph shape before replacing a live draft.
            foreach (var row in n) Rows(row, "content");
            document = data; noticeData = n; activityData = a; advancedDirty = false;
            RefreshLists(null, null); RefreshAdvanced();
        }
        void RefreshAdvanced() { filling = true; try { document["notices"] = noticeData; document["activities"] = activityData; advanced.Text = json.Serialize(document); advancedDirty = false; } finally { filling = false; } }
        bool TryApplyAdvanced() {
            try { Install(json.DeserializeObject(advanced.Text) as Dictionary<string, object>); MarkDirty(); ShowResult("已应用高级 JSON，完整字段已保留。"); return true; }
            catch (Exception ex) { ShowResult("JSON 未应用，原草稿保留：" + ex.Message); return false; }
        }
        bool ResolveAdvanced() {
            if (!advancedDirty) return true;
            var answer = MessageBox.Show(this, "高级 JSON 尚未应用。是：应用；否：放弃 JSON 编辑；取消：继续编辑。", "未提交编辑", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel) return false;
            if (answer == DialogResult.Yes) return TryApplyAdvanced();
            RefreshAdvanced(); return true;
        }
        void MarkDirty() { dirty = true; state.Text = "草稿已修改，尚未发布（时间单位：UTC Unix 秒）"; }
        void ShowResult(string text) { if (!IsDisposed && !closing) result.Text = DateTime.Now.ToString("HH:mm:ss") + "  " + text; }
        bool AllowReplace() { return !(dirty || advancedDirty) || MessageBox.Show(this, "当前存在未保存草稿。继续将替换所有编辑，是否继续？", "替换草稿", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes; }
        void SetBusy(bool value) { busy = value; if (IsDisposed || closing) return; toolbar.Enabled = !value; tabs.Enabled = !value; UseWaitCursor = value; }
        async Task LoadServer() {
            if (busy || closing) return; SetBusy(true);
            try {
                var data = await Task.Run(delegate { return service.LoadContent(); });
                var names = await Task.Run(delegate { return ReadActivityNames(); });
                if (closing || IsDisposed) return;
                activityNames.Clear(); foreach (var pair in names) activityNames.Add(pair.Key, pair.Value);
                Install(Copy(data)); dirty = false; state.Text = "已加载服务配置；修改后请校验并发布。"; ShowResult("加载完成。合法活动 ID：" + activityNames.Count);
            } catch (Exception ex) { ShowResult("加载失败，现有草稿保留：" + ex.Message); }
            finally { SetBusy(false); }
        }
        Dictionary<int, string> ReadActivityNames() {
            var names = new Dictionary<int, string>();
            var root = json.DeserializeObject(File.ReadAllText(service.ActivityTablePath)) as Dictionary<string, object>;
            object table; if (root == null || !root.TryGetValue("Activity", out table)) throw new FormatException("活动资源表缺少 Activity 节点。");
            foreach (var row in Rows((Dictionary<string, object>)table, "Datas")) {
                int id; if (!Int32.TryParse(Value(row, "ID"), out id) || id <= 0) continue;
                string name = Value(row, "Name"); if (name.Length == 0) name = Value(row, "ActivityName");
                if (name.Length == 0) name = "活动（TextID " + Value(row, "TextID") + "）";
                names[id] = name;
            }
            return names;
        }
        async Task OpenDraft() {
            if (busy || closing || !AllowReplace()) return;
            using (var dialog = new OpenFileDialog { Filter = "JSON 草稿|*.json|所有文件|*.*" }) {
                if (dialog.ShowDialog(this) != DialogResult.OK) return; SetBusy(true);
                try { string text = await Task.Run(delegate { return File.ReadAllText(dialog.FileName); }); if (closing || IsDisposed) return; Install(json.DeserializeObject(text) as Dictionary<string, object>); MarkDirty(); ShowResult("草稿已打开；尚未发布。"); }
                catch (Exception ex) { ShowResult("打开失败，现有草稿保留：" + ex.Message); } finally { SetBusy(false); }
            }
        }
        async Task SaveDraft() {
            if (busy || closing || !ResolveAdvanced() || !CommitForms()) return;
            using (var dialog = new SaveFileDialog { Filter = "JSON 草稿|*.json", FileName = "server-content.draft.json", DefaultExt = "json", AddExtension = true }) {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string text = json.Serialize(document); SetBusy(true);
                try { await Task.Run(delegate { File.WriteAllText(dialog.FileName, text); }); if (closing || IsDisposed) return; dirty = false; state.Text = "草稿已保存到本地，尚未发布。"; ShowResult("草稿保存成功：" + dialog.FileName); }
                catch (Exception ex) { ShowResult("保存失败，编辑内容仍保留：" + ex.Message); } finally { SetBusy(false); }
            }
        }
        async Task Send(bool publish) {
            if (busy || closing || !ResolveAdvanced() || !CommitForms()) return;
            if (publish && MessageBox.Show(this, "将校验并发布当前全部公告和活动；删除的条目会被撤下。确认发布？", "发布确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            string text = json.Serialize(document); cancelPublish = false; SetBusy(true);
            try {
                ShowResult("正在校验…"); string check = await service.CheckContent(text);
                if (closing || IsDisposed) return;
                if (cancelPublish) { ShowResult("校验已结束；由于尝试关闭窗口，本次后续发布已取消，草稿保留。"); return; }
                ShowResult("校验通过：" + check);
                if (publish) {
                    // Never start publishing once the containing window has begun closing.
                    if (closing || IsDisposed || (host != null && (host.Disposing || host.IsDisposed))) return;
                    string response = await service.PublishContent(text);
                    if (closing || IsDisposed) return;
                    dirty = false; state.Text = "当前内容已发布。"; ShowResult("校验：" + check + Environment.NewLine + "发布结果：" + response);
                }
            } catch (Exception ex) { ShowResult("操作失败，草稿完整保留：" + ex.Message); }
            finally { SetBusy(false); }
        }
        void HostClosing(object sender, FormClosingEventArgs e) {
            if (busy) cancelPublish = true;
            if (e.Cancel) return;
            if (!busy && (dirty || advancedDirty) && MessageBox.Show(this, "存在未保存草稿，关闭将放弃编辑。是否关闭？", "未保存草稿", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) { e.Cancel = true; return; }
            closing = true; // A pending validation may finish, but may not advance to PublishContent.
        }
        protected override void Dispose(bool disposing) {
            if (disposing) { closing = true; if (host != null) host.FormClosing -= HostClosing; }
            base.Dispose(disposing);
        }
    }
}
