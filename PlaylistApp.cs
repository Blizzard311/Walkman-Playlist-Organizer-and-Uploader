// M3U8 歌单管理器 - a small WinForms front-end for the Walkman SD card.
// Manage .m3u8 playlists on the device over MTP (or on a local folder),
// upload newly downloaded tracks and re-order them by rule or by hand.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using WpdTool;

namespace M3U8Tool
{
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
                var form = new MainForm();
                // "--smoke" opens the window and closes itself, so an automated
                // check can prove the UI starts without leaving a stray process.
                if (args.Length > 0 && args[0] == "--smoke")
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
    }

    public class MainForm : Form
    {
        IBackend backend;
        PlaylistDoc doc;
        bool busy;
        readonly HashSet<string> index = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool indexReady;

        // widgets
        Label lblBackend;
        Button btnConnect, btnOpenFolder, btnRefresh;
        ListBox lstPlaylists;
        ListView lvTracks;
        Button btnNewPl, btnDelPl, btnRenPl, btnSync, btnLoadPl;
        Button btnAddLocal, btnAddRemote, btnDelTrack, btnUp, btnDown, btnTop, btnBottom;
        Button btnSort, btnSaveDev, btnExport, btnCheckIdx, btnReload;
        CheckBox chkAutoSort, chkCompanions;
        StatusStrip status;
        ToolStripStatusLabel statusLabel;
        ToolStripProgressBar progress;

        public MainForm()
        {
            Text = "M3U8 歌单管理器  -  Walkman / NW-A306";
            Width = 1220; Height = 760;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9f);

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(6, 6, 6, 0), AutoSize = false };
            lblBackend = new Label { Text = "● 未连接", AutoSize = true, Padding = new Padding(0, 8, 14, 0), ForeColor = Color.Firebrick };
            btnConnect = MkButton("连接 WALKMAN", 120);
            btnOpenFolder = MkButton("打开本地文件夹…", 130);
            btnRefresh = MkButton("刷新歌单", 90);
            btnConnect.Click += (s, e) => ConnectDevice();
            btnOpenFolder.Click += (s, e) => OpenLocalFolder();
            btnRefresh.Click += (s, e) => RefreshPlaylists();
            top.Controls.AddRange(new Control[] { lblBackend, btnConnect, btnOpenFolder, btnRefresh });

            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };

            // ---------------- left: playlists ----------------
            var left = new Panel { Dock = DockStyle.Fill };
            var gbPl = new GroupBox { Text = "歌单 (.m3u8)", Dock = DockStyle.Fill };
            lstPlaylists = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
            lstPlaylists.SelectedIndexChanged += (s, e) => { if (!busy) LoadSelectedPlaylist(); };
            gbPl.Controls.Add(lstPlaylists);

            var plBtns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 96, Padding = new Padding(4) };
            btnNewPl = MkButton("新建歌单", 96); btnDelPl = MkButton("删除歌单", 96);
            btnRenPl = MkButton("重命名", 96); btnLoadPl = MkButton("重新载入", 96);
            btnSync = MkButton("从设备文件夹同步…", 200);
            btnNewPl.Click += (s, e) => NewPlaylist();
            btnDelPl.Click += (s, e) => DeletePlaylist();
            btnRenPl.Click += (s, e) => RenamePlaylist();
            btnLoadPl.Click += (s, e) => LoadSelectedPlaylist();
            btnSync.Click += (s, e) => SyncFromFolder();
            plBtns.Controls.AddRange(new Control[] { btnNewPl, btnDelPl, btnRenPl, btnLoadPl, btnSync });
            left.Controls.Add(gbPl);
            left.Controls.Add(plBtns);
            split.Panel1.Controls.Add(left);

            // ---------------- right: tracks ----------------
            var right = new Panel { Dock = DockStyle.Fill };
            lvTracks = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = true,
                HideSelection = false,
                AllowDrop = true,
                GridLines = false
            };
            lvTracks.Columns.Add("#", 50);
            lvTracks.Columns.Add("曲目", 420);
            lvTracks.Columns.Add("相对路径", 480);
            lvTracks.Columns.Add("状态", 90);
            lvTracks.ItemDrag += (s, e) => { try { lvTracks.DoDragDrop(e.Item, DragDropEffects.Move); } catch { } };
            lvTracks.DragEnter += LvDragEnter;
            lvTracks.DragOver += LvDragOver;
            lvTracks.DragDrop += LvDragDrop;

            var trBtns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 132, Padding = new Padding(4) };
            btnAddLocal = MkButton("添加本地文件并上传…", 180);
            btnAddRemote = MkButton("添加设备上的曲目…", 170);
            btnDelTrack = MkButton("移除选中", 90);
            btnUp = MkButton("上移", 70); btnDown = MkButton("下移", 70);
            btnTop = MkButton("置顶", 70); btnBottom = MkButton("置底", 70);
            btnSort = MkButton("按规则排序", 110);
            btnCheckIdx = MkButton("建立文件索引", 110);
            btnSaveDev = MkButton("保存到设备", 110);
            btnExport = MkButton("导出到本地…", 110);
            btnReload = MkButton("放弃修改", 90);
            chkAutoSort = new CheckBox { Text = "添加后自动按规则排序", AutoSize = true, Checked = true, Padding = new Padding(8, 8, 0, 0) };
            chkCompanions = new CheckBox { Text = "同时上传同名歌词/封面(.lrc/.jpg)", AutoSize = true, Checked = true, Padding = new Padding(8, 8, 0, 0) };

            btnAddLocal.Click += (s, e) => AddLocalFiles();
            btnAddRemote.Click += (s, e) => AddRemoteTracks();
            btnDelTrack.Click += (s, e) => RemoveSelected();
            btnUp.Click += (s, e) => MoveSelected(-1);
            btnDown.Click += (s, e) => MoveSelected(1);
            btnTop.Click += (s, e) => MoveToEdge(true);
            btnBottom.Click += (s, e) => MoveToEdge(false);
            btnSort.Click += (s, e) => { if (doc != null) { doc.Items.Sort(new Rules.PathComparer()); RefreshTracks(); SetStatus("已按规则排序。"); } };
            btnCheckIdx.Click += (s, e) => BuildIndex();
            btnSaveDev.Click += (s, e) => SaveToDevice();
            btnExport.Click += (s, e) => ExportLocal();
            btnReload.Click += (s, e) => LoadSelectedPlaylist();

            trBtns.Controls.AddRange(new Control[] {
                btnAddLocal, btnAddRemote, btnDelTrack, btnUp, btnDown, btnTop, btnBottom,
                btnSort, btnCheckIdx, chkAutoSort, chkCompanions, btnSaveDev, btnExport, btnReload
            });
            right.Controls.Add(lvTracks);
            right.Controls.Add(trBtns);
            split.Panel2.Controls.Add(right);

            status = new StatusStrip();
            statusLabel = new ToolStripStatusLabel("正在启动…") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            progress = new ToolStripProgressBar { Visible = false, Style = ProgressBarStyle.Marquee, Width = 140 };
            status.Items.Add(statusLabel);
            status.Items.Add(progress);

            Controls.Add(split);
            Controls.Add(top);
            Controls.Add(status);

            // SplitterDistance can only be set once the control has a real width
            Load += (s, e) =>
            {
                try { split.SplitterDistance = 330; } catch { }
                // try to connect right away, so a plugged-in Walkman just works
                // without the user having to press anything
                BeginInvoke((Action)(() => ConnectDevice(true)));
            };

            EnableUi(false);
        }

        static Button MkButton(string text, int w)
        {
            return new Button { Text = text, Width = w, Height = 28, Margin = new Padding(2, 2, 4, 2) };
        }

        // ------------------------------------------------------------ plumbing
        void SetStatus(string s)
        {
            if (InvokeRequired) { try { BeginInvoke((Action)(() => SetStatus(s))); } catch { } return; }
            statusLabel.Text = s;
        }

        void EnableUi(bool on)
        {
            foreach (var c in new Control[] { lstPlaylists, btnNewPl, btnDelPl, btnRenPl, btnLoadPl, btnSync,
                btnAddLocal, btnAddRemote, btnDelTrack, btnUp, btnDown, btnTop, btnBottom, btnSort,
                btnCheckIdx, btnSaveDev, btnExport, btnReload, chkAutoSort, chkCompanions,
                btnConnect, btnOpenFolder, btnRefresh })
                c.Enabled = on;
        }

        void SetBackendLabel()
        {
            if (backend == null)
            {
                lblBackend.Text = "● 未连接";
                lblBackend.ForeColor = Color.Firebrick;
            }
            else
            {
                lblBackend.Text = "● " + backend.Label;
                lblBackend.ForeColor = Color.FromArgb(0, 128, 0);
            }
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
                catch (Exception ex) { err = ex; Program.LogErr(ex); }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        busy = false;
                        progress.Visible = false;
                        EnableUi(true);
                        if (err != null)
                        {
                            SetBackendLabel();
                            SetStatus((quiet ? "未能自动连接：" : "出错：") + err.Message.Replace("\r\n", " "));
                            if (!quiet) MessageBox.Show(this, err.Message, "出错", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                        else if (after != null) after();
                    }));
                }
                catch { }
            });
        }

        // ------------------------------------------------------------- connect
        void ConnectDevice() { ConnectDevice(false); }

        void ConnectDevice(bool quiet)
        {
            RunBg("正在查找并连接设备…", () =>
            {
                var devices = WpdSession.FindDevices();
                if (devices.Count == 0)
                    throw new Exception("没有找到便携设备。\r\n请确认 Walkman 已用 USB 连接电脑，并且屏幕已解锁。");
                var pick = devices.FirstOrDefault(d => d.Name.IndexOf("WALKMAN", StringComparison.OrdinalIgnoreCase) >= 0) ?? devices[0];
                var s = new WpdSession();
                s.Open(pick.Id, "NW-A306", pick.Name);
                var b = new WpdBackend(s, "Music");
                if (backend != null) backend.Dispose();
                backend = b;
                index.Clear(); indexReady = false;
            },
            () =>
            {
                SetBackendLabel();
                RefreshPlaylists();
            }, quiet);
        }

        void OpenLocalFolder()
        {
            using (var d = new FolderBrowserDialog())
            {
                d.Description = "选择一个本地文件夹作为歌单根目录（相当于设备上的 Music 文件夹）";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (backend != null) backend.Dispose();
                backend = new FsBackend(d.SelectedPath);
                index.Clear(); indexReady = false;
                SetBackendLabel();
                RefreshPlaylists();
            }
        }

        // ----------------------------------------------------------- playlists
        void RefreshPlaylists()
        {
            if (backend == null) return;
            string keep = lstPlaylists.SelectedItem as string;
            RunBg("正在读取歌单列表…", () =>
            {
                var list = new List<string>();
                foreach (var e in backend.List(""))
                    if (!e.IsFolder && (e.Name.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase)))
                        list.Add(e.Name);
                list.Sort(StringComparer.OrdinalIgnoreCase);
                BeginInvoke((Action)(() =>
                {
                    lstPlaylists.BeginUpdate();
                    lstPlaylists.Items.Clear();
                    foreach (var n in list) lstPlaylists.Items.Add(n);
                    lstPlaylists.EndUpdate();
                    if (keep != null && lstPlaylists.Items.Contains(keep)) lstPlaylists.SelectedItem = keep;
                }));
            },
            () =>
            {
                SetStatus(string.Format("共 {0} 个歌单。", lstPlaylists.Items.Count));
                if (lstPlaylists.SelectedItem != null) LoadSelectedPlaylist();
            });
        }

        void LoadSelectedPlaylist()
        {
            if (backend == null) return;
            string name = lstPlaylists.SelectedItem as string;
            if (name == null) { doc = null; RefreshTracks(); return; }
            RunBg("正在载入 " + name + " …", () =>
            {
                string text = backend.ReadText(name);
                var d = PlaylistDoc.Parse(name, text);
                BeginInvoke((Action)(() =>
                {
                    doc = d;
                    ApplyIndex();
                    RefreshTracks();
                }));
            },
            () => SetStatus(string.Format("已载入 {0}：{1} 首。", doc.Name, doc.Items.Count)));
        }

        void RefreshTracks()
        {
            lvTracks.BeginUpdate();
            lvTracks.Items.Clear();
            if (doc != null)
            {
                for (int i = 0; i < doc.Items.Count; i++)
                {
                    var t = doc.Items[i];
                    string st = t.ExistsState == 0 ? "未检查" : (t.ExistsState == 1 ? "存在" : "缺失");
                    var lvi = new ListViewItem(new[] { (i + 1).ToString(), t.FileName, t.Path, st });
                    if (t.ExistsState == 2) lvi.ForeColor = Color.Firebrick;
                    lvTracks.Items.Add(lvi);
                }
            }
            lvTracks.EndUpdate();
            Text = "M3U8 歌单管理器  -  " + (backend == null ? "未连接" : backend.Label)
                 + (doc == null ? "" : "  |  " + doc.Name + "  " + doc.Items.Count + " 首");
        }

        void NewPlaylist()
        {
            if (backend == null) return;
            string name = InputForm.Ask(this, "新建歌单", "歌单文件名（会自动补上 .m3u8）：", "新歌单");
            if (string.IsNullOrEmpty(name)) return;
            name = name.Trim();
            if (!name.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase))
                name += ".m3u8";
            string finalName = name;
            RunBg("正在创建 " + finalName + " …", () =>
            {
                backend.WriteText(finalName, "#EXTM3U\r\n");
            },
            () => { RefreshPlaylists(); SetStatus("已创建：" + finalName); });
        }

        void DeletePlaylist()
        {
            string name = lstPlaylists.SelectedItem as string;
            if (name == null || backend == null) return;
            if (MessageBox.Show(this, "确定要从" + (backend.IsRemote ? "设备" : "磁盘") + "删除歌单\r\n" + name + " 吗？\r\n（只会删除歌单文件，不会删除歌曲）",
                    "确认删除", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            RunBg("正在删除…", () => backend.DeleteFile(name),
                () => { doc = null; RefreshTracks(); RefreshPlaylists(); SetStatus("已删除：" + name); });
        }

        void RenamePlaylist()
        {
            string name = lstPlaylists.SelectedItem as string;
            if (name == null || backend == null) return;
            string nn = InputForm.Ask(this, "重命名歌单", "新的文件名：", name);
            if (string.IsNullOrEmpty(nn) || nn == name) return;
            nn = nn.Trim();
            if (!nn.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) && !nn.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase))
                nn += ".m3u8";
            string to = nn;
            if (string.Equals(to, name, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this,
                    "新名字和原名只有大小写不同。\r\nTF 卡是 exFAT，设备通常会把它们当成同一个文件，\r\n"
                    + "改名要么失败、要么把歌单弄丢，所以这里不做处理。",
                    "未改名", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            RunBg("正在重命名…", () =>
            {
                backend.WriteText(to, backend.ReadText(name));
                backend.DeleteFile(name);
            },
            () => { RefreshPlaylists(); SetStatus("已重命名为：" + to); });
        }

        // ------------------------------------------------------------- tracks
        void RemoveSelected()
        {
            if (doc == null || lvTracks.SelectedIndices.Count == 0) return;
            var idx = lvTracks.SelectedIndices.Cast<int>().OrderByDescending(i => i).ToList();
            foreach (var i in idx) doc.Items.RemoveAt(i);
            RefreshTracks();
            SetStatus(string.Format("已移除 {0} 首（尚未写入设备，记得保存）。", idx.Count));
        }

        void MoveSelected(int dir)
        {
            if (doc == null || lvTracks.SelectedIndices.Count == 0) return;
            var idx = lvTracks.SelectedIndices.Cast<int>().OrderBy(i => i).ToList();
            var moved = idx.Select(i => doc.Items[i]).ToList();
            foreach (var i in idx.OrderByDescending(i => i)) doc.Items.RemoveAt(i);

            int insertAt = dir < 0
                ? Math.Max(0, idx[0] - 1)
                : Math.Min(doc.Items.Count, idx[idx.Count - 1] - idx.Count + 2);

            doc.Items.InsertRange(insertAt, moved);
            RefreshTracks();
            SelectIndices(Enumerable.Range(insertAt, moved.Count));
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
            SetStatus("顺序已手动调整（尚未写入设备，记得保存）。");
        }

        // -------------------------------------------------------------- index
        void ApplyIndex()
        {
            if (doc == null) return;
            foreach (var t in doc.Items)
            {
                if (!indexReady) { t.ExistsState = 0; continue; }
                t.ExistsState = index.Contains(t.Path.Replace('\\', '/')) ? 1 : 2;
            }
        }

        void BuildIndex()
        {
            if (backend == null) return;
            RunBg("正在扫描" + (backend.IsRemote ? "设备" : "磁盘") + "上的文件（首次较慢）…", () =>
            {
                index.Clear();
                WalkIndex("");
                indexReady = true;
            },
            () =>
            {
                ApplyIndex();
                RefreshTracks();
                SetStatus(string.Format("索引完成：{0} 个文件。", index.Count));
            });
        }

        void WalkIndex(string relDir)
        {
            foreach (var e in backend.List(relDir))
            {
                string child = relDir.Length == 0 ? e.Name : relDir + "/" + e.Name;
                if (e.IsFolder) { SetStatus("正在扫描 " + child + " …"); WalkIndex(child); }
                else index.Add(child);
            }
        }

        // ---------------------------------------------------- add / upload
        void AddLocalFiles()
        {
            using (var d = new OpenFileDialog())
            {
                d.Title = "选择要上传到" + (backend != null && backend.IsRemote ? "设备" : "文件夹") + "的歌曲";
                d.Multiselect = true;
                d.Filter = "音频文件|*.flac;*.mp3;*.wav;*.m4a;*.ape;*.aac;*.wma;*.dsf;*.dff;*.aif;*.aiff;*.mka|所有文件|*.*";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                AddLocalFilesCore(d.FileNames);
            }
        }

        void AddLocalFilesCore(string[] files)
        {
            if (backend == null) { MessageBox.Show(this, "请先连接设备或打开本地文件夹。"); return; }
            if (files == null || files.Length == 0) return;

            string startDir = "大杂烩2.0";
            var selList = lvTracks.SelectedIndices.Cast<int>().ToList();
            int sel = selList.Count > 0 ? selList[0] : -1;
            if (doc != null && sel >= 0)
            {
                var parts = doc.Items[sel].Path.Split(new[] { '\\', '/' });
                if (parts.Length > 1) startDir = string.Join("/", parts, 0, parts.Length - 1);
            }

            string target;
            using (var pick = new FolderPickerForm(backend, "选择这些歌曲要放到哪里（" + files.Length + " 个文件）", startDir))
            {
                if (pick.ShowDialog(this) != DialogResult.OK) return;
                target = pick.SelectedPath;
            }

            // read the checkbox on the UI thread - a WinForms control must not be
            // touched from the worker thread that RunBg spins up
            bool wantCompanions = chkCompanions.Checked;
            alignCache.Clear();

            RunBg("正在上传…", () =>
            {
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

                foreach (var f in files)
                {
                    if (!File.Exists(f)) continue;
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
                    foreach (var c in filesIn(dir))
                    {
                        string cext = Rules.Ext(c);
                        if (!Rules.CompanionExt.Contains(cext)) continue;
                        // match on the normalised base too, so a lyric named
                        // "<name>_kgg-dec.lrc" still pairs with "<name>.flac"
                        string cBase = Path.GetFileNameWithoutExtension(c);
                        if (!string.Equals(cBase, myBase, StringComparison.OrdinalIgnoreCase)
                            && Rules.NormalizeBase(cBase) != myBaseNorm) continue;
                        if (!queued.Add(c)) continue;
                        plan.Add(new[] { c, alignedBase + cext, "0" });
                    }
                }

                int audioCount = plan.Count(p => p[2] == "1");
                int sideCount = plan.Count - audioCount;

                // ---- upload ----
                var added = new List<TrackItem>();
                int done = 0;
                foreach (var p in plan)
                {
                    string local = p[0], remote = p[1];
                    bool isAudio = p[2] == "1";
                    SetStatus(string.Format("正在上传 ({0}/{1})：{2}", ++done, plan.Count, remote));
                    backend.Upload(local, target, remote);
                    if (!isAudio) continue;
                    var it = new TrackItem { Path = (target.Length == 0 ? remote : target.Replace('/', '\\') + "\\" + remote) };
                    it.Pre.Add(Rules.ExtInfFor(remote));
                    added.Add(it);
                    if (indexReady) index.Add(it.Path.Replace('\\', '/'));
                }

                BeginInvoke((Action)(() =>
                {
                    if (added.Count == 0)
                    {
                        SetStatus(string.Format("已上传 {0} 个文件（没有音频，未改歌单）。", plan.Count));
                        return;
                    }
                    if (doc == null)
                    {
                        doc = PlaylistDoc.Parse("新歌单.m3u8", "#EXTM3U\r\n");
                        MessageBox.Show(this, "当前没有打开的歌单，已新建一个临时列表「新歌单.m3u8」。\r\n点“保存到设备”即可创建它。", "提示");
                    }
                    doc.Items.AddRange(added);
                    if (chkAutoSort.Checked) doc.Items.Sort(new Rules.PathComparer());
                    RefreshTracks();
                    SetStatus(string.Format("已上传 {0} 个文件（{1} 首音频 + {2} 个歌词/封面），加入 {3} 首到歌单。记得“保存到设备”。",
                        plan.Count, audioCount, sideCount, added.Count));
                }));
            },
            null);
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
            try
            {
                string ext = Rules.Ext(plainName);
                string myNorm = Rules.NormalizeBase(Path.GetFileNameWithoutExtension(plainName));
                if (myNorm.Length == 0) return plainName;
                foreach (var e in CachedList(relDir))
                {
                    if (e.IsFolder) continue;
                    string eExt = Rules.Ext(e.Name);
                    if (eExt.Equals(ext, StringComparison.OrdinalIgnoreCase)) continue;
                    // IsAudioLike, not IsAudio: an .ogg/.opus twin must still be able
                    // to lend its base name, otherwise replacing an unplayable ogg
                    // with a playable flac would silently leave a duplicate behind.
                    if (!Rules.IsAudioLike(e.Name) && !eExt.Equals(".lrc", StringComparison.OrdinalIgnoreCase)
                        && !eExt.Equals(".jpg", StringComparison.OrdinalIgnoreCase) && !eExt.Equals(".png", StringComparison.OrdinalIgnoreCase)) continue;
                    if (Rules.NormalizeBase(Path.GetFileNameWithoutExtension(e.Name)) == myNorm)
                        return Path.GetFileNameWithoutExtension(e.Name) + ext;
                }
            }
            catch (Exception ex) { Program.LogErr(ex); }
            return plainName;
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
            RunBg("正在扫描 " + (dir.Length == 0 ? "(根目录)" : dir) + " …", () =>
            {
                var found = new List<string>();
                CollectAudio(dir, found);
                found.Sort(Rules.ComparePath);
                BeginInvoke((Action)(() =>
                {
                    if (found.Count == 0) { MessageBox.Show(this, "该文件夹里没有找到可播放的音频文件。", "提示"); return; }
                    if (doc == null) doc = PlaylistDoc.Parse("新歌单.m3u8", "#EXTM3U\r\n");
                    foreach (var p in found)
                    {
                        var it = new TrackItem { Path = p.Replace('/', '\\') };
                        it.Pre.Add(Rules.ExtInfFor(it.FileName));
                        doc.Items.Add(it);
                    }
                    if (chkAutoSort.Checked) doc.Items.Sort(new Rules.PathComparer());
                    ApplyIndex();
                    RefreshTracks();
                    SetStatus(string.Format("已添加 {0} 首。记得“保存到设备”。", found.Count));
                }));
            }, null);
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
            using (var pick = new FolderPickerForm(backend, "用这个文件夹里的全部曲目替换当前歌单内容", "大杂烩2.0"))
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
                    if (doc == null) doc = PlaylistDoc.Parse("新歌单.m3u8", "#EXTM3U\r\n");
                    doc.Items.Clear();
                    foreach (var p in found)
                    {
                        var it = new TrackItem { Path = p.Replace('/', '\\') };
                        it.Pre.Add(Rules.ExtInfFor(it.FileName));
                        doc.Items.Add(it);
                    }
                    ApplyIndex();
                    RefreshTracks();
                    SetStatus(string.Format("已从 {0} 同步 {1} 首。记得“保存到设备”。", dir.Length == 0 ? "(根目录)" : dir, found.Count));
                }));
            }, null);
        }

        // -------------------------------------------------------------- save
        void SaveToDevice()
        {
            if (doc == null || backend == null) return;
            string name = doc.Name;
            string text = doc.Serialize();
            RunBg("正在写入 " + name + " …", () =>
            {
                backend.WriteText(name, text);
            },
            () =>
            {
                SetStatus(string.Format("已保存 {0}（{1} 首）。", name, doc.Items.Count));
                MessageBox.Show(this, string.Format("已写入{0}：\r\n{1}\r\n共 {2} 首。",
                    backend.IsRemote ? "设备" : "磁盘", name, doc.Items.Count), "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
        }

        void ExportLocal()
        {
            if (doc == null) return;
            using (var d = new SaveFileDialog())
            {
                d.FileName = doc.Name;
                d.Filter = "M3U8 播放列表|*.m3u8";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    File.WriteAllText(d.FileName, doc.Serialize(), new UTF8Encoding(true));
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
                f.Text = title;
                f.Width = 460; f.Height = 160;
                f.StartPosition = FormStartPosition.CenterParent;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MinimizeBox = false; f.MaximizeBox = false;
                var l = new Label { Text = prompt, Left = 14, Top = 14, Width = 420, AutoSize = false };
                f.tb = new TextBox { Left = 14, Top = 40, Width = 420, Text = def };
                var ok = new Button { Text = "确定", Left = 268, Top = 74, Width = 78, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "取消", Left = 356, Top = 74, Width = 78, DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { l, f.tb, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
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
        {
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
                if (!string.IsNullOrEmpty(startPath)) SelectPath(startPath);
                else { root.Expand(); tv.SelectedNode = root; UpdatePathLabel(); }
            };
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

        void SelectPath(string path)
        {
            var parts = path.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            var cur = root;
            string acc = "";
            foreach (var p in parts)
            {
                Fill(cur);
                TreeNode next = null;
                foreach (TreeNode c in cur.Nodes) if (c.Text == p) { next = c; break; }
                if (next == null) break;
                acc = acc.Length == 0 ? p : acc + "/" + p;
                next.Tag = acc;
                cur = next;
            }
            tv.SelectedNode = cur;
            cur.Expand();
            UpdatePathLabel();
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
            name = name.Trim().Replace('\\', '/').Trim('/');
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
