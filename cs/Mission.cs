// 세 손가락 위로 = 맥 Mission Control (마우스가 있는 모니터에만)
// - 위쪽 띠: 칸 썸네일(«데스크탑» → 전체 화면 창들), 지금 칸은 파란 테두리, 아래에 이름
// - 아래: 지금 칸의 창들을 겹치지 않게 펼친다(Exposé). 창이 없으면 «사용 가능한 윈도우 없음»
// - 손가락을 따라 서서히 펼쳐지고, 놓으면 끝까지 열리거나 다시 접힌다
// - 띠의 칸 클릭 = 그 칸으로 / 창 클릭 = 그 창을 앞으로 / 빈 곳·Esc·세 손가락 아래 = 닫기
// - 그림은 전부 DWM 실시간 썸네일
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace MonitorSpaces
{
    class Mission
    {
        class Item { public IntPtr H, Thumb; public N.RECT Real, Grid; public string Title; public N.RECT? Src; }
        class Part { public IntPtr Id; public N.RECT Dest; public N.RECT? Src; }
        class Tile { public Space Sp; public N.RECT Rect; public string Name; public readonly List<Part> Parts = new(); }

        class Screen : Form
        {
            public N.RECT Mon; public IntPtr Hmon; public int BarH, Cur;
            public readonly List<Item> Items = new();
            public readonly List<Tile> Tiles = new();
            public IntPtr Wall, BandWall; public N.RECT WallSrc;
            public Item Flyer;   // 전체 화면 칸에서 열면: 그 창이 통째로 작아지며 띠의 자기 칸 자리로 날아간다 (맥)
            public readonly List<(IntPtr id, N.RECT dest)> Bars = new();
            public Labels Lbl; public int HoverItem = -1, HoverTile = -1;
            public Action<Screen, int, int> Clicked; public Action Escape;

            public Screen()
            {
                FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
                BackColor = Color.Black; StartPosition = FormStartPosition.Manual; KeyPreview = true;
                Text = "MonitorSpacesOverlay";
            }
            protected override CreateParams CreateParams
            {
                get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x8; return cp; } // TOOLWINDOW | TOPMOST
            }
            public (int item, int tile) Hit(Point p)
            {
                for (int i = 0; i < Tiles.Count; i++)
                {
                    var r = Tiles[i].Rect;
                    if (p.X >= r.L && p.X < r.R && p.Y >= r.T && p.Y < r.B + 24) return (-1, i);
                }
                for (int i = Items.Count - 1; i >= 0; i--)
                {
                    var g = Items[i].Grid;
                    if (p.X >= g.L && p.X < g.R && p.Y >= g.T && p.Y < g.B + 30) return (i, -1);
                }
                return (-1, -1);
            }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                var (it, tl) = Hit(e.Location);
                if (it != HoverItem || tl != HoverTile) { HoverItem = it; HoverTile = tl; Lbl?.Invalidate(); }
            }
            protected override void OnMouseUp(MouseEventArgs e) { var (it, tl) = Hit(e.Location); Clicked?.Invoke(this, it, tl); }
            protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Escape?.Invoke(); }
        }

        /// <summary>썸네일 위에 이름·테두리를 그리는 창 — 픽셀마다 투명도가 있는 레이어 창(UpdateLayeredWindow)이라
        /// 글자 가장자리가 매끄럽다 (색 하나를 빼는 방식은 글자 테두리가 깨지고 색이 번졌다)</summary>
        class Labels : Form
        {
            readonly Screen s; public bool ShowText;
            public Labels(Screen owner)
            {
                s = owner; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
                StartPosition = FormStartPosition.Manual;
            }
            protected override bool ShowWithoutActivation => true;
            protected override CreateParams CreateParams
            {
                get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x8 | 0x20 | 0x80000 | 0x08000000; return cp; }
            }
            public new void Invalidate() => Render();

            static readonly Font TileFont = Pick(10f);
            static readonly Font TitleFont = Pick(10.5f);
            static Font Pick(float size)
            {
                foreach (var name in new[] { "Noto Sans KR Medium", "Noto Sans KR", "맑은 고딕" })
                {
                    var f = new Font(name, size, FontStyle.Regular);
                    if (f.Name == name) return f;
                    f.Dispose();
                }
                return new Font(FontFamily.GenericSansSerif, size, FontStyle.Regular);
            }

            public void Render()
            {
                if (!IsHandleCreated || s.Mon.W <= 0) return;
                using var bmp = new Bitmap(s.Mon.W, s.Mon.H, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    if (ShowText) Paint(g);
                }
                Push(bmp);
            }

            void Paint(Graphics g)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias; // 회색조 안티앨리어싱 (투명 바탕에서도 깨끗)
                using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                // 위쪽 띠: 이름 + 지금 칸(파랑) / 마우스 올린 칸(흰색)
                for (int i = 0; i < s.Tiles.Count; i++)
                {
                    var t = s.Tiles[i]; var r = t.Rect;
                    if (i == s.Cur || i == s.HoverTile)
                    {
                        using var pen = new Pen(i == s.Cur ? Color.FromArgb(10, 132, 255) : Color.FromArgb(235, 255, 255, 255), i == s.Cur ? 4 : 3);
                        using var path = Round(new Rectangle(r.L - 4, r.T - 4, r.W + 8, r.H + 8), 8);
                        g.DrawPath(pen, path);
                    }
                    var box = new RectangleF(r.L - 14, r.B + 5, r.W + 28, 22);
                    var sz = g.MeasureString(t.Name, TileFont, (int)box.Width, center);
                    var bgr = new RectangleF(box.X + (box.Width - sz.Width - 14) / 2, box.Y + 1, sz.Width + 14, 20);
                    using (var b = new SolidBrush(Color.FromArgb(150, 255, 255, 255))) using (var p = Round(Rectangle.Round(bgr), 10)) g.FillPath(b, p); // 바탕 글씨와 섞이지 않게 옅은 받침
                    using (var tb = new SolidBrush(Color.FromArgb(25, 25, 28))) g.DrawString(t.Name, TileFont, tb, box, center);
                }
                // 아래: 창 이름 + 마우스 올린 창 테두리
                for (int i = 0; i < s.Items.Count; i++)
                {
                    var it = s.Items[i]; var r = it.Grid;
                    if (i == s.HoverItem)
                    {
                        using var pen = new Pen(Color.FromArgb(10, 132, 255), 5);
                        using var path = Round(new Rectangle(r.L - 5, r.T - 5, r.W + 10, r.H + 10), 10);
                        g.DrawPath(pen, path);
                    }
                    Pill(g, it.Title, new RectangleF(r.L, r.B + 8, r.W, 26), center);
                }
                if (s.Items.Count == 0)
                {
                    int cy = s.BarH + (s.Mon.H - s.BarH) / 2;
                    Pill(g, "사용 가능한 윈도우 없음", new RectangleF(0, cy - 14, s.Mon.W, 28), center);
                }
            }

            static void Pill(Graphics g, string text, RectangleF box, StringFormat f)
            {
                var sz = g.MeasureString(text, TitleFont, (int)box.Width, f);
                float w = Math.Min(sz.Width + 26, box.Width);
                var pill = new RectangleF(box.X + (box.Width - w) / 2, box.Y, w, box.Height);
                using (var bg = new SolidBrush(Color.FromArgb(215, 40, 40, 42))) using (var p = Round(Rectangle.Round(pill), (int)box.Height / 2)) g.FillPath(bg, p);
                using var tb = new SolidBrush(Color.White);
                g.DrawString(text, TitleFont, tb, pill, f);
            }

            void Push(Bitmap bmp)
            {
                IntPtr screen = N.GetDC(IntPtr.Zero), mem = N.CreateCompatibleDC(screen), hb = bmp.GetHbitmap(Color.FromArgb(0)), old = N.SelectObject(mem, hb);
                try
                {
                    var size = new N.SIZE { cx = bmp.Width, cy = bmp.Height };
                    var src = new N.POINT(); var dst = new N.POINT { X = s.Mon.L, Y = s.Mon.T };
                    var blend = new N.BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                    N.UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2);
                }
                finally { N.SelectObject(mem, old); N.DeleteObject(hb); N.DeleteDC(mem); N.ReleaseDC(IntPtr.Zero, screen); }
            }

            static GraphicsPath Round(Rectangle r, int rad)
            {
                var p = new GraphicsPath(); int d = rad * 2;
                p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                p.CloseFigure(); return p;
            }
        }

        readonly Control ui;
        Screen scr; readonly Screen cache;
        readonly object gate = new();
        readonly object drawLock = new(); // 그리기(렌더 스레드)와 썸네일 목록 변경·해제(UI 스레드)가 겹치지 않게
        readonly AutoResetEvent wake = new(false);
        readonly Stopwatch clock = Stopwatch.StartNew();
        int phase;                         // 0 쉼, 1 손가락 따라감, 2 마무리 애니메이션
        double goal, shown, aFrom, aTo, aMs; long aStart;
        IntPtr prevFg, picked;
        public bool Active { get; private set; }
        public bool Opened { get; private set; }
        bool closing;
        int zoomIdx = -1; double zq;   // 띠의 칸을 골랐을 때 커지는 칸과 진행도

        public Mission(Control uiControl)
        {
            ui = uiControl;
            cache = new Screen { Text = "MonitorSpacesOverlay" };
            cache.Clicked = OnClick; cache.Escape = () => Close();
            _ = cache.Handle;
            cache.Lbl = new Labels(cache);
            _ = cache.Lbl.Handle;
            new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
        }

        /// <summary>창 제목의 이모지는 뺀다 (이름 글꼴에 이모지가 없어 네모로 나왔다)</summary>
        static string Clean(string t)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if (char.IsSurrogate(c) || c == '️' || c == '​' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.OtherSymbol) continue;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        static N.RECT Rel(N.RECT r, N.RECT m) => new() { L = r.L - m.L, T = r.T - m.T, R = r.R - m.L, B = r.B - m.T };
        static N.RECT Scale(N.RECT r, double sc, int ox, int oy) =>
            new() { L = ox + (int)(r.L * sc), T = oy + (int)(r.T * sc), R = ox + (int)(r.R * sc), B = oy + (int)(r.B * sc) };

        // ------------------------------------------------ 열기
        public void Begin()
        {
            if (Active) return;
            Active = true; Opened = false; closing = false; picked = IntPtr.Zero;
            prevFg = N.GetForegroundWindow();
            N.GetCursorPos(out var pt);
            var hmon = N.MonitorFromPoint(pt, 2);
            var s = scr = cache; zoomIdx = -1; zq = 0;
            s.Items.Clear(); s.Tiles.Clear(); s.Bars.Clear(); s.Wall = s.BandWall = IntPtr.Zero; s.Flyer = null; s.HoverItem = s.HoverTile = -1;
            s.Hmon = hmon; s.Mon = N.MonRect(hmon);
            s.BarH = (int)(s.Mon.H * 0.16);   // 맥 실측: 띠 높이 = 화면 높이의 16%
            s.Bounds = new Rectangle(s.Mon.L, s.Mon.T, s.Mon.W, s.Mon.H);


            var (spaces, cur) = Windows.Build(hmon);
            if (spaces.Count == 0) { spaces = new List<Space> { new Space { Desk = new List<IntPtr>() } }; cur = 0; }
            s.Cur = cur;

            // ① 바탕화면 그림 (등록 순서 = 그리는 순서, 나중 것이 위)
            var prog = N.FindWindow("Progman", null);
            N.RECT pr = default;
            if (prog != IntPtr.Zero && N.DwmRegisterThumbnail(s.Handle, prog, out var wall) == 0)
            {
                N.GetWindowRect(prog, out pr);
                s.Wall = wall;
                s.WallSrc = new N.RECT { L = s.Mon.L - pr.L, T = s.Mon.T - pr.T, R = s.Mon.R - pr.L, B = s.Mon.B - pr.T };
                if (N.DwmRegisterThumbnail(s.Handle, prog, out var bw) == 0) s.BandWall = bw;   // 띠 자리: 바탕화면을 살짝 어둡게 (검은 바탕 위 반투명)
            }
            // ② 지금 칸의 창들 (아래 창부터)
            // 데스크탑 칸이면 그 칸의 창들을 펼치고, 전체 화면 칸이면 펼칠 창이 없다 (그 창은 띠로 날아간다)
            var here = spaces[cur].IsDesk ? spaces[cur].Desk : new List<IntPtr>();
            foreach (var h in Enumerable.Reverse(here))
            {
                if (N.DwmRegisterThumbnail(s.Handle, h, out var t) != 0) continue;
                var r = Windows.ThumbRect(h, hmon);
                s.Items.Add(new Item { Src = Windows.SourceFor(t, h, hmon), H = h, Thumb = t, Title = Clean(N.Title(h)), Real = Rel(r, s.Mon) });
            }
            // ③ 위쪽 띠의 칸 썸네일
            int tw = (int)(s.Mon.W * 0.08), th = tw * s.Mon.H / s.Mon.W, gap = (int)(s.Mon.W * 0.02); // 맥 실측: 폭 8%, 간격 2%
            int total = spaces.Count * tw + (spaces.Count - 1) * gap;
            if (total > s.Mon.W - 80) { double k = (s.Mon.W - 80.0) / total; tw = (int)(tw * k); th = (int)(th * k); gap = (int)(gap * k); total = s.Mon.W - 80; }
            int x0 = (s.Mon.W - total) / 2, y0 = Math.Max(6, (s.BarH - th - 22) / 2);
            double sc = (double)tw / s.Mon.W;
            for (int i = 0; i < spaces.Count; i++)
            {
                var sp = spaces[i];
                var tile = new Tile { Sp = sp, Name = sp.IsDesk ? "데스크탑" : Clean(N.Title(sp.Full)) };
                tile.Rect = new N.RECT { L = x0 + i * (tw + gap), T = y0, R = x0 + i * (tw + gap) + tw, B = y0 + th };
                void add(IntPtr src, N.RECT dest, N.RECT? srcRect = null)
                {
                    if (N.DwmRegisterThumbnail(s.Handle, src, out var id) == 0) tile.Parts.Add(new Part { Id = id, Dest = dest, Src = srcRect ?? (src == prog ? null : Windows.SourceFor(id, src, hmon)) });
                }
                if (sp.IsDesk)
                {
                    if (prog != IntPtr.Zero) add(prog, new N.RECT { L = 0, T = 0, R = tw, B = th }, s.WallSrc);
                    foreach (var h in Enumerable.Reverse(sp.Desk)) { var r = Windows.ThumbRect(h, hmon); add(h, Scale(Rel(r, s.Mon), sc, 0, 0)); }
                }
                else { var r = Windows.ThumbRect(sp.Full, hmon); add(sp.Full, Scale(Rel(r, s.Mon), sc, 0, 0)); }
                s.Tiles.Add(tile);
            }
            if (!spaces[cur].IsDesk && N.DwmRegisterThumbnail(s.Handle, spaces[cur].Full, out var fl) == 0)   // 날아갈 창은 띠 칸들보다 위에
            {
                var r = Windows.ThumbRect(spaces[cur].Full, hmon);
                s.Flyer = new Item { Src = Windows.SourceFor(fl, spaces[cur].Full, hmon), H = spaces[cur].Full, Thumb = fl, Real = Rel(r, s.Mon), Grid = s.Tiles[cur].Rect };
            }
            // ④ 작업표시줄은 제자리
            foreach (var cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
            {
                IntPtr t = IntPtr.Zero;
                while ((t = N.FindWindowEx(IntPtr.Zero, t, cls, null)) != IntPtr.Zero)
                    if (N.MonitorFromWindow(t, 2) == hmon && N.IsWindowVisible(t) && N.DwmRegisterThumbnail(s.Handle, t, out var tb) == 0)
                    {
                        N.GetWindowRect(t, out var tr); s.Bars.Add((tb, Rel(tr, s.Mon)));
                    }
            }
            Layout(s);
            s.Lbl.ShowText = false;
            lock (gate) { shown = goal = 0; phase = 1; samples.Clear(); samples.Add((clock.Elapsed.TotalMilliseconds, 0)); }
            Draw(0);
            N.SetWindowPos(s.Handle, (IntPtr)(-1), s.Mon.L, s.Mon.T, s.Mon.W, s.Mon.H, 0x10 | 0x40); // 맨 위에, 포커스 없이 보이기
            // 이름·테두리 창(투명 레이어)은 다 펼쳐진 뒤에만 띄운다 — 움직이는 동안 화면 전체 투명 창이 있으면 느려진다
            wake.Set();
            Log.W($"미션 컨트롤 시작 — 칸 {spaces.Count}개(지금 {cur + 1}), 창 {s.Items.Count}개");
        }

        /// <summary>지금 칸의 창 바둑판 — 원래 위치 순서를 지키고 화면을 가장 넓게 쓰는 칸 수를 고른다</summary>
        static void Layout(Screen s)
        {
            var items = s.Items.OrderBy(i => (i.Real.T + i.Real.B) / 2 / 200).ThenBy(i => (i.Real.L + i.Real.R) / 2).ToList();
            int n = items.Count; if (n == 0) return;
            var work = Rel(N.WorkRect(s.Hmon), s.Mon);
            int ax = work.L + 60, ay = s.BarH + 40, aw = work.W - 120, ah = work.B - 40 - ay;
            int bestCols = 1; double bestArea = -1;
            for (int cols = 1; cols <= n; cols++)
            {
                int rows = (n + cols - 1) / cols; double cw = aw / (double)cols, ch = ah / (double)rows, area = 0;
                foreach (var it in items) { double k = Math.Min(1, Math.Min(cw * 0.88 / it.Real.W, (ch - 44) * 0.92 / it.Real.H)); area += it.Real.W * k * it.Real.H * k; }
                if (area > bestArea) { bestArea = area; bestCols = cols; }
            }
            int R = (n + bestCols - 1) / bestCols; double CW = aw / (double)bestCols, CH = ah / (double)R;
            for (int k = 0; k < n; k++)
            {
                var it = items[k]; int row = k / bestCols, col = k % bestCols;
                int inRow = Math.Min(bestCols, n - row * bestCols);
                double x0 = ax + (aw - inRow * CW) / 2 + col * CW, y0 = ay + row * CH;
                double sc = Math.Min(1, Math.Min(CW * 0.88 / it.Real.W, (CH - 44) * 0.92 / it.Real.H));
                int w = (int)(it.Real.W * sc), h = (int)(it.Real.H * sc);
                int x = (int)(x0 + (CW - w) / 2), y = (int)(y0 + (CH - 44 - h) / 2);
                it.Grid = new N.RECT { L = x, T = y, R = x + w, B = y + h };
            }
        }

        // ------------------------------------------------ 손가락 / 마무리
        public void Follow(double p)
        {
            lock (gate)
            {
                if (phase == 2) return;
                goal = Math.Clamp(p, 0, 1); phase = 1;
                samples.Add((clock.Elapsed.TotalMilliseconds, goal)); if (samples.Count > 32) samples.RemoveAt(0);
            }
            wake.Set();
        }

        readonly List<(double t, double v)> samples = new();
        /// <summary>그 시각의 손가락 위치 (입력 박자와 화면 박자가 달라도 고르게)</summary>
        double SampleAt(double t)
        {
            if (samples.Count == 0) return goal;
            if (t >= samples[^1].t) return samples[^1].v;
            for (int i = samples.Count - 1; i > 0; i--)
            {
                var (t1, v1) = samples[i]; var (t0, v0) = samples[i - 1];
                if (t >= t0) return t1 > t0 ? v0 + (v1 - v0) * (t - t0) / (t1 - t0) : v1;
            }
            return samples[0].v;
        }

        public void Settle(bool open)
        {
            lock (gate) { aFrom = shown; aTo = open ? 1 : 0; aMs = Math.Max(150, 260 * Math.Abs(aTo - aFrom)); aStart = clock.ElapsedMilliseconds; phase = 2; }
            if (!open) closing = true;
            if (scr != null) { scr.Lbl.ShowText = false; scr.Lbl.Hide(); }
            wake.Set();
        }

        public double Progress { get { lock (gate) return shown; } }

        public void Close(IntPtr pick = default)
        {
            if (!Active || closing) return;
            picked = pick;
            if (pick != IntPtr.Zero && scr != null)
            {
                Windows.Activate(pick);
                lock (drawLock)
                {
                    var it = scr.Items.FirstOrDefault(i => i.H == pick);
                    if (it != null) // 고른 창이 접히면서 맨 위에 오도록 다시 등록
                    {
                        N.DwmUnregisterThumbnail(it.Thumb);
                        N.DwmRegisterThumbnail(scr.Handle, it.H, out it.Thumb);
                        it.Src = Windows.SourceFor(it.Thumb, it.H, scr.Hmon);
                        scr.Items.Remove(it); scr.Items.Add(it);
                    }
                }
                Log.W("미션 컨트롤에서 창 고름 — " + N.Title(pick));
            }
            Settle(false);
        }

        void OnClick(Screen s, int item, int tile)
        {
            if (!Opened || closing) return;
            if (tile >= 0)
            {
                var sp = s.Tiles[tile].Sp;
                if (tile == s.Cur && !sp.IsDesk) { Close(sp.Full); return; }      // 지금 칸이면 그냥 날아온 길로 되돌아간다
                closing = true;
                s.Lbl.ShowText = false; s.Lbl.Hide();
                bool ok = Windows.Enter(sp, s.Hmon);                               // 덮개 밑에서 미리 바꿔 두고
                if (ok) Windows.Current[s.Hmon] = sp.Key;
                picked = sp.IsDesk ? (sp.Desk.FirstOrDefault()) : sp.Full;
                if (picked == IntPtr.Zero) picked = (IntPtr)1; // 빈 데스크탑이어도 이전 창으로 돌아가지 않게
                Log.W("미션 컨트롤에서 칸 고름 — " + s.Tiles[tile].Name);
                lock (gate) { zoomIdx = tile; zq = 0; aStart = clock.ElapsedMilliseconds; phase = 3; } // 그 칸 썸네일이 커지며 화면을 채운다 (맥)
                wake.Set();
            }
            else if (item >= 0) Close(s.Items[item].H);
            else Close();
        }

        void Loop()
        {
            while (true)
            {
                wake.WaitOne();
                while (true)
                {
                    N.DwmFlush();
                    bool reachedOpen = false, reachedClosed = false; double p;
                    lock (gate)
                    {
                        if (phase == 1) shown = SampleAt(clock.Elapsed.TotalMilliseconds - Cfg.LagMs);
                        else if (phase == 3)
                        {
                            double t = Math.Min(1.0, (clock.ElapsedMilliseconds - aStart) / 380.0);  // 맥 실측: 300~450ms 감속
                            zq = 1 - Math.Pow(1 - t, 3);
                            if (t >= 1) { phase = 0; reachedClosed = true; }
                        }
                        else if (phase == 2)
                        {
                            double t = Math.Min(1.0, (clock.ElapsedMilliseconds - aStart) / aMs);
                            shown = aFrom + (aTo - aFrom) * (1 - Math.Pow(1 - t, 3));
                            if (t >= 1) { phase = 0; if (aTo >= 1) reachedOpen = true; else reachedClosed = true; }
                        }
                        else break;
                        p = shown;
                    }
                    lock (drawLock) Draw(p);
                    if (reachedOpen) { ui.BeginInvoke(new Action(OnOpened)); break; }
                    if (reachedClosed) { N.DwmFlush(); ui.BeginInvoke(new Action(OnClosed)); break; }
                }
            }
        }

        void Draw(double p)
        {
            var s = scr; if (s == null) return;
            int band = (int)(s.BarH * p);
            if (s.Wall != IntPtr.Zero) // 맥처럼 바탕화면은 제자리·제 크기, 띠 부분만 살짝 어둡게 (아래는 검은 바탕)
            {
                var src = s.WallSrc; src.T += band;
                Set(s.Wall, new N.RECT { L = 0, T = band, R = s.Mon.W, B = s.Mon.H }, src, 255);
                if (s.BandWall != IntPtr.Zero)
                {
                    var bs = s.WallSrc; bs.B = bs.T + Math.Max(1, band);
                    Set(s.BandWall, new N.RECT { L = 0, T = 0, R = s.Mon.W, B = Math.Max(1, band) }, bs, 225); // 맥 실측: 245→216 (약 12% 어둡게)
                }
            }
            foreach (var it in s.Items)
            {
                var a = it.Real; var b = it.Grid;
                Set(it.Thumb, new N.RECT
                {
                    L = (int)(a.L + (b.L - a.L) * p), T = (int)(a.T + (b.T - a.T) * p),
                    R = (int)(a.R + (b.R - a.R) * p), B = (int)(a.B + (b.B - a.B) * p),
                }, it.Src, 255);
            }
            int dy = -(int)(s.BarH * (1 - p));   // 띠는 위에서 내려온다
            byte op = (byte)(255 * Math.Clamp(p * 1.3, 0, 1));
            for (int ti = 0; ti < s.Tiles.Count; ti++)
            {
                var t = s.Tiles[ti];
                if (ti == zoomIdx) // 고른 칸: 띠 자리 → 화면 전체로 커진다
                {
                    var a = t.Rect;
                    var z = new N.RECT { L = (int)(a.L * (1 - zq)), T = (int)(a.T * (1 - zq)), R = (int)(a.R + (s.Mon.W - a.R) * zq), B = (int)(a.B + (s.Mon.H - a.B) * zq) };
                    double k = (double)z.W / Math.Max(1, a.W);
                    foreach (var part in t.Parts)
                    {
                        var d = part.Dest;
                        Set(part.Id, new N.RECT { L = z.L + (int)(d.L * k), T = z.T + (int)(d.T * k), R = z.L + (int)(d.R * k), B = z.T + (int)(d.B * k) }, part.Src, 255, z, 0);
                    }
                    continue;
                }
                foreach (var part in t.Parts)
                {
                    var d = part.Dest;
                    Set(part.Id, new N.RECT { L = t.Rect.L + d.L, T = t.Rect.T + d.T + dy, R = t.Rect.L + d.R, B = t.Rect.T + d.B + dy }, part.Src, op, t.Rect, dy);
                }
            }
            if (s.Flyer != null)
            {
                var a = s.Flyer.Real; var b = s.Flyer.Grid;
                Set(s.Flyer.Thumb, new N.RECT
                {
                    L = (int)(a.L + (b.L - a.L) * p), T = (int)(a.T + (b.T - a.T) * p),
                    R = (int)(a.R + (b.R - a.R) * p), B = (int)(a.B + (b.B - a.B) * p),
                }, s.Flyer.Src, 255);
            }
            foreach (var (id, dest) in s.Bars) Set(id, dest, null, 255);
        }

        static void Set(IntPtr id, N.RECT dest, N.RECT? src, byte opacity, N.RECT? clip = null, int dy = 0)
        {
            if (clip != null) // 칸 썸네일 밖으로 삐져나온 부분(최대화 창 테두리 등)은 자른다
            {
                var c = clip.Value; c.T += dy; c.B += dy;
                if (dest.L < c.L) dest.L = c.L; if (dest.T < c.T) dest.T = c.T;
                if (dest.R > c.R) dest.R = c.R; if (dest.B > c.B) dest.B = c.B;
            }
            var prop = new N.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = 0x1 | 0x4 | 0x8 | 0x10 | (src != null ? 0x2u : 0),
                rcDestination = dest, opacity = opacity, fVisible = dest.R > dest.L && dest.B > dest.T, fSourceClientAreaOnly = false,
            };
            if (src != null) prop.rcSource = src.Value;
            N.DwmUpdateThumbnailProperties(id, ref prop);
        }

        void OnOpened()
        {
            if (closing || scr == null) return;
            Opened = true;
            scr.Lbl.Bounds = new Rectangle(scr.Mon.L, scr.Mon.T, scr.Mon.W, scr.Mon.H);
            scr.Lbl.ShowText = true;
            if (!scr.Lbl.Visible) { if (scr.Lbl.Owner == null) scr.Lbl.Show(scr); else scr.Lbl.Show(); }
            scr.Lbl.Invalidate();
            Windows.Activate(scr.Handle); // Esc 를 받으려고
        }

        void OnClosed()
        {
            Screen s;
            lock (drawLock) { s = scr; scr = null; }
            if (s != null)
            {
                if (s.Wall != IntPtr.Zero) N.DwmUnregisterThumbnail(s.Wall);
                if (s.BandWall != IntPtr.Zero) N.DwmUnregisterThumbnail(s.BandWall);
                if (s.Flyer != null) N.DwmUnregisterThumbnail(s.Flyer.Thumb);
                foreach (var it in s.Items) N.DwmUnregisterThumbnail(it.Thumb);
                foreach (var t in s.Tiles) foreach (var part in t.Parts) N.DwmUnregisterThumbnail(part.Id);
                foreach (var (id, _) in s.Bars) N.DwmUnregisterThumbnail(id);
                s.Lbl.Hide(); N.ShowWindow(s.Handle, 0); // 닫지 않고 숨겨 두고 다음에 다시 쓴다
            }
            if (picked == IntPtr.Zero && prevFg != IntPtr.Zero && N.IsWindow(prevFg)) Windows.Activate(prevFg);
            Active = Opened = closing = false;
        }
    }
}
