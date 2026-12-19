// Walkman歌单整理上传工具（M3U8）
// Manage .m3u8 playlists on the device over MTP (or on a local folder),
// upload newly downloaded tracks and re-order them by rule or by hand.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using WpdTool;

[assembly: AssemblyVersion(M3U8Tool.AppInfo.WindowsVersion)]
[assembly: AssemblyFileVersion(M3U8Tool.AppInfo.WindowsVersion)]
[assembly: AssemblyInformationalVersion(M3U8Tool.AppInfo.Version)]
[assembly: AssemblyTitle(M3U8Tool.MainForm.AppName)]
[assembly: AssemblyProduct(M3U8Tool.MainForm.AppName)]
[assembly: AssemblyCompany(M3U8Tool.AppInfo.Author)]
[assembly: AssemblyCopyright("© " + M3U8Tool.AppInfo.Author)]

namespace M3U8Tool
{
    static class AppInfo
    {
        internal const string Version = "2.33";
        internal const string WindowsVersion = Version + ".0.0";
        internal const string Author = "Blizzard311";
    }

    static class Program
    {
        public static readonly string LogPath =
            Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "playlist-tool.log");

        public static void LogErr(Exception ex)
        {
            try { File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + ex + "\r\n"); }
            catch { }
        }

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => { LogErr(e.Exception); MessageBox.Show(e.Exception.Message, "未处理的错误", MessageBoxButtons.OK, MessageBoxIcon.Error); };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => LogErr(e.ExceptionObject as Exception);
            try
            {
                bool smoke = args.Length > 0 && args[0] == "--smoke";
                if (!smoke) PromptForUpdate();
                var form = new MainForm();
                // "--smoke" opens the window and closes itself, so an automated
                // check can prove the UI starts without leaving a stray process.
                if (smoke)
                {
                    var t = new System.Windows.Forms.Timer { Interval = 3000 };
                    t.Tick += (s, e) =>
                    {
                        t.Stop();
                        try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "smoke-ok.txt"), "window opened\r\n"); }
                        catch { }
                        form.Close();
                    };
                    t.Start();
                }
                Application.Run(form);
            }
            catch (Exception ex) { LogErr(ex); MessageBox.Show(ex.Message, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        static void PromptForUpdate()
        {
            string latest = UpdateChecker.CheckForUpdate();
            if (latest == null) return;
            var choice = MessageBox.Show(
                "发现新版本 " + latest + "，当前版本为 v" + AppInfo.Version + "。\r\n\r\n要打开 GitHub 发布页吗？",
                "发现更新", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2);
            if (choice != DialogResult.Yes) return;

            try { Process.Start(new ProcessStartInfo(UpdateChecker.ReleasesPage) { UseShellExecute = true }); }
            catch (Exception ex)
            {
                LogErr(ex);
                MessageBox.Show("无法打开浏览器。你可以复制下面的网址访问发布页。\r\n\r\n" + UpdateChecker.ReleasesPage,
                    "无法打开发布页", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    public class MainForm : Form
    {
        internal const string AppName = "Walkman歌单整理上传工具（M3U8）";

        IBackend backend;
        string uploadFolderKey;
        readonly UploadFolderHistory uploadFolders = new UploadFolderHistory(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        PlaylistDoc doc;
        string savedPlaylistText;
        PlaylistSnapshot loadedPlaylist;
        bool updatingPlaylistList;
        bool busy;
        bool closeConfirmed;
        HashSet<string> index = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool indexReady;

        // widgets
        static readonly Color Canvas = Color.FromArgb(237, 242, 247);
        static readonly Color Ink = Color.FromArgb(27, 43, 64);
        static readonly Color Muted = Color.FromArgb(80, 99, 121);
        static readonly Color Border = Color.FromArgb(211, 222, 235);
        static readonly Color Blue = Color.FromArgb(26, 81, 173);
        static readonly Color BlueTint = Color.FromArgb(232, 240, 254);
        static readonly Color Green = Color.FromArgb(26, 104, 77);
        static readonly Color Amber = Color.FromArgb(139, 82, 10);
        const string SaveToWalkmanLabel = "保存到 Walkman";

        Label lblBackend, lblPlaylistName, lblPlaylistState;
        Button btnConnect, btnOpenFolder, btnRefresh;
        ListBox lstPlaylists;
        ListView lvTracks;
        Button btnNewPl, btnDelPl, btnRenPl, btnSync, btnLoadPl;
        Button btnAddLocal, btnAddRemote, btnDelTrack, btnUp, btnDown, btnSaveDev, btnMore;
        ToolStripMenuItem menuExport;
        CheckBox chkAutoSort, chkCompanions;
        StatusStrip status;
        ToolStripStatusLabel statusLabel;
        ToolStripProgressBar progress;

        public MainForm()
        {
            SuspendLayout();
            Text = AppName;
            Width = 1320;
            Height = 830;
            MinimumSize = new Size(990, 625);
            StartPosition = FormStartPosition.CenterScreen;
            var fonts = FontFamily.Families.Select(f => f.Name).ToList();
            string family = new[] { "Microsoft YaHei UI", "Noto Sans CJK SC" }.FirstOrDefault(fonts.Contains)
                ?? SystemFonts.MessageBoxFont.Name;
            Font = new Font(family, 10f);
            BackColor = Canvas;
            ForeColor = Ink;

            var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));
            shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));

            var workspace = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(22, 18, 22, 16),
                Margin = Padding.Empty
            };
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 302));
            workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            workspace.Controls.Add(BuildPlaylistPane(), 0, 0);
            workspace.Controls.Add(BuildTrackPane(), 1, 0);

            status = new StatusStrip
            {
                Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(22, 0, 22, 0),
                BackColor = Color.White, ForeColor = Muted, Font = Font
            };
            statusLabel = new ToolStripStatusLabel("正在启动…") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            progress = new ToolStripProgressBar { Visible = false, Style = ProgressBarStyle.Marquee, Width = 140 };
            status.Items.Add(statusLabel);
            status.Items.Add(progress);
            status.Items.Add(new ToolStripStatusLabel("v" + AppInfo.Version + " · " + AppInfo.Author));

            shell.Controls.Add(BuildConnectionHeader(), 0, 0);
            shell.Controls.Add(workspace, 0, 1);
            shell.Controls.Add(status, 0, 2);
            Controls.Add(shell);

            Load += (s, e) =>
            {
                var workArea = Screen.FromControl(this).WorkingArea;
                Size = new Size(Math.Min(Width, workArea.Width), Math.Min(Height, workArea.Height));
                var dpi = CurrentAutoScaleDimensions;
                lstPlaylists.ItemHeight = (int)Math.Round(34 * dpi.Height / 96);
                lvTracks.Columns[0].Width = (int)Math.Round(48 * dpi.Width / 96);
                lvTracks.Columns[3].Width = (int)Math.Round(86 * dpi.Width / 96);
                FitTrackColumns();
                BeginInvoke((Action)(() => ConnectDevice(true)));
            };
            UpdatePlaylistHeading();
            EnableUi(false);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(true);
        }

        Control BuildConnectionHeader()
        {
            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(24, 14, 24, 12),
                BackColor = Color.White, Margin = Padding.Empty
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 306));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            header.Controls.Add(Heading(AppName, 18f), 0, 0);
            lblBackend = new Label
            {
                Text = "● 未连接 Walkman", ForeColor = Muted, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Margin = Padding.Empty
            };
            header.Controls.Add(lblBackend, 0, 1);

            btnConnect = MkButton("连接 Walkman", 136, Blue);
            btnOpenFolder = MkButton("打开本地文件夹…", 156);
            btnConnect.Click += (s, e) => ConnectDevice();
            btnOpenFolder.Click += (s, e) => OpenLocalFolder();
            var actions = ActionBar(btnOpenFolder, btnConnect);
            actions.FlowDirection = FlowDirection.RightToLeft;
            actions.Padding = new Padding(0, 12, 0, 0);
            header.Controls.Add(actions, 1, 0);
            header.SetRowSpan(actions, 2);
            return header;
        }

        Control BuildPlaylistPane()
        {
            var pane = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(14, 14, 14, 10),
                Margin = new Padding(0, 0, 14, 0), BackColor = Color.White
            };
            pane.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            pane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
            pane.Controls.Add(Heading("歌单", 14f), 0, 0);

            lstPlaylists = new ListBox
            {
                Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None,
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 34,
                BackColor = Color.White, ForeColor = Ink, Margin = new Padding(0, 0, 0, 8)
            };
            lstPlaylists.DrawItem += DrawPlaylistItem;
            lstPlaylists.SelectedIndexChanged += (s, e) => ChangePlaylistSelection();

            btnNewPl = MkButton("新建歌单", 107, Blue);
            btnRefresh = MkButton("刷新歌单", 105);
            btnDelPl = MkButton("删除歌单", 84);
            btnRenPl = MkButton("重命名", 64);
            btnLoadPl = MkButton("重新载入", 90);
            btnNewPl.Click += (s, e) => NewPlaylist();
            btnRefresh.Click += (s, e) => RefreshPlaylists();
            btnDelPl.Click += (s, e) => DeletePlaylist();
            btnRenPl.Click += (s, e) => RenamePlaylist();
            btnLoadPl.Click += (s, e) => ConfirmPlaylistChange(LoadSelectedPlaylist);

            pane.Controls.Add(ActionBar(btnNewPl, btnRefresh), 0, 1);
            pane.Controls.Add(lstPlaylists, 0, 2);
            var footer = ActionBar(btnRenPl, btnDelPl, btnLoadPl);
            footer.Padding = new Padding(0, 6, 0, 0);
            pane.Controls.Add(footer, 0, 3);
            return pane;
        }

        Control BuildTrackPane()
        {
            var pane = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(20, 14, 20, 8),
                Margin = Padding.Empty, BackColor = Color.White
            };
            pane.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            pane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

            lvTracks = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true,
                HideSelection = false, AllowDrop = true, GridLines = false, BorderStyle = BorderStyle.FixedSingle,
                HeaderStyle = ColumnHeaderStyle.Nonclickable, OwnerDraw = true, Margin = Padding.Empty,
                BackColor = Color.White, ForeColor = Ink
            };
            lvTracks.Columns.Add("#", 48, HorizontalAlignment.Left);
            lvTracks.Columns.Add("曲目", 350);
            lvTracks.Columns.Add("相对路径", 410);
            lvTracks.Columns.Add("状态", 86);
            lvTracks.DrawColumnHeader += DrawTrackColumnHeader;
            lvTracks.DrawItem += (s, e) => { e.DrawDefault = true; };
            lvTracks.DrawSubItem += (s, e) => { e.DrawDefault = true; };
            lvTracks.SizeChanged += (s, e) => FitTrackColumns();
            lvTracks.ItemDrag += (s, e) => { try { lvTracks.DoDragDrop(e.Item, DragDropEffects.Move); } catch { } };
            lvTracks.DragEnter += LvDragEnter;
            lvTracks.DragOver += LvDragOver;
            lvTracks.DragDrop += LvDragDrop;

            btnAddLocal = MkButton("上传本地文件…", 146, Blue);
            btnAddRemote = MkButton("添加设备曲目…", 144);
            btnSync = MkButton("从设备文件夹同步…", 172);
            btnDelTrack = MkButton("移除选中", 94);
            btnUp = MkButton("上移", 60);
            btnDown = MkButton("下移", 60);
            btnMore = MkButton("更多 ▾", 80);
            btnAddLocal.Click += (s, e) => AddLocalFiles();
            btnAddRemote.Click += (s, e) => AddRemoteTracks();
            btnSync.Click += (s, e) => SyncFromFolder();
            btnDelTrack.Click += (s, e) => RemoveSelected();
            btnUp.Click += (s, e) => MoveSelected(-1);
            btnDown.Click += (s, e) => MoveSelected(1);
            var menu = new ContextMenuStrip { Font = Font };
            menu.Items.Add("置顶", null, (s, e) => MoveToEdge(true));
            menu.Items.Add("置底", null, (s, e) => MoveToEdge(false));
            menu.Items.Add("按规则排序", null, (s, e) =>
            {
                if (doc == null) return;
                doc.Items.Sort(new Rules.PathComparer());
                RefreshTracks();
                SetStatus("已按规则排序。");
            });
            menu.Items.Add("建立文件索引", null, (s, e) => BuildIndex());
            menu.Items.Add(new ToolStripSeparator());
            menuExport = (ToolStripMenuItem)menu.Items.Add("导出到本地…", null, (s, e) => ExportLocal());
            menu.Items.Add("放弃修改", null, (s, e) => ConfirmPlaylistChange(LoadSelectedPlaylist));
            btnMore.ContextMenuStrip = menu;
            btnMore.Click += (s, e) => menu.Show(btnMore, new Point(0, btnMore.Height));

            chkAutoSort = new CheckBox
            {
                Text = "添加后自动按规则排序", AutoSize = true, Checked = true, ForeColor = Muted,
                Margin = new Padding(0, 8, 20, 0)
            };
            chkCompanions = new CheckBox
            {
                Text = "同时上传同名歌词和封面", AutoSize = true, Checked = true, ForeColor = Muted,
                Margin = new Padding(0, 8, 0, 0)
            };
            pane.Controls.Add(BuildTrackHeading(), 0, 0);
            var transfers = ActionBar(btnAddLocal, btnAddRemote, btnSync);
            transfers.Padding = new Padding(0, 6, 0, 0);
            pane.Controls.Add(transfers, 0, 1);
            pane.Controls.Add(ActionBar(btnUp, btnDown, btnDelTrack, btnMore), 0, 2);
            pane.Controls.Add(lvTracks, 0, 3);
            pane.Controls.Add(ActionBar(chkAutoSort, chkCompanions), 0, 4);
            return pane;
        }

        Control BuildTrackHeading()
        {
            var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 147));
            heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            heading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            lblPlaylistName = Heading("未选择歌单", 18f);
            lblPlaylistState = new Label
            {
                ForeColor = Muted, Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft
            };

            btnSaveDev = MkButton(SaveToWalkmanLabel, 142);
            btnSaveDev.FlatAppearance.BorderSize = 0;
            btnSaveDev.FlatAppearance.MouseOverBackColor = Color.FromArgb(20, 65, 145);
            btnSaveDev.FlatAppearance.MouseDownBackColor = Color.FromArgb(17, 54, 121);
            btnSaveDev.EnabledChanged += (s, e) =>
            {
                btnSaveDev.BackColor = btnSaveDev.Enabled ? Blue : Canvas;
                btnSaveDev.ForeColor = btnSaveDev.Enabled ? Color.White : Muted;
            };
            btnSaveDev.Click += (s, e) => SaveToDevice();
            var save = ActionBar(btnSaveDev);
            save.FlowDirection = FlowDirection.RightToLeft;
            save.Padding = new Padding(0, 12, 0, 0);
            heading.Controls.Add(lblPlaylistName, 0, 0);
            heading.Controls.Add(lblPlaylistState, 0, 1);
            heading.Controls.Add(save, 1, 0);
            heading.SetRowSpan(save, 2);
            return heading;
        }

        Label Heading(string title, float size)
        {
            return new Label
            {
                Text = title, Font = new Font(Font.FontFamily, size, FontStyle.Bold), Dock = DockStyle.Fill,
                Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
            };
        }

        static FlowLayoutPanel ActionBar(params Control[] actions)
        {
            var row = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
            row.Controls.AddRange(actions);
            return row;
        }

        static Button MkButton(string text, int width, Color? accent = null)
        {
            var button = new Button
            {
                Text = text, Width = width, Height = 34, Margin = new Padding(0, 0, 5, 0),
                FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
                BackColor = accent.HasValue ? BlueTint : Color.White, ForeColor = accent ?? Ink
            };
            button.FlatAppearance.BorderColor = accent.HasValue ? Color.FromArgb(185, 205, 242) : Border;
            button.FlatAppearance.MouseOverBackColor = Canvas;
            return button;
        }

        void DrawPlaylistItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var bounds = Rectangle.Inflate(e.Bounds, -1, -2);
            using (var brush = new SolidBrush(selected ? BlueTint : Color.White))
                e.Graphics.FillRectangle(brush, bounds);
            if (selected)
            {
                using (var brush = new SolidBrush(Blue))
                    e.Graphics.FillRectangle(brush, bounds.Left, bounds.Top, 3, bounds.Height);
            }
            bounds.Inflate(-11, 0);
            TextRenderer.DrawText(e.Graphics, (string)lstPlaylists.Items[e.Index], e.Font, bounds, selected ? Blue : Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            e.DrawFocusRectangle();
        }

        void FitTrackColumns()
        {
            int width = lvTracks.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2;
            int details = Math.Max(0, width - lvTracks.Columns[0].Width - lvTracks.Columns[3].Width);
            lvTracks.Columns[1].Width = details * 46 / 100;
            lvTracks.Columns[2].Width = details - lvTracks.Columns[1].Width;
        }

        void DrawTrackColumnHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            using (var brush = new SolidBrush(Canvas)) e.Graphics.FillRectangle(brush, e.Bounds);
            using (var pen = new Pen(Border))
                e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            var bounds = Rectangle.Inflate(e.Bounds, -5, 0);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, Font, bounds, Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        // ------------------------------------------------------------ plumbing
        void SetStatus(string s)
        {
            if (InvokeRequired) { try { BeginInvoke((Action)(() => SetStatus(s))); } catch { } return; }
            statusLabel.Text = s;
        }

        void EnableUi(bool on)
        {
            btnConnect.Enabled = btnOpenFolder.Enabled = on;
            foreach (var c in new Control[] { lstPlaylists, btnNewPl, btnSync, btnAddLocal, btnAddRemote,
                btnDelTrack, btnUp, btnDown, btnMore, chkAutoSort, chkCompanions, lvTracks, btnRefresh })
                c.Enabled = on && backend != null;
            UpdatePlaylistActions(on);
        }

        void UpdatePlaylistActions(bool on)
        {
            bool hasSelection = on && lstPlaylists.SelectedItem != null;
            btnRenPl.Enabled = btnDelPl.Enabled = btnLoadPl.Enabled = hasSelection;
            btnSaveDev.Enabled = menuExport.Enabled = on && doc != null;
        }

        void SetBackendLabel()
        {
            if (backend == null)
            {
                lblBackend.Text = "● 未连接 Walkman";
                lblBackend.ForeColor = Muted;
            }
            else
            {
                lblBackend.Text = "● " + backend.Label;
                lblBackend.ForeColor = backend.IsRemote ? Green : Blue;
            }
            btnSaveDev.Text = backend != null && !backend.IsRemote ? "保存到电脑" : SaveToWalkmanLabel;
        }

        void RunBg(string statusText, Action work, Action after) { RunBg(statusText, work, after, false); }

        void RunBg(string statusText, Action work, Action after, bool quiet)
        {
            if (busy) return;
            busy = true;
            EnableUi(false);
            progress.Visible = true;
            SetStatus(statusText);
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                Exception err = null;
                try { work(); }
                catch (OperationCanceledException ex) { err = ex; }
                catch (Exception ex) { err = ex; Program.LogErr(ex); }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        busy = false;
                        progress.Visible = false;
                        EnableUi(true);
                        if (err is OperationCanceledException) { SetStatus("操作已取消。"); return; }
                        if (err != null)
                        {
                            SetBackendLabel();
                            SetStatus(quiet ? "未能自动连接 Walkman。可以重试连接或打开本地文件夹。"
                                : "出错：" + err.Message.Replace("\r\n", " "));
                            if (!quiet) MessageBox.Show(this, err.Message, "出错", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                        else if (after != null) after();
                    }));
                }
                catch { }
            });
        }

        // ------------------------------------------------------------- connect
        void ConnectDevice() { ConfirmPlaylistChange(() => ConnectDevice(false)); }

        void ConnectDevice(bool quiet)
        {
            WpdBackend next = null;
            string nextUploadFolderKey = null;
            RunBg("正在查找并连接设备…", () =>
            {
                var devices = WpdSession.FindDevices();
                if (devices.Count == 0)
                    throw new Exception("没有找到便携设备。\r\n请确认 Walkman 已用 USB 连接电脑，并且屏幕已解锁。");
                var matches = devices.Where(d => IsWalkmanName(d.Name)).ToList();
                DeviceInfo pick;
                if (matches.Count == 1) pick = matches[0];
                else if (quiet) throw new IOException("请点击「连接 Walkman」并选择设备。");
                else pick = ChooseTarget("选择要连接的设备", devices, d => d.Name);
                var s = new WpdSession();
                try
                {
                    Func<List<WpdEntry>, WpdEntry> choose = null;
                    if (!quiet) choose = volumes => ChooseTarget("选择 Walkman 存储卷", volumes, volume => volume.Name);
                    s.Open(pick.Id, "NW-A306", pick.Name, choose);
                    const string musicFolder = "Music";
                    next = new WpdBackend(s, musicFolder);
                    nextUploadFolderKey = string.Join("\0", new[] { pick.Id, s.StorageName, musicFolder });
                }
                catch { s.Dispose(); throw; }
                if (backend != null) backend.Dispose();
            }, () => UseBackend(next, nextUploadFolderKey), quiet);
        }

        internal static bool IsWalkmanName(string name)
        {
            return !string.IsNullOrEmpty(name) && (name.IndexOf("WALKMAN", StringComparison.OrdinalIgnoreCase) >= 0
                || name.StartsWith("NW-", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("NWZ-", StringComparison.OrdinalIgnoreCase));
        }

        T ChooseTarget<T>(string title, List<T> options, Func<T, string> label)
        {
            int selected = (int)Invoke((Func<int>)(() =>
            {
                using (var dialog = new Form { Text = title, StartPosition = FormStartPosition.CenterParent,
                    FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
                    ClientSize = new Size(380, 86) })
                {
                    dialog.SuspendLayout();
                    var list = new ComboBox { Left = 12, Top = 12, Width = 356, DropDownStyle = ComboBoxStyle.DropDownList };
                    foreach (var option in options) list.Items.Add(label(option) ?? "未知设备");
                    if (options.Count == 1) list.SelectedIndex = 0;
                    var ok = new Button { Text = "确定", Left = 208, Top = 48, Width = 76,
                        Enabled = list.SelectedIndex >= 0, DialogResult = DialogResult.OK };
                    var cancel = new Button { Text = "取消", Left = 292, Top = 48, Width = 76, DialogResult = DialogResult.Cancel };
                    list.SelectedIndexChanged += (sender, args) => ok.Enabled = list.SelectedIndex >= 0;
                    dialog.Controls.AddRange(new Control[] { list, ok, cancel });
                    dialog.AcceptButton = ok;
                    dialog.CancelButton = cancel;
                    dialog.AutoScaleDimensions = new SizeF(96f, 96f);
                    dialog.AutoScaleMode = AutoScaleMode.Dpi;
                    dialog.ResumeLayout(true);
                    return dialog.ShowDialog(this) == DialogResult.OK ? list.SelectedIndex : -1;
                }
            }));
            if (selected < 0) throw new OperationCanceledException();
            return options[selected];
        }

        void OpenLocalFolder()
        {
            string path;
            using (var d = new FolderBrowserDialog())
            {
                d.Description = "选择一个本地文件夹作为歌单根目录（相当于设备上的 Music 文件夹）";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                path = d.SelectedPath;
            }
            ConfirmPlaylistChange(() =>
            {
                if (backend != null) backend.Dispose();
                UseBackend(new FsBackend(path));
            });
        }

        void UseBackend(IBackend next, string walkmanUploadKey = null)
        {
            backend = next;
            uploadFolderKey = walkmanUploadKey;
            index.Clear();
            indexReady = false;
            SetPlaylistList(new string[0], null);
            SetPlaylistDocument(null);
            SetBackendLabel();
            RefreshPlaylists();
        }

        // ----------------------------------------------------------- playlists
        // A named file with no verified snapshot must stay protected like an edit,
        // but must not be saved as a new draft or overwritten without a reload.
        bool WriteUnverified
        {
            get { return savedPlaylistText != null && loadedPlaylist == null; }
        }

        internal bool HasUnsavedPlaylist()
        {
            return doc != null && (loadedPlaylist == null || doc.Serialize() != savedPlaylistText);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.CloseReason == CloseReason.UserClosing && busy)
            {
                e.Cancel = true;
                SetStatus("操作正在进行，请在完成后关闭窗口。");
                return;
            }
            if (e.Cancel || e.CloseReason != CloseReason.UserClosing || closeConfirmed || !HasUnsavedPlaylist()) return;

            e.Cancel = true;
            ConfirmPlaylistChange(() => BeginInvoke((Action)(() =>
            {
                closeConfirmed = true;
                try { Close(); }
                finally { closeConfirmed = false; }
            })));
        }

        void ConfirmPlaylistChange(Action next)
        {
            if (busy) return;
            if (!HasUnsavedPlaylist()) { next(); return; }
            if (WriteUnverified)
            {
                if (MessageBox.Show(this, "未能核对写入后的歌单，继续可能丢失当前编辑。\r\n"
                    + "如需保留，请先选择「否」，再通过「更多」导出副本。\r\n\r\n仍要继续吗？",
                    "保存结果未核实", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) == DialogResult.Yes) next();
                return;
            }

            var choice = MessageBox.Show(this, "当前歌单有未保存的修改。\r\n是否先保存？",
                "未保存的修改", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button3);
            if (choice == DialogResult.Yes) SavePlaylist(next);
            else if (choice == DialogResult.No) next();
        }

        void ChangePlaylistSelection()
        {
            if (busy || updatingPlaylistList) return;
            string selected = lstPlaylists.SelectedItem as string;
            SetPlaylistSelection(savedPlaylistText == null ? null : doc.Name);
            ConfirmPlaylistChange(() => LoadPlaylist(selected));
        }

        void SetPlaylistSelection(string selected)
        {
            updatingPlaylistList = true;
            try { lstPlaylists.SelectedItem = selected; }
            finally { updatingPlaylistList = false; }
        }

        void SetPlaylistList(IEnumerable<string> names, string selected)
        {
            var sorted = names.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
            updatingPlaylistList = true;
            lstPlaylists.BeginUpdate();
            try
            {
                lstPlaylists.Items.Clear();
                lstPlaylists.Items.AddRange(sorted);
                lstPlaylists.SelectedItem = selected;
            }
            finally
            {
                lstPlaylists.EndUpdate();
                updatingPlaylistList = false;
            }
        }

        void RefreshPlaylists()
        {
            if (backend == null) return;
            string keep = lstPlaylists.SelectedItem as string;
            bool keepEdits = HasUnsavedPlaylist();
            List<string> list = null;
            RunBg("正在读取歌单列表…", () =>
            {
                list = backend.List("").Where(e => !e.IsFolder && IsPlaylistName(e.Name)).Select(e => e.Name).ToList();
            },
            () =>
            {
                SetPlaylistList(list, keep);
                SetStatus(string.Format("共 {0} 个歌单。", list.Count));
                if (keepEdits)
                {
                    // A removed file becomes a draft so saving cannot overwrite
                    // a different playlist that later takes the same name.
                    if (lstPlaylists.SelectedItem == null)
                    {
                        savedPlaylistText = null;
                        loadedPlaylist = null;
                        UpdatePlaylistActions(true);
                    }
                    UpdatePlaylistHeading();
                    return;
                }
                LoadSelectedPlaylist();
            });
        }

        void LoadSelectedPlaylist()
        {
            LoadPlaylist(lstPlaylists.SelectedItem as string);
        }

        void LoadPlaylist(string name)
        {
            if (busy || backend == null) return;
            if (name == null)
            {
                SetPlaylistSelection(null);
                SetPlaylistDocument(null);
                return;
            }
            PlaylistDoc loaded = null;
            PlaylistSnapshot original = null;
            RunBg("正在载入 " + name + " …", () =>
            {
                original = backend.ReadPlaylist(name);
                string text = PlaylistDoc.Decode(name, original.Bytes, backend.FileExists, (utf, gbk) =>
                    ChooseTarget("选择歌单编码 · " + name, new List<bool> { false, true },
                        useGbk => useGbk ? "GBK · " + gbk : "UTF-8 · " + utf));
                loaded = PlaylistDoc.Parse(name, text, backend.FileExists);
            },
            () =>
            {
                SetPlaylistSelection(name);
                SetPlaylistDocument(loaded, original);
                SetStatus(string.Format("已载入 {0}：{1} 首。", doc.Name, doc.Items.Count));
            });
        }

        internal void SetPlaylistDocument(PlaylistDoc playlist, PlaylistSnapshot snapshot = null)
        {
            doc = playlist;
            loadedPlaylist = snapshot;
            savedPlaylistText = playlist == null ? null : playlist.Serialize();
            ApplyIndex();
            RefreshTracks();
        }

        static bool IsPlaylistName(string name)
        {
            return !string.IsNullOrEmpty(name) && (name.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase));
        }

        string AskPlaylistName(string title, string prompt, string initialName)
        {
            string name = InputForm.Ask(this, title, prompt, initialName);
            if (string.IsNullOrWhiteSpace(name)) return null;
            name = name.Trim();
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0)
            {
                MessageBox.Show(this, "请输入歌单文件名。", "文件名无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            return IsPlaylistName(name) ? name : name + ".m3u8";
        }

        void EnsurePlaylistNameAvailable(string name)
        {
            if (backend.List("").Any(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("已存在同名文件或文件夹：" + name + "。请换一个名字。");
        }

        void RefreshTracks()
        {
            UpdatePlaylistActions(!busy);
            lvTracks.BeginUpdate();
            lvTracks.Items.Clear();
            if (doc != null)
            {
                for (int i = 0; i < doc.Items.Count; i++)
                {
                    var t = doc.Items[i];
                    string st = t.ExistsState == 0 ? "未检查" : (t.ExistsState == 1 ? "存在" : "缺失");
                    var lvi = new ListViewItem(new[] { (i + 1).ToString(), t.FileName, t.Path, st });
                    lvi.BackColor = i % 2 == 0 ? Color.White : Color.FromArgb(245, 248, 252);
                    lvi.UseItemStyleForSubItems = false;
                    foreach (ListViewItem.ListViewSubItem cell in lvi.SubItems) cell.BackColor = lvi.BackColor;
                    lvi.SubItems[0].ForeColor = Muted;
                    lvi.SubItems[2].ForeColor = Muted;
                    lvi.SubItems[3].ForeColor = t.ExistsState == 2 ? Color.Firebrick : (t.ExistsState == 1 ? Green : Muted);
                    lvTracks.Items.Add(lvi);
                }
            }
            lvTracks.EndUpdate();
            UpdatePlaylistHeading();
        }

        void UpdatePlaylistHeading()
        {
            lblPlaylistName.Text = doc == null ? "未选择歌单" : doc.Name;
            bool unsaved = HasUnsavedPlaylist();
            lblPlaylistState.Text = doc == null ? "" : string.Format("{0} 首   ·   {1}", doc.Items.Count,
                WriteUnverified ? "保存结果未核实" : unsaved ? "有未保存修改" : "已保存");
            lblPlaylistState.ForeColor = unsaved ? Amber : Muted;
        }

        // Serialize playlist mutations across windows and processes using the same library.
        void WithLibraryLock(Action action)
        {
            string key;
            using (var hash = System.Security.Cryptography.SHA256.Create())
                key = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(backend.Label.ToUpperInvariant())));
            using (var mutex = new System.Threading.Mutex(false, "WalkmanPlaylist-" + key))
            {
                try { mutex.WaitOne(); }
                catch (System.Threading.AbandonedMutexException) { /* This thread now owns the mutex. */ }
                try { action(); }
                finally { mutex.ReleaseMutex(); }
            }
        }

        void RequireCurrentPlaylist(string name, PlaylistSnapshot expected)
        {
            if (expected == null || !backend.FileExists(name) || !expected.Matches(backend.ReadPlaylist(name)))
                throw new IOException("歌单已变更或当前版本无法核实。请重新载入后再操作。如需保留当前编辑，请先导出副本。");
        }

        PlaylistSnapshot ReadBack(string name, byte[] expected)
        {
            // The mutation has committed. If a disconnect prevents verification,
            // keep the displayed document but require a reload before further writes.
            try
            {
                var current = backend.ReadPlaylist(name);
                if (current.Bytes.SequenceEqual(expected)) return current;
            }
            catch (Exception ex) { Program.LogErr(ex); }
            return null;
        }

        const string ReloadNotice = "未能核对写入后的歌单。如需保留当前编辑，请先导出副本，再重新载入。";

        void NewPlaylist()
        {
            if (backend == null) return;
            string name = AskPlaylistName("新建歌单", "歌单文件名（会自动补上 .m3u8）：", "新歌单");
            if (name == null) return;
            if (HasUnsavedPlaylist())
                RunBg("正在检查歌单名称…", () => EnsurePlaylistNameAvailable(name),
                    () => ConfirmPlaylistChange(() => CreatePlaylist(name)));
            else CreatePlaylist(name);
        }

        void CreatePlaylist(string name)
        {
            const string empty = "#EXTM3U\r\n";
            PlaylistSnapshot created = null;
            RunBg("正在创建 " + name + " …", () => WithLibraryLock(() =>
            {
                EnsurePlaylistNameAvailable(name);
                backend.CreateText(name, empty);
                created = ReadBack(name, PlaylistDoc.Encode(empty));
            }),
            () =>
            {
                SetPlaylistList(lstPlaylists.Items.Cast<string>().Concat(new[] { name }), name);
                SetPlaylistDocument(PlaylistDoc.Parse(name, empty), created);
                SetStatus("已创建：" + name + (created == null ? "。" + ReloadNotice : ""));
            });
        }

        void DeletePlaylist()
        {
            string name = lstPlaylists.SelectedItem as string;
            if (name == null || backend == null) return;
            string pending = doc != null && doc.Name == name && HasUnsavedPlaylist() ? "\r\n该歌单的未保存修改也会丢弃。" : "";
            if (MessageBox.Show(this, "确定要从" + (backend.IsRemote ? "设备" : "磁盘") + "删除歌单\r\n" + name + " 吗？\r\n（只会删除歌单文件，不会删除歌曲）" + pending,
                    "确认删除", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            var expected = loadedPlaylist;
            RunBg("正在删除…", () => WithLibraryLock(() =>
                {
                    RequireCurrentPlaylist(name, expected);
                    backend.DeleteFile(name);
                }),
                () =>
                {
                    SetPlaylistList(lstPlaylists.Items.Cast<string>().Where(n => n != name), null);
                    SetPlaylistDocument(null);
                    SetStatus("已删除：" + name);
                });
        }

        void RenamePlaylist()
        {
            string name = lstPlaylists.SelectedItem as string;
            if (name == null || backend == null) return;
            string to = AskPlaylistName("重命名歌单", "新的文件名：", name);
            if (to == null || to == name) return;
            if (string.Equals(to, name, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this,
                    "新名字和原名只有大小写不同。\r\nTF 卡是 exFAT，设备通常会把它们当成同一个文件，\r\n"
                    + "改名要么失败、要么把歌单弄丢，所以这里不做处理。",
                    "未改名", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var expected = loadedPlaylist;
            PlaylistSnapshot renamed = null;
            RunBg("正在重命名…", () => WithLibraryLock(() =>
            {
                RequireCurrentPlaylist(name, expected);
                EnsurePlaylistNameAvailable(to);
                backend.RenameFile(name, to);
                renamed = ReadBack(to, expected.Bytes);
            }),
            () =>
            {
                SetPlaylistList(lstPlaylists.Items.Cast<string>().Select(n => n == name ? to : n), to);
                loadedPlaylist = renamed;
                if (doc != null) { doc.Name = to; RefreshTracks(); }
                SetStatus("已重命名为：" + to + (renamed == null ? "。" + ReloadNotice : ""));
            });
        }

        // ------------------------------------------------------------- tracks
        void RemoveSelected()
        {
            if (doc == null || lvTracks.SelectedIndices.Count == 0) return;
            var idx = lvTracks.SelectedIndices.Cast<int>().OrderByDescending(i => i).ToList();
            foreach (var i in idx) doc.Items.RemoveAt(i);
            RefreshTracks();
            SetStatus(string.Format("已从歌单移除 {0} 首，修改尚未保存。", idx.Count));
        }

        void MoveSelected(int dir)
        {
            if (doc == null || lvTracks.SelectedIndices.Count == 0) return;
            var selected = new HashSet<int>(lvTracks.SelectedIndices.Cast<int>());
            var order = selected.OrderBy(i => i).ToList();
            if (dir > 0) order.Reverse();
            foreach (int i in order)
            {
                int next = i + dir;
                if (next < 0 || next >= doc.Items.Count || selected.Contains(next)) continue;
                var item = doc.Items[i];
                doc.Items[i] = doc.Items[next];
                doc.Items[next] = item;
                selected.Remove(i);
                selected.Add(next);
            }
            RefreshTracks();
            SelectIndices(selected);
        }

        void MoveToEdge(bool top)
        {
            if (doc == null || lvTracks.SelectedIndices.Count == 0) return;
            var idx = lvTracks.SelectedIndices.Cast<int>().OrderBy(i => i).ToList();
            var moved = idx.Select(i => doc.Items[i]).ToList();
            foreach (var i in idx.OrderByDescending(i => i)) doc.Items.RemoveAt(i);
            if (top) doc.Items.InsertRange(0, moved);
            else doc.Items.AddRange(moved);
            RefreshTracks();
            SelectIndices(top ? Enumerable.Range(0, moved.Count) : Enumerable.Range(doc.Items.Count - moved.Count, moved.Count));
        }

        void SelectIndices(IEnumerable<int> idx)
        {
            lvTracks.SelectedIndices.Clear();
            foreach (var i in idx) if (i >= 0 && i < lvTracks.Items.Count) lvTracks.Items[i].Selected = true;
        }

        // -------------------------------------------------------- drag & drop
        void LvDragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            else if (e.Data.GetDataPresent(typeof(ListViewItem))) e.Effect = DragDropEffects.Move;
            else e.Effect = DragDropEffects.None;
        }

        void LvDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effect = DragDropEffects.Copy; return; }
            if (!e.Data.GetDataPresent(typeof(ListViewItem))) { e.Effect = DragDropEffects.None; return; }
            e.Effect = DragDropEffects.Move;
            var p = lvTracks.PointToClient(new Point(e.X, e.Y));
            var it = lvTracks.GetItemAt(p.X, p.Y);
            lvTracks.InsertionMark.Index = it == null ? lvTracks.Items.Count : it.Index;
            lvTracks.InsertionMark.AppearsAfterItem = it != null && p.Y > it.Bounds.Top + it.Bounds.Height / 2;
        }

        void LvDragDrop(object sender, DragEventArgs e)
        {
            lvTracks.InsertionMark.Index = -1;
            if (busy) return;
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                AddLocalFilesCore(files);
                return;
            }
            if (doc == null || !e.Data.GetDataPresent(typeof(ListViewItem))) return;

            var dragged = lvTracks.SelectedIndices.Cast<int>().OrderBy(i => i).ToList();
            if (dragged.Count == 0) return;

            var p = lvTracks.PointToClient(new Point(e.X, e.Y));
            var target = lvTracks.GetItemAt(p.X, p.Y);
            int insertAt = target == null ? doc.Items.Count : target.Index;
            if (target != null && p.Y > target.Bounds.Top + target.Bounds.Height / 2) insertAt++;

            var moved = dragged.Select(i => doc.Items[i]).ToList();
            foreach (var i in dragged.OrderByDescending(i => i)) doc.Items.RemoveAt(i);

            int removedBefore = dragged.Count(i => i < insertAt);
            insertAt -= removedBefore;
            insertAt = Math.Max(0, Math.Min(insertAt, doc.Items.Count));
            doc.Items.InsertRange(insertAt, moved);

            RefreshTracks();
            SelectIndices(Enumerable.Range(insertAt, moved.Count));
            SetStatus("顺序已调整，修改尚未保存。");
        }

        // -------------------------------------------------------------- index
        void ApplyIndex()
        {
            if (doc == null) return;
            foreach (var t in doc.Items)
            {
                if (!indexReady) { t.ExistsState = 0; continue; }
                t.ExistsState = index.Contains(Rules.PathKey(t.Path)) ? 1 : 2;
            }
        }

        void BuildIndex()
        {
            if (backend == null) return;
            var scanned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            RunBg("正在扫描" + (backend.IsRemote ? "设备" : "磁盘") + "上的文件（首次较慢）…",
                () => WalkIndex("", scanned),
            () =>
            {
                index = scanned;
                indexReady = true;
                ApplyIndex();
                RefreshTracks();
                SetStatus(string.Format("索引完成：{0} 个文件。", index.Count));
            });
        }

        void WalkIndex(string relDir, HashSet<string> scanned)
        {
            foreach (var e in backend.List(relDir))
            {
                string child = relDir.Length == 0 ? e.Name : relDir + "/" + e.Name;
                if (e.IsFolder) { SetStatus("正在扫描 " + child + " …"); WalkIndex(child, scanned); }
                else scanned.Add(Rules.PathKey(child));
            }
        }

        // ---------------------------------------------------- add / upload
        void AddLocalFiles()
        {
            using (var d = new OpenFileDialog())
            {
                d.Title = "选择要上传到" + (backend != null && backend.IsRemote ? "设备" : "文件夹") + "的歌曲";
                d.Multiselect = true;
                d.Filter = Rules.AudioFileFilter;
                string sourceDirectory = uploadFolders.ReadSourceDirectory();
                if (sourceDirectory != null) d.InitialDirectory = sourceDirectory;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                AddLocalFilesCore(d.FileNames);
            }
        }

        void AddLocalFilesCore(string[] files)
        {
            if (backend == null) { MessageBox.Show(this, "请先连接设备或打开本地文件夹。"); return; }
            if (files == null || files.Length == 0) return;

            string startDir = "";
            var selList = lvTracks.SelectedIndices.Cast<int>().ToList();
            int sel = selList.Count > 0 ? selList[0] : -1;
            if (doc != null && sel >= 0)
            {
                var parts = doc.Items[sel].Path.Split(new[] { '\\', '/' });
                if (parts.Length > 1) startDir = string.Join("/", parts, 0, parts.Length - 1);
            }

            string key = uploadFolderKey;
            string target;
            using (var pick = new FolderPickerForm(backend, "选择这些歌曲要放到哪里（" + files.Length + " 个文件）",
                startDir, uploadFolders.Read(key)))
            {
                if (pick.ShowDialog(this) != DialogResult.OK) return;
                target = pick.SelectedPath;
            }

            bool wantCompanions = chkCompanions.Checked;
            alignCache.Clear();
            var added = new List<TrackItem>();
            int uploadedCount = 0;
            Exception uploadError = null;
            string failedName = null;

            RunBg("正在上传…", () =>
            {
                string lastSourceDirectory = null;
                // ---- work out exactly which files travel together ----
                // For every audio file we also take its side-cars (same base name:
                // .lrc lyrics, .jpg/.png covers) so lyrics never arrive orphaned.
                var plan = new List<string[]>();            // { localPath, remoteName, isAudio }
                var queued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var dirCache = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

                Func<string, string[]> filesIn = d =>
                {
                    string[] got;
                    if (!dirCache.TryGetValue(d, out got)) { got = Directory.GetFiles(d); dirCache[d] = got; }
                    return got;
                };

                var missing = files.Where(f => !File.Exists(f)).ToArray();
                if (missing.Length > 0)
                    throw new IOException("本批次尚未上传。以下源文件已移走或无法读取：\r\n" + string.Join("\r\n", missing));

                foreach (var f in files)
                {
                    string plain = Path.GetFileName(f);
                    string ext = Rules.Ext(plain);
                    bool isAudio = Rules.IsAudio(plain) && !Rules.NotPlayableExt.Contains(ext);
                    string aligned = AlignName(target, plain);

                    if (queued.Add(f))
                    {
                        plan.Add(new[] { f, aligned, isAudio ? "1" : "0" });
                        if (aligned != plain) SetStatus("已对齐基名：" + plain + "  ->  " + aligned);
                    }

                    // only an audio file pulls in side-cars
                    if (!isAudio || !wantCompanions) continue;
                    string dir = Path.GetDirectoryName(f);
                    string myBase = Path.GetFileNameWithoutExtension(f);
                    string myBaseNorm = Rules.NormalizeBase(myBase);
                    string alignedBase = Path.GetFileNameWithoutExtension(aligned);
                    var candidates = filesIn(dir).Where(c => Rules.CompanionExt.Contains(Path.GetExtension(c))
                        && Rules.NormalizeBase(Path.GetFileNameWithoutExtension(c)) == myBaseNorm);
                    foreach (var group in candidates.GroupBy(c => Path.GetExtension(c), StringComparer.OrdinalIgnoreCase))
                    {
                        var exact = group.FirstOrDefault(c => string.Equals(Path.GetFileNameWithoutExtension(c),
                            myBase, StringComparison.OrdinalIgnoreCase));
                        if (exact == null && group.Count() > 1)
                            throw new IOException("找到多个可能匹配的伴随文件，请将需要的文件改为 " + myBase + group.Key);
                        string companion = exact ?? group.First();
                        if (queued.Add(companion)) plan.Add(new[] { companion, alignedBase + group.Key, "0" });
                    }
                }

                var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in plan)
                {
                    if (!destinations.Add(entry[1]))
                        throw new IOException("本批次有多个文件要写入同一个名称：" + entry[1] + "。请先改名或分到不同的目标文件夹。");
                }

                foreach (var p in plan)
                {
                    string local = p[0], remote = p[1];
                    bool isAudio = p[2] == "1";
                    SetStatus(string.Format("正在上传 ({0}/{1})：{2}", uploadedCount + 1, plan.Count, remote));
                    try { WithLibraryLock(() => backend.Upload(local, target, remote)); }
                    catch (Exception ex)
                    {
                        Program.LogErr(ex);
                        failedName = remote;
                        uploadError = ex;
                        break;
                    }
                    uploadedCount++;
                    lastSourceDirectory = Path.GetDirectoryName(local);
                    if (!isAudio) continue;
                    var it = new TrackItem { Path = (target.Length == 0 ? remote : target.Replace('/', '\\') + "\\" + remote) };
                    it.Pre.Add(Rules.ExtInfFor(remote));
                    added.Add(it);
                    if (indexReady) index.Add(Rules.PathKey(it.Path));
                }
                if (uploadedCount > 0)
                {
                    uploadFolders.Remember(key, target);
                    uploadFolders.RememberSourceDirectory(lastSourceDirectory);
                }
            },
            () =>
            {
                if (added.Count > 0) AddTracksToPlaylist(added);
                if (uploadError != null)
                {
                    string message = string.Format("上传在 {0} 处中断，已上传 {1} 个文件。\r\n{2}",
                        failedName, uploadedCount, uploadError.Message);
                    if (HasUnsavedPlaylist()) message += "\r\n当前歌单有未保存的修改。";
                    SetStatus(string.Format("上传中断，已上传 {0} 个文件。", uploadedCount));
                    MessageBox.Show(this, message, "上传中断", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                SetStatus(string.Format("已上传 {0} 首音频和 {1} 个其他文件。{2}", added.Count, uploadedCount - added.Count,
                    HasUnsavedPlaylist() ? "歌单修改尚未保存。" : ""));
            });
        }

        /// <summary>
        /// If the destination folder already holds the same song under another name
        /// (typically the *_kgg-dec one that the .lrc / .jpg pair with), reuse that
        /// base name so the lyrics and cover stay matched.
        ///
        /// The folder listing is cached per directory: without that, a batch of N
        /// files meant N full MTP enumerations of the same folder.
        /// </summary>
        readonly Dictionary<string, List<DirEntry>> alignCache = new Dictionary<string, List<DirEntry>>(StringComparer.OrdinalIgnoreCase);

        List<DirEntry> CachedList(string relDir)
        {
            List<DirEntry> got;
            if (!alignCache.TryGetValue(relDir, out got))
            {
                got = backend.List(relDir);
                alignCache[relDir] = got;
            }
            return got;
        }

        string AlignName(string relDir, string plainName)
        {
            var entries = CachedList(relDir);
            var exact = entries.FirstOrDefault(e => string.Equals(e.Name, plainName, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact.Name;

            string ext = Rules.Ext(plainName);
            string stem = Path.GetFileNameWithoutExtension(plainName);
            string normalized = Rules.NormalizeBase(stem);
            if (normalized.Length == 0) return plainName;
            var bases = entries.Where(e => !e.IsFolder
                    && !string.Equals(Rules.Ext(e.Name), ext, StringComparison.OrdinalIgnoreCase)
                    && (Rules.IsAudioLike(e.Name) || Rules.CompanionExt.Contains(Rules.Ext(e.Name))))
                .Select(e => Path.GetFileNameWithoutExtension(e.Name))
                .Where(b => Rules.NormalizeBase(b) == normalized)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string exactBase = bases.FirstOrDefault(b => string.Equals(b, stem, StringComparison.OrdinalIgnoreCase));
            if (exactBase != null) return exactBase + ext;
            return bases.Count == 1 ? bases[0] + ext : plainName;
        }

        void AddRemoteTracks()
        {
            if (backend == null) return;
            string dir;
            using (var pick = new FolderPickerForm(backend, "选择要加入歌单的文件夹", ""))
            {
                if (pick.ShowDialog(this) != DialogResult.OK) return;
                dir = pick.SelectedPath;
            }
            var found = new List<string>();
            RunBg("正在扫描 " + (dir.Length == 0 ? "(根目录)" : dir) + " …", () =>
            {
                CollectAudio(dir, found);
                found.Sort(Rules.ComparePath);
            },
            () =>
            {
                if (found.Count == 0) { MessageBox.Show(this, "该文件夹里没有找到可播放的音频文件。", "提示"); return; }
                int added = AddTracksToPlaylist(found.Select(path =>
                {
                    var item = new TrackItem { Path = path.Replace('/', '\\') };
                    item.Pre.Add(Rules.ExtInfFor(item.FileName));
                    return item;
                }));
                SetStatus(added == 0 ? "所选文件夹的曲目已在歌单中。"
                    : string.Format("已添加 {0} 首，歌单修改尚未保存。", added));
            });
        }

        int AddTracksToPlaylist(IEnumerable<TrackItem> tracks)
        {
            if (doc == null) CreateDraftPlaylist();
            int added = doc.AddMissingTracks(tracks);
            if (added > 0 && chkAutoSort.Checked) doc.Items.Sort(new Rules.PathComparer());
            ApplyIndex();
            RefreshTracks();
            return added;
        }

        void CollectAudio(string relDir, List<string> found)
        {
            foreach (var e in backend.List(relDir))
            {
                string child = relDir.Length == 0 ? e.Name : relDir + "/" + e.Name;
                if (e.IsFolder) { SetStatus("正在扫描 " + child + " …"); CollectAudio(child, found); }
                else if (Rules.IsAudio(e.Name) && !Rules.NotPlayableExt.Contains(Rules.Ext(e.Name))) found.Add(child);
            }
        }

        void SyncFromFolder()
        {
            if (backend == null) return;
            string dir;
            using (var pick = new FolderPickerForm(backend, "用这个文件夹里的全部曲目替换当前歌单内容", ""))
            {
                if (pick.ShowDialog(this) != DialogResult.OK) return;
                dir = pick.SelectedPath;
            }
            int oldCount = doc == null ? 0 : doc.Items.Count;
            RunBg("正在扫描 " + (dir.Length == 0 ? "(根目录)" : dir) + " …", () =>
            {
                var found = new List<string>();
                CollectAudio(dir, found);
                found.Sort(Rules.ComparePath);
                BeginInvoke((Action)(() =>
                {
                    if (MessageBox.Show(this,
                            string.Format("将用 {0} 首曲目替换当前歌单的 {1} 首。\r\n（仅供参考，不会动设备上的歌曲文件）\r\n\r\n继续吗？", found.Count, oldCount),
                            "确认同步", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    if (doc == null) CreateDraftPlaylist();
                    doc.Items.Clear();
                    foreach (var p in found)
                    {
                        var it = new TrackItem { Path = p.Replace('/', '\\') };
                        it.Pre.Add(Rules.ExtInfFor(it.FileName));
                        doc.Items.Add(it);
                    }
                    ApplyIndex();
                    RefreshTracks();
                    SetStatus(string.Format("已从 {0} 同步 {1} 首，歌单修改尚未保存。", dir.Length == 0 ? "(根目录)" : dir, found.Count));
                }));
            }, null);
        }

        // -------------------------------------------------------------- save
        void CreateDraftPlaylist()
        {
            SetPlaylistSelection(null);
            doc = PlaylistDoc.Parse("新歌单.m3u8", "#EXTM3U\r\n");
            loadedPlaylist = null;
            savedPlaylistText = null;
        }

        void SaveToDevice()
        {
            SavePlaylist(null);
        }

        void SavePlaylist(Action after)
        {
            if (busy || doc == null || backend == null) return;
            string name = doc.Name;
            string text = doc.Serialize();
            bool isDraft = savedPlaylistText == null;
            var expected = loadedPlaylist;
            PlaylistSnapshot written = null;
            RunBg("正在写入 " + name + " …", () => WithLibraryLock(() =>
            {
                if (isDraft)
                {
                    var existing = new HashSet<string>(backend.List("").Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
                    string stem = Path.GetFileNameWithoutExtension(name);
                    string extension = Path.GetExtension(name);
                    for (int suffix = 2; existing.Contains(name); suffix++)
                        name = stem + " (" + suffix + ")" + extension;
                    backend.CreateText(name, text);
                }
                else
                {
                    RequireCurrentPlaylist(name, expected);
                    backend.WriteText(name, text);
                }
                written = ReadBack(name, PlaylistDoc.Encode(text));
            }),
            () =>
            {
                savedPlaylistText = text;
                loadedPlaylist = written;
                if (isDraft)
                {
                    doc.Name = name;
                    SetPlaylistList(lstPlaylists.Items.Cast<string>().Concat(new[] { name }), name);
                    RefreshTracks();
                }
                else UpdatePlaylistHeading();
                if (written == null)
                {
                    SetStatus(ReloadNotice);
                    MessageBox.Show(this, ReloadNotice, "保存结果未核实", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                SetStatus(string.Format("已保存 {0}（{1} 首）。", name, doc.Items.Count));
                if (after != null) after();
                else MessageBox.Show(this, string.Format("已{0}：\r\n{1}\r\n共 {2} 首。",
                    btnSaveDev.Text, name, doc.Items.Count), "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
        }

        void ExportLocal()
        {
            if (doc == null) return;
            using (var d = new SaveFileDialog())
            {
                d.FileName = doc.Name;
                d.Filter = "M3U8 播放列表|*.m3u8|M3U 播放列表|*.m3u";
                d.FilterIndex = doc.Name.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    // Exporting over the open file needs the same revision check and
                    // read-back as Save. A separate copy leaves the editor untouched.
                    var local = backend as FsBackend;
                    if (local != null && !backend.IsRemote && savedPlaylistText != null
                        && local.IsSamePath(doc.Name, d.FileName))
                    {
                        SaveToDevice();
                        return;
                    }
                    FsBackend.SaveText(d.FileName, doc.Serialize(), true);
                    SetStatus("已导出到 " + d.FileName);
                }
                catch (Exception ex) { Program.LogErr(ex); MessageBox.Show(this, ex.Message, "导出失败"); }
            }
        }
    }

    // ------------------------------------------------------------ small forms
    public class InputForm : Form
    {
        TextBox tb;
        public static string Ask(IWin32Window owner, string title, string prompt, string def)
        {
            using (var f = new InputForm())
            {
                f.SuspendLayout();
                f.Text = title;
                f.ClientSize = new Size(448, 136);
                f.StartPosition = FormStartPosition.CenterParent;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MinimizeBox = false; f.MaximizeBox = false;
                var l = new Label { Text = prompt, Left = 14, Top = 12, Width = 420, Height = 50 };
                f.tb = new TextBox { Left = 14, Top = 64, Width = 420, Text = def };
                var ok = new Button { Text = "确定", Left = 268, Top = 98, Width = 78, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "取消", Left = 356, Top = 98, Width = 78, DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { l, f.tb, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                f.AutoScaleDimensions = new SizeF(96f, 96f);
                f.AutoScaleMode = AutoScaleMode.Dpi;
                f.ResumeLayout(true);
                return f.ShowDialog(owner) == DialogResult.OK ? f.tb.Text : null;
            }
        }
    }

    /// <summary>
    /// Folder chooser that walks the backend lazily (so it opens instantly) and
    /// can create new folders, including several levels at once like "3/3.5".
    /// </summary>
    public class FolderPickerForm : Form
    {
        readonly IBackend backend;
        readonly string caption;
        TreeView tv;
        Label lblPath;
        TreeNode root;
        public string SelectedPath = "";

        const string ROOT_LABEL = "(根目录 - 与歌单同一层)";

        public FolderPickerForm(IBackend b, string caption, string startPath)
            : this(b, caption, startPath, null)
        {
        }

        internal FolderPickerForm(IBackend b, string caption, string startPath, string rememberedPath)
        {
            SuspendLayout();
            backend = b;
            this.caption = caption;
            Text = caption;
            Width = 580; Height = 620;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false; MaximizeBox = false;

            tv = new TreeView { Dock = DockStyle.Fill, HideSelection = false };
            tv.BeforeExpand += (s, e) => { if (NeedsFill(e.Node)) Fill(e.Node); };
            tv.AfterSelect += (s, e) => UpdatePathLabel();

            root = new TreeNode(ROOT_LABEL) { Tag = "" };
            AddDummy(root);
            tv.Nodes.Add(root);

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 96 };
            lblPath = new Label { Left = 12, Top = 10, Width = 545, Height = 20, AutoEllipsis = true, Text = "目标：" + ROOT_LABEL };
            var mk = new Button { Text = "新建文件夹…", Width = 110, Left = 12, Top = 40 };
            var rf = new Button { Text = "刷新", Width = 70, Left = 130, Top = 40 };
            var ok = new Button { Text = "选择此文件夹", Width = 130, Left = 320, Top = 40, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "取消", Width = 78, Left = 458, Top = 40, DialogResult = DialogResult.Cancel };
            bottom.Controls.AddRange(new Control[] { lblPath, mk, rf, ok, cancel });

            mk.Click += (s, e) => NewFolder();
            rf.Click += (s, e) => { Fill(NodeOrRoot(), true); UpdatePathLabel(); };

            ok.Click += (s, e) =>
            {
                var n = tv.SelectedNode ?? root;
                SelectedPath = (string)(n.Tag ?? "");
            };

            Controls.Add(tv);
            Controls.Add(bottom);
            AcceptButton = ok; CancelButton = cancel;

            Load += (s, e) =>
            {
                Fill(root, true);
                if (rememberedPath == null || !SelectPath(rememberedPath, requireExact: true))
                    SelectPath(startPath ?? "");
            };
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(true);
        }

        TreeNode NodeOrRoot() { return tv.SelectedNode ?? root; }

        static void AddDummy(TreeNode n) { n.Nodes.Add(new TreeNode("…")); }

        // placeholder children have no Tag, real ones always do
        static bool NeedsFill(TreeNode n) { return n.Nodes.Count == 1 && n.Nodes[0].Tag == null; }

        void Fill(TreeNode node, bool force = false)
        {
            if (!force && !NeedsFill(node)) return;
            string path = (string)(node.Tag ?? "");
            try
            {
                Cursor = Cursors.WaitCursor;
                node.Nodes.Clear();
                foreach (var d in backend.List(path))
                {
                    if (!d.IsFolder) continue;
                    string child = path.Length == 0 ? d.Name : path + "/" + d.Name;
                    var n = new TreeNode(d.Name) { Tag = child };
                    AddDummy(n);
                    node.Nodes.Add(n);
                }
            }
            catch (Exception ex) { Program.LogErr(ex); MessageBox.Show(this, ex.Message, "读取失败"); }
            finally { Cursor = Cursors.Default; }
        }

        bool SelectPath(string path, bool requireExact = false)
        {
            var parts = Rules.PathKey(path).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            var cur = root;
            foreach (var part in parts)
            {
                Fill(cur);
                var next = cur.Nodes.Cast<TreeNode>().FirstOrDefault(child =>
                    string.Equals(child.Text, part, StringComparison.OrdinalIgnoreCase));
                if (next == null)
                {
                    if (requireExact) return false;
                    break;
                }
                cur = next;
            }
            tv.SelectedNode = cur;
            cur.EnsureVisible();
            cur.Expand();
            UpdatePathLabel();
            return true;
        }

        void UpdatePathLabel()
        {
            var n = tv.SelectedNode ?? root;
            string p = (string)(n.Tag ?? "");
            lblPath.Text = "目标：" + (p.Length == 0 ? ROOT_LABEL : p);
        }

        void NewFolder()
        {
            var node = NodeOrRoot();
            string basePath = (string)(node.Tag ?? "");
            string name = InputForm.Ask(this, "新建文件夹",
                "在「" + (basePath.Length == 0 ? ROOT_LABEL : basePath) + "」下新建。\r\n可带 / 一次建多层，例如 3/3.5 ：", "");
            if (string.IsNullOrEmpty(name)) return;
            name = name.Trim().Replace('\\', '/').Trim(new[] { '/' });
            if (name.Length == 0) return;
            string full = basePath.Length == 0 ? name : basePath + "/" + name;

            try
            {
                Cursor = Cursors.WaitCursor;
                backend.CreateDirectory(full);

                // the device can take a moment to list the new folder
                bool shown = false;
                for (int i = 0; i < 3 && !shown; i++)
                {
                    Fill(node, true);
                    SelectPath(full);
                    shown = ((string)((tv.SelectedNode ?? root).Tag ?? "")) == full;
                    if (!shown) System.Threading.Thread.Sleep(500);
                }
                Text = caption + "   已创建：" + full;
                if (!shown)
                {
                    MessageBox.Show(this,
                        "文件夹已创建：\r\n" + full + "\r\n\r\n"
                        + "不过设备还没把它列出来 —— MTP 设备端的目录刷新有延迟。\r\n"
                        + "点「刷新」按钮，或把它重新插拔一次，就能看到并选中它了。",
                        "已创建（列表待刷新）", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                Program.LogErr(ex);
                MessageBox.Show(this, "创建文件夹失败：\r\n" + ex.Message,
                    "无法新建文件夹", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { Cursor = Cursors.Default; }
        }
    }
}
