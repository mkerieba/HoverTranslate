using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Win32;
using System.Net;
using System.Security.Cryptography;
using System.IO.Compression;
using System.Threading;

[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: AssemblyInformationalVersion("1.1.0")]

namespace HoverTranslate
{
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var ctx = new App())
                Application.Run(ctx);
        }
    }

    public class App : ApplicationContext
    {
        // ---- P/Invoke (low-level mouse hook) ----
        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        private const int WH_MOUSE_LL = 14;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const uint MOUSEEVENTF_FROMTOUCH = 0xFF515700;

        [DllImport("user32.dll")]
        private static extern uint GetMessageExtraInfo();

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData; public uint flags; public uint time; public IntPtr dwExtraInfo; }

        private const int HOVER_DELAY_MS = 400;
        public const int TOOLTIP_SHOW_MS = 7000;

        private NotifyIcon _tray;
        private LowLevelMouseProc _hookProc;
        private IntPtr _hookID = IntPtr.Zero;
        private System.Windows.Forms.Timer _hoverTimer;
        private DateTime _lastMove = DateTime.Now;
        private bool _enabled = true;
        private bool _busy = false;
        private string _lastWord = "";
        private TipForm _tip;
        private ToolStripMenuItem _miStartup;
        private ToolStripMenuItem _miDictGeneral;
        private ToolStripMenuItem _miDictScientific;
        private ToolStripMenuItem _miDictBoth;
        private ToolStripMenuItem _miCheckUpdates;
        private ToolStripMenuItem _miInstallUpdate;
        private System.Windows.Forms.Timer _updateTimer;
        private Control _uiSync;
        private bool _checkingUpdates;
        private string _notifiedUpdateVersion;
        private UpdateNotificationForm _updateForm;
        private UpdateInfo _updateInfo;
        private bool _enabledBeforeUpdateForm;
        private Point _touchDown = Point.Empty;
        private DateTime _touchDownTime = DateTime.MinValue;
        private Walkthrough _walkthrough;

        private static string StartupShortcut
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "HoverTranslate.lnk"); }
        }

        public App()
        {
            // hidden control used to marshal background update results to the UI thread
            _uiSync = new Control();
            _uiSync.CreateControl();
            GC.KeepAlive(_uiSync.Handle);

            UpdateInstaller.CleanupOldExecutable();
            Settings.Load();
            ShowSplash();
            _tip = new TipForm();
            Dictionary.Init(AppDomain.CurrentDomain.BaseDirectory);
            SetupTray();
            SetupUpdateChecker();
            _hookProc = HookCallback;
            using (var cur = Process.GetCurrentProcess())
            using (var mod = cur.MainModule)
                _hookID = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, GetModuleHandle(mod.ModuleName), 0);

            _hoverTimer = new System.Windows.Forms.Timer();
            _hoverTimer.Interval = 180;
            _hoverTimer.Tick += (s, e) => CheckHover();
            _hoverTimer.Start();

            // show the guided tour on first run (after the message loop starts)
            if (!IsTourDone())
            {
                var t = new System.Windows.Forms.Timer();
                t.Interval = 1200;
                t.Tick += (s, e) => { t.Stop(); RunWalkthrough(); };
                t.Start();
            }
        }

        private static bool IsTourDone()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\HoverTranslate")) return k != null && k.GetValue("TourDone") != null; }
            catch { return false; }
        }

        private static void MarkTourDone()
        {
            try { using (var k = Registry.CurrentUser.CreateSubKey(@"Software\HoverTranslate")) k.SetValue("TourDone", 1); }
            catch { }
        }

        private void RunWalkthrough()
        {
            bool prev = _enabled;
            _enabled = false;
            if (_tip != null) _tip.Hide();
            try
            {
                // create a fresh walkthrough each time (its forms are disposed when closed)
                _walkthrough = new Walkthrough();
                _walkthrough.Show();
                MarkTourDone();
            }
            finally { _enabled = prev; }
        }

        private void ShowSplash()
        {
            try
            {
                Icon logo = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                using (var splash = new SplashForm(logo))
                    splash.ShowDialog();
            }
            catch { }
        }

        private void SetupTray()
        {
            _tray = new NotifyIcon();
            try { _tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { _tray.Icon = SystemIcons.Application; }
            _tray.Text = "Hover Translate — English → Arabic";
            _tray.Visible = true;
            var menu = new ContextMenuStrip();
            // scale the tray menu with the display so it is readable on every device
            menu.Font = new Font("Segoe UI", Math.Min(15f, UiMetrics.F(12f)));
            menu.Padding = new Padding(UiMetrics.S(4));
            menu.Items.Add("تشغيل / إيقاف الترجمة", null, (s, e) => ToggleEnabled());
            _miStartup = new ToolStripMenuItem("تشغيل مع بداية ويندوز");
            _miStartup.Click += (s, e) => ToggleStartup();
            menu.Items.Add(_miStartup);

            var dictMenu = new ToolStripMenuItem("نوع القاموس");
            _miDictGeneral = new ToolStripMenuItem("عام (الاستخدام اليومي)");
            _miDictScientific = new ToolStripMenuItem("علمي (فيزياء، كيمياء، أحياء، طب...)");
            _miDictBoth = new ToolStripMenuItem("عام + علمي (تغطية شاملة)");
            _miDictGeneral.Click += (s, e) => SetDictMode("general");
            _miDictScientific.Click += (s, e) => SetDictMode("scientific");
            _miDictBoth.Click += (s, e) => SetDictMode("both");
            _miDictScientific.Enabled = Dictionary.HasScientific;
            _miDictBoth.Enabled = Dictionary.HasScientific;
            dictMenu.DropDownItems.Add(_miDictGeneral);
            dictMenu.DropDownItems.Add(_miDictScientific);
            dictMenu.DropDownItems.Add(_miDictBoth);
            menu.Items.Add(dictMenu);

            menu.Items.Add("دليل الاستخدام (شرح)", null, (s, e) => RunWalkthrough());
            menu.Items.Add("الإعدادات...", null, (s, e) => OpenSettings());

            var versionItem = new ToolStripMenuItem("الإصدار " + UpdateConfig.CurrentVersion);
            versionItem.Enabled = false;
            menu.Items.Add(versionItem);

            _miCheckUpdates = new ToolStripMenuItem("التحقق من التحديثات...");
            _miCheckUpdates.Click += (s, e) => CheckForUpdates(true);
            menu.Items.Add(_miCheckUpdates);

            _miInstallUpdate = new ToolStripMenuItem("تحديث التطبيق الآن");
            _miInstallUpdate.Visible = false;
            _miInstallUpdate.Click += (s, e) => { if (_updateInfo != null) StartUpdate(_updateInfo); };
            menu.Items.Add(_miInstallUpdate);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("خروج", null, (s, e) => Exit());
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, e) => ToggleEnabled();
            _tray.BalloonTipClicked += (s, e) => { if (_updateInfo != null) ShowUpdateForm(_updateInfo); };
            UpdateStartupCheck();
            UpdateDictChecks();
        }

        private void OpenSettings()
        {
            using (var f = new SettingsForm(Settings.FontSize, Settings.TextColor))
            {
                if (f.ShowDialog() == DialogResult.OK)
                {
                    Settings.FontSize = f.FontSize;
                    Settings.TextColor = f.TextColor;
                    Settings.UseGoogle = f.UseGoogle;
                    Settings.DictMode = f.DictMode;
                    Settings.Save();
                    UpdateDictChecks();
                }
            }
        }

        private bool IsStartupEnabled()
        {
            try { return File.Exists(StartupShortcut); }
            catch { return false; }
        }

        private void UpdateStartupCheck()
        {
            if (_miStartup != null) _miStartup.Checked = IsStartupEnabled();
        }

        private void UpdateDictChecks()
        {
            if (_miDictGeneral != null) _miDictGeneral.Checked = Settings.DictMode == "general";
            if (_miDictScientific != null) _miDictScientific.Checked = Settings.DictMode == "scientific";
            if (_miDictBoth != null) _miDictBoth.Checked = Settings.DictMode == "both";
        }

        private void SetDictMode(string mode)
        {
            Settings.DictMode = mode;
            Settings.Save();
            UpdateDictChecks();
        }

        private void SetupUpdateChecker()
        {
            // First check a few seconds after startup, then every 6 hours.
            var first = new System.Windows.Forms.Timer();
            first.Interval = 8000;
            first.Tick += (s, e) => { first.Stop(); first.Dispose(); CheckForUpdates(false); };
            first.Start();

            _updateTimer = new System.Windows.Forms.Timer();
            _updateTimer.Interval = 6 * 60 * 60 * 1000;
            _updateTimer.Tick += (s, e) => CheckForUpdates(false);
            _updateTimer.Start();
        }

        private void CheckForUpdates(bool manual)
        {
            if (_checkingUpdates) return;

            if (!manual && Settings.LastUpdateCheckUtc > 0)
            {
                try
                {
                    var last = new DateTime(Settings.LastUpdateCheckUtc, DateTimeKind.Utc);
                    if ((DateTime.UtcNow - last).TotalHours < 6) return;
                }
                catch { }
            }

            _checkingUpdates = true;
            if (manual)
            {
                try { _tray.ShowBalloonTip(3000, "التحديثات", "جارٍ التحقق من وجود تحديث...", ToolTipIcon.Info); }
                catch { }
                if (_miCheckUpdates != null) _miCheckUpdates.Enabled = false;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateInfo info = UpdateChecker.Check();
                try
                {
                    if (_uiSync != null && _uiSync.IsHandleCreated)
                        _uiSync.BeginInvoke(new Action(delegate { OnUpdateCheckDone(info, manual); }));
                    else
                        OnUpdateCheckDone(info, manual);
                }
                catch
                {
                    OnUpdateCheckDone(info, manual);
                }
            });
        }

        private void OnUpdateCheckDone(UpdateInfo info, bool manual)
        {
            _checkingUpdates = false;
            Settings.LastUpdateCheckUtc = DateTime.UtcNow.Ticks;
            Settings.Save();
            if (_miCheckUpdates != null) _miCheckUpdates.Enabled = true;

            if (info != null)
            {
                ShowUpdateAvailable(info, manual);
            }
            else if (manual)
            {
                try
                {
                    _tray.ShowBalloonTip(6000, "التحديثات",
                        "أنت تستخدم أحدث إصدار (" + UpdateConfig.CurrentVersion + ").",
                        ToolTipIcon.Info);
                }
                catch { }
            }
        }

        private void ShowUpdateAvailable(UpdateInfo info, bool manual)
        {
            _updateInfo = info;
            if (_miInstallUpdate != null)
            {
                _miInstallUpdate.Text = "تحديث إلى الإصدار " + info.Version;
                _miInstallUpdate.Visible = true;
                _miInstallUpdate.Enabled = true;
            }

            if (manual || _notifiedUpdateVersion != info.Version)
            {
                _notifiedUpdateVersion = info.Version;
                ShowUpdateForm(info);
            }
        }

        private void ShowUpdateForm(UpdateInfo info)
        {
            try
            {
                if (_updateForm != null && !_updateForm.IsDisposed) _updateForm.Close();

                // Stop hover translation while the update window is open so its
                // tooltip cannot cover the update button.
                _enabledBeforeUpdateForm = _enabled;
                _enabled = false;
                if (_tip != null) _tip.Hide();

                _updateForm = new UpdateNotificationForm(info);
                _updateForm.UpdateNow += delegate { _updateForm.Close(); StartUpdate(info); };
                _updateForm.Later += delegate { _updateForm.Close(); };
                _updateForm.FormClosed += delegate
                {
                    _enabled = _enabledBeforeUpdateForm;
                    _updateForm = null;
                };
                _updateForm.Show();
                _updateForm.Activate();
                _updateForm.BringToFront();
            }
            catch { }
        }

        private void StartUpdate(UpdateInfo info)
        {
            if (info == null) return;
            bool prev = _enabled;
            _enabled = false;
            if (_tip != null) _tip.Hide();
            try
            {
                using (var f = new UpdateProgressForm(info))
                {
                    f.ShowDialog();
                    if (f.Installed)
                    {
                        // the installer already started the new executable
                        ExitThread();
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("تعذر بدء التحديث:\r\n" + ex.Message, "التحديث",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _enabled = prev;
            }
        }

        private void ToggleStartup()
        {
            try
            {
                if (IsStartupEnabled())
                {
                    File.Delete(StartupShortcut);
                }
                else
                {
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                    dynamic sc = shell.CreateShortcut(StartupShortcut);
                    sc.TargetPath = Application.ExecutablePath;
                    sc.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory;
                    sc.Description = "Hover Translate — English to Arabic";
                    sc.Save();
                }
                UpdateStartupCheck();
            }
            catch { }
        }

        private void ToggleEnabled()
        {
            _enabled = !_enabled;
            if (!_enabled) _tip.Hide();
        }

        private string Translate(string word)
        {
            string w = word.ToLowerInvariant();
            string local;

            if (Settings.DictMode == "scientific")
            {
                // scientific dictionary first, then the general one as a safety net
                local = Dictionary.TranslateScientific(w);
                if (local != null) return local;
                local = Dictionary.Translate(w);
                if (local != null) return local;
            }
            else if (Settings.DictMode == "general")
            {
                local = Dictionary.Translate(w);
                if (local != null) return local;
            }
            else // "both": everyday dictionary first, scientific fills the gaps
            {
                local = Dictionary.Translate(w);
                if (local != null) return local;
                local = Dictionary.TranslateScientific(w);
                if (local != null) return local;
            }

            // optional online Google Translate for words not found locally
            if (Settings.UseGoogle) return GoogleTranslate.Translate(word);
            return null;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                long msg = wParam.ToInt64();
                var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                bool fromTouch = (GetMessageExtraInfo() & 0xFFFFFF00) == MOUSEEVENTF_FROMTOUCH;

                if (msg == WM_MOUSEMOVE && _enabled)
                {
                    _lastMove = DateTime.Now;
                }
                else if (fromTouch && msg == WM_LBUTTONDOWN)
                {
                    _touchDown = new Point(info.pt.x, info.pt.y);
                    _touchDownTime = DateTime.Now;
                }
                else if (fromTouch && msg == WM_LBUTTONUP && _enabled)
                {
                    var up = new Point(info.pt.x, info.pt.y);
                    bool quickTap = (DateTime.Now - _touchDownTime).TotalMilliseconds < 1200;
                    bool notMoved = Math.Abs(up.X - _touchDown.X) < 30 && Math.Abs(up.Y - _touchDown.Y) < 30;
                    if (quickTap && notMoved)
                    {
                        // tap a word on a touch screen -> translate it
                        if (_tip.Visible && _tip.Bounds.Contains(up)) _tip.Hide();
                        else DoTranslate(up);
                    }
                }
            }
            return CallNextHookEx(_hookID, nCode, wParam, lParam);
        }

        private void CheckHover()
        {
            if (!_enabled) return;
            if ((DateTime.Now - _lastMove).TotalMilliseconds < HOVER_DELAY_MS) return;
            if (_busy) return;

            Point p = Control.MousePosition;
            if (_tip.Visible && _tip.Bounds.Contains(p)) return;
            DoTranslate(p);
        }

        private void DoTranslate(Point p)
        {
            if (_busy) return;
            _busy = true;
            try
            {
                string word = GetWordAtPoint(p);
                if (word == null) { _tip.Hide(); return; }
                if (word == _lastWord && _tip.Visible) return;
                _lastWord = word;
                string translation = Translate(word);
                if (string.IsNullOrEmpty(translation) || translation.Trim() == "(not found)")
                {
                    _tip.Hide();
                    return;
                }
                _tip.ShowTranslation(word, translation, p);
            }
            catch { }
            finally { _busy = false; }
        }

        private static string GetWordAtPoint(Point p)
        {
            string w = UiaWordAtPoint(p);
            if (w != null) return w;
            return Ocr.WordAtPoint(p);
        }

        private static string UiaWordAtPoint(Point p)
        {
            try
            {
                var pt = new System.Windows.Point(p.X, p.Y);
                var el = AutomationElement.FromPoint(pt);
                if (el == null) return null;
                var current = el;
                int guard = 0;
                while (current != null && guard++ < 10)
                {
                    object tpObj;
                    if (current.TryGetCurrentPattern(TextPattern.Pattern, out tpObj))
                    {
                        var tp = (TextPattern)tpObj;
                        try
                        {
                            var rng = tp.RangeFromPoint(pt);
                            if (rng != null)
                            {
                                rng.ExpandToEnclosingUnit(TextUnit.Word);
                                string w = CleanWord(rng.GetText(64));
                                if (w != null) return w;
                            }
                        }
                        catch { }
                    }
                    object vpObj;
                    if (current.TryGetCurrentPattern(ValuePattern.Pattern, out vpObj))
                    {
                        var vp = (ValuePattern)vpObj;
                        try { string w = CleanWord(vp.Current.Value); if (w != null) return w; }
                        catch { }
                    }
                    try { current = TreeWalker.RawViewWalker.GetParent(current); }
                    catch { break; }
                }
                string name = CleanWord(el.Current.Name);
                if (name != null) return name;
            }
            catch { }
            return null;
        }

        private static string CleanWord(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var sb = new StringBuilder();
            bool started = false;
            foreach (char c in text)
            {
                if (c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z') { sb.Append(c); started = true; }
                else if (started && (c == '-' || c == '\'')) sb.Append(c);
                else if (started) break;
            }
            string w = sb.ToString().Trim('-', '\'');
            if (w.Length < 2) return null;
            return w;
        }

        protected override void ExitThreadCore()
        {
            try
            {
                _hoverTimer.Stop();
                if (_updateTimer != null) _updateTimer.Stop();
                if (_updateForm != null && !_updateForm.IsDisposed) _updateForm.Close();
                if (_uiSync != null) _uiSync.Dispose();
                if (_hookID != IntPtr.Zero) UnhookWindowsHookEx(_hookID);
                if (_tip != null) _tip.Dispose();
                if (_tray != null) _tray.Dispose();
            }
            catch { }
            base.ExitThreadCore();
        }

        private void Exit() { ExitThread(); }
    }

    /// <summary>
    /// In-process dictionary engine. Loads the original EasyLingo LIG DLLs
    /// (32-bit) directly via P/Invoke — no helper executable, no self-extraction,
    /// which keeps the app clean and AV-friendly.
    /// </summary>
    /// <summary>
    /// Offline English → Arabic dictionary. Loads a bundled word list (enar.txt)
    /// into memory for instant, fully offline lookups — no external files needed.
    /// </summary>
    public static class Dictionary
    {
        private static Dictionary<string, string> _general;
        private static Dictionary<string, string> _scientific;

        public static bool HasScientific { get { return _scientific != null; } }

        public static bool Init(string dir)
        {
            try
            {
                string genPath = Path.Combine(dir, "enar.txt");
                string sciPath = Path.Combine(dir, "enar_sci.txt");
                if (File.Exists(genPath)) _general = Load(genPath);
                if (File.Exists(sciPath)) _scientific = Load(sciPath);
                return _general != null || _scientific != null;
            }
            catch { return false; }
        }

        private static Dictionary<string, string> Load(string path)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                int t = line.IndexOf('\t');
                if (t <= 0 || t >= line.Length - 1) continue;
                string eng = line.Substring(0, t);
                string ara = line.Substring(t + 1);
                if (eng.Length == 0 || ara.Length == 0) continue;
                map[eng] = ara;
            }
            return map;
        }

        /// <summary>Everyday / general English → Arabic dictionary.</summary>
        public static string Translate(string word)
        {
            return Lookup(_general, word);
        }

        /// <summary>Science & technology English → Arabic dictionary.</summary>
        public static string TranslateScientific(string word)
        {
            return Lookup(_scientific, word);
        }

        private static string Lookup(Dictionary<string, string> map, string word)
        {
            if (map == null || string.IsNullOrEmpty(word)) return null;
            string v;
            if (map.TryGetValue(word.Trim().ToLowerInvariant(), out v)) return v;
            return null;
        }
    }

    /// <summary>
    /// Online fallback using Google Translate's public web endpoint.
    /// Used only for words not present in the offline dictionary (optional).
    /// </summary>
    public static class GoogleTranslate
    {
        public static string Translate(string word)
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                string url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=en&tl=ar&dt=t&q=" +
                             Uri.EscapeDataString(word);
                using (var wc = new WebClient())
                {
                    wc.Encoding = Encoding.UTF8;
                    string json = wc.DownloadString(url);
                    return Parse(json);
                }
            }
            catch { return null; }
        }

        private static string Parse(string json)
        {
            try
            {
                var jss = new System.Web.Script.Serialization.JavaScriptSerializer();
                var root = jss.DeserializeObject(json) as object[];
                var sentences = root != null && root.Length > 0 ? root[0] as object[] : null;
                if (sentences != null && sentences.Length > 0)
                {
                    var seg = sentences[0] as object[];
                    if (seg != null && seg.Length > 0 && seg[0] != null) return seg[0].ToString();
                }
            }
            catch { }
            return null;
        }
    }

    /// <summary>
    /// Version and GitHub release configuration. Keep this version in sync with
    /// the VERSION file and the release tag (vX.Y.Z).
    /// </summary>
    public static class UpdateConfig
    {
        public const string Owner = "mkerieba";
        public const string Repo = "HoverTranslate";
        public const string CurrentVersion = "1.1.0";

        public static string ReleasePageUrl
        {
            get { return "https://github.com/" + Owner + "/" + Repo + "/releases/latest"; }
        }

        public static string ManifestUrl
        {
            get
            {
                // local testing override, e.g. http://127.0.0.1:8765/update.json
                string custom = Environment.GetEnvironmentVariable("HOVERTRANSLATE_UPDATE_URL");
                if (!string.IsNullOrEmpty(custom)) return custom;
                return "https://github.com/" + Owner + "/" + Repo + "/releases/latest/download/update.json";
            }
        }

        public static string DownloadUrl(string tag, string asset)
        {
            return "https://github.com/" + Owner + "/" + Repo + "/releases/download/" + tag + "/" + asset;
        }
    }

    public class UpdateInfo
    {
        public string Version;
        public string Tag;
        public string Notes;
        public string Asset;
        public string Url;
        public string Sha256;
        public long Size;
    }

    /// <summary>
    /// Checks the repository's latest release manifest (update.json) and compares
    /// the published version with the version of this build.
    /// </summary>
    public static class UpdateChecker
    {
        public static UpdateInfo Check()
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                string url = UpdateConfig.ManifestUrl;
                url += (url.IndexOf('?') < 0 ? "?" : "&") + "t=" + DateTime.UtcNow.Ticks;

                using (var wc = new WebClient())
                {
                    wc.Encoding = Encoding.UTF8;
                    wc.Headers[HttpRequestHeader.UserAgent] = "HoverTranslate-Updater/" + UpdateConfig.CurrentVersion;
                    wc.Headers[HttpRequestHeader.Accept] = "application/json";
                    string json = wc.DownloadString(url);
                    var jss = new System.Web.Script.Serialization.JavaScriptSerializer();
                    var root = jss.DeserializeObject(json) as Dictionary<string, object>;
                    if (root == null) return null;

                    var info = new UpdateInfo();
                    info.Version = Get(root, "version");
                    info.Tag = Get(root, "tag");
                    info.Notes = Get(root, "notes");
                    info.Asset = Get(root, "asset");
                    info.Url = Get(root, "url");
                    info.Sha256 = Get(root, "sha256");
                    long size;
                    if (long.TryParse(Get(root, "size"), out size)) info.Size = size;

                    if (string.IsNullOrEmpty(info.Version) || string.IsNullOrEmpty(info.Tag)) return null;
                    if (string.IsNullOrEmpty(info.Url) && !string.IsNullOrEmpty(info.Asset))
                        info.Url = UpdateConfig.DownloadUrl(info.Tag, info.Asset);
                    if (string.IsNullOrEmpty(info.Url)) return null;
                    if (!IsNewer(info.Version, UpdateConfig.CurrentVersion)) return null;
                    return info;
                }
            }
            catch { return null; }
        }

        private static string Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? v.ToString() : null;
        }

        public static bool IsNewer(string latest, string current)
        {
            Version a, b;
            if (!Version.TryParse((latest ?? "").Trim(), out a)) return false;
            if (!Version.TryParse((current ?? "").Trim(), out b)) return false;
            return a > b;
        }
    }

    /// <summary>
    /// Downloads a release ZIP, verifies its SHA-256, replaces the portable app
    /// files in place (renaming the running exe first) and restarts the app.
    /// </summary>
    public static class UpdateInstaller
    {
        public static void DownloadAndInstall(UpdateInfo info, Action<int, string> progress)
        {
            if (info == null || string.IsNullOrEmpty(info.Url))
                throw new Exception("بيانات التحديث غير مكتملة.");

            string safeVersion = (info.Version ?? "new").Replace('.', '_').Replace(' ', '_');
            string zipPath = Path.Combine(Path.GetTempPath(), "HoverTranslate-update-" + safeVersion + ".zip");
            string extractDir = Path.Combine(Path.GetTempPath(), "HoverTranslate-update-" + safeVersion);

            try
            {
                if (File.Exists(zipPath)) File.Delete(zipPath);
                if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);

                progress(0, "جارٍ تنزيل التحديث...");
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "HoverTranslate-Updater/" + UpdateConfig.CurrentVersion;
                    using (var done = new ManualResetEvent(false))
                    {
                        Exception error = null;
                        wc.DownloadProgressChanged += (s, e) =>
                        {
                            progress(e.ProgressPercentage, "جارٍ تنزيل التحديث... " + e.ProgressPercentage + "%");
                        };
                        wc.DownloadFileCompleted += (s, e) => { error = e.Error; done.Set(); };
                        wc.DownloadFileAsync(new Uri(info.Url), zipPath);
                        if (!done.WaitOne(TimeSpan.FromMinutes(10)))
                        {
                            try { wc.CancelAsync(); } catch { }
                            throw new Exception("انتهت مهلة تنزيل التحديث.");
                        }
                        if (error != null) throw error;
                    }
                }

                progress(94, "جارٍ التحقق من الملف...");
                if (!string.IsNullOrEmpty(info.Sha256))
                {
                    string actual = Sha256(zipPath);
                    if (!actual.Equals(info.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                        throw new Exception("ملف التحديث تالف أو غير موثوق (SHA-256 غير مطابق).");
                }

                progress(96, "جارٍ فك ضغط التحديث...");
                ZipFile.ExtractToDirectory(zipPath, extractDir);
                string newExe = Path.Combine(extractDir, "HoverTranslate.exe");
                if (!File.Exists(newExe))
                    throw new Exception("ملف التحديث لا يحتوي على HoverTranslate.exe.");

                progress(98, "جارٍ تثبيت التحديث...");
                string appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

                // Copy data/support files first, keeping the running exe untouched
                // until the very end. This leaves a working app if a copy fails.
                foreach (string file in Directory.GetFiles(extractDir))
                {
                    string name = Path.GetFileName(file);
                    if (name.Equals("HoverTranslate.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Equals("HoverTranslate.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    File.Copy(file, Path.Combine(appDir, name), true);
                }
                foreach (string dir in Directory.GetDirectories(extractDir))
                {
                    string name = Path.GetFileName(dir);
                    if (name.Equals("HoverTranslate.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    CopyDirectory(dir, Path.Combine(appDir, name));
                }

                string currentExe = Path.Combine(appDir, "HoverTranslate.exe");
                string oldExe = currentExe + ".old";
                try { if (File.Exists(oldExe)) File.Delete(oldExe); } catch { }
                File.Move(currentExe, oldExe);
                try
                {
                    File.Copy(newExe, currentExe, true);
                }
                catch
                {
                    // roll back to the previous executable
                    try { if (File.Exists(currentExe)) File.Delete(currentExe); } catch { }
                    try { File.Move(oldExe, currentExe); } catch { }
                    throw;
                }

                progress(100, "تم التثبيت. جارٍ إعادة التشغيل...");
                try
                {
                    var psi = new ProcessStartInfo(currentExe);
                    psi.WorkingDirectory = appDir;
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                }
                catch { }

                try { File.Delete(zipPath); } catch { }
                try { Directory.Delete(extractDir, true); } catch { }
            }
            catch
            {
                try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                try { if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true); } catch { }
                throw;
            }
        }

        public static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        private static void CopyDirectory(string source, string target)
        {
            if (!Directory.Exists(target)) Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            foreach (string dir in Directory.GetDirectories(source))
                CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
        }

        /// <summary>Removes the .old executable left behind by a previous update.</summary>
        public static void CleanupOldExecutable()
        {
            try
            {
                string old = Application.ExecutablePath + ".old";
                if (File.Exists(old)) File.Delete(old);
            }
            catch { }
        }
    }

    /// <summary>
    /// OCR fallback using the built-in Windows 10/11 OCR engine (Windows.Media.Ocr),
    /// reached at runtime via reflection. Works with PDFs, images and any on-screen
    /// text that UIA cannot expose.
    /// </summary>
    public static class Ocr
    {
        private static readonly Type TEngine = Type.GetType("Windows.Media.Ocr.OcrEngine, Windows.Media.Ocr, ContentType=WindowsRuntime");
        private static readonly Type TSwb = Type.GetType("Windows.Graphics.Imaging.SoftwareBitmap, Windows.Graphics.Imaging, ContentType=WindowsRuntime");
        private static readonly Type TFmt = Type.GetType("Windows.Graphics.Imaging.BitmapPixelFormat, Windows.Graphics.Imaging, ContentType=WindowsRuntime");
        private static readonly Type TResult = Type.GetType("Windows.Media.Ocr.OcrResult, Windows.Media.Ocr, ContentType=WindowsRuntime");

        [DllImport("user32.dll")]
        private static extern int ShowCursor(bool bShow);

        public static bool Available
        {
            get { return TEngine != null && TSwb != null && TFmt != null && TResult != null; }
        }

        public static string WordAtPoint(Point p)
        {
            if (!Available) return null;
            try
            {
                int w = 480, h = 90;
                var scr = Screen.FromPoint(p).Bounds;
                int rx = p.X - w / 2, ry = p.Y - h / 2;
                if (rx < scr.Left) rx = scr.Left;
                if (ry < scr.Top) ry = scr.Top;
                if (rx + w > scr.Right) rx = scr.Right - w;
                if (ry + h > scr.Bottom) ry = scr.Bottom - h;
                var region = new Rectangle(rx, ry, w, h);

                int hideState = ShowCursor(false);
                byte[] tight = null;
                try
                {
                    using (var bmp = new Bitmap(w, h))
                    {
                        using (var g = Graphics.FromImage(bmp))
                            g.CopyFromScreen(region.Location, Point.Empty, region.Size);
                        var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                        byte[] raw = new byte[bd.Stride * bd.Height];
                        Marshal.Copy(bd.Scan0, raw, 0, raw.Length);
                        tight = new byte[w * 4 * h];
                        for (int row = 0; row < h; row++)
                            Buffer.BlockCopy(raw, row * bd.Stride, tight, row * w * 4, w * 4);
                        bmp.UnlockBits(bd);
                    }
                }
                finally
                {
                    if (hideState >= -1) ShowCursor(true);
                }
                if (tight == null) return null;

                var asBuffer = typeof(WindowsRuntimeBufferExtensions).GetMethods()
                    .First(m => m.Name == "AsBuffer" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(byte[]));
                var buffer = asBuffer.Invoke(null, new object[] { tight });
                var format = Enum.Parse(TFmt, "Bgra8");
                var ctor = TSwb.GetMethods().First(m => m.Name == "CreateCopyFromBuffer" && m.GetParameters().Length == 4);
                var swb = ctor.Invoke(null, new object[] { buffer, format, w, h });

                var engine = TEngine.GetMethod("TryCreateFromUserProfileLanguages").Invoke(null, null);
                if (engine == null) return null;
                var op = TEngine.GetMethods().First(m => m.Name == "RecognizeAsync" && m.GetParameters().Length == 1)
                    .Invoke(engine, new object[] { swb });
                var asTaskGen = typeof(WindowsRuntimeSystemExtensions).GetMethods()
                    .First(m => m.Name == "AsTask" && m.GetGenericArguments().Length == 1 && m.GetParameters().Length == 1);
                var asTask = asTaskGen.MakeGenericMethod(TResult);
                var task = asTask.Invoke(null, new object[] { op });
                var result = task.GetType().GetProperty("Result").GetValue(task);
                if (result == null) return null;

                int localX = p.X - region.X;
                int localY = p.Y - region.Y;
                var lines = (IEnumerable)result.GetType().GetProperty("Lines").GetValue(result);
                string best = null;
                double bestDist = double.MaxValue;
                foreach (var line in lines)
                {
                    var words = (IEnumerable)line.GetType().GetProperty("Words").GetValue(line);
                    foreach (var word in words)
                    {
                        string text = (string)word.GetType().GetProperty("Text").GetValue(word);
                        var rObj = word.GetType().GetProperty("BoundingRect").GetValue(word);
                        double rxx = (double)rObj.GetType().GetProperty("X").GetValue(rObj);
                        double ryy = (double)rObj.GetType().GetProperty("Y").GetValue(rObj);
                        double rww = (double)rObj.GetType().GetProperty("Width").GetValue(rObj);
                        double rhh = (double)rObj.GetType().GetProperty("Height").GetValue(rObj);
                        double wordCY = ryy + rhh / 2;
                        if (Math.Abs(wordCY - localY) > 34) continue;
                        double wordCX = rxx + rww / 2;
                        double dist = Math.Abs(wordCX - localX);
                        if (dist < bestDist) { bestDist = dist; best = text; }
                    }
                }
                if (best == null) return null;
                return CleanWord(best);
            }
            catch { return null; }
        }

        private static string CleanWord(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var sb = new StringBuilder();
            bool started = false;
            foreach (char c in text)
            {
                if (c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z') { sb.Append(c); started = true; }
                else if (started && (c == '-' || c == '\'')) sb.Append(c);
                else if (started) break;
            }
            string w = sb.ToString().Trim('-', '\'');
            if (w.Length < 2) return null;
            return w;
        }
    }

    public class Settings
    {
        private static string Path
        {
            get { return System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HoverTranslate.ini"); }
        }

        // FontSize = -1 means "automatic" (computed from screen size / scale / resolution)
        public static float FontSize = -1f;
        public static Color TextColor = Color.FromArgb(30, 30, 50);
        public static bool UseGoogle = true;
        // "general" = everyday dictionary, "scientific" = science/technology dictionary,
        // "both" = general first then scientific (best coverage)
        public static string DictMode = "both";
        // UTC ticks of the last automatic update check (throttled to once per 6 hours)
        public static long LastUpdateCheckUtc = 0;

        public static float EffectiveFontSize()
        {
            return FontSize > 0f ? FontSize : ScreenMetrics.DefaultFontSize();
        }

        public static void Load()
        {
            try
            {
                if (!File.Exists(Path)) return;
                foreach (string line in File.ReadAllLines(Path))
                {
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    if (key == "FontSize")
                    {
                        if (val.Equals("Auto", StringComparison.OrdinalIgnoreCase)) FontSize = -1f;
                        else { float f; if (float.TryParse(val, out f) && f >= 8f && f <= 40f) FontSize = f; }
                    }
                    else if (key == "TextColor")
                    {
                        int i; if (int.TryParse(val, out i)) TextColor = Color.FromArgb(i);
                    }
                    else if (key == "UseGoogle")
                    {
                        bool b; if (bool.TryParse(val, out b)) UseGoogle = b;
                    }
                    else if (key == "DictMode")
                    {
                        string m = val.Trim().ToLowerInvariant();
                        if (m == "general" || m == "scientific" || m == "both") DictMode = m;
                    }
                    else if (key == "LastUpdateCheckUtc")
                    {
                        long l; if (long.TryParse(val, out l)) LastUpdateCheckUtc = l;
                    }
                }
            }
            catch { }
        }

        public static void Save()
        {
            try
            {
                File.WriteAllText(Path,
                    "FontSize=" + (FontSize > 0f ? FontSize.ToString() : "Auto") + "\r\n" +
                    "TextColor=" + TextColor.ToArgb().ToString() + "\r\n" +
                    "UseGoogle=" + UseGoogle.ToString() + "\r\n" +
                    "DictMode=" + DictMode + "\r\n" +
                    "LastUpdateCheckUtc=" + LastUpdateCheckUtc.ToString());
            }
            catch { }
        }
    }

    /// <summary>Computes a default tooltip font size proportional to the display.</summary>
    public static class ScreenMetrics
    {
        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        /// <summary>The Windows display scale factor (1.0 = 100%, 1.5 = 150%, ...).</summary>
        public static float SystemScale()
        {
            try
            {
                uint dpi = GetDpiForSystem();
                if (dpi > 0) return dpi / 96f;
            }
            catch { }
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; }
            catch { return 1f; }
        }

        /// <summary>
        /// Returns the set font size that, after the system display scaling is applied,
        /// appears proportional to the screen size, scale and resolution.
        /// (The app is DPI-unaware, so Windows scales its output by the display scale;
        /// the resulting physical size therefore equals Size * scale.)
        /// </summary>
        public static float DefaultFontSize()
        {
            float scale = SystemScale();
            float resFactor = 1.0f;
            try
            {
                // effective resolution at 100% = physical pixels / scale
                float virtW = Screen.PrimaryScreen.Bounds.Width;
                if (virtW >= 2560f) resFactor = 1.18f;
                else if (virtW >= 1920f) resFactor = 1.10f;
                else if (virtW >= 1600f) resFactor = 1.05f;
            }
            catch { }

            // base physical size at 100% scale for a ~1920 screen
            float basePt = 13.5f * resFactor;

            // clamp to a sane range
            if (basePt < 9f) basePt = 9f;
            if (basePt > 30f) basePt = 30f;

            // scale factor is applied by the OS to the rendered output, so we do not
            // multiply here; we expose it only for completeness / diagnostics.
            float unused = scale;
            return basePt;
        }
    }

    /// <summary>
    /// Resolution-aware sizing for the settings UI. Keeps the dialog and menus
    /// readable on small laptops as well as large high-resolution monitors.
    /// </summary>
    public static class UiMetrics
    {
        public static float Scale()
        {
            float s = 1f;
            try
            {
                var b = Screen.PrimaryScreen.Bounds;
                float sw = b.Width / 1536f;
                float sh = b.Height / 864f;
                s = Math.Min(sw, sh);
            }
            catch { }
            if (s < 0.90f) s = 0.90f;
            if (s > 1.50f) s = 1.50f;
            return s;
        }

        public static int S(int value) { return (int)Math.Round(value * Scale()); }
        public static float F(float value) { return value * Scale(); }
    }

    public class SettingsForm : Form
    {
        private NumericUpDown _size;
        private Button _colorBtn;
        private Color _color;
        private Panel _preview;
        private CheckBox _auto;
        private Label _autoInfo;
        private ComboBox _dictMode;
        private ToolTip _dictTip;
        private Label _lblSample;
        private CheckBox _google;

        public float FontSize { get { return _auto.Checked ? -1f : (float)_size.Value; } }
        public Color TextColor { get { return _color; } }
        public bool UseGoogle { get { return _google.Checked; } }
        public string DictMode
        {
            get
            {
                if (_dictMode.SelectedIndex == 1) return "scientific";
                if (_dictMode.SelectedIndex == 2) return "both";
                return "general";
            }
        }

        public SettingsForm(float fontSize, Color textColor)
        {
            _color = textColor;
            float scale = UiMetrics.Scale();

            Text = "إعدادات الترجمة";
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(250, 250, 252);

            // base design: 500 x 460 at 1536 x 864 -> grows/shrinks with the screen
            int baseW = 500, baseH = 420;
            int cw = Math.Min(UiMetrics.S(baseW), Math.Max(UiMetrics.S(400), Screen.PrimaryScreen.WorkingArea.Width - UiMetrics.S(60)));
            int ch = Math.Min(UiMetrics.S(baseH), Math.Max(UiMetrics.S(360), Screen.PrimaryScreen.WorkingArea.Height - UiMetrics.S(60)));
            ClientSize = new Size(cw, ch);
            MinimumSize = new Size(UiMetrics.S(420), UiMetrics.S(460));
            Font = new Font("Segoe UI", UiMetrics.F(12f));
            Padding = new Padding(UiMetrics.S(16));

            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.AutoScroll = true;
            root.ColumnCount = 2;
            root.RowCount = 9;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            for (int i = 0; i < 9; i++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles[3] = new RowStyle(SizeType.Absolute, UiMetrics.S(66));
            root.RowStyles[7] = new RowStyle(SizeType.Percent, 100f);
            root.RowStyles[8] = new RowStyle(SizeType.Absolute, UiMetrics.S(54));
            Controls.Add(root);

            int gap = UiMetrics.S(10);

            // --- automatic font size ---
            _auto = new CheckBox();
            _auto.Text = "تلقائي حسب الشاشة";
            _auto.AutoSize = true;
            _auto.Checked = fontSize <= 0f;
            _auto.Margin = new Padding(0, 0, 0, UiMetrics.S(8));
            _auto.CheckedChanged += (s, e) => { _size.Enabled = !_auto.Checked; UpdateSample(); };
            root.Controls.Add(_auto, 0, 0);
            root.SetColumnSpan(_auto, 2);

            // --- font size row ---
            var lblSize = new Label();
            lblSize.Text = "حجم الخط:";
            lblSize.AutoSize = true;
            lblSize.Anchor = AnchorStyles.Left;
            lblSize.Margin = new Padding(0, UiMetrics.S(12), gap, UiMetrics.S(12));
            root.Controls.Add(lblSize, 0, 1);

            var sizeFlow = new FlowLayoutPanel();
            sizeFlow.AutoSize = true;
            sizeFlow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            sizeFlow.Dock = DockStyle.Fill;
            sizeFlow.WrapContents = false;
            sizeFlow.Margin = new Padding(0, UiMetrics.S(4), 0, UiMetrics.S(4));
            root.Controls.Add(sizeFlow, 1, 1);

            _size = new NumericUpDown();
            _size.Minimum = 8;
            _size.Maximum = 40;
            float eff = fontSize > 0f ? fontSize : ScreenMetrics.DefaultFontSize();
            _size.Value = (decimal)Math.Max(8, Math.Min(40, eff));
            _size.Enabled = !_auto.Checked;
            _size.Width = UiMetrics.S(90);
            _size.Margin = new Padding(0, UiMetrics.S(4), 0, 0);
            sizeFlow.Controls.Add(_size);

            _autoInfo = new Label();
            _autoInfo.Text = "(" + (int)Math.Round(ScreenMetrics.DefaultFontSize()) + " نقطة حسب شاشتك)";
            _autoInfo.AutoSize = true;
            _autoInfo.ForeColor = Color.Gray;
            _autoInfo.Anchor = AnchorStyles.Left;
            _autoInfo.Margin = new Padding(UiMetrics.S(12), UiMetrics.S(8), 0, 0);
            sizeFlow.Controls.Add(_autoInfo);

            // --- text color row ---
            var lblColor = new Label();
            lblColor.Text = "لون النص:";
            lblColor.AutoSize = true;
            lblColor.Anchor = AnchorStyles.Left;
            lblColor.Margin = new Padding(0, UiMetrics.S(12), gap, UiMetrics.S(12));
            root.Controls.Add(lblColor, 0, 2);

            var colorFlow = new FlowLayoutPanel();
            colorFlow.AutoSize = true;
            colorFlow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            colorFlow.Dock = DockStyle.Fill;
            colorFlow.WrapContents = false;
            colorFlow.Margin = new Padding(0, UiMetrics.S(4), 0, UiMetrics.S(4));
            root.Controls.Add(colorFlow, 1, 2);

            _colorBtn = new Button();
            _colorBtn.Text = "اختيار اللون...";
            _colorBtn.AutoSize = true;
            _colorBtn.MinimumSize = new Size(UiMetrics.S(150), UiMetrics.S(36));
            _colorBtn.Margin = new Padding(0);
            _colorBtn.Click += (s, e) =>
            {
                using (var cd = new ColorDialog())
                {
                    cd.Color = _color;
                    cd.FullOpen = true;
                    if (cd.ShowDialog() == DialogResult.OK) { _color = cd.Color; UpdatePreview(); }
                }
            };
            colorFlow.Controls.Add(_colorBtn);

            _preview = new Panel();
            _preview.Width = UiMetrics.S(68);
            _preview.Height = UiMetrics.S(34);
            _preview.BorderStyle = BorderStyle.FixedSingle;
            _preview.Margin = new Padding(UiMetrics.S(14), UiMetrics.S(2), 0, 0);
            colorFlow.Controls.Add(_preview);

            // --- live preview ---
            _lblSample = new Label();
            _lblSample.Text = "معاينة: نص الترجمة";
            _lblSample.AutoSize = false;
            _lblSample.Dock = DockStyle.Fill;
            _lblSample.TextAlign = ContentAlignment.MiddleLeft;
            _lblSample.Padding = new Padding(UiMetrics.S(6), 0, 0, 0);
            _lblSample.Margin = new Padding(0, UiMetrics.S(10), 0, UiMetrics.S(10));
            root.Controls.Add(_lblSample, 0, 3);
            root.SetColumnSpan(_lblSample, 2);

            // --- dictionary type ---
            var lblDict = new Label();
            lblDict.Text = "نوع القاموس:";
            lblDict.AutoSize = true;
            lblDict.Anchor = AnchorStyles.Left;
            lblDict.Margin = new Padding(0, UiMetrics.S(12), gap, UiMetrics.S(12));
            root.Controls.Add(lblDict, 0, 4);

            _dictMode = new ComboBox();
            _dictMode.DropDownStyle = ComboBoxStyle.DropDownList;
            _dictMode.Dock = DockStyle.Fill;
            _dictMode.Margin = new Padding(0, UiMetrics.S(6), 0, UiMetrics.S(6));
            _dictMode.Items.Add("عام (الاستخدام اليومي)");
            _dictMode.Items.Add("علمي (فيزياء، كيمياء، أحياء، طب، هندسة)");
            _dictMode.Items.Add("عام + علمي (تغطية شاملة)");
            _dictMode.SelectedIndex = Settings.DictMode == "scientific" ? 1
                                     : Settings.DictMode == "general" ? 0 : 2;
            root.Controls.Add(_dictMode, 1, 4);

            _dictTip = new ToolTip();
            _dictTip.SetToolTip(_dictMode,
                "القاموس العلمي: 75,948 مصطلحًا من معاجم علمية متخصصة — بيانات arabterm (CC BY 4.0)");

            // --- optional Google fallback ---
            _google = new CheckBox();
            _google.Text = "استخدام ترجمة جوجل للكلمات غير الموجودة محليًا";
            _google.AutoSize = true;
            _google.Checked = Settings.UseGoogle;
            _google.Margin = new Padding(0, UiMetrics.S(10), 0, 0);
            root.Controls.Add(_google, 0, 5);
            root.SetColumnSpan(_google, 2);

            var googleNote = new Label();
            googleNote.Text = "(يتطلب اتصالًا بالإنترنت)";
            googleNote.AutoSize = true;
            googleNote.ForeColor = Color.Gray;
            googleNote.Margin = new Padding(UiMetrics.S(24), 0, 0, UiMetrics.S(6));
            root.Controls.Add(googleNote, 0, 6);
            root.SetColumnSpan(googleNote, 2);

            // row 7 is a flexible spacer

            // --- buttons ---
            var buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Fill;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.WrapContents = false;
            buttons.Margin = new Padding(0);
            root.Controls.Add(buttons, 0, 8);
            root.SetColumnSpan(buttons, 2);

            var btnCancel = new Button();
            btnCancel.Text = "إلغاء";
            btnCancel.AutoSize = true;
            btnCancel.MinimumSize = new Size(UiMetrics.S(105), UiMetrics.S(40));
            btnCancel.Margin = new Padding(UiMetrics.S(10), 0, 0, 0);
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            buttons.Controls.Add(btnCancel);

            var btnOk = new Button();
            btnOk.Text = "موافق";
            btnOk.AutoSize = true;
            btnOk.MinimumSize = new Size(UiMetrics.S(115), UiMetrics.S(40));
            btnOk.Margin = new Padding(UiMetrics.S(10), 0, 0, 0);
            btnOk.Click += (s, e) => { DialogResult = DialogResult.OK; Close(); };
            buttons.Controls.Add(btnOk);

            var btnDefault = new Button();
            btnDefault.Text = "الافتراضي";
            btnDefault.AutoSize = true;
            btnDefault.MinimumSize = new Size(UiMetrics.S(120), UiMetrics.S(40));
            btnDefault.Margin = new Padding(0);
            btnDefault.Click += (s, e) =>
            {
                _auto.Checked = true;
                _color = Color.FromArgb(30, 30, 50);
                _dictMode.SelectedIndex = 2;
                _google.Checked = true;
                UpdatePreview();
            };
            buttons.Controls.Add(btnDefault);

            AcceptButton = btnOk;
            CancelButton = btnCancel;

            _size.ValueChanged += (s, e) => UpdateSample();
            FormClosed += (s, e) => { if (_dictTip != null) _dictTip.Dispose(); };

            UpdatePreview();
            UpdateSample();
        }

        private void UpdatePreview() { _preview.BackColor = _color; }

        private void UpdateSample()
        {
            float size = _auto.Checked ? ScreenMetrics.DefaultFontSize() : (float)_size.Value;
            // keep the preview within the dialog; the real tooltip uses the full size
            float shown = Math.Min(size, UiMetrics.F(22f));
            _lblSample.Font = new Font("Segoe UI", shown);
            _lblSample.ForeColor = _color;
        }
    }

    public class UpdateNotificationForm : Form
    {
        public event EventHandler UpdateNow;
        public event EventHandler Later;

        private readonly UpdateInfo _info;

        public UpdateNotificationForm(UpdateInfo info)
        {
            _info = info;
            Text = "تحديث متاح";
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            MaximizeBox = false;
            MinimizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(UiMetrics.S(470), UiMetrics.S(260));
            Font = new Font("Segoe UI", UiMetrics.F(11f));
            BackColor = Color.FromArgb(255, 253, 245);
            Padding = new Padding(UiMetrics.S(16));

            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 5;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiMetrics.S(50)));
            Controls.Add(root);

            var title = new Label();
            title.Text = "تحديث متاح";
            title.Font = new Font("Segoe UI", UiMetrics.F(15f), FontStyle.Bold);
            title.ForeColor = Color.FromArgb(21, 101, 192);
            title.AutoSize = true;
            title.Margin = new Padding(0, 0, 0, UiMetrics.S(6));
            root.Controls.Add(title, 0, 0);

            var version = new Label();
            version.Text = "الإصدار " + info.Version + " متاح الآن (لديك " + UpdateConfig.CurrentVersion + ")";
            version.Font = new Font("Segoe UI", UiMetrics.F(11f), FontStyle.Bold);
            version.AutoSize = true;
            version.Margin = new Padding(0, 0, 0, UiMetrics.S(8));
            root.Controls.Add(version, 0, 1);

            var notes = new Label();
            notes.Text = string.IsNullOrEmpty(info.Notes)
                ? "يتضمن هذا الإصدار تحسينات وإصلاحات."
                : TrimNotes(info.Notes);
            notes.AutoSize = false;
            notes.Dock = DockStyle.Fill;
            notes.AutoEllipsis = true;
            notes.ForeColor = Color.FromArgb(60, 70, 90);
            notes.Margin = new Padding(0, 0, 0, UiMetrics.S(8));
            root.Controls.Add(notes, 0, 2);

            var link = new LinkLabel();
            link.Text = "عرض تفاصيل الإصدار على GitHub";
            link.AutoSize = true;
            link.Margin = new Padding(0, 0, 0, UiMetrics.S(8));
            link.LinkClicked += (s, e) =>
            {
                try { Process.Start(UpdateConfig.ReleasePageUrl); } catch { }
            };
            root.Controls.Add(link, 0, 3);

            var buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Fill;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.WrapContents = false;
            buttons.Margin = new Padding(0);
            root.Controls.Add(buttons, 0, 4);

            var later = new Button();
            later.Text = "لاحقًا";
            later.AutoSize = true;
            later.MinimumSize = new Size(UiMetrics.S(95), UiMetrics.S(38));
            later.Margin = new Padding(UiMetrics.S(10), 0, 0, 0);
            later.Click += (s, e) =>
            {
                var h = Later;
                if (h != null) h(this, EventArgs.Empty); else Close();
            };
            buttons.Controls.Add(later);

            var now = new Button();
            now.Text = "تحديث الآن";
            now.AutoSize = true;
            now.MinimumSize = new Size(UiMetrics.S(130), UiMetrics.S(38));
            now.Margin = new Padding(0);
            now.Click += (s, e) =>
            {
                var h = UpdateNow;
                if (h != null) h(this, EventArgs.Empty); else Close();
            };
            buttons.Controls.Add(now);

            Load += (s, e) => PositionTopRight();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000008;   // WS_EX_TOPMOST
                return cp;
            }
        }

        private void PositionTopRight()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            int x = wa.Right - Width - UiMetrics.S(16);
            int y = wa.Top + UiMetrics.S(16);
            Location = new Point(Math.Max(wa.Left, x), Math.Max(wa.Top, y));
        }

        private static string TrimNotes(string text)
        {
            text = (text ?? "").Replace("\r", "").Trim();
            if (text.Length > 320) text = text.Substring(0, 317) + "...";
            return text;
        }
    }

    public class UpdateProgressForm : Form
    {
        private readonly UpdateInfo _info;
        private Label _status;
        private ProgressBar _bar;
        private bool _started;
        private bool _installed;

        public bool Installed { get { return _installed; } }

        public UpdateProgressForm(UpdateInfo info)
        {
            _info = info;
            Text = "تحديث HoverTranslate";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ControlBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(UiMetrics.S(500), UiMetrics.S(160));
            Font = new Font("Segoe UI", UiMetrics.F(11f));
            Padding = new Padding(UiMetrics.S(18));

            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 3;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiMetrics.S(30)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            Controls.Add(root);

            _status = new Label();
            _status.Text = "جارٍ تحضير التحديث...";
            _status.AutoSize = true;
            _status.Margin = new Padding(0, 0, 0, UiMetrics.S(8));
            root.Controls.Add(_status, 0, 0);

            _bar = new ProgressBar();
            _bar.Dock = DockStyle.Fill;
            _bar.Minimum = 0;
            _bar.Maximum = 100;
            _bar.Style = ProgressBarStyle.Continuous;
            _bar.Margin = new Padding(0, 0, 0, UiMetrics.S(8));
            root.Controls.Add(_bar, 0, 1);

            var note = new Label();
            note.Text = "لا تغلق التطبيق أثناء التحديث. سيُعاد تشغيله تلقائيًا بعد الانتهاء.";
            note.AutoSize = true;
            note.ForeColor = Color.Gray;
            note.Margin = new Padding(0);
            root.Controls.Add(note, 0, 2);

            Shown += (s, e) => StartWork();
        }

        private void StartWork()
        {
            if (_started) return;
            _started = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    UpdateInstaller.DownloadAndInstall(_info, ReportProgress);
                    TryBeginInvoke(delegate
                    {
                        _installed = true;
                        DialogResult = DialogResult.OK;
                        Close();
                    });
                }
                catch (Exception ex)
                {
                    TryBeginInvoke(delegate
                    {
                        if (IsDisposed) return;
                        MessageBox.Show(this,
                            "تعذر تثبيت التحديث:\r\n" + ex.Message,
                            "خطأ في التحديث", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        DialogResult = DialogResult.Cancel;
                        Close();
                    });
                }
            });
        }

        private void ReportProgress(int percent, string message)
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (IsDisposed) return;
                    _bar.Value = Math.Max(0, Math.Min(100, percent));
                    _status.Text = message;
                }));
            }
            catch { }
        }

        private void TryBeginInvoke(Action action)
        {
            try { BeginInvoke(action); }
            catch { try { action(); } catch { } }
        }
    }

    public class Walkthrough
    {
        public class Step
        {
            public string Title;
            public string Body;
            public Rectangle Target;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        private WalkthroughOverlay _overlay;
        private WalkthroughBubble _bubble;
        private readonly List<Step> _steps;

        public Walkthrough()
        {
            _overlay = new WalkthroughOverlay();
            _bubble = new WalkthroughBubble();
            var scr = Screen.PrimaryScreen.WorkingArea;
            var center = new Rectangle(scr.X + (scr.Width - 500) / 2, scr.Y + (scr.Height - 280) / 2, 500, 280);
            var tray = TrayArea();

            _steps = new List<Step>
            {
                new Step { Title = "مرحبًا بك!", Target = center,
                    Body = "هذه الأداة تترجم أي كلمة إنجليزية إلى العربية فورًا، بمجرد تمرير مؤشر الماوس فوق الكلمة." },
                new Step { Title = "كيف تترجم؟", Target = center,
                    Body = "مرّر مؤشر الماوس فوق كلمة إنجليزية وأبقِه ثابتًا نصف ثانية تقريبًا، فتظهر الترجمة. وفي الشاشات اللمسية، انقر على الكلمة بإصبعك." },
                new Step { Title = "أيقونة البرنامج", Target = tray,
                    Body = "توجد أيقونة البرنامج في شريط المهام بجوار الساعة. منها تصل إلى جميع خيارات التحكم." },
                new Step { Title = "التحكم", Target = tray,
                    Body = "انقر بزر الفأرة الأيمن على الأيقونة لتظهر القائمة: تشغيل/إيقاف الترجمة، التشغيل مع بداية ويندوز، نوع القاموس، دليل الاستخدام، الإعدادات، والخروج." },
                new Step { Title = "الإعدادات", Target = tray,
                    Body = "من «الإعدادات» يمكنك ضبط حجم الخط (تلقائي حسب الشاشة أو يدوي)، ولون نص الترجمة، ونوع القاموس." },
                new Step { Title = "القاموس العلمي", Target = tray,
                    Body = "اختر «عام» للكلمات اليومية، أو «علمي» لمصطلحات الفيزياء والكيمياء والأحياء والطب والهندسة، أو «عام + علمي» لتغطية شاملة." },
                new Step { Title = "جاهز!", Target = center,
                    Body = "ابدأ الآن: مرّر مؤشر الماوس على أي كلمة إنجليزية في أي تطبيق وستظهر ترجمتها العربية خلال لحظات." },
            };
        }

        private static Rectangle TrayArea()
        {
            try
            {
                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray != IntPtr.Zero)
                {
                    RECT r; GetWindowRect(tray, out r);
                    int w = r.Right - r.Left, h = r.Bottom - r.Top;
                    // the notification area is the right-hand portion of the taskbar
                    int nw = Math.Min(w, 360);
                    return new Rectangle(r.Right - nw, r.Top, nw, h);
                }
            }
            catch { }
            var scr = Screen.PrimaryScreen.WorkingArea;
            return new Rectangle(scr.Right - 340, scr.Bottom - 70, 340, 70);
        }

        public void Show()
        {
            _overlay.Show();
            int index = 0;
            try
            {
                while (index >= 0 && index < _steps.Count)
                {
                    Step step = _steps[index];
                    _overlay.SetTarget(step.Target);
                    DialogResult r = _bubble.ShowStep(step, index, _steps.Count);
                    if (r == DialogResult.Yes) index++;
                    else if (r == DialogResult.No) index--;
                    else break;
                }
            }
            finally
            {
                _overlay.Close();
                _bubble.Close();
            }
        }
    }

    public class WalkthroughOverlay : Form
    {
        private Rectangle _target;
        private bool _hasTarget;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll")]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObj);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObj);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        public WalkthroughOverlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            var scr = Screen.PrimaryScreen.Bounds;
            Bounds = scr;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000;   // WS_EX_LAYERED
                cp.ExStyle |= 0x08000000;   // WS_EX_NOACTIVATE
                cp.ExStyle |= 0x00000080;   // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        public void SetTarget(Rectangle target) { _target = target; _hasTarget = true; Render(); }
        public void ClearTarget() { _hasTarget = false; Render(); }

        private void Render()
        {
            try
            {
                var scr = Bounds;
                int w = scr.Width, h = scr.Height;
                using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        using (var dim = new SolidBrush(Color.FromArgb(125, 10, 10, 20)))
                            g.FillRectangle(dim, 0, 0, w, h);
                        if (_hasTarget && _target.Width > 0 && _target.Height > 0)
                        {
                            var local = new Rectangle(_target.X - scr.X, _target.Y - scr.Y, _target.Width, _target.Height);
                            using (var hole = RoundedRect(local, 16))
                            using (var transparent = new SolidBrush(Color.FromArgb(0, 0, 0, 0)))
                                g.FillPath(transparent, hole);
                            using (var ring = new Pen(Color.FromArgb(230, 255, 213, 79), 4f))
                                g.DrawPath(ring, RoundedRect(local, 16));
                            using (var outer = new Pen(Color.FromArgb(120, 255, 255, 255), 2f))
                                g.DrawPath(outer, RoundedRect(new Rectangle(local.X - 4, local.Y - 4, local.Width + 8, local.Height + 8), 20));
                        }
                    }

                    IntPtr hdcScreen = GetDC(IntPtr.Zero);
                    IntPtr hdcMem = CreateCompatibleDC(hdcScreen);
                    IntPtr hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                    SelectObject(hdcMem, hBitmap);
                    var ptDst = new POINT { x = scr.X, y = scr.Y };
                    var ptSrc = new POINT { x = 0, y = 0 };
                    var sz = new SIZE { cx = w, cy = h };
                    var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                    UpdateLayeredWindow(Handle, hdcScreen, ref ptDst, ref sz, hdcMem, ref ptSrc, 0, ref blend, 2);
                    DeleteObject(hBitmap);
                    DeleteDC(hdcMem);
                    ReleaseDC(IntPtr.Zero, hdcScreen);
                }
            }
            catch { }
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    public class WalkthroughBubble : Form
    {
        private Label _title;
        private Label _body;
        private Label _step;
        private Button _prev, _next, _close;

        public WalkthroughBubble()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(255, 253, 245);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(0);
            ClientSize = new Size(420, 210);
            Font = new Font("Segoe UI", 10f);

            var band = new Panel();
            band.BackColor = Color.FromArgb(21, 101, 192);
            band.Bounds = new Rectangle(0, 0, 420, 6);
            Controls.Add(band);

            _step = new Label();
            _step.Bounds = new Rectangle(18, 14, 60, 20);
            _step.ForeColor = Color.Gray;
            Controls.Add(_step);

            _title = new Label();
            _title.Font = new Font("Segoe UI", 14f, FontStyle.Bold);
            _title.ForeColor = Color.FromArgb(21, 101, 192);
            _title.Bounds = new Rectangle(18, 34, 384, 28);
            Controls.Add(_title);

            _body = new Label();
            _body.Font = new Font("Segoe UI", 11f);
            _body.ForeColor = Color.FromArgb(50, 60, 80);
            _body.Bounds = new Rectangle(18, 66, 384, 90);
            _body.AutoEllipsis = false;
            Controls.Add(_body);

            _prev = new Button();
            _prev.Text = "السابق";
            _prev.Bounds = new Rectangle(18, 168, 84, 30);
            _prev.Click += (s, e) => { DialogResult = DialogResult.No; Close(); };
            Controls.Add(_prev);

            _next = new Button();
            _next.Text = "التالي";
            _next.Bounds = new Rectangle(242, 168, 84, 30);
            _next.Click += (s, e) => { DialogResult = DialogResult.Yes; Close(); };
            Controls.Add(_next);

            _close = new Button();
            _close.Text = "إغلاق";
            _close.Bounds = new Rectangle(332, 168, 70, 30);
            _close.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(_close);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000;   // WS_EX_NOACTIVATE
                cp.ExStyle |= 0x00000080;   // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        public DialogResult ShowStep(Walkthrough.Step step, int index, int total)
        {
            _step.Text = (index + 1) + " / " + total;
            _title.Text = step.Title;
            _body.Text = step.Body;
            _prev.Visible = index > 0;
            _next.Text = index == total - 1 ? "إنهاء" : "التالي";
            PositionNear(step.Target);
            return ShowDialog();
        }

        private void PositionNear(Rectangle target)
        {
            int w = Width, h = Height;
            var scr = Screen.PrimaryScreen.WorkingArea;
            int x = target.X + target.Width + 18;
            int y = target.Y + target.Height - h - 10;
            if (x + w > scr.Right) x = target.X - w - 18;
            if (y < scr.Top) y = target.Bottom + 12;
            if (y + h > scr.Bottom) y = scr.Bottom - h - 4;
            x = Math.Max(scr.Left + 4, Math.Min(x, scr.Right - w - 4));
            y = Math.Max(scr.Top + 4, Math.Min(y, scr.Bottom - h - 4));
            Location = new Point(x, y);
        }
    }

    public class SplashForm : Form
    {
        public SplashForm(Icon logo)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(480, 300);
            BackColor = Color.White;
            DoubleBuffered = true;

            // logo picture (from the app icon)
            if (logo != null)
            {
                var pic = new PictureBox();
                pic.Image = logo.ToBitmap();
                pic.SizeMode = PictureBoxSizeMode.Zoom;
                pic.Bounds = new Rectangle(170, 34, 140, 140);
                Controls.Add(pic);
            }

            // title
            var title = new Label();
            title.Text = "EasyLingo";
            title.Font = new Font("Segoe UI", 22f, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(21, 101, 192);
            title.Bounds = new Rectangle(0, 180, 480, 40);
            title.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(title);

            // subtitle
            var sub = new Label();
            sub.Text = "الترجمة الفورية بالتمرير";
            sub.Font = new Font("Segoe UI", 12f, FontStyle.Regular);
            sub.ForeColor = Color.FromArgb(90, 105, 125);
            sub.Bounds = new Rectangle(0, 222, 480, 26);
            sub.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(sub);

            // credit line
            var credit = new Label();
            credit.Text = "بناء و تطوير  م / محمد خيري";
            credit.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            credit.ForeColor = Color.FromArgb(60, 70, 90);
            credit.Bounds = new Rectangle(0, 260, 480, 28);
            credit.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(credit);

            // top accent band
            var band = new Panel();
            band.BackColor = Color.FromArgb(21, 101, 192);
            band.Bounds = new Rectangle(0, 0, 480, 8);
            Controls.Add(band);

            // bottom accent band
            var band2 = new Panel();
            band2.BackColor = Color.FromArgb(0, 150, 136);
            band2.Bounds = new Rectangle(0, 292, 480, 8);
            Controls.Add(band2);

            // auto-close
            var t = new System.Windows.Forms.Timer();
            t.Interval = 2600;
            t.Tick += (s, e) => { t.Stop(); Close(); };
            t.Start();
        }
    }

    public class TipForm : Form
    {
        private Label _lbl;
        public TipForm()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.FromArgb(255, 250, 205);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(12, 8, 12, 8);
            _lbl = new Label();
            _lbl.AutoSize = true;
            _lbl.Font = new Font("Segoe UI", Settings.EffectiveFontSize());
            _lbl.ForeColor = Settings.TextColor;
            _lbl.MaximumSize = new Size(460, 0);
            _lbl.RightToLeft = RightToLeft.Yes;
            Controls.Add(_lbl);
            Visible = false;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000080;
                cp.ExStyle |= 0x08000000;
                cp.ExStyle |= 0x00000020;
                return cp;
            }
        }

        private System.Windows.Forms.Timer _hideTimer;
        public void ShowTranslation(string word, string translation, Point cursor)
        {
            // apply user settings (font size + color)
            _lbl.Font = new Font("Segoe UI", Settings.EffectiveFontSize());
            _lbl.ForeColor = Settings.TextColor;
            _lbl.Text = word + "\r\n" + translation;
            AutoSize = true;
            int w = Math.Min(_lbl.PreferredWidth, 460);
            int h = _lbl.PreferredHeight + 16;
            int x = cursor.X + 16;
            int y = cursor.Y + 16;
            var wa = Screen.FromPoint(cursor).WorkingArea;
            if (x + w > wa.Right) x = cursor.X - w - 8;
            if (y + h > wa.Bottom) y = cursor.Y - h - 8;
            Location = new Point(Math.Max(wa.Left, x), Math.Max(wa.Top, y));
            if (!Visible) Show();
            BringToFront();
            if (_hideTimer == null)
            {
                _hideTimer = new System.Windows.Forms.Timer();
                _hideTimer.Interval = App.TOOLTIP_SHOW_MS;
                _hideTimer.Tick += (s, e) => { _hideTimer.Stop(); Hide(); };
            }
            _hideTimer.Stop();
            _hideTimer.Start();
        }
    }
}