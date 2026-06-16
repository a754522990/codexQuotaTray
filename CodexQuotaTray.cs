using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace CodexQuotaTray
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool once = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--once", StringComparison.OrdinalIgnoreCase))
                {
                    once = true;
                }
            }

            if (once)
            {
                RunOnce();
                return;
            }

            Application.Run(new QuotaAppContext());
        }

        private static void RunOnce()
        {
            try
            {
                using (CodexRpcClient client = new CodexRpcClient())
                {
                    QuotaSnapshot snapshot = client.ReadRateLimits();
                    Log.Write("once: " + snapshot.ToLogString());
                }
            }
            catch (Exception ex)
            {
                Log.Write("once failed: " + ex);
            }
        }
    }

    internal sealed class QuotaAppContext : ApplicationContext
    {
        private readonly NotifyIcon _notifyIcon;
        private readonly QuotaWindow _window;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly object _refreshLock = new object();
        private readonly CodexRpcClient _client;
        private bool _refreshing;
        private bool _disposed;

        public QuotaAppContext()
        {
            _window = new QuotaWindow();
            _window.ManualRefreshRequested += delegate { RefreshSoon(); };
            _window.HideRequested += delegate { _window.Hide(); };

            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem showItem = new ToolStripMenuItem("显示 / 隐藏");
            showItem.Click += delegate { ToggleWindow(); };
            ToolStripMenuItem refreshItem = new ToolStripMenuItem("立即刷新");
            refreshItem.Click += delegate { RefreshSoon(); };
            ToolStripMenuItem startupItem = new ToolStripMenuItem("随 Windows 启动");
            startupItem.Checked = StartupShortcut.IsEnabled();
            startupItem.Click += delegate
            {
                try
                {
                    bool enable = !StartupShortcut.IsEnabled();
                    StartupShortcut.SetEnabled(enable);
                    startupItem.Checked = enable;
                }
                catch (Exception ex)
                {
                    MessageBox.Show("设置启动项失败：\r\n" + ex.Message, "Codex 额度", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            ToolStripMenuItem openLogItem = new ToolStripMenuItem("打开日志目录");
            openLogItem.Click += delegate { Process.Start("explorer.exe", Log.DirectoryPath); };
            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { ExitThread(); };

            menu.Items.Add(showItem);
            menu.Items.Add(refreshItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(startupItem);
            menu.Items.Add(openLogItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            _notifyIcon = new NotifyIcon();
            _notifyIcon.Text = "Codex 额度：正在读取";
            SetTrayIcon(TrayIconFactory.Create(null, false));
            _notifyIcon.Visible = true;
            _notifyIcon.ContextMenuStrip = menu;
            _notifyIcon.MouseUp += NotifyIconMouseUp;

            _client = new CodexRpcClient();
            _client.RateLimitsUpdated += delegate(QuotaSnapshot snapshot)
            {
                ApplySnapshot(snapshot);
            };

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 5 * 60 * 1000;
            _timer.Tick += delegate { RefreshSoon(); };
            _timer.Start();

            _window.ShowNearTray();
            RefreshSoon();
        }

        private void NotifyIconMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ToggleWindow();
            }
        }

        private void ToggleWindow()
        {
            if (_window.Visible)
            {
                _window.Hide();
            }
            else
            {
                _window.ShowNearTray();
            }
        }

        private void RefreshSoon()
        {
            lock (_refreshLock)
            {
                if (_refreshing || _disposed)
                {
                    return;
                }
                _refreshing = true;
            }

            _window.SetRefreshing(true);

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    QuotaSnapshot snapshot = _client.ReadRateLimits();
                    ApplySnapshot(snapshot);
                }
                catch (Exception ex)
                {
                    Log.Write("refresh failed: " + ex);
                    ApplyError(ShortError(ex));
                }
                finally
                {
                    lock (_refreshLock)
                    {
                        _refreshing = false;
                    }
                    SafeUi(delegate { _window.SetRefreshing(false); });
                }
            });
        }

        private void ApplySnapshot(QuotaSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return;
            }

            SafeUi(delegate
            {
                _window.SetSnapshot(snapshot);
                _notifyIcon.Text = TooltipText(snapshot);
                SetTrayIcon(TrayIconFactory.Create(snapshot.BestRemainingPercent(), snapshot.HasAnyLimit()));
            });
        }

        private void ApplyError(string message)
        {
            SafeUi(delegate
            {
                _window.SetError(message);
                _notifyIcon.Text = TrimTooltip("Codex 额度：读取失败\r\n" + message);
                SetTrayIcon(TrayIconFactory.Create(null, false));
            });
        }

        private void SetTrayIcon(Icon icon)
        {
            Icon oldIcon = _notifyIcon.Icon;
            _notifyIcon.Icon = icon;
            if (oldIcon != null)
            {
                oldIcon.Dispose();
            }
        }

        private void SafeUi(MethodInvoker action)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                if (_window.IsHandleCreated)
                {
                    _window.BeginInvoke(action);
                }
            }
            catch
            {
            }
        }

        private static string TooltipText(QuotaSnapshot snapshot)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Codex 额度");
            sb.AppendLine(snapshot.FiveHour.ToTooltipLine("5小时"));
            sb.AppendLine(snapshot.Weekly.ToTooltipLine("周限额"));
            return TrimTooltip(sb.ToString());
        }

        private static string TrimTooltip(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            return value.Length <= 63 ? value : value.Substring(0, 63);
        }

        private static string ShortError(Exception ex)
        {
            if (ex == null)
            {
                return "未知错误";
            }
            return ex.Message;
        }

        protected override void ExitThreadCore()
        {
            _disposed = true;
            _timer.Stop();
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _window.Dispose();
            _client.Dispose();
            base.ExitThreadCore();
        }
    }

    internal sealed class QuotaWindow : Form
    {
        private readonly QuotaDisplayControl _display;
        private readonly Button _refreshButton;
        private readonly Button _hideButton;

        public event EventHandler ManualRefreshRequested;
        public event EventHandler HideRequested;

        public QuotaWindow()
        {
            Text = "Codex 额度";
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Width = 390;
            Height = 134;
            BackColor = Color.FromArgb(247, 248, 250);
            Padding = new Padding(12);

            _display = new QuotaDisplayControl();
            _display.Dock = DockStyle.Fill;

            _refreshButton = new Button();
            _refreshButton.Text = "刷新";
            _refreshButton.Width = 58;
            _refreshButton.Height = 26;
            _refreshButton.FlatStyle = FlatStyle.Flat;
            _refreshButton.FlatAppearance.BorderColor = Color.FromArgb(205, 211, 219);
            _refreshButton.Click += delegate
            {
                EventHandler handler = ManualRefreshRequested;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }
            };

            _hideButton = new Button();
            _hideButton.Text = "隐藏";
            _hideButton.Width = 58;
            _hideButton.Height = 26;
            _hideButton.FlatStyle = FlatStyle.Flat;
            _hideButton.FlatAppearance.BorderColor = Color.FromArgb(205, 211, 219);
            _hideButton.Click += delegate
            {
                EventHandler handler = HideRequested;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }
            };

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Dock = DockStyle.Bottom;
            buttons.Height = 32;
            buttons.Padding = new Padding(0, 4, 0, 0);
            buttons.Controls.Add(_hideButton);
            buttons.Controls.Add(_refreshButton);

            Controls.Add(_display);
            Controls.Add(buttons);

            MouseDown += DragWindow;
            _display.MouseDown += DragWindow;
        }

        public void ShowNearTray()
        {
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Right - Width - 14, area.Bottom - Height - 14);
            Show();
            BringToFront();
        }

        public void SetSnapshot(QuotaSnapshot snapshot)
        {
            _display.SetSnapshot(snapshot);
        }

        public void SetRefreshing(bool refreshing)
        {
            _display.SetRefreshing(refreshing);
        }

        public void SetError(string message)
        {
            _display.SetError(message);
        }

        private void DragWindow(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left)
            {
                return;
            }
            NativeMethods.ReleaseCapture();
            NativeMethods.SendMessage(Handle, 0xA1, new IntPtr(0x2), IntPtr.Zero);
        }
    }

    internal sealed class QuotaDisplayControl : Control
    {
        private QuotaSnapshot _snapshot;
        private bool _refreshing;
        private string _error;

        public QuotaDisplayControl()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
            Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            _snapshot = QuotaSnapshot.Empty();
        }

        public void SetSnapshot(QuotaSnapshot snapshot)
        {
            _snapshot = snapshot ?? QuotaSnapshot.Empty();
            _error = null;
            Invalidate();
        }

        public void SetRefreshing(bool refreshing)
        {
            _refreshing = refreshing;
            Invalidate();
        }

        public void SetError(string message)
        {
            _error = message;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.FromArgb(247, 248, 250));

            using (Font titleFont = new Font("Segoe UI", 10.5F, FontStyle.Bold, GraphicsUnit.Point))
            using (Brush titleBrush = new SolidBrush(Color.FromArgb(29, 36, 44)))
            using (Brush mutedBrush = new SolidBrush(Color.FromArgb(101, 111, 124)))
            {
                g.DrawString("Codex 额度", titleFont, titleBrush, 0, 0);

                string status = _refreshing ? "刷新中" : "已更新 " + _snapshot.UpdatedAt.ToString("HH:mm", CultureInfo.CurrentCulture);
                SizeF statusSize = g.MeasureString(status, Font);
                g.DrawString(status, Font, mutedBrush, Width - statusSize.Width - 2, 2);

                DrawRow(g, "5小时", _snapshot.FiveHour, 30);
                DrawRow(g, "周限额", _snapshot.Weekly, 64);

                if (!string.IsNullOrEmpty(_error))
                {
                    using (Brush errorBrush = new SolidBrush(Color.FromArgb(176, 54, 46)))
                    {
                        string error = _error.Length > 42 ? _error.Substring(0, 42) + "..." : _error;
                        g.DrawString(error, Font, errorBrush, 0, 95);
                    }
                }
                else if (!_snapshot.HasAnyLimit())
                {
                    g.DrawString("未读到额度；请确认 Codex 已登录 ChatGPT。", Font, mutedBrush, 0, 95);
                }
            }
        }

        private void DrawRow(Graphics g, string label, QuotaBucket bucket, int top)
        {
            Rectangle labelRect = new Rectangle(0, top + 5, 52, 20);
            Rectangle barRect = new Rectangle(58, top + 8, 160, 12);
            Rectangle percentRect = new Rectangle(228, top + 3, 50, 22);
            Rectangle resetRect = new Rectangle(282, top + 3, Width - 282, 22);

            using (Brush labelBrush = new SolidBrush(Color.FromArgb(57, 66, 77)))
            using (Brush mutedBrush = new SolidBrush(Color.FromArgb(101, 111, 124)))
            using (Brush valueBrush = new SolidBrush(Color.FromArgb(24, 30, 38)))
            {
                g.DrawString(label, Font, labelBrush, labelRect);
                DrawSegmentBar(g, barRect, bucket.RemainingPercentOrZero(), bucket.HasValue);

                StringFormat right = new StringFormat();
                right.Alignment = StringAlignment.Far;
                g.DrawString(bucket.HasValue ? bucket.RemainingText() : "--", Font, valueBrush, percentRect, right);
                g.DrawString(bucket.HasValue ? bucket.ResetText() : "--", Font, mutedBrush, resetRect);
            }
        }

        private static void DrawSegmentBar(Graphics g, Rectangle rect, double remaining, bool active)
        {
            int segments = 10;
            int gap = 3;
            int segmentWidth = (rect.Width - gap * (segments - 1)) / segments;
            int filled = active ? (int)Math.Ceiling(Math.Max(0, Math.Min(100, remaining)) / 10.0) : 0;

            Color fill = Color.FromArgb(35, 143, 98);
            if (remaining < 25)
            {
                fill = Color.FromArgb(210, 84, 72);
            }
            else if (remaining < 50)
            {
                fill = Color.FromArgb(218, 151, 42);
            }

            for (int i = 0; i < segments; i++)
            {
                Rectangle segment = new Rectangle(rect.Left + i * (segmentWidth + gap), rect.Top, segmentWidth, rect.Height);
                using (GraphicsPath path = RoundedRect(segment, 3))
                using (Brush brush = new SolidBrush(i < filled ? fill : Color.FromArgb(222, 227, 233)))
                {
                    g.FillPath(brush, path);
                }
            }
        }

        private static GraphicsPath RoundedRect(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int diameter = radius * 2;
            Rectangle arc = new Rectangle(rect.Location, new Size(diameter, diameter));
            path.AddArc(arc, 180, 90);
            arc.X = rect.Right - diameter;
            path.AddArc(arc, 270, 90);
            arc.Y = rect.Bottom - diameter;
            path.AddArc(arc, 0, 90);
            arc.X = rect.Left;
            path.AddArc(arc, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class CodexRpcClient : IDisposable
    {
        private readonly object _sync = new object();
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private readonly Dictionary<int, PendingRequest> _pending = new Dictionary<int, PendingRequest>();
        private Process _process;
        private StreamWriter _stdin;
        private Thread _readerThread;
        private int _nextId = 1;
        private bool _initialized;
        private bool _disposed;

        public event Action<QuotaSnapshot> RateLimitsUpdated;

        public QuotaSnapshot ReadRateLimits()
        {
            EnsureStarted();
            Dictionary<string, object> response = SendRequest("account/rateLimits/read", null, 15000);
            return QuotaSnapshot.FromRpcResponse(response);
        }

        private void EnsureStarted()
        {
            bool shouldInitialize = false;

            lock (_sync)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException("CodexRpcClient");
                }

                if (_process != null && !_process.HasExited && _initialized)
                {
                    return;
                }

                StartProcess();
                shouldInitialize = true;
            }

            if (shouldInitialize)
            {
                Initialize();
            }
        }

        private void StartProcess()
        {
            DisposeProcessOnly();

            string codexPath = CodexPathResolver.Resolve();
            Log.Write("starting codex app-server: " + codexPath);

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = codexPath;
            psi.Arguments = "app-server --listen stdio://";
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;

            _process = Process.Start(psi);
            if (_process == null)
            {
                throw new InvalidOperationException("无法启动 codex app-server。");
            }

            _stdin = new StreamWriter(_process.StandardInput.BaseStream, new UTF8Encoding(false));
            _stdin.AutoFlush = true;
            _process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
            {
                if (!string.IsNullOrEmpty(e.Data))
                {
                    Log.Write("codex stderr: " + e.Data);
                }
            };
            _process.BeginErrorReadLine();

            _readerThread = new Thread(ReadLoop);
            _readerThread.IsBackground = true;
            _readerThread.Name = "Codex app-server reader";
            _readerThread.Start();
        }

        private void Initialize()
        {
            Dictionary<string, object> clientInfo = new Dictionary<string, object>();
            clientInfo["name"] = "codex_quota_tray_windows";
            clientInfo["title"] = "Codex Quota Tray for Windows";
            clientInfo["version"] = "0.1.0";

            Dictionary<string, object> parameters = new Dictionary<string, object>();
            parameters["clientInfo"] = clientInfo;

            SendRequest("initialize", parameters, 15000);
            SendNotification("initialized", new Dictionary<string, object>());
            _initialized = true;
        }

        private Dictionary<string, object> SendRequest(string method, Dictionary<string, object> parameters, int timeoutMs)
        {
            int id;
            PendingRequest pending = new PendingRequest();
            lock (_sync)
            {
                id = _nextId++;
                _pending[id] = pending;
                SendMessage(BuildMessage(method, id, parameters));
            }

            bool signaled = pending.Event.WaitOne(timeoutMs);
            lock (_sync)
            {
                _pending.Remove(id);
            }

            if (!signaled)
            {
                throw new TimeoutException("等待 " + method + " 响应超时。");
            }

            if (pending.Response == null)
            {
                throw new InvalidOperationException(method + " 没有返回响应。");
            }

            object error;
            if (pending.Response.TryGetValue("error", out error) && error != null)
            {
                throw new InvalidOperationException(JsonLite.ToReadable(error));
            }

            return pending.Response;
        }

        private void SendNotification(string method, Dictionary<string, object> parameters)
        {
            lock (_sync)
            {
                SendMessage(BuildNotification(method, parameters));
            }
        }

        private Dictionary<string, object> BuildMessage(string method, int id, Dictionary<string, object> parameters)
        {
            Dictionary<string, object> message = new Dictionary<string, object>();
            message["method"] = method;
            message["id"] = id;
            if (parameters != null)
            {
                message["params"] = parameters;
            }
            return message;
        }

        private Dictionary<string, object> BuildNotification(string method, Dictionary<string, object> parameters)
        {
            Dictionary<string, object> message = new Dictionary<string, object>();
            message["method"] = method;
            if (parameters != null)
            {
                message["params"] = parameters;
            }
            return message;
        }

        private void SendMessage(Dictionary<string, object> message)
        {
            if (_stdin == null)
            {
                throw new InvalidOperationException("codex app-server stdin 不可用。");
            }
            string line = _json.Serialize(message);
            _stdin.WriteLine(line);
            Log.Write("client: " + line);
        }

        private void ReadLoop()
        {
            try
            {
                while (_process != null && !_process.HasExited)
                {
                    string line = _process.StandardOutput.ReadLine();
                    if (line == null)
                    {
                        break;
                    }

                    Log.Write("server: " + line);
                    Dictionary<string, object> message = _json.DeserializeObject(line) as Dictionary<string, object>;
                    if (message == null)
                    {
                        continue;
                    }

                    object idObject;
                    if (message.TryGetValue("id", out idObject) && idObject != null)
                    {
                        int id = Convert.ToInt32(idObject, CultureInfo.InvariantCulture);
                        PendingRequest pending = null;
                        lock (_sync)
                        {
                            _pending.TryGetValue(id, out pending);
                        }
                        if (pending != null)
                        {
                            pending.Response = message;
                            pending.Event.Set();
                        }
                    }
                    else
                    {
                        HandleNotification(message);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    Log.Write("reader failed: " + ex);
                }
            }
        }

        private void HandleNotification(Dictionary<string, object> message)
        {
            object methodObject;
            if (!message.TryGetValue("method", out methodObject) || methodObject == null)
            {
                return;
            }

            string method = Convert.ToString(methodObject, CultureInfo.InvariantCulture);
            if (!string.Equals(method, "account/rateLimits/updated", StringComparison.Ordinal))
            {
                return;
            }

            try
            {
                QuotaSnapshot snapshot = QuotaSnapshot.FromNotification(message);
                Action<QuotaSnapshot> handler = RateLimitsUpdated;
                if (handler != null && snapshot.HasAnyLimit())
                {
                    handler(snapshot);
                }
            }
            catch (Exception ex)
            {
                Log.Write("notification parse failed: " + ex);
            }
        }

        private void DisposeProcessOnly()
        {
            _initialized = false;
            try
            {
                if (_process != null && !_process.HasExited)
                {
                    _process.Kill();
                }
            }
            catch
            {
            }
            try
            {
                if (_process != null)
                {
                    _process.Dispose();
                }
            }
            catch
            {
            }
            _process = null;
            _stdin = null;
        }

        public void Dispose()
        {
            _disposed = true;
            lock (_sync)
            {
                foreach (PendingRequest pending in _pending.Values)
                {
                    pending.Event.Set();
                }
                _pending.Clear();
                DisposeProcessOnly();
            }
        }

        private sealed class PendingRequest
        {
            public readonly ManualResetEvent Event = new ManualResetEvent(false);
            public Dictionary<string, object> Response;
        }
    }

    internal sealed class QuotaSnapshot
    {
        public QuotaBucket FiveHour;
        public QuotaBucket Weekly;
        public DateTime UpdatedAt;

        public static QuotaSnapshot Empty()
        {
            QuotaSnapshot snapshot = new QuotaSnapshot();
            snapshot.FiveHour = QuotaBucket.Empty();
            snapshot.Weekly = QuotaBucket.Empty();
            snapshot.UpdatedAt = DateTime.Now;
            return snapshot;
        }

        public static QuotaSnapshot FromRpcResponse(Dictionary<string, object> response)
        {
            object result;
            if (response == null || !response.TryGetValue("result", out result))
            {
                return Empty();
            }
            Dictionary<string, object> resultMap = result as Dictionary<string, object>;
            return FromResultMap(resultMap);
        }

        public static QuotaSnapshot FromNotification(Dictionary<string, object> message)
        {
            object parameters;
            if (message == null || !message.TryGetValue("params", out parameters))
            {
                return Empty();
            }
            Dictionary<string, object> parametersMap = parameters as Dictionary<string, object>;
            return FromResultMap(parametersMap);
        }

        private static QuotaSnapshot FromResultMap(Dictionary<string, object> resultMap)
        {
            QuotaSnapshot snapshot = Empty();
            if (resultMap == null)
            {
                return snapshot;
            }

            List<QuotaBucket> buckets = new List<QuotaBucket>();

            object byLimitId;
            if (resultMap.TryGetValue("rateLimitsByLimitId", out byLimitId))
            {
                Dictionary<string, object> limitMap = byLimitId as Dictionary<string, object>;
                if (limitMap != null)
                {
                    foreach (KeyValuePair<string, object> item in limitMap)
                    {
                        AddLimitBuckets(buckets, item.Value as Dictionary<string, object>, item.Key);
                    }
                }
            }

            object rateLimits;
            if (resultMap.TryGetValue("rateLimits", out rateLimits))
            {
                AddLimitBuckets(buckets, rateLimits as Dictionary<string, object>, null);
            }

            snapshot.FiveHour = PickBucket(buckets, true);
            snapshot.Weekly = PickBucket(buckets, false);
            return snapshot;
        }

        private static void AddLimitBuckets(List<QuotaBucket> buckets, Dictionary<string, object> limit, string fallbackName)
        {
            if (limit == null)
            {
                return;
            }

            string limitId = ReadString(limit, "limitId");
            string limitName = ReadString(limit, "limitName");
            string displayName = !string.IsNullOrEmpty(limitName) ? limitName : (!string.IsNullOrEmpty(limitId) ? limitId : fallbackName);

            AddWindowBucket(buckets, limit, "primary", displayName);
            AddWindowBucket(buckets, limit, "secondary", displayName);
        }

        private static void AddWindowBucket(List<QuotaBucket> buckets, Dictionary<string, object> limit, string key, string displayName)
        {
            object windowObject;
            if (!limit.TryGetValue(key, out windowObject) || windowObject == null)
            {
                return;
            }

            Dictionary<string, object> window = windowObject as Dictionary<string, object>;
            if (window == null)
            {
                return;
            }

            bool hasUsed = window.ContainsKey("usedPercent");
            bool hasDuration = window.ContainsKey("windowDurationMins");
            if (!hasUsed || !hasDuration)
            {
                return;
            }

            QuotaBucket bucket = new QuotaBucket();
            bucket.HasValue = true;
            bucket.Name = displayName;
            bucket.Kind = key;
            bucket.UsedPercent = Clamp(ToDouble(window, "usedPercent", 0), 0, 100);
            bucket.WindowDurationMins = ToInt(window, "windowDurationMins", 0);
            bucket.ResetsAtUnix = ToLong(window, "resetsAt", 0);
            buckets.Add(bucket);
        }

        private static QuotaBucket PickBucket(List<QuotaBucket> buckets, bool fiveHour)
        {
            QuotaBucket best = QuotaBucket.Empty();
            double bestScore = -1;

            for (int i = 0; i < buckets.Count; i++)
            {
                QuotaBucket bucket = buckets[i];
                double score = fiveHour ? FiveHourScore(bucket) : WeeklyScore(bucket);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = bucket;
                }
            }

            if (bestScore < 0)
            {
                return QuotaBucket.Empty();
            }
            return best;
        }

        private static double FiveHourScore(QuotaBucket bucket)
        {
            int d = bucket.WindowDurationMins;
            if (d == 300)
            {
                return 100;
            }
            if (d >= 240 && d <= 360)
            {
                return 80 - Math.Abs(d - 300);
            }
            if (d > 0 && d < 10080)
            {
                return 10 - Math.Abs(d - 300) / 1000.0;
            }
            return -1;
        }

        private static double WeeklyScore(QuotaBucket bucket)
        {
            int d = bucket.WindowDurationMins;
            if (d == 10080)
            {
                return 100;
            }
            if (d >= 9000 && d <= 11000)
            {
                return 80 - Math.Abs(d - 10080) / 100.0;
            }
            if (d >= 7 * 24 * 60 || d >= 6 * 24 * 60)
            {
                return 10;
            }
            return -1;
        }

        public bool HasAnyLimit()
        {
            return FiveHour.HasValue || Weekly.HasValue;
        }

        public int? BestRemainingPercent()
        {
            if (FiveHour.HasValue)
            {
                return (int)Math.Round(FiveHour.RemainingPercentOrZero());
            }
            if (Weekly.HasValue)
            {
                return (int)Math.Round(Weekly.RemainingPercentOrZero());
            }
            return null;
        }

        public string ToLogString()
        {
            return "5h=" + FiveHour.ToTooltipLine("5小时") + "; weekly=" + Weekly.ToTooltipLine("周限额");
        }

        private static string ReadString(Dictionary<string, object> map, string key)
        {
            object value;
            if (map.TryGetValue(key, out value) && value != null)
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            return null;
        }

        private static double ToDouble(Dictionary<string, object> map, string key, double fallback)
        {
            object value;
            if (!map.TryGetValue(key, out value) || value == null)
            {
                return fallback;
            }
            return Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }

        private static int ToInt(Dictionary<string, object> map, string key, int fallback)
        {
            object value;
            if (!map.TryGetValue(key, out value) || value == null)
            {
                return fallback;
            }
            return Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }

        private static long ToLong(Dictionary<string, object> map, string key, long fallback)
        {
            object value;
            if (!map.TryGetValue(key, out value) || value == null)
            {
                return fallback;
            }
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min)
            {
                return min;
            }
            if (value > max)
            {
                return max;
            }
            return value;
        }
    }

    internal sealed class QuotaBucket
    {
        public bool HasValue;
        public string Name;
        public string Kind;
        public double UsedPercent;
        public int WindowDurationMins;
        public long ResetsAtUnix;

        public static QuotaBucket Empty()
        {
            return new QuotaBucket();
        }

        public double RemainingPercentOrZero()
        {
            if (!HasValue)
            {
                return 0;
            }
            double value = 100 - UsedPercent;
            if (value < 0)
            {
                return 0;
            }
            if (value > 100)
            {
                return 100;
            }
            return value;
        }

        public string RemainingText()
        {
            return Math.Round(RemainingPercentOrZero()).ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        public string ResetText()
        {
            if (!HasValue || ResetsAtUnix <= 0)
            {
                return "重置 --";
            }

            DateTime local = DateTimeOffset.FromUnixTimeSeconds(ResetsAtUnix).LocalDateTime;
            TimeSpan diff = local - DateTime.Now;
            if (diff.TotalSeconds < 0)
            {
                return "即将重置";
            }
            if (diff.TotalHours < 24)
            {
                return "重置 " + local.ToString("HH:mm", CultureInfo.CurrentCulture);
            }
            return "重置 " + local.ToString("MM-dd HH:mm", CultureInfo.CurrentCulture);
        }

        public string ToTooltipLine(string label)
        {
            if (!HasValue)
            {
                return label + "：--";
            }
            return label + "：" + RemainingText() + "，" + ResetText();
        }
    }

    internal static class CodexPathResolver
    {
        public static string Resolve()
        {
            List<string> candidates = new List<string>();

            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(local))
            {
                candidates.Add(Path.Combine(local, "OpenAI", "Codex", "bin", "codex.exe"));
                string bin = Path.Combine(local, "OpenAI", "Codex", "bin");
                try
                {
                    if (Directory.Exists(bin))
                    {
                        string[] nested = Directory.GetFiles(bin, "codex.exe", SearchOption.AllDirectories);
                        Array.Sort(nested);
                        for (int i = nested.Length - 1; i >= 0; i--)
                        {
                            candidates.Add(nested[i]);
                        }
                    }
                }
                catch
                {
                }
            }

            candidates.Add("codex.exe");

            for (int i = 0; i < candidates.Count; i++)
            {
                string candidate = candidates[i];
                if (string.Equals(candidate, "codex.exe", StringComparison.OrdinalIgnoreCase))
                {
                    if (CanStartFromPath(candidate))
                    {
                        return candidate;
                    }
                }
                else if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            throw new FileNotFoundException("找不到 codex.exe。请确认 Codex 已安装，或把 codex.exe 加入 PATH。");
        }

        private static bool CanStartFromPath(string exeName)
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            string[] parts = path.Split(Path.PathSeparator);
            for (int i = 0; i < parts.Length; i++)
            {
                try
                {
                    string full = Path.Combine(parts[i], exeName);
                    if (File.Exists(full))
                    {
                        return true;
                    }
                }
                catch
                {
                }
            }
            return false;
        }
    }

    internal static class TrayIconFactory
    {
        public static Icon Create(int? percent, bool active)
        {
            using (Bitmap bitmap = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);

                    Color bg = active ? Color.FromArgb(35, 143, 98) : Color.FromArgb(116, 125, 136);
                    if (percent.HasValue && percent.Value < 25)
                    {
                        bg = Color.FromArgb(210, 84, 72);
                    }
                    else if (percent.HasValue && percent.Value < 50)
                    {
                        bg = Color.FromArgb(218, 151, 42);
                    }

                    using (Brush brush = new SolidBrush(bg))
                    {
                        g.FillEllipse(brush, 1, 1, 30, 30);
                    }
                    using (Pen pen = new Pen(Color.FromArgb(245, 247, 250), 2))
                    {
                        g.DrawEllipse(pen, 2, 2, 28, 28);
                    }

                    string text = percent.HasValue ? percent.Value.ToString(CultureInfo.InvariantCulture) : "--";
                    float size = text.Length > 2 ? 9F : 11F;
                    using (Font font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Point))
                    using (Brush textBrush = new SolidBrush(Color.White))
                    {
                        StringFormat sf = new StringFormat();
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        g.DrawString(text, font, textBrush, new RectangleF(1, 1, 30, 30), sf);
                    }
                }

                IntPtr handle = bitmap.GetHicon();
                try
                {
                    using (Icon icon = Icon.FromHandle(handle))
                    {
                        return (Icon)icon.Clone();
                    }
                }
                finally
                {
                    NativeMethods.DestroyIcon(handle);
                }
            }
        }
    }

    internal static class StartupShortcut
    {
        private const string ValueName = "CodexQuotaTray";

        public static bool IsEnabled()
        {
            try
            {
                Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
                if (key == null)
                {
                    return false;
                }
                using (key)
                {
                    object value = key.GetValue(ValueName);
                    return value != null;
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetEnabled(bool enabled)
        {
            Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (key == null)
            {
                key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            }

            using (key)
            {
                if (enabled)
                {
                    key.SetValue(ValueName, "\"" + Application.ExecutablePath + "\"");
                }
                else
                {
                    key.DeleteValue(ValueName, false);
                }
                    }
                }
            }

    internal static class Log
    {
        public static readonly string DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexQuotaTray");
        private static readonly object Sync = new object();

        public static void Write(string message)
        {
            try
            {
                lock (Sync)
                {
                    if (!Directory.Exists(DirectoryPath))
                    {
                        Directory.CreateDirectory(DirectoryPath);
                    }
                    string path = Path.Combine(DirectoryPath, "quota-tray.log");
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + message + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch
            {
            }
        }
    }

    internal static class JsonLite
    {
        public static string ToReadable(object value)
        {
            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                return serializer.Serialize(value);
            }
            catch
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
        }
    }

    internal static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern bool ReleaseCapture();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr hIcon);
    }
}
