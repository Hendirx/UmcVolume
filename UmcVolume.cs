// UmcVolume - software master volume for interfaces whose hardware volume is broken
// (e.g. BEHRINGER UMC202HD). Holds the device's own volume at 0 dB and does the
// attenuation in software on every app's audio session, with a smooth dB curve.
// Built with the .NET Framework csc (C# 5) - see build.ps1.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyVersion("1.2.0")]
[assembly: System.Reflection.AssemblyTitle("UmcVolume")]

namespace UmcVolume
{
    // ---------------------------------------------------------------- Core Audio COM interop
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCo { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        void OpenPropertyStore(int access, out IPropertyStore store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetState(out int state);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey { public Guid fmtid; public int pid; }

    [StructLayout(LayoutKind.Sequential)]
    struct PropVariant { public ushort vt; public ushort r1, r2, r3; public IntPtr p; public IntPtr p2; }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out int count);
        void GetAt(int index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr notify);
        void UnregisterControlChangeNotify(IntPtr notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float levelDb, ref Guid ctx);
        void SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        void GetMasterVolumeLevel(out float levelDb);
        void GetMasterVolumeLevelScalar(out float level);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        void GetAudioSessionControl(IntPtr guid, int flags, out IntPtr ctl);
        void GetSimpleAudioVolume(IntPtr guid, int flags, out IntPtr vol);
        void GetSessionEnumerator(out IAudioSessionEnumerator e);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        // IAudioSessionControl
        void GetState(out int state);
        void GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid ctx);
        void GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        void SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid ctx);
        void GetGroupingParam(out Guid g);
        void SetGroupingParam(ref Guid g, ref Guid ctx);
        void RegisterAudioSessionNotification(IntPtr n);
        void UnregisterAudioSessionNotification(IntPtr n);
        // IAudioSessionControl2
        void GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetProcessId(out uint pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        void SetMasterVolume(float level, ref Guid ctx);
        void GetMasterVolume(out float level);
    }

    static class Native
    {
        [DllImport("ole32.dll")] public static extern int PropVariantClear(ref PropVariant pv);
        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc fn, IntPtr hMod, uint threadId);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] public static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    }

    // ---------------------------------------------------------------- Log (%APPDATA%\UmcVolume\log.txt)
    static class Log
    {
        static string FilePath { get { return Path.Combine(State.Dir, "log.txt"); } }

        public static void Write(string msg)
        {
            try
            {
                Directory.CreateDirectory(State.Dir);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 256 * 1024) // keep it small: drop the older half
                {
                    var lines = File.ReadAllLines(FilePath);
                    File.WriteAllLines(FilePath, lines.Skip(lines.Length / 2));
                }
                File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
            }
            catch { }
        }
    }

    // ---------------------------------------------------------------- Start at sign-in (Task Scheduler)
    // A per-user logon task instead of the HKCU Run key: Windows was seen skipping the Run entry
    // at sign-in with no reason logged. No admin needed for a task that runs as yourself.
    static class Startup
    {
        const string TaskName = "UmcVolume";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static int Schtasks(string args)
        {
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", args)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = Process.Start(psi))
                {
                    string err = p.StandardError.ReadToEnd(); p.StandardOutput.ReadToEnd();
                    p.WaitForExit(15000);
                    if (p.ExitCode != 0 && !args.StartsWith("/query")) Log.Write("schtasks " + args.Split(' ')[0] + " failed: " + err.Trim());
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { Log.Write("schtasks error: " + ex.Message); return -1; }
        }

        public static bool IsEnabled() { return Schtasks("/query /tn " + TaskName) == 0; }

        public static bool HasLegacyRunEntry()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(TaskName) != null;
        }

        static void RemoveLegacyRunEntry()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true)) if (k != null) k.DeleteValue(TaskName, false); }
            catch { }
        }

        public static bool Enable(string exePath)
        {
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            Func<string, string> esc = System.Security.SecurityElement.Escape;
            string xml =
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>Starts UmcVolume when you sign in</Description></RegistrationInfo>\r\n" +
"  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + esc(user) + "</UserId></LogonTrigger></Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + esc(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Priority>4</Priority>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>" + esc(exePath) + "</Command></Exec></Actions>\r\n" +
"</Task>\r\n";
            string tmp = Path.Combine(Path.GetTempPath(), "UmcVolume-task.xml");
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            bool ok = Schtasks("/create /tn " + TaskName + " /xml \"" + tmp + "\" /f") == 0;
            try { File.Delete(tmp); } catch { }
            if (ok) { RemoveLegacyRunEntry(); Log.Write("Start at sign-in: enabled (scheduled task)"); }
            return ok;
        }

        public static void Disable()
        {
            if (IsEnabled()) Schtasks("/delete /tn " + TaskName + " /f");
            RemoveLegacyRunEntry();
            Log.Write("Start at sign-in: disabled");
        }
    }

    // ---------------------------------------------------------------- Settings / state file
    class State
    {
        public float Master = -1f;           // 0..1 slider position, -1 = unknown
        public float RangeDb = 50f;          // dB of attenuation across the slider
        public float Step = 0.02f;           // per volume-key press
        public string DeviceMatch = "UMC";   // substring of the output device name
        public Dictionary<string, float> Prefs = new Dictionary<string, float>(); // per-app relative volume

        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UmcVolume"); } }
        public static string FilePath { get { return Path.Combine(Dir, "state.txt"); } }

        public static State Load()
        {
            var s = new State();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int t = line.IndexOf('\t');
                    if (t < 0 || line.StartsWith("#")) continue;
                    string k = line.Substring(0, t), v = line.Substring(t + 1);
                    float f;
                    bool num = float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f);
                    if (k == "master" && num) s.Master = f;
                    else if (k == "rangeDb" && num) s.RangeDb = Math.Max(10f, Math.Min(96f, f));
                    else if (k == "step" && num) s.Step = Math.Max(0.005f, Math.Min(0.1f, f));
                    else if (k == "device") s.DeviceMatch = v;
                    else if (k.StartsWith("app:") && num) s.Prefs[k.Substring(4)] = f;
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                var sb = new StringBuilder();
                sb.AppendLine("# UmcVolume state. Tab-separated. Edit rangeDb/step/device while the app is closed.");
                sb.AppendLine("master\t" + Master.ToString("0.####", ci));
                sb.AppendLine("rangeDb\t" + RangeDb.ToString("0.#", ci));
                sb.AppendLine("step\t" + Step.ToString("0.###", ci));
                sb.AppendLine("device\t" + DeviceMatch);
                foreach (var kv in Prefs) sb.AppendLine("app:" + kv.Key + "\t" + kv.Value.ToString("0.####", ci));
                File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }
    }

    // ---------------------------------------------------------------- Volume engine
    class Engine
    {
        static readonly Guid Ctx = new Guid("6f0c5a52-2b7e-4c1e-9d3a-0a1d5e7b9c11");
        static PropertyKey FriendlyNameKey = new PropertyKey { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };

        public readonly State S;
        readonly IMMDeviceEnumerator enumerator;
        IMMDevice device; string deviceId; public string DeviceName = "";
        IAudioEndpointVolume endpoint; IAudioSessionManager2 sessions;
        readonly Dictionary<string, float> lastSet = new Dictionary<string, float>(); // instance id -> volume we wrote
        float appliedGain = -1f;
        float lastSeenHw = -1f; DateTime hwChangedAt = DateTime.MinValue;
        bool dirty; DateTime dirtyAt;

        public bool Active { get { return endpoint != null; } }
        // Volume keys are only ours while the managed device is also the default output.
        public bool IsDefault { get; private set; }
        DateTime lastScan = DateTime.MinValue;

        public Engine(State s)
        {
            S = s;
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
        }

        public static float GainFor(float master, float rangeDb)
        {
            if (master <= 0.0005f) return 0f;
            return (float)Math.Pow(10.0, -rangeDb * (1.0 - master) / 20.0);
        }

        public float DbNow { get { return S.Master <= 0.0005f ? float.NegativeInfinity : -S.RangeDb * (1f - S.Master); } }

        string DefaultId()
        {
            IMMDevice d; string id = null;
            if (enumerator.GetDefaultAudioEndpoint(0, 0, out d) == 0 && d != null) { d.GetId(out id); Marshal.ReleaseComObject(d); }
            return id;
        }

        // Find the active output whose name matches, whether or not it's the default.
        // Plugging the interface back in can give it a new endpoint id, and Windows doesn't
        // always make it the default again, so we look it up by name.
        IMMDevice FindMatchingDevice(out string id, out string name)
        {
            id = null; name = "";
            IMMDeviceCollection col; enumerator.EnumAudioEndpoints(0, 1 /* ACTIVE */, out col);
            uint n; col.GetCount(out n);
            string defId = DefaultId();
            IMMDevice best = null;
            for (uint i = 0; i < n; i++)
            {
                IMMDevice d; col.Item(i, out d);
                string nm = FriendlyName(d);
                if (nm.IndexOf(S.DeviceMatch, StringComparison.OrdinalIgnoreCase) < 0) { Marshal.ReleaseComObject(d); continue; }
                string did; d.GetId(out did);
                bool better = best == null || did == defId; // prefer the default if several match
                if (better)
                {
                    if (best != null) Marshal.ReleaseComObject(best);
                    best = d; id = did; name = nm;
                }
                else Marshal.ReleaseComObject(d);
            }
            Marshal.ReleaseComObject(col);
            return best;
        }

        // Re-resolve the managed device (rescans once a second); returns true if it changed.
        bool RefreshDevice()
        {
            IsDefault = deviceId != null && deviceId == DefaultId();
            if ((DateTime.Now - lastScan).TotalMilliseconds < 1000) return false;
            lastScan = DateTime.Now;

            string id, name;
            IMMDevice d = FindMatchingDevice(out id, out name);
            if (id == deviceId) { if (d != null) Marshal.ReleaseComObject(d); return false; }

            if (deviceId != null) Log.Write("Device gone or changed: " + DeviceName);
            Detach();
            if (d == null) return true; // nothing to manage: idle until it's plugged in

            deviceId = id; device = d; DeviceName = name;
            IsDefault = id == DefaultId();
            Log.Write("Managing: " + name + (IsDefault ? " (default output)" : " (not default output)"));

            object o;
            Guid iidEp = typeof(IAudioEndpointVolume).GUID;
            d.Activate(ref iidEp, 23, IntPtr.Zero, out o); endpoint = (IAudioEndpointVolume)o;
            Guid iidSm = typeof(IAudioSessionManager2).GUID;
            d.Activate(ref iidSm, 23, IntPtr.Zero, out o); sessions = (IAudioSessionManager2)o;

            float hw; endpoint.GetMasterVolumeLevelScalar(out hw);
            if (S.Master < 0) S.Master = hw;     // first run: start where Windows was (quiet = safe)
            SetHardwareUnity();
            appliedGain = -1f;
            return true;
        }

        void Detach()
        {
            if (endpoint != null)
            {
                // Leave the device behaving like plain Windows again.
                RestoreSessions();
                try { Guid c = Ctx; endpoint.SetMasterVolumeLevelScalar(Clamp01(S.Master), ref c); } catch { }
            }
            endpoint = null; sessions = null; device = null; deviceId = null; DeviceName = "";
            lastSet.Clear(); appliedGain = -1f; IsDefault = false;
        }

        static string FriendlyName(IMMDevice d)
        {
            try
            {
                IPropertyStore ps; d.OpenPropertyStore(0, out ps);
                PropVariant pv; var key = FriendlyNameKey;
                ps.GetValue(ref key, out pv);
                string name = pv.vt == 31 ? Marshal.PtrToStringUni(pv.p) : "";
                Native.PropVariantClear(ref pv);
                return name ?? "";
            }
            catch { return ""; }
        }

        void SetHardwareUnity()
        {
            try { Guid c = Ctx; endpoint.SetMasterVolumeLevelScalar(1f, ref c); lastSeenHw = 1f; } catch { }
        }

        // Called on a timer. Returns true if the master level changed from outside (Windows slider).
        public bool Tick()
        {
            bool changedOutside = false;
            try
            {
                if (RefreshDevice()) changedOutside = true;
                if (!Active) return changedOutside;

                // Someone moved the Windows slider: adopt its position as our master,
                // then put the hardware back to 0 dB once they stop moving it.
                float hw; endpoint.GetMasterVolumeLevelScalar(out hw);
                if (hw < 0.999f)
                {
                    if (Math.Abs(hw - lastSeenHw) > 0.0005f)
                    {
                        lastSeenHw = hw; hwChangedAt = DateTime.Now;
                        S.Master = hw; MarkDirty(); changedOutside = true;
                    }
                    else if ((DateTime.Now - hwChangedAt).TotalMilliseconds > 900) SetHardwareUnity();
                }
                else lastSeenHw = hw;

                ApplySessions();
            }
            catch (Exception ex)
            {
                // Usually the device was unplugged mid-call; the next scan picks it up again.
                Log.Write("Tick error (" + DeviceName + "): " + ex.GetType().Name + ": " + ex.Message);
                Detach(); lastScan = DateTime.MinValue;
            }

            if (dirty && (DateTime.Now - dirtyAt).TotalSeconds > 2) { S.Save(); dirty = false; }
            return changedOutside;
        }

        public void SetMaster(float m)
        {
            S.Master = Clamp01(m); MarkDirty();
            if (Active) { try { ApplySessions(); } catch { } }
        }

        void MarkDirty() { if (!dirty) dirtyAt = DateTime.Now; dirty = true; }

        void ApplySessions()
        {
            float gain = GainFor(S.Master, S.RangeDb);
            IAudioSessionEnumerator e; sessions.GetSessionEnumerator(out e);
            int n; e.GetCount(out n);
            var seen = new HashSet<string>();
            for (int i = 0; i < n; i++)
            {
                IAudioSessionControl2 ctl = null;
                try
                {
                    e.GetSession(i, out ctl);
                    int state; ctl.GetState(out state);
                    if (state == 2) continue; // expired
                    string key, inst;
                    ctl.GetSessionIdentifier(out key); ctl.GetSessionInstanceIdentifier(out inst);
                    key = StripDevice(key);
                    seen.Add(inst);
                    var vol = (ISimpleAudioVolume)ctl;
                    float v; vol.GetMasterVolume(out v);

                    float last; float pref;
                    if (lastSet.TryGetValue(inst, out last))
                    {
                        // The app slider was moved in the Volume Mixer: treat it as a new per-app level.
                        // Relative threshold: at low master levels a real mixer move is a tiny absolute change.
                        if (Math.Abs(v - last) > Math.Max(1e-5f, last * 0.01f) && appliedGain > 1e-5f)
                        { S.Prefs[key] = Clamp01(v / appliedGain); MarkDirty(); }
                    }
                    else if (!S.Prefs.ContainsKey(key)) { S.Prefs[key] = v; MarkDirty(); }

                    pref = S.Prefs[key];
                    float target = pref * gain;
                    if (Math.Abs(v - target) > target * 0.001f + 1e-7f) { Guid c = Ctx; vol.SetMasterVolume(target, ref c); }
                    lastSet[inst] = target;
                }
                catch { }
                finally { if (ctl != null) Marshal.ReleaseComObject(ctl); }
            }
            Marshal.ReleaseComObject(e);
            appliedGain = gain;
            if (lastSet.Count > seen.Count)
                foreach (var k in new List<string>(lastSet.Keys)) if (!seen.Contains(k)) lastSet.Remove(k);
        }

        void RestoreSessions()
        {
            if (sessions == null) return;
            try
            {
                IAudioSessionEnumerator e; sessions.GetSessionEnumerator(out e);
                int n; e.GetCount(out n);
                for (int i = 0; i < n; i++)
                {
                    IAudioSessionControl2 ctl = null;
                    try
                    {
                        e.GetSession(i, out ctl);
                        string key; ctl.GetSessionIdentifier(out key); key = StripDevice(key);
                        float pref;
                        if (S.Prefs.TryGetValue(key, out pref)) { Guid c = Ctx; ((ISimpleAudioVolume)ctl).SetMasterVolume(pref, ref c); }
                    }
                    catch { }
                    finally { if (ctl != null) Marshal.ReleaseComObject(ctl); }
                }
            }
            catch { }
        }

        // Session identifiers start with the endpoint id; keep only the app part so prefs survive device changes.
        static string StripDevice(string id)
        {
            int bar = id.IndexOf('|');
            return bar >= 0 ? id.Substring(bar + 1) : id;
        }

        public void Shutdown() { Detach(); S.Save(); }

        // Make whatever is currently the default output the managed device.
        public bool UseCurrentDevice()
        {
            IMMDevice d;
            if (enumerator.GetDefaultAudioEndpoint(0, 0, out d) != 0 || d == null) return false;
            string name = FriendlyName(d);
            if (name.Length == 0) return false;
            S.DeviceMatch = name;
            Log.Write("Device match set to: " + name);
            Detach(); lastScan = DateTime.MinValue;
            S.Save();
            Tick();
            return true;
        }

        static float Clamp01(float f) { return f < 0 ? 0 : (f > 1 ? 1 : f); }
    }

    // ---------------------------------------------------------------- UI
    class Osd : Form
    {
        float level; string text = "";
        readonly float s;
        int Px(float v) { return (int)Math.Round(v * s); }
        readonly System.Windows.Forms.Timer hide = new System.Windows.Forms.Timer { Interval = 1400 };

        public Osd()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual;
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            Size = new Size(Px(260), Px(56));
            BackColor = Color.FromArgb(32, 32, 32); Opacity = 0.94; DoubleBuffered = true;
            hide.Tick += delegate { hide.Stop(); Hide(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x80 | 0x20; return cp; } // noactivate, toolwindow, transparent
        }

        public void Flash(float master, double db)
        {
            level = master;
            text = master <= 0.0005f ? "Muted" : string.Format("{0:0}%   {1:0.0} dB", master * 100, db);
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Bottom - Height - Px(60));
            if (!Visible) Show();
            Invalidate(); hide.Stop(); hide.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var f = new Font("Segoe UI", 10f)) using (var b = new SolidBrush(Color.White))
                g.DrawString("UMC  " + text, f, b, Px(14), Px(8));
            var track = new Rectangle(Px(14), Px(36), Width - Px(28), Px(6));
            using (var b = new SolidBrush(Color.FromArgb(80, 80, 80))) g.FillRectangle(b, track);
            using (var b = new SolidBrush(Color.FromArgb(76, 194, 255)))
                g.FillRectangle(b, new Rectangle(track.X, track.Y, (int)(track.Width * level), track.Height));
        }
    }

    // Dark, custom-drawn popup: level text, device line, and a slider (drag, click, wheel, arrow keys).
    class SliderPopup : Form
    {
        public event Action<float> Changed;
        float level; string line1 = "", line2 = "";
        readonly float s; // DPI scale
        bool dragging;

        public SliderPopup()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; KeyPreview = true;
            StartPosition = FormStartPosition.Manual; DoubleBuffered = true;
            BackColor = Color.FromArgb(32, 32, 32);
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            ClientSize = new Size(Px(340), Px(104));
            Deactivate += delegate { dragging = false; Hide(); };
        }

        int Px(float v) { return (int)Math.Round(v * s); }

        public void SetState(float lvl, string l1, string l2)
        {
            level = Math.Max(0, Math.Min(1, lvl)); line1 = l1; line2 = l2; Invalidate();
        }

        Rectangle Track { get { return new Rectangle(Px(16), Px(72), ClientSize.Width - Px(32), Px(6)); } }

        void SetFromX(int x)
        {
            var t = Track;
            float v = (float)(x - t.Left) / t.Width;
            v = (float)Math.Round(Math.Max(0, Math.Min(1, v)) * 100) / 100f;
            Fire(v);
        }

        void Fire(float v)
        {
            v = Math.Max(0, Math.Min(1, v));
            level = v; Invalidate();
            var h = Changed; if (h != null) h(v);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && e.Y > Px(56)) { dragging = true; Capture = true; SetFromX(e.X); }
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (dragging) SetFromX(e.X); }
        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; Capture = false; }
        protected override void OnMouseWheel(MouseEventArgs e) { Fire((float)Math.Round(level * 100 + (e.Delta > 0 ? 2 : -2)) / 100f); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Hide();
            else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up) Fire((float)Math.Round(level * 100 + 1) / 100f);
            else if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down) Fire((float)Math.Round(level * 100 - 1) / 100f);
            else if (e.KeyCode == Keys.PageUp) Fire((float)Math.Round(level * 100 + 10) / 100f);
            else if (e.KeyCode == Keys.PageDown) Fire((float)Math.Round(level * 100 - 10) / 100f);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var pen = new Pen(Color.FromArgb(70, 70, 70))) g.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            // Fonts are in points, so they scale with DPI by themselves.
            using (var big = new Font("Segoe UI Semibold", 14f)) using (var white = new SolidBrush(Color.White))
                g.DrawString(line1, big, white, Px(14), Px(8));
            using (var small = new Font("Segoe UI", 9f)) using (var grey = new SolidBrush(Color.FromArgb(190, 190, 190)))
            {
                var fmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                g.DrawString(line2, small, grey, new RectangleF(Px(15), Px(40), ClientSize.Width - Px(30), Px(20)), fmt);
            }
            var t = Track;
            using (var b = new SolidBrush(Color.FromArgb(80, 80, 80))) g.FillRectangle(b, t);
            int fill = (int)(t.Width * level);
            using (var b = new SolidBrush(Color.FromArgb(76, 194, 255)))
            {
                g.FillRectangle(b, new Rectangle(t.X, t.Y, fill, t.Height));
                int r = Px(8);
                g.FillEllipse(b, t.X + fill - r, t.Y + t.Height / 2 - r, 2 * r, 2 * r);
            }
        }

        public void ShowNear(Point p)
        {
            var wa = Screen.FromPoint(p).WorkingArea;
            int x = Math.Min(Math.Max(wa.Left, p.X - Width / 2), wa.Right - Width);
            int y = Math.Min(p.Y - Height - 8, wa.Bottom - Height);
            Location = new Point(x, Math.Max(wa.Top, y));
            Show(); Activate();
        }
    }

    class App : ApplicationContext
    {
        readonly Engine engine;
        readonly NotifyIcon tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 250 };
        readonly Osd osd = new Osd();
        readonly SliderPopup popup = new SliderPopup();
        readonly ToolStripMenuItem startupItem;
        readonly Native.LowLevelKeyboardProc hookProc;
        IntPtr hook = IntPtr.Zero;
        readonly EventWaitHandle exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ExitEventName);

        public App()
        {
            engine = new Engine(State.Load());

            tray.Icon = MakeIcon(); tray.Visible = true; tray.Text = "UmcVolume";
            var menu = new ContextMenuStrip();
            var managingItem = new ToolStripMenuItem("") { Enabled = false };
            menu.Items.Add(managingItem);
            menu.Items.Add("Use current output device", null, delegate { engine.UseCurrentDevice(); UpdateLabels(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Opening += delegate
            {
                managingItem.Text = engine.Active
                    ? "Managing: " + engine.DeviceName + (engine.IsDefault ? "" : " (not default)")
                    : "Waiting for a \"" + engine.S.DeviceMatch + "\" device to connect";
            };
            menu.Items.Add("Volume slider...", null, delegate { ShowPopup(); });
            menu.Items.Add("Open settings file", null, delegate { engine.S.Save(); Process.Start("notepad.exe", "\"" + State.FilePath + "\""); });
            startupItem = new ToolStripMenuItem("Start with Windows", null, delegate { ToggleStartup(); });
            // 1.0/1.1 used the Run key, which Windows sometimes skips at sign-in: move to the task.
            if (Startup.HasLegacyRunEntry()) Startup.Enable(Application.ExecutablePath);
            startupItem.Checked = Startup.IsEnabled();
            menu.Items.Add(startupItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { ExitThread(); });
            tray.ContextMenuStrip = menu;
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowPopup(); };

            popup.Changed += m => { engine.SetMaster(m); UpdateLabels(); };

            hookProc = HookCallback;
            using (var p = Process.GetCurrentProcess()) using (var m = p.MainModule)
                hook = Native.SetWindowsHookEx(13, hookProc, Native.GetModuleHandle(m.ModuleName), 0);

            timer.Tick += delegate
            {
                if (exitSignal.WaitOne(0)) { ExitThread(); return; } // "UmcVolume.exe --exit" (installer/uninstaller)
                if (engine.Tick()) { UpdateLabels(); if (!popup.Visible && engine.Active) osd.Flash(engine.S.Master, engine.DbNow); }
                UpdateTrayText();
            };
            engine.Tick(); UpdateLabels();
            timer.Start();
        }

        // Swallow the keyboard volume keys while the UMC is the default output and step our master instead.
        IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && engine.Active && engine.IsDefault)
            {
                int vk = Marshal.ReadInt32(lParam);
                if (vk == 0xAF || vk == 0xAE) // VK_VOLUME_UP / VK_VOLUME_DOWN
                {
                    int msg = wParam.ToInt32();
                    if (msg == 0x100 || msg == 0x104) // WM_KEYDOWN / WM_SYSKEYDOWN
                    {
                        // An exception escaping a native callback would kill the process outright.
                        try
                        {
                            float step = engine.S.Step * (vk == 0xAF ? 1 : -1);
                            float m = (float)Math.Round((engine.S.Master + step) / engine.S.Step) * engine.S.Step;
                            engine.SetMaster(m);
                            UpdateLabels(); osd.Flash(engine.S.Master, engine.DbNow);
                        }
                        catch (Exception ex) { Log.Write("Key error: " + ex.Message); }
                    }
                    return (IntPtr)1;
                }
            }
            return Native.CallNextHookEx(hook, nCode, wParam, lParam);
        }

        void ShowPopup()
        {
            UpdateLabels();
            popup.ShowNear(Cursor.Position);
        }

        void UpdateLabels()
        {
            string l1, l2;
            if (!engine.Active) { l1 = "Waiting"; l2 = "No '" + engine.S.DeviceMatch + "' device connected"; }
            else
            {
                l1 = engine.S.Master <= 0.0005f ? "Muted" : string.Format("{0:0}%     {1:0.0} dB", engine.S.Master * 100, engine.DbNow);
                l2 = engine.DeviceName;
            }
            popup.SetState(engine.S.Master, l1, l2);
            UpdateTrayText();
        }

        void UpdateTrayText()
        {
            string t = engine.Active ? string.Format("UMC volume {0:0}%", engine.S.Master * 100) : "UmcVolume (idle)";
            if (tray.Text != t) tray.Text = t;
        }

        void ToggleStartup()
        {
            if (Startup.IsEnabled()) Startup.Disable(); else Startup.Enable(Application.ExecutablePath);
            startupItem.Checked = Startup.IsEnabled();
        }

        static Icon MakeIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Color.Transparent);
                    using (var b = new SolidBrush(Color.FromArgb(76, 194, 255)))
                        g.FillPolygon(b, new[] { new Point(3, 12), new Point(10, 12), new Point(18, 4), new Point(18, 28), new Point(10, 20), new Point(3, 20) });
                    using (var p = new Pen(Color.White, 2.5f))
                    { g.DrawArc(p, 14, 9, 10, 14, -50, 100); g.DrawArc(p, 14, 4, 16, 24, -50, 100); }
                }
                IntPtr h = bmp.GetHicon();
                var icon = (Icon)Icon.FromHandle(h).Clone();
                Native.DestroyIcon(h);
                return icon;
            }
        }

        protected override void ExitThreadCore()
        {
            Log.Write("Exiting (Exit menu, --exit, or Windows shutting down)");
            timer.Stop();
            if (hook != IntPtr.Zero) Native.UnhookWindowsHookEx(hook);
            engine.Shutdown();
            tray.Visible = false; tray.Dispose();
            base.ExitThreadCore();
        }
    }

    static class Program
    {
        public const string ExitEventName = "UmcVolume.Exit";
        const string MutexName = "UmcVolume.SingleInstance";

        [STAThread]
        static void Main(string[] args)
        {
            // Installer/uninstaller hooks for the sign-in task.
            if (Array.Exists(args, a => a.Equals("--enable-startup", StringComparison.OrdinalIgnoreCase)))
            { Environment.ExitCode = Startup.Enable(Application.ExecutablePath) ? 0 : 1; return; }
            if (Array.Exists(args, a => a.Equals("--disable-startup", StringComparison.OrdinalIgnoreCase)))
            { Startup.Disable(); return; }

            if (Array.Exists(args, a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase)))
            {
                // Ask a running copy to close cleanly (restores app volumes), and wait until it has.
                EventWaitHandle ev;
                if (!EventWaitHandle.TryOpenExisting(ExitEventName, out ev)) return;
                using (ev) ev.Set();
                using (var m = new Mutex(false, MutexName))
                {
                    try { if (m.WaitOne(8000)) m.ReleaseMutex(); }
                    catch (AbandonedMutexException) { }
                }
                return;
            }

            bool created;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                if (!created) return;
                try { Native.SetProcessDPIAware(); } catch { } // sharp text instead of bitmap-stretched
                Log.Write("Started v" + typeof(Program).Assembly.GetName().Version + " from " + Application.ExecutablePath);
                // Never die silently: log anything unexpected and keep running where possible.
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) => Log.Write("UI error: " + e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("FATAL: " + e.ExceptionObject);
                SystemEvents.SessionEnding += (s, e) => Log.Write("Windows session ending (" + e.Reason + ")");
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new App());
                mutex.ReleaseMutex();
            }
        }
    }
}
