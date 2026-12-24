// 모니터별 칸 넘기기 — 맥 «디스플레이마다 별도 Space» 흉내 (C# 버전)
//
// - 세 손가락을 좌우로 밀면 마우스가 있는 모니터의 화면이 손가락을 1:1로 따라 움직인다
// - 손을 떼면: 충분히 밀었거나 빠르게 튕겼으면 다음 칸으로, 아니면 제자리로 돌아간다
// - 칸 = [바탕화면(최대화 안 한 창 묶음)] + [최대화·꽉 찬 창 하나하나]
// - 화면은 DWM 썸네일(실시간 창 화면)로 그린다 → 캡처 사진이 아니라서 끊기지 않는다
// - 세 손가락 위로 = 작업 보기(Win+Tab)
// - 윈도우 자체 세 손가락 밀기는 꺼 둬야 한다 (레지스트리 ThreeFingerSlideEnabled=0)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MonitorSpaces
{
    static class Cfg
    {
        /// <summary>넘기는 방향. true = 손가락을 따라 화면이 움직임(맥 기본), false = 오른쪽으로 밀면 오른쪽 화면. 트레이 메뉴에서 바꾼다</summary>
        public static bool Natural { get; private set; } = true;
        static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitorSpaces", "settings.ini");

        /// <summary>저장해 둔 방향을 읽는다. 파일이 없거나 못 읽으면 맥 기본</summary>
        public static void Load()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return;
                foreach (var line in File.ReadAllLines(SettingsPath))
                {
                    var kv = line.Split('=', 2);
                    if (kv.Length == 2 && kv[0].Trim() == "Natural" && bool.TryParse(kv[1].Trim(), out var v)) Natural = v;
                }
            }
            catch (Exception e) { Log.W("설정을 못 읽음 — " + e.Message); }
        }

        /// <summary>방향을 바로 바꾸고 파일에 저장한다</summary>
        public static void SetNatural(bool v)
        {
            Natural = v;
            try { Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)); File.WriteAllText(SettingsPath, "Natural=" + (v ? "true" : "false") + Environment.NewLine); }
            catch (Exception e) { Log.W("설정을 못 저장함 (이번에 켜 둔 동안만 적용) — " + e.Message); }
        }

        public const double PadPerScreen = 0.25;  // 맥 실측: 손가락이 트랙패드 폭의 16% 갈 때 화면 65~70% → 약 4배 // 트랙패드 가로폭의 몇 배를 밀면 화면 한 장만큼 움직일지
        public const double StartRatio = 0.008;   // 이만큼 움직여야 «가로 밀기» 시작으로 본다
        public const double MissionPad = 0.35;   // 트랙패드 세로폭의 이 비율을 올리면 다 펼쳐진다
        public const int AnimMs = 280;           // 손 뗀 뒤 마무리 최대 시간
        public const double Follow = 1.0;        // 1 = 손가락 위치를 그 프레임에 바로 반영 (지연 없음)
        public static int Gap(int screenW) => (int)(screenW * 0.037); // 맥 실측: 두 칸 사이 검은 틈 = 화면 폭의 3.7%
        public const double CommitPad = 0.10;     // 맥 실측: 손가락이 트랙패드 폭의 10% 넘게 갔으면 넘김
        public const double CommitPadSpeed = 0.8; // 맥 실측: 놓을 때 손가락 속도가 초당 트랙패드 폭의 0.8배 넘으면 넘김
        public const double SettleTau = 95;       // 맥 실측: 손 뗀 뒤 남은 거리가 시간상수 95ms로 지수 감속 (65ms마다 절반)
        public const double RubberMax = 0.04;     // 맥 실측: 끝 칸에서는 화면 폭의 4%까지만 끌려온다
        public const double LagMs = 12;          // 입력 박자 차이를 메우려고 12ms 전 위치를 그린다 (화면 한 장보다 짧다)               // 넘길 때 두 칸 사이 검은 틈 (px)
    }

    static class Log
    {
        static readonly string Path = System.IO.Path.Combine(AppContext.BaseDirectory, "monitor_spaces.log");
        public static void W(string s)
        {
            try { File.AppendAllText(Path, DateTime.Now.ToString("HH:mm:ss.fff ") + s + Environment.NewLine, Encoding.UTF8); } catch { }
        }
    }

    // ------------------------------------------------------------------ 트레이 아이콘
    /// <summary>작업표시줄 알림 영역 아이콘 — 오른쪽 클릭: 넘기는 방향 고르기, 종료</summary>
    class Tray : IDisposable
    {
        readonly NotifyIcon icon;
        public readonly ToolStripMenuItem Follow = new("손가락을 따라 화면이 움직이기 (맥 기본)");
        public readonly ToolStripMenuItem Reverse = new("오른쪽으로 밀면 오른쪽 화면");
        public readonly ToolStripMenuItem Quit = new("종료");

        public Tray()
        {
            Follow.Click += (s, e) => Pick(true);
            Reverse.Click += (s, e) => Pick(false);
            Quit.Click += (s, e) => Application.Exit();   // ApplicationExit 에서 비켜 둔 창을 제자리로 돌린다
            var menu = new ContextMenuStrip();
            menu.Items.AddRange(new ToolStripItem[] { Follow, Reverse, new ToolStripSeparator(), Quit });
            Mark();
            icon = new NotifyIcon { Icon = MakeIcon(), Text = "MonitorSpaces", ContextMenuStrip = menu, Visible = true };
        }

        void Pick(bool natural)
        {
            Cfg.SetNatural(natural); Mark();
            Log.W("넘기는 방향 — " + (natural ? Follow.Text : Reverse.Text));
        }
        void Mark() { Follow.Checked = Cfg.Natural; Reverse.Checked = !Cfg.Natural; }

        /// <summary>나란한 칸 두 개 그림 (앞 칸은 파랑)</summary>
        static System.Drawing.Icon MakeIcon()
        {
            using var b = new System.Drawing.Bitmap(32, 32);
            using (var g = System.Drawing.Graphics.FromImage(b))
            {
                g.FillRectangle(System.Drawing.Brushes.White, 1, 5, 30, 22);
                using var blue = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(10, 132, 255));
                using var gray = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(120, 120, 128));
                g.FillRectangle(blue, 3, 7, 16, 18);
                g.FillRectangle(gray, 21, 7, 8, 18);
            }
            return System.Drawing.Icon.FromHandle(b.GetHicon());
        }

        public void Dispose() { icon.Visible = false; icon.Dispose(); }   // 안 지우면 끈 뒤에도 아이콘이 남아 보인다
    }

    // ------------------------------------------------------------------ Win32
    static class N
    {
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; public int W => R - L; public int H => B - T; }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }
        [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTHEADER { public uint dwType, dwSize; public IntPtr hDevice, wParam; }
        [StructLayout(LayoutKind.Sequential)]
        public struct DWM_THUMBNAIL_PROPERTIES
        {
            public uint dwFlags; public RECT rcDestination, rcSource; public byte opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
        }
        public delegate bool EnumProc(IntPtr h, IntPtr l);

        [DllImport("user32")] public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, uint size);
        [DllImport("user32")] public static extern uint GetRawInputData(IntPtr h, uint cmd, IntPtr data, ref uint size, uint hdr);
        [DllImport("user32", EntryPoint = "GetRawInputDeviceInfoW")] public static extern uint GetRawInputDeviceInfo(IntPtr dev, uint cmd, IntPtr data, ref uint size);
        [DllImport("user32")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
        public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr h, int obj, int child, uint thread, uint time);
        [DllImport("user32")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc p, uint pid, uint tid, uint flags);
        [DllImport("user32")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32")] public static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr after, string c, string t);
        [DllImport("user32")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint f);
        [DllImport("user32")] public static extern IntPtr MonitorFromPoint(POINT p, uint f);
        [DllImport("user32")] public static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
        [DllImport("user32")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32")] public static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32")] public static extern void SwitchToThisWindow(IntPtr h, bool alt);
        [DllImport("user32")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("user32")] public static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
        [DllImport("user32", EntryPoint = "GetWindowThreadProcessId")] public static extern uint GetWindowThreadProcessIdPid(IntPtr h, out uint pid);
        [DllImport("user32")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("kernel32")] public static extern uint GetCurrentThreadId();
        [DllImport("user32")] public static extern IntPtr GetThreadDpiAwarenessContext();
        [DllImport("user32")] public static extern int GetAwarenessFromDpiAwarenessContext(IntPtr ctx);
        [DllImport("dwmapi")] public static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi")] public static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi")] public static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES p);
        [DllImport("dwmapi")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);
        [DllImport("dwmapi")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT v, int size);
        [DllImport("dwmapi")] public static extern int DwmFlush();
        [DllImport("dwmapi")] public static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);
        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
        [DllImport("user32")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pt, ref SIZE sz, IntPtr src, ref POINT spt, int key, ref BLENDFUNCTION bl, int flags);
        [DllImport("user32")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32")] public static extern bool DeleteObject(IntPtr o);

        [DllImport("hid")] public static extern int HidP_GetCaps(IntPtr pp, byte[] caps);
        [DllImport("hid")] public static extern int HidP_GetValueCaps(int type, byte[] caps, ref ushort len, IntPtr pp);
        [DllImport("hid")] public static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint v, IntPtr pp, byte[] rep, uint len);
        [DllImport("hid")] public static extern int HidP_GetUsages(int type, ushort page, ushort link, ushort[] list, ref uint len, IntPtr pp, byte[] rep, uint len2);

        public const int HIDP_OK = 0x00110000;

        public static RECT MonRect(IntPtr mon)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(mon, ref mi);
            return mi.rcMonitor;
        }
        public static RECT WorkRect(IntPtr mon)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(mon, ref mi);
            return mi.rcWork;
        }
        public static string Title(IntPtr h)
        {
            var sb = new StringBuilder(200); GetWindowText(h, sb, 200); return sb.ToString();
        }
        public static string Class(IntPtr h)
        {
            var sb = new StringBuilder(256); GetClassName(h, sb, 256); return sb.ToString();
        }
    }

    // ------------------------------------------------------------------ 트랙패드
    class Pad
    {
        public IntPtr PP;
        public readonly List<ushort> Fingers = new();
        public ushort CountLink; public bool Ok; public int Width = 1, Height = 1;

        public Pad(IntPtr dev)
        {
            uint size = 0;
            N.GetRawInputDeviceInfo(dev, 0x20000005, IntPtr.Zero, ref size);
            PP = Marshal.AllocHGlobal((int)size);
            N.GetRawInputDeviceInfo(dev, 0x20000005, PP, ref size);
            var caps = new byte[64];
            N.HidP_GetCaps(PP, caps);
            ushort n = BitConverter.ToUInt16(caps, 48); // NumberInputValueCaps
            var vb = new byte[72 * Math.Max((int)n, 1)];
            N.HidP_GetValueCaps(0, vb, ref n, PP);
            bool haveCount = false;
            for (int i = 0; i < n; i++)
            {
                int o = i * 72;
                ushort page = BitConverter.ToUInt16(vb, o), link = BitConverter.ToUInt16(vb, o + 6);
                bool isRange = vb[o + 12] != 0;
                int lmin = BitConverter.ToInt32(vb, o + 40), lmax = BitConverter.ToInt32(vb, o + 44);
                ushort usage = BitConverter.ToUInt16(vb, o + 56);
                if (isRange) continue;
                if (page == 1 && usage == 0x30) { if (!Fingers.Contains(link)) Fingers.Add(link); Width = Math.Max(1, lmax - lmin); }
                else if (page == 1 && usage == 0x31) Height = Math.Max(1, lmax - lmin);
                else if (page == 0x0D && usage == 0x54) { CountLink = link; haveCount = true; }
            }
            Fingers.Sort();
            Ok = Fingers.Count > 0 && haveCount;
        }

        uint? Val(ushort page, ushort link, ushort usage, byte[] rep)
            => N.HidP_GetUsageValue(0, page, link, usage, out uint v, PP, rep, (uint)rep.Length) == N.HIDP_OK ? v : null;

        bool Tip(ushort link, byte[] rep)
        {
            var list = new ushort[16]; uint len = 16;
            return N.HidP_GetUsages(0, 0x0D, link, list, ref len, PP, rep, (uint)rep.Length) == N.HIDP_OK
                   && list.Take((int)len).Contains((ushort)0x42);
        }

        /// <returns>count(이 프레임 손가락 수, 0이면 이어지는 리포트), 닿아 있는 손가락 (id, x, y)</returns>
        public (int count, List<(uint id, int x, int y)> pts) Parse(byte[] rep)
        {
            int cnt = (int)(Val(0x0D, CountLink, 0x54, rep) ?? 0);
            var pts = new List<(uint, int, int)>();
            foreach (var link in Fingers)
            {
                if (!Tip(link, rep)) continue;
                var x = Val(1, link, 0x30, rep); var y = Val(1, link, 0x31, rep);
                var id = Val(0x0D, link, 0x51, rep) ?? link;
                if (x != null) pts.Add((id, (int)x, (int)(y ?? 0)));
            }
            return (cnt, pts);
        }
    }

    // ------------------------------------------------------------------ 창·칸
    class Space
    {
        public IntPtr Full;                 // 전체 화면 칸이면 그 창
        public List<IntPtr> Desk;           // 바탕화면 칸이면 그 창들 (z 위→아래)
        public bool IsDesk => Desk != null;
        public string Name => IsDesk ? $"바탕화면 ({Desk.Count}개)" : N.Title(Full);
        public object Key => IsDesk ? "DESK" : Full;
    }

    static class Windows
    {
        static readonly HashSet<string> Skip = new() { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
            "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "MonitorSpacesOverlay" };
        static readonly Dictionary<IntPtr, List<IntPtr>> order = new();
        public static readonly Dictionary<IntPtr, object> Current = new();

        public static bool IsApp(IntPtr h)
        {
            if (!N.IsWindowVisible(h) || N.IsIconic(h) || N.GetWindow(h, 4) != IntPtr.Zero) return false;
            long ex = (long)N.GetWindowLongPtr(h, -20);
            if ((ex & 0x80) != 0 || (ex & 0x08000000) != 0 || (ex & 0x8) != 0) return false; // TOOL / NOACTIVATE / TOPMOST
            if (N.GetWindowTextLength(h) == 0) return false;
            N.DwmGetWindowAttribute(h, 14, out int cloaked, 4);
            if (cloaked != 0) return false;
            return !Skip.Contains(N.Class(h));
        }

        public static List<IntPtr> OnMonitor(IntPtr mon)
        {
            var res = new List<IntPtr>();
            N.EnumWindows((h, l) =>
            {
                if (IsApp(h) && !IsOffscreen(h) && N.MonitorFromWindow(h, 2) == mon) res.Add(h); // 화면 밖에 비켜 둔 창은 빼야 옆 모니터에 섞이지 않는다
                return true;
            }, IntPtr.Zero);
            return res; // z 위→아래
        }

        public static bool IsOffscreen(IntPtr h) => ParkedMonitor(h) != IntPtr.Zero ||
            (N.GetWindowRect(h, out var r) && (r.L >= FarX - 1000 || r.R <= SystemInformation.VirtualScreen.Left - 1000));

        public static bool IsFull(IntPtr h, IntPtr mon)
        {
            if (N.IsZoomed(h)) return true;
            var m = N.WorkRect(mon);
            N.GetWindowRect(h, out var r);
            long iw = Math.Max(0, Math.Min(r.R, m.R) - Math.Max(r.L, m.L));
            long ih = Math.Max(0, Math.Min(r.B, m.B) - Math.Max(r.T, m.T));
            return iw * ih >= 0.9 * m.W * m.H;
        }

        /// <summary>이 모니터의 칸 목록과 지금 칸 번호</summary>
        // 모니터마다: 칸 순서(최대화한 순서, 절대 다시 정렬하지 않음) / 데스크탑 칸에 가느라 우리가 최소화해 둔 창
        // 데스크탑 칸에 가 있는 동안 전체 화면 창은 «화면 밖»으로 비켜 둔다 (최소화하면 실시간 썸네일이 안 나와서)
        static readonly Dictionary<IntPtr, Dictionary<IntPtr, N.RECT>> parked = new(); // 모니터 → (창 → 원래 자리)
        public static readonly int FarX = SystemInformation.VirtualScreen.Right + 3000;
        const uint MoveOnly = 0x1 | 0x4 | 0x10; // NOSIZE | NOZORDER | NOACTIVATE

        static readonly Dictionary<IntPtr, N.RECT> parkedFrame = new();

        /// <summary>창이 «눈에 보이는» 테두리 (GetWindowRect는 보이지 않는 크기조절 테두리 8px까지 포함해서 썸네일이 살짝 커 보였다)</summary>
        public static N.RECT Frame(IntPtr h)
        {
            if (N.DwmGetWindowAttribute(h, 9, out N.RECT f, 16) == 0 && f.W > 0) return f; // DWMWA_EXTENDED_FRAME_BOUNDS
            N.GetWindowRect(h, out var r); return r;
        }

        /// <summary>썸네일을 그릴 자리 = 눈에 보이는 창 테두리 (비켜 뒀으면 원래 자리, 최소화면 작업 영역)</summary>
        public static N.RECT ThumbRect(IntPtr h, IntPtr mon)
        {
            if (ParkedMonitor(h) != IntPtr.Zero && parkedFrame.TryGetValue(h, out var pf)) return pf;
            if (N.IsIconic(h)) return N.WorkRect(mon);
            return Frame(h);
        }

        /// <summary>창 사각형 (보이지 않는 테두리 포함, 비켜 뒀으면 원래 자리)</summary>
        public static N.RECT WinRect(IntPtr h)
        {
            foreach (var d in parked.Values) if (d.TryGetValue(h, out var r0)) return r0;
            N.GetWindowRect(h, out var r); return r;
        }

        /// <summary>썸네일 원본에서 «눈에 보이는 부분»만 잘라 1:1로 그리게 하는 원본 사각형.
        /// DWM은 창에 따라 원본을 보이는 테두리로 주기도, 보이지 않는 8px 테두리까지 주기도 한다(화면 밖에 비켜 둔 창 등) —
        /// 그대로 두면 옆 칸이 살짝 작게 그려졌다가 실제 창으로 바뀌며 «커지는» 느낌이 났다</summary>
        public static N.RECT? SourceFor(IntPtr thumb, IntPtr h, IntPtr mon)
        {
            if (N.DwmQueryThumbnailSourceSize(thumb, out var ss) != 0) return null;
            var f = ThumbRect(h, mon); var wr = WinRect(h);
            if (ss.cx == f.W && ss.cy == f.H) return null;
            if (ss.cx == wr.W && ss.cy == wr.H)
                return new N.RECT { L = f.L - wr.L, T = f.T - wr.T, R = f.L - wr.L + f.W, B = f.T - wr.T + f.H };
            Log.W($"  [크기 안 맞음] {N.Title(h)} 원본 {ss.cx}x{ss.cy} / 보이는 {f.W}x{f.H} / 창 {wr.W}x{wr.H}");
            return null;
        }

        static Dictionary<IntPtr, N.RECT> Parked(IntPtr mon) => parked.TryGetValue(mon, out var d) ? d : parked[mon] = new();
        static void Park(IntPtr h, IntPtr mon)
        {
            N.GetWindowRect(h, out var r); Parked(mon)[h] = r; parkedFrame[h] = Frame(h);
            var vs = SystemInformation.VirtualScreen; var m = N.MonRect(mon);
            int x = (m.L <= vs.Left) ? vs.Left - 3000 - r.W : FarX;   // 왼쪽 끝 모니터 창은 왼쪽 바깥으로 → 가장 가까운 모니터가 그대로라 DPI가 안 바뀐다
            N.SetWindowPos(h, IntPtr.Zero, x, r.T, 0, 0, MoveOnly);
        }
        static bool Unpark(IntPtr h)
        {
            foreach (var d in parked.Values)
                if (d.TryGetValue(h, out var r))
                {
                    if (!N.SetWindowPos(h, IntPtr.Zero, r.L, r.T, r.W, r.H, 0x4 | 0x10)) // 자리와 크기 둘 다 (NOZORDER|NOACTIVATE) { Log.W("제자리로 못 돌림 — " + N.Title(h)); return false; }
                    // 크롬·엣지 같은 앱은 화면 밖에 갔다 오면 «최대화 테두리»를 다시 계산하지 않아 위쪽에 8px 틈이 남았다 → 테두리 다시 계산시키기
                    N.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x1 | 0x2 | 0x4 | 0x10 | 0x20); // NOSIZE|NOMOVE|NOZORDER|NOACTIVATE|FRAMECHANGED
                    d.Remove(h); return true;
                }
            return false;
        }
        public static IntPtr ParkedMonitor(IntPtr h) { foreach (var kv in parked) if (kv.Value.ContainsKey(h)) return kv.Key; return IntPtr.Zero; }

        /// <summary>비켜 둔 창을 전부 제자리로 (프로그램 끝날 때·테스트 끝)</summary>
        public static int RestoreAll()
        {
            int n = 0;
            foreach (var d in parked.Values) foreach (var h in d.Keys.ToList()) { if (!N.IsWindow(h)) d.Remove(h); else if (Unpark(h)) n++; }
            return n;
        }

        /// <summary>프로그램이 강제로 꺼져서 화면 밖에 남은 창이 있으면 첫 모니터로 데려온다</summary>
        public static int RescueStranded()
        {
            int n = 0; var work = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            N.EnumWindows((h, l) =>
            {
                if (N.IsWindowVisible(h) && !N.IsIconic(h) && N.GetWindowRect(h, out var r) && (r.L >= FarX - 1000 || r.R <= SystemInformation.VirtualScreen.Left - 1000))
                { N.SetWindowPos(h, IntPtr.Zero, work.Left, Math.Clamp(r.T, work.Top, Math.Max(work.Top, work.Bottom - 200)), 0, 0, MoveOnly); n++; }
                return true;
            }, IntPtr.Zero);
            return n;
        }

        /// <summary>이 모니터의 칸 목록(데스크탑 = 늘 1번, 그 뒤로 최대화한 순서)과 지금 칸 번호</summary>
        public static (List<Space> spaces, int cur) Build(IntPtr mon)
        {
            var z = OnMonitor(mon);
            var hid = Parked(mon);
            foreach (var h in hid.Keys.ToList())                               // 닫혔거나 사용자가 화면 안으로 옮긴 창은 뺀다
                if (!N.IsWindow(h) || !N.GetWindowRect(h, out var pr) || (pr.L < FarX - 1000 && pr.R > SystemInformation.VirtualScreen.Left - 1000)) hid.Remove(h);
            var full = z.Where(h => IsFull(h, mon)).ToList();
            var desk = z.Where(h => !full.Contains(h)).ToList();
            if (!order.TryGetValue(mon, out var lst)) lst = order[mon] = new List<IntPtr>();
            foreach (var h in lst.ToList())
                if (!N.IsWindow(h) || (!hid.ContainsKey(h) && !full.Contains(h) &&
                    (z.Contains(h)                                                        // 이 모니터에 보이는데 최대화가 풀림
                     || N.IsIconic(h)                                                     // 사용자가 최소화함
                     || (N.IsWindowVisible(h) && !IsOffscreen(h) && N.MonitorFromWindow(h, 2) != mon)))) // 다른 모니터로 옮겨 감
                    // ※ 화면 밖에서 막 돌아오는 중(창 이동은 그 앱이 처리할 때까지 늦을 수 있음)인 창은 빼지 않는다
                {
                    N.GetWindowRect(h, out var rr);
                    Log.W($"  [순서에서 뺌] {N.Title(h)} 보임={N.IsWindowVisible(h)} 최소화={N.IsIconic(h)} 최대화={N.IsZoomed(h)} 앱창={IsApp(h)} 모니터같음={N.MonitorFromWindow(h, 2) == mon} 위치={rr.L},{rr.T},{rr.W}x{rr.H}");
                    lst.Remove(h);
                }       // 닫히거나 최대화가 풀린 창만 뺀다
            foreach (var h in Enumerable.Reverse(full)) if (!lst.Contains(h)) lst.Add(h); // 새로 최대화한 창은 맨 끝
            var spaces = new List<Space> { new Space { Desk = desk } };
            spaces.AddRange(lst.Select(h => new Space { Full = h }));

            var fg = N.GetForegroundWindow();
            object key;
            if (z.Contains(fg)) key = full.Contains(fg) ? fg : "DESK";
            else if (Current.TryGetValue(mon, out var k) && spaces.Any(s => s.Key.Equals(k))) key = k;
            else key = z.Count > 0 && full.Contains(z[0]) ? z[0] : "DESK";
            int cur = spaces.FindIndex(s => s.Key.Equals(key));
            return (spaces, Math.Max(0, cur));
        }

        /// <summary>그 창의 화면 위치 (최소화돼 있으면 최대화 자리 = 작업 영역)</summary>
        public static N.RECT RectOf(IntPtr h, IntPtr mon)
        {
            foreach (var d in parked.Values) if (d.TryGetValue(h, out var pr)) return pr;
            if (N.IsIconic(h)) return N.WorkRect(mon);
            N.GetWindowRect(h, out var r); return r;
        }

        public static string OrderText(IntPtr mon) =>
            "[데스크탑, " + string.Join(", ", (order.TryGetValue(mon, out var l) ? l : new List<IntPtr>()).Select(h => N.Title(h))) + "]";

        public static bool Activate(IntPtr h)
        {
            var fg = N.GetForegroundWindow();
            uint me = N.GetCurrentThreadId(), other = fg != IntPtr.Zero ? N.GetWindowThreadProcessId(fg, IntPtr.Zero) : 0;
            if (other != 0 && other != me) N.AttachThreadInput(me, other, true);
            N.BringWindowToTop(h); N.SetForegroundWindow(h);
            if (other != 0 && other != me) N.AttachThreadInput(me, other, false);
            if (N.GetForegroundWindow() != h)
            {
                N.keybd_event(0x12, 0, 0, UIntPtr.Zero); N.SetForegroundWindow(h); N.keybd_event(0x12, 0, 2, UIntPtr.Zero);
            }
            if (N.GetForegroundWindow() != h) N.SwitchToThisWindow(h, true);
            return N.GetForegroundWindow() == h;
        }

        /// <summary>그 칸으로 간다 — 데스크탑이면 최대화 창들을 내려 두고, 전체 화면 칸이면 그 창만 띄운다</summary>
        public static bool Enter(Space s, IntPtr mon)
        {
            var hid = Parked(mon);
            if (!s.IsDesk)
            {
                Unpark(s.Full);
                if (N.IsIconic(s.Full)) N.ShowWindow(s.Full, 9);                     // SW_RESTORE
                return Activate(s.Full);
            }
            if (order.TryGetValue(mon, out var lst))
                foreach (var h in lst)
                    if (!hid.ContainsKey(h) && !N.IsIconic(h)) Park(h, mon);       // 전체 화면 창은 화면 밖으로 비켜 둔다
            foreach (var h in Enumerable.Reverse(s.Desk.Skip(1)))                  // 아래 창부터 위로 올리기만 (포커스는 안 줌)
                N.SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x1 | 0x2 | 0x10);      // HWND_TOP, NOSIZE|NOMOVE|NOACTIVATE
            if (s.Desk.Count > 0) Activate(s.Desk[0]);                              // 맨 위 창만 활성화
            if (s.Desk.Count == 0) { var prog = N.FindWindow("Progman", null); if (prog != IntPtr.Zero) Activate(prog); return true; } // 빈 바탕화면이면 포커스를 바탕화면에 (화면 밖 창에 남지 않게)
            return N.GetForegroundWindow() == s.Desk[0];
        }
    }

    // ------------------------------------------------------------------ 화면 덮개 + 실시간 썸네일
    class Overlay : Form
    {
        class Thumb { public IntPtr Id; public N.RECT Dest; public N.RECT? Src; }
        readonly List<(int slot, Thumb t)> thumbs = new(); // slot: -1 왼쪽 칸, 0 지금 칸, +1 오른쪽 칸, 9 고정(작업표시줄)
        N.RECT mon;

        public Overlay()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            BackColor = System.Drawing.Color.Black; StartPosition = FormStartPosition.Manual;
            Text = "MonitorSpacesOverlay";
        }
        protected override bool ShowWithoutActivation => true;
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } // WM_MOUSEACTIVATE → MA_NOACTIVATE
            base.WndProc(ref m);
        }
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassName = null;
                cp.ExStyle |= 0x08000000 | 0x80 | 0x8 | 0x20; // NOACTIVATE | TOOLWINDOW | TOPMOST | TRANSPARENT
                return cp;
            }
        }

        public static bool Check;
        void Add(int slot, IntPtr src, N.RECT dest, N.RECT? srcRect = null)
        {
            if (N.DwmRegisterThumbnail(Handle, src, out var id) != 0) return;
            srcRect ??= Windows.SourceFor(id, src, hmon);
            if (Check && N.DwmQueryThumbnailSourceSize(id, out var ss) == 0)   // 진단: 원본 크기와 그릴 크기가 다르면 늘었다 줄었다 한다
                Log.W($"  [크기] 칸{slot} {N.Title(src)[..Math.Min(20, N.Title(src).Length)]} 원본 {ss.cx}x{ss.cy} 자름 {(srcRect is N.RECT sr ? $"{sr.W}x{sr.H}" : "없음")} / 그림 {dest.W}x{dest.H} {((srcRect is N.RECT q ? (q.W == dest.W && q.H == dest.H) : (ss.cx == dest.W && ss.cy == dest.H)) ? "1:1" : "늘어남!")}");
            thumbs.Add((slot, new Thumb { Id = id, Dest = dest, Src = srcRect }));
        }

        IntPtr hmon;
        N.RECT Rel(IntPtr h)
        {
            var r = Windows.ThumbRect(h, hmon);
            return new N.RECT { L = r.L - mon.L, T = r.T - mon.T, R = r.R - mon.L, B = r.B - mon.T };
        }

        void AddSpace(int slot, Space s)
        {
            if (s == null) return;
            if (s.IsDesk)
            {
                var prog = N.FindWindow("Progman", null);                  // 바탕화면 그림
                if (prog != IntPtr.Zero)
                {
                    N.GetWindowRect(prog, out var pr);
                    var src = new N.RECT { L = mon.L - pr.L, T = mon.T - pr.T, R = mon.R - pr.L, B = mon.B - pr.T };
                    Add(slot, prog, new N.RECT { L = 0, T = 0, R = mon.W, B = mon.H }, src);
                }
                foreach (var h in Enumerable.Reverse(s.Desk)) Add(slot, h, Rel(h)); // 아래 창부터 (나중 것이 위)
            }
            else Add(slot, s.Full, Rel(s.Full));
        }

        public void Begin(IntPtr monitor, Space left, Space cur, Space right) { Prepare(monitor, left, cur, right); ShowNow(); }

        /// <summary>썸네일 등록·배치까지만 (화면에는 아직 안 보임) — 세 손가락이 닿는 순간 미리 해 둔다</summary>
        public void Prepare(IntPtr monitor, Space left, Space cur, Space right)
        {
            mon = N.WorkRect(monitor); hmon = monitor; // 작업표시줄 자리는 덮지 않는다 → 진짜 작업표시줄이 그대로 보인다 (썸네일로 그리면 반투명 바탕이 달라 보였음)
            Bounds = new System.Drawing.Rectangle(mon.L, mon.T, mon.W, mon.H);
            if (!IsHandleCreated) CreateHandle();
            AddSpace(-1, left); AddSpace(0, cur); AddSpace(1, right);
            // 항상 위에 떠 있는 작은 창(바탕화면 스티커·타이머 위젯 등)도 제자리에 그대로 — 안 그리면 넘기는 동안 깜빡 사라졌다
            var tops = new List<IntPtr>();
            uint me = (uint)Environment.ProcessId;
            N.EnumWindows((h, l) =>
            {
                if (!N.IsWindowVisible(h) || ((long)N.GetWindowLongPtr(h, -20) & 0x8) == 0) return true;   // TOPMOST 만
                N.GetWindowThreadProcessIdPid(h, out uint pid); if (pid == me) return true;
                N.DwmGetWindowAttribute(h, 14, out int cloaked, 4); if (cloaked != 0) return true;
                var cls = N.Class(h); if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return true;
                if (N.MonitorFromWindow(h, 2) != monitor || !N.GetWindowRect(h, out var r) || r.W <= 0 || r.H <= 0) return true;
                tops.Add(h); return true;
            }, IntPtr.Zero);
            foreach (var h in Enumerable.Reverse(tops)) Add(9, h, Rel(h));
            Move(0);
        }

        public void ShowNow()
        {
            N.SetWindowPos(Handle, (IntPtr)(-1), mon.L, mon.T, mon.W, mon.H, 0x10 | 0x40); // TOPMOST, NOACTIVATE|SHOWWINDOW — 포커스를 절대 안 가져간다
        }

        /// <summary>미리 준비했는데 가로 쓸기가 아니었을 때: 썸네일만 풀어 준다</summary>
        public void Discard()
        {
            foreach (var (_, t) in thumbs) N.DwmUnregisterThumbnail(t.Id);
            thumbs.Clear();
        }

        public new void Move(int offset)
        {
            foreach (var (slot, t) in thumbs)
            {
                int dx = slot == 9 ? 0 : offset + slot * (mon.W + Cfg.Gap(mon.W));
                var p = new N.DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = 0x1 | 0x8 | 0x10 | (t.Src != null ? 0x2u : 0),
                    rcDestination = new N.RECT { L = t.Dest.L + dx, T = t.Dest.T, R = t.Dest.R + dx, B = t.Dest.B },
                    fVisible = true, fSourceClientAreaOnly = false, opacity = 255,
                };
                if (t.Src != null) p.rcSource = t.Src.Value;
                N.DwmUpdateThumbnailProperties(t.Id, ref p);
            }
        }

        public void End()
        {
            foreach (var (_, t) in thumbs) N.DwmUnregisterThumbnail(t.Id);
            thumbs.Clear();
            N.ShowWindow(Handle, 0); // SW_HIDE — Hide()는 다른 창을 활성화시킬 수 있어서 직접 숨긴다
        }
    }

    // ------------------------------------------------------------------ 제스처
    class Engine : NativeWindow
    {
        readonly Dictionary<IntPtr, Pad> pads = new();
        readonly Overlay overlay = new();
        readonly byte[] buf = new byte[16384];

        // 손가락 상태
        int frameCount; readonly Dictionary<uint, (int x, int y)> pos = new();
        bool down; double sx, sy; char axis; // ' ' 미정, 'h' 가로, 'v' 세로
        // 끌기 상태
        bool dragging; IntPtr mon; List<Space> spaces; int cur; int monW; Pad dragPad;
        int offset; readonly List<(long t, int off)> hist = new();
        readonly Stopwatch clock = Stopwatch.StartNew();
        public Mission mission; char vmode = ' '; // 'o' 펼치는 중, 'c' 접는 중

        public Engine()
        {
            CreateHandle(new CreateParams { Caption = "MonitorSpacesInput" });
            _ = overlay.Handle; // 첫 동작 때 창 만드느라 멈칫하지 않게 미리
            mission = new Mission(overlay);
            new Thread(RenderLoop) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
            var rid = new[] { new N.RAWINPUTDEVICE { usUsagePage = 0x0D, usUsage = 0x05, dwFlags = 0x100, hwndTarget = Handle } };
            if (!N.RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf<N.RAWINPUTDEVICE>()))
                Log.W("Raw Input 등록 실패 " + Marshal.GetLastWin32Error());
            else Log.W("시작 (C#) — 세 손가락 좌우: 마우스 있는 모니터 칸 넘기기 / 위: 작업 보기");
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x00FF)
            {
                try { OnInput(m.LParam); } catch (Exception e) { Log.W("오류 " + e); }
            }
            base.WndProc(ref m);
        }

        unsafe void OnInput(IntPtr h)
        {
            uint hdr = (uint)Marshal.SizeOf<N.RAWINPUTHEADER>(), size = (uint)buf.Length;
            fixed (byte* p = buf)
            {
                uint r = N.GetRawInputData(h, 0x10000003, (IntPtr)p, ref size, hdr);
                if (r == 0 || r == uint.MaxValue) return;
                var head = Marshal.PtrToStructure<N.RAWINPUTHEADER>((IntPtr)p);
                if (head.dwType != 2) return;
                if (!pads.TryGetValue(head.hDevice, out var pad))
                {
                    pad = pads[head.hDevice] = new Pad(head.hDevice);
                    Log.W($"터치패드 연결 손가락칸 {pad.Fingers.Count} 가로폭 {pad.Width} {(pad.Ok ? "OK" : "해석 불가")}");
                }
                if (!pad.Ok) return;
                int each = BitConverter.ToInt32(buf, (int)hdr), count = BitConverter.ToInt32(buf, (int)hdr + 4);
                for (int k = 0; k < count; k++)
                {
                    var rep = new byte[each];
                    Buffer.BlockCopy(buf, (int)hdr + 8 + k * each, rep, 0, each);
                    var (cnt, pts) = pad.Parse(rep);
                    if (cnt > 0) { frameCount = cnt; pos.Clear(); }   // 새 프레임: 닿아 있는 손가락만 다시 모은다
                    foreach (var (id, x, y) in pts) pos[id] = (x, y);
                    Frame(pad);
                }
            }
        }

        void Frame(Pad pad)
        {
            bool three = pos.Count == 3;   // 실제로 닿아 있는 손가락이 딱 3개
            if (!three)
            {
                if (down) Release();
                return;
            }
            double ax = pos.Values.Average(v => v.x), ay = pos.Values.Average(v => v.y);
            if (!down) { down = true; sx = ax; sy = ay; axis = ' '; vmode = ' '; downAt = clock.Elapsed.TotalMilliseconds; PrepareDrag(); return; }
            double dx = ax - sx, dy = ay - sy;
            if (axis == ' ')
            {
                if (Math.Abs(dx) > pad.Width * Cfg.StartRatio && Math.Abs(dx) >= Math.Abs(dy) * (double)pad.Height / pad.Width) { axis = 'h'; sx = ax; StartDrag(pad); }
                else if (Math.Abs(dy) > pad.Height * 0.06)
                {
                    axis = 'v'; DiscardPrepared();
                    if (dy < 0 && !mission.Active && !busy) { mission.Begin(); vmode = 'o'; }
                    else if (dy > 0 && mission.Opened) vmode = 'c';
                }
                return;
            }
            if (axis == 'v')
            {
                double prog = -dy / (pad.Height * Cfg.MissionPad);   // 위로 민 비율
                if (vmode == 'o') mission.Follow(prog);
                else if (vmode == 'c') mission.Follow(1 + prog);
                return;
            }
            if (dragging) Drag((ax - sx) / (pad.Width * Cfg.PadPerScreen) * monW);
        }

        public static long LastSwitch;

        static System.Drawing.Bitmap Grab(N.RECT m)
        {
            var b = new System.Drawing.Bitmap(m.W, m.H);
            using var g = System.Drawing.Graphics.FromImage(b);
            g.CopyFromScreen(m.L, m.T, 0, 0, new System.Drawing.Size(m.W, m.H), System.Drawing.CopyPixelOperation.SourceCopy);
            return b;
        }
        /// <summary>두 화면 사진이 다른 곳의 범위 (차이가 30 넘는 픽셀)</summary>
        static string Diff(System.Drawing.Bitmap a, System.Drawing.Bitmap b)
        {
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1, n = 0;
            for (int y = 0; y < a.Height; y += 2)
                for (int x = 0; x < a.Width; x += 2)
                {
                    var p = a.GetPixel(x, y); var q = b.GetPixel(x, y);
                    if (Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B) > 30)
                    { n++; minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); }
                }
            return n == 0 ? "차이 없음" : $"다른 픽셀 {n * 4}개, 범위 ({minX},{minY})~({maxX},{maxY})";
        }

        /// <summary>테스트: 덮개(썸네일)를 0 위치에 띄웠을 때 실제 화면과 똑같은지 사진으로 비교</summary>
        public void TestThumbCompare(string tag)
        {
            N.GetCursorPos(out var pt); var m = N.MonRect(N.MonitorFromPoint(pt, 2));
            using var real = Grab(m);
            StartDrag(pads.Values.FirstOrDefault());
            if (!dragging) { Log.W("비교 테스트: 시작 안 됨"); return; }
            Thread.Sleep(250);
            using var over = Grab(m);
            real.Save(Path.Combine(AppContext.BaseDirectory, $"cmp_{tag}_real.png")); over.Save(Path.Combine(AppContext.BaseDirectory, $"cmp_{tag}_overlay.png"));
            Log.W($"[비교 {tag}] 실제 화면 vs 덮개: {Diff(real, over)}");
            Release();
        }

        /// <summary>테스트: 손가락 대신 실제 경로(덮개·애니메이션·놓기)로 한 번 쓸기</summary>
        public void TestDrag(int px)
        {
            StartDrag(pads.Values.FirstOrDefault());
            if (!dragging) { Log.W("테스트 쓸기: 시작 안 됨"); return; }
            for (int i = 1; i <= 12; i++) { Drag((Cfg.Natural ? -1 : 1) * px * i / 12.0); Thread.Sleep(8); }
            Release();
        }

        /// <summary>테스트: 방향 설정과 상관없이 «손가락»을 오른쪽(+)·왼쪽(-)으로 민다. 넘어간 칸 수(+1 오른쪽 칸, -1 왼쪽 칸)를 돌려준다</summary>
        public int TestFinger(int px)
        {
            StartDrag(pads.Values.FirstOrDefault());
            if (!dragging) { Log.W("방향 테스트: 시작 안 됨"); return 0; }
            int before = cur; var m = mon;
            for (int i = 1; i <= 12; i++) { Drag(px * i / 12.0); Thread.Sleep(8); }
            Release();
            return Windows.Build(m).cur - before;
        }

        double downAt, prepAt;
        bool prepared;

        /// <summary>세 손가락이 닿는 순간: 칸 목록·썸네일을 미리 준비해 둔다 → 밀기 시작할 때는 보이기만 하면 된다 (첫 움직임 지연 없앰)</summary>
        void PrepareDrag()
        {
            if (busy || mission.Active || prepared) return;
            N.GetCursorPos(out var pt);
            mon = N.MonitorFromPoint(pt, 2);
            (spaces, cur) = Windows.Build(mon);
            if (cur < 0) return;
            monW = N.MonRect(mon).W;
            Space left = cur > 0 ? spaces[cur - 1] : null, right = cur < spaces.Count - 1 ? spaces[cur + 1] : null;
            overlay.Prepare(mon, left, spaces[cur], right);
            prepared = true;
        }

        void DiscardPrepared() { if (prepared && !dragging) { overlay.Discard(); prepared = false; } }

        void StartDrag(Pad pad)
        {
            prepAt = clock.Elapsed.TotalMilliseconds;
            if (busy || mission.Active) { dragging = false; return; } // 앞 동작이 끝나기 전·미션 컨트롤 중엔 받지 않는다
            N.GetCursorPos(out var pt);
            if (prepared && N.MonitorFromPoint(pt, 2) != mon) DiscardPrepared();      // 그사이 마우스가 다른 모니터로 갔으면 다시
            if (!prepared) PrepareDrag();
            if (!prepared) { dragging = false; return; }
            prepared = false;
            dragPad = pad;
            overlay.ShowNow();
            dragging = true; busy = true; offset = 0; hist.Clear();
            Log.W($"  [지연] 세 손가락 닿음 → 덮개 준비 끝 {clock.Elapsed.TotalMilliseconds - downAt:F0}ms (준비 자체 {clock.Elapsed.TotalMilliseconds - prepAt:F0}ms)");
            lock (gate) { goal = 0; shown = 0; phase = 1; samples.Clear(); samples.Add((clock.Elapsed.TotalMilliseconds, 0)); }
            wake.Set();
        }

        // ---- 그리기 스레드: 화면 새로고침(vsync)마다 한 번씩, 손가락 위치를 부드럽게 따라간다
        readonly object gate = new();
        readonly AutoResetEvent wake = new(false);
        int phase;              // 0 쉼, 1 끄는 중, 2 손 뗀 뒤 마무리
        double goal, shown;     // goal: 손가락이 가리키는 위치, shown: 화면에 그린 위치
        double sFrom, sTo, sMs; long sStart;
        volatile bool busy;

        void RenderLoop()
        {
            while (true)
            {
                wake.WaitOne();
                while (true)
                {
                    N.DwmFlush(); // 다음 화면 새로고침까지 기다린다
                    bool done = false;
                    lock (gate)
                    {
                        if (phase == 1) shown = SampleAt(clock.Elapsed.TotalMilliseconds - Cfg.LagMs);
                        else if (phase == 2)
                        {
                            double el = clock.ElapsedMilliseconds - sStart;
                            double t = el >= sMs || Math.Abs((sFrom - sTo) * Math.Exp(-el / Cfg.SettleTau)) < 0.5 ? 1.0 : 0.5;
                            double e = t >= 1 ? 1 : 1 - Math.Exp(-el / Cfg.SettleTau);     // 맥처럼 지수 감속
                            shown = sFrom + (sTo - sFrom) * e;
                            if (t >= 1) { phase = 0; done = true; }
                        }
                        else break;
                    }
                    overlay.Move((int)Math.Round(shown));
                    if (done)
                    {
                        N.DwmFlush();
                        overlay.BeginInvoke(new Action(() => { overlay.End(); busy = false; }));
                        break;
                    }
                }
            }
        }

        readonly List<(double t, double o)> samples = new();
        /// <summary>그 시각의 손가락 위치 (앞뒤 입력 사이를 직선으로 잇는다)</summary>
        double SampleAt(double t)
        {
            if (samples.Count == 0) return goal;
            if (t >= samples[^1].t) return samples[^1].o;
            for (int i = samples.Count - 1; i > 0; i--)
            {
                var (t1, o1) = samples[i]; var (t0, o0) = samples[i - 1];
                if (t >= t0) return t1 > t0 ? o0 + (o1 - o0) * (t - t0) / (t1 - t0) : o1;
            }
            return samples[0].o;
        }

        void Drag(double raw)
        {
            double o = Cfg.Natural ? raw : -raw;
            bool hasLeft = cur > 0, hasRight = cur < spaces.Count - 1;
            if ((o > 0 && !hasLeft) || (o < 0 && !hasRight))                    // 끝 칸이면 아주 조금만 끌려온다
                o = Math.Sign(o) * Math.Min(Math.Abs(o) * 0.12, monW * Cfg.RubberMax);
            o = Math.Clamp(o, -(monW + Cfg.Gap(monW)), monW + Cfg.Gap(monW));
            offset = (int)o;
            hist.Add((clock.ElapsedMilliseconds, offset));
            if (hist.Count > 10) hist.RemoveAt(0);
            lock (gate) { goal = o; samples.Add((clock.Elapsed.TotalMilliseconds, o)); if (samples.Count > 32) samples.RemoveAt(0); }
        }

        void Release()
        {
            down = false;
            if (vmode == 'o') mission.Settle(mission.Progress > 0.25);
            else if (vmode == 'c') { if (mission.Progress < 0.8) mission.Close(); else mission.Settle(true); }
            vmode = ' ';
            if (!dragging) { DiscardPrepared(); return; }
            dragging = false;
            double v = 0; // px/ms, 최근 60ms 동안의 속도
            if (hist.Count >= 2)
            {
                var b = hist[^1]; var a = hist.FirstOrDefault(h => b.t - h.t <= 60);
                if (b.t > a.t) v = (double)(b.off - a.off) / (b.t - a.t);
            }
            bool hasLeft = cur > 0, hasRight = cur < spaces.Count - 1;
            int dir = 0; // -1: 왼쪽 칸으로, +1: 오른쪽 칸으로
            // 맥 실측 기준: 화면 거리가 아니라 «손가락이 트랙패드에서 얼마나·얼마나 빨리 움직였나»로 판단
            double padFrac = Math.Abs(offset) / (double)monW * Cfg.PadPerScreen;          // 손가락 이동 (트랙패드 폭 대비)
            double padSpeed = Math.Abs(v) * 1000 / monW * Cfg.PadPerScreen;               // 놓을 때 손가락 속도 (초당 트랙패드 폭)
            int sgn = Math.Sign(offset);
            bool reversing = padSpeed > Cfg.CommitPadSpeed && Math.Sign(v) == -sgn;       // 놓기 직전 반대로 튕겼으면 취소
            bool go = !reversing && (padFrac > Cfg.CommitPad || (padSpeed > Cfg.CommitPadSpeed && Math.Sign(v) == sgn) || Math.Abs(offset) > monW * 0.5);
            if (go && sgn > 0 && hasLeft) dir = -1;
            else if (go && sgn < 0 && hasRight) dir = +1;
            double to = dir == 0 ? 0 : -dir * (monW + Cfg.Gap(monW));
            lock (gate)
            {
                double dist = Math.Abs(to - shown);
                double speed = Math.Max(Math.Abs(v), 1.8);              // 튕긴 속도를 이어받는다
                sMs = 450;                                        // 지수 감속은 이 안에 거의 다 끝난다
                sFrom = shown; sTo = to; sStart = clock.ElapsedMilliseconds; phase = 2;
            }
            wake.Set();
            if (dir == 0) Log.W($"되돌아감 — 손가락 이동 {padFrac * 100:F1}% (기준 {Cfg.CommitPad * 100:F0}%), 손가락 속도 {padSpeed:F2}/s (기준 {Cfg.CommitPadSpeed}){(reversing ? ", 반대로 튕김" : "")}");
            if (dir != 0) // 덮개가 미끄러지는 동안 밑에서 창을 바꿔 둔다
            {
                var s = spaces[cur + dir];
                LastSwitch = Environment.TickCount64;   // 훅이 이 전환을 «사용자가 고른 것»으로 오해하지 않게 먼저
                bool ok = Windows.Enter(s, mon);
                if (ok) Windows.Current[mon] = s.Key;
                LastSwitch = Environment.TickCount64;
                Log.W($"넘김 {(dir > 0 ? "→" : "←")} {cur + dir + 1}/{spaces.Count} {s.Name} {(ok ? "OK" : "포커스 실패")} v={v:F1}");
            }
        }

        /// <summary>테스트용: 손가락 대신 한 칸 쓸기 (같은 칸 목록·같은 이동 규칙)</summary>
        public string TestSwipe(int dir)
        {
            N.GetCursorPos(out var pt);
            var m = N.MonitorFromPoint(pt, 2);
            var (sp, c) = Windows.Build(m);
            int to = c + dir;
            string moved = "끝 칸 — 안 넘어감";
            if (to >= 0 && to < sp.Count) { Windows.Enter(sp[to], m); Windows.Current[m] = sp[to].Key; moved = $"{c + 1}→{to + 1} {(sp[to].IsDesk ? "데스크탑" : N.Title(sp[to].Full))}"; }
            return moved;
        }

        static void TaskView()
        {
            N.keybd_event(0x5B, 0, 0, UIntPtr.Zero); N.keybd_event(0x09, 0, 0, UIntPtr.Zero);
            N.keybd_event(0x09, 0, 2, UIntPtr.Zero); N.keybd_event(0x5B, 0, 2, UIntPtr.Zero);
            Log.W("작업 보기");
        }
    }

    static class Program
    {
        static N.WinEventProc keepHook;
        /// <summary>창 4개를 최대화해 두고 쓸기 10번 + 중간에 창 클릭 → 칸 순서가 한 번도 안 바뀌는지 본다</summary>
        static void OrderTest(Engine engine)
        {
            N.GetCursorPos(out var pt);
            var m = N.MonitorFromPoint(pt, 2); var r = N.MonRect(m);
            var forms = new List<Form>();
            for (int i = 1; i <= 4; i++)
            {
                var f = new Form { Text = $"테스트 창 {i}", StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(r.L + 100, r.T + 100) };
                f.Show(); f.WindowState = FormWindowState.Maximized; forms.Add(f);
            }
            var steps = new (string what, int dir, int click)[]
            {
                ("쓸기", -1, 0), ("쓸기", -1, 0), ("쓸기", +1, 0), ("쓸기", +1, 0), ("쓸기", +1, 0),
                ("클릭", 0, 2), ("쓸기", +1, 0), ("쓸기", +1, 0), ("쓸기", -1, 0), ("쓸기", -1, 0), ("쓸기", -1, 0), ("쓸기", -1, 0),
                ("쓸기", -1, 0), ("쓸기", -1, 0), ("쓸기", +1, 0), ("쓸기", +1, 0),
            };
            string first = null; int k = -1, bad = 0;
            var t = new System.Windows.Forms.Timer { Interval = 450 };
            t.Tick += (s, e) =>
            {
                if (k == -1) { Windows.Build(m); first = Windows.OrderText(m); Log.W("[순서 테스트] 처음 순서 " + first); k++; return; }
                if (k < steps.Length)
                {
                    var st = steps[k++]; string res;
                    if (st.what == "클릭") { var f = forms[st.click - 1]; if (f.WindowState == FormWindowState.Minimized) f.WindowState = FormWindowState.Maximized; Windows.Activate(f.Handle); res = "창 클릭 " + f.Text; }
                    else res = engine.TestSwipe(st.dir);
                    Windows.Build(m); var now = Windows.OrderText(m);
                    if (now != first) bad++;
                    var vs = Windows.OnMonitor(m).Count;
                    Log.W($"[순서 테스트] 화면에 보이는 창 {vs}개");
                    Log.W($"[순서 테스트] {k,2}. {st.what} {(st.dir > 0 ? "→" : st.dir < 0 ? "←" : "")} {res} | 순서 {(now == first ? "그대로" : "바뀜! " + now)}");
                    return;
                }
                t.Stop();
                foreach (var f in forms) f.Close();
                Log.W($"[순서 테스트] 끝 — 순서 바뀐 횟수 {bad}, 테스트 중 내려 둔 창 {Windows.RestoreAll()}개 다시 띄움");
                Application.Exit();
            };
            t.Start();
        }

        /// <summary>최대화 창 2개를 띄우고 가운데 칸에서 손가락을 오른쪽으로 밀어, 메뉴에서 고른 방향대로 가는지 본다. 끝나면 원래 설정으로 되돌린다</summary>
        static void DirectionTest(Engine engine, Tray tray)
        {
            bool saved = Cfg.Natural; int bad = 0, k = 0;
            var b = System.Windows.Forms.Screen.FromPoint(Cursor.Position).Bounds;
            var forms = new List<Form>();
            for (int i = 1; i <= 2; i++)
            {
                var f = new Form { Text = $"방향 테스트 {i}", StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(b.X + 100, b.Y + 100) };
                f.Show(); f.WindowState = FormWindowState.Maximized; forms.Add(f);
            }
            Windows.Build(N.MonitorFromWindow(forms[0].Handle, 2));   // 칸 순서를 띄운 순서(1, 2)로 굳힌다 — 안 하면 먼저 활성화한 1번이 맨 끝 칸이 된다
            var steps = new (bool natural, int finger, int want)[] { (true, +900, -1), (true, -900, +1), (false, +900, +1), (false, -900, -1) };
            var t = new System.Windows.Forms.Timer { Interval = 1200 };
            t.Tick += (s, e) =>
            {
                if (k % 2 == 0 && k / 2 < steps.Length) { Windows.Activate(forms[0].Handle); k++; return; }   // 양옆에 칸이 있는 자리에서 시작
                if (k / 2 < steps.Length)
                {
                    var st = steps[k / 2]; k++;
                    (st.natural ? tray.Follow : tray.Reverse).PerformClick();
                    Cfg.Load();                                            // 파일에 저장된 값으로 다시 읽어도 같은지
                    int got = engine.TestFinger(st.finger);
                    bool ok = got == st.want && Cfg.Natural == st.natural && tray.Follow.Checked == st.natural && tray.Reverse.Checked == !st.natural;
                    if (!ok) bad++;
                    Log.W($"[방향 테스트] {(st.natural ? "맥 기본" : "오른쪽=오른쪽")} 손가락 {(st.finger > 0 ? "→" : "←")} : 칸 {got:+0;-0;0} (기대 {st.want:+0;-0}) {(ok ? "OK" : "틀림!")}");
                    return;
                }
                t.Stop(); Cfg.SetNatural(saved);
                foreach (var f in forms) f.Close();
                Log.W($"[방향 테스트] 끝 — 틀린 횟수 {bad}");
                tray.Quit.PerformClick();
            };
            t.Start();
        }

        [STAThread]
        static void Main(string[] args)
        {
            using var mutex = new Mutex(true, "Local\\monitor_spaces_mutex", out bool first);
            if (!first) { Log.W("이미 실행 중 — 종료"); return; }
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Cfg.Load();
            int rescued = Windows.RescueStranded();
            if (rescued > 0) Log.W($"지난번에 화면 밖에 남은 창 {rescued}개를 데려옴");
            Application.ApplicationExit += (s, e) => Windows.RestoreAll();
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Windows.RestoreAll();
            N.WinEventProc onFg = (hook, ev, h, obj, child, th, time) =>
            {
                if (Environment.TickCount64 - Engine.LastSwitch < 1500) Log.W("  포커스 → " + N.Title(h) + " [" + N.Class(h) + "]"); // 진단: 넘긴 직후 포커스 변화
                var pm = Windows.ParkedMonitor(h);   // 작업표시줄·Alt+Tab 으로 비켜 둔 창을 고르면 그 칸으로
                if (pm != IntPtr.Zero && N.GetForegroundWindow() == h && Environment.TickCount64 - Engine.LastSwitch > 700) { Windows.Enter(new Space { Full = h }, pm); Windows.Current[pm] = h; Log.W("비켜 둔 창을 직접 골라서 데려옴 — " + N.Title(h)); }
            };
            N.SetWinEventHook(3, 3, IntPtr.Zero, onFg, 0, 0, 0);
            keepHook = onFg; // 대리자가 GC로 사라지면 훅이 죽는다
            Application.EnableVisualStyles();
            var engine = new Engine();
            using var tray = new Tray();
            if (args.Contains("--direction-test")) DirectionTest(engine, tray);
            if (args.Contains("--order-test")) OrderTest(engine);
            if (args.Contains("--thumb-test")) // 칸마다: 덮개를 0 위치에 띄운 모습이 실제 화면과 같은지
            {
                Overlay.Check = true;
                Log.W($"DPI 인식: {N.GetAwarenessFromDpiAwarenessContext(N.GetThreadDpiAwarenessContext())} (2 = 모니터별 인식)");
                var scr = System.Windows.Forms.Screen.AllScreens;
                var t = new System.Windows.Forms.Timer { Interval = 1400 }; int n = 0;
                t.Tick += (s, e) =>
                {
                    if (n < scr.Length)
                    {
                        var b = scr[n].Bounds; Cursor.Position = new System.Drawing.Point(b.X + b.Width / 2, b.Y + b.Height / 2);
                        Log.W($"[모니터 {n + 1}] {b}");
                        engine.TestThumbCompare("m" + (n + 1));
                    }
                    else { t.Stop(); Application.Exit(); }
                    n++;
                };
                t.Start();
            }
            if (args.Contains("--swipe-test")) // 실제 경로로 → 쓸기 3번, 그때마다 1초 뒤 포커스 창 기록
            {
                // 칸이 제일 많은 모니터로 마우스를 옮겨 놓고 시험
                var best = System.Windows.Forms.Screen.AllScreens.OrderByDescending(sc =>
                    Windows.Build(N.MonitorFromPoint(new N.POINT { X = sc.Bounds.X + 50, Y = sc.Bounds.Y + 50 }, 2)).spaces.Count).First();
                Cursor.Position = new System.Drawing.Point(best.Bounds.X + best.Bounds.Width / 2, best.Bounds.Y + best.Bounds.Height / 2);
                var dirs = new[] { +1, +1, -1, -1, -1 };
                var t = new System.Windows.Forms.Timer { Interval = 1300 }; int n = 0;
                t.Tick += (s, e) =>
                {
                    if (n > 0) Log.W($"  1.3초 뒤 앞 창: {N.Title(N.GetForegroundWindow())}");
                    if (n < dirs.Length) engine.TestDrag(900 * dirs[n++]); else { t.Stop(); Application.Exit(); }
                };
                t.Start();
            }
            if (args.Contains("--mission-test")) // 손 안 대고 미션 컨트롤을 열었다 닫아 본다
            {
                var t = new System.Windows.Forms.Timer { Interval = 500 }; int step = 0;
                t.Tick += (s, e) =>
                {
                    step++;
                    if (step == 1) { engine.mission.Begin(); engine.mission.Settle(true); }
                    if (step == 6) engine.mission.Close();
                    if (step == 8) { engine.mission.Begin(); engine.mission.Settle(true); }   // 두 번째 열기 (창 재사용 확인)
                    if (step == 12) engine.mission.Close();
                    if (step == 15) { Log.W($"미션 테스트 끝 Active={engine.mission.Active}"); Application.Exit(); }
                };
                t.Start();
            }
            Application.Run();
            GC.KeepAlive(engine);
        }
    }
}

