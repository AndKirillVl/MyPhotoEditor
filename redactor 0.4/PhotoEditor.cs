using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

class State {
    public int Style, Filter, Power = 100, BrushSize = 15, BrushPower = 70, Size = 35;
    public bool HasFace;
    public List<Stroke> Strokes = new List<Stroke>();
    public float FaceX = .5f, FaceY = .42f;
    public Dictionary<string, int> Adj = new Dictionary<string, int>();
    public State Copy() { return (State)MemberwiseClone(); }
}

class Stroke {
    public List<PointF> Points = new List<PointF>();
    public float Radius, Alpha;
    public Color Color;
}

class Editor : Form, IMessageFilter {
    static readonly string[] Styles = {
        "Без стиля|", "Портрет|bokeh=100 soft=45 exposure=8 warmth=8 vibrance=10 vignette=15",
        "Мыльница|fade=32 grain=38 warmth=22 tint=-6 contrast=8 saturation=-12 vignette=45 leak=60 stamp=1 sharp=-20",
        "Пейзаж|vibrance=40 contrast=15 clarity=35 highlights=-20 shadows=15 sharp=25",
        "Еда|warmth=18 saturation=18 exposure=8 contrast=10 sharp=30",
        "Ночь|shadows=45 exposure=15 highlights=-30 noise=45 warmth=-8 black=10",
        "Кино|teal=100 contrast=18 fade=10 saturation=-10 vignette=30",
        "Студия ч/б|mono=100 bokeh=100 soft=30 contrast=28 exposure=5 vignette=30" };
    static readonly string[] Filters = {
        "Оригинал|", "Яркий|vibrance=45 contrast=10", "Тёплый|warmth=35 saturation=8", "Холодный|warmth=-35 contrast=6",
        "Драматичный|contrast=35 shadows=-15 highlights=-15 saturation=-10", "Моно|mono=100",
        "Нуар|mono=100 contrast=45 black=18 vignette=30", "Серебро|mono=100 brightness=12 fade=14",
        "Сепия|sepia=100 contrast=6", "Выцветший|fade=40 saturation=-25", "Плёнка|grain=25 fade=15 warmth=12 tint=8" };
    static readonly string[] Sliders = {
        "exposure|Экспозиция", "brilliance|Блеск", "highlights|Светлые участки", "shadows|Тени", "contrast|Контраст",
        "brightness|Яркость", "black|Точка чёрного", "saturation|Насыщенность", "vibrance|Сочность", "warmth|Теплота",
        "tint|Оттенок", "sharp|Резкость", "clarity|Чёткость", "noise|Шумоподавление", "vignette|Виньетка" };

    State s = new State();
    Bitmap original, first, preview, small;
    Canvas view = new Canvas();
    Stroke stroke;
    bool panning;
    Point last;
    FlowLayoutPanel nav = new FlowLayoutPanel();
    Panel body = new Panel();
    int tab;
    Timer timer = new Timer();

    static float C(float x) { return x < 0 ? 0 : x > 1 ? 1 : x; }

    static Dictionary<string, float> Params(State st) {
        var p = new Dictionary<string, float>();
        Action<string, float> add = (k, v) => { float old; p.TryGetValue(k, out old); p[k] = old + v; };
        Action<string, float> preset = (line, mul) => {
            foreach (var pair in line.Split('|')[1].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) {
                var a = pair.Split('='); add(a[0], int.Parse(a[1]) / 100f * mul);
            }
        };
        preset(Styles[st.Style], 1); preset(Filters[st.Filter], st.Power / 100f);
        foreach (var a in st.Adj) add(a.Key, a.Value / 100f);
        return p;
    }

    static byte[] Blur(byte[] src, int w, int h, int r) {
        byte[] a = (byte[])src.Clone(), b = (byte[])src.Clone();
        for (int n = 0; n < 2; n++) { Pass(a, b, w, h, 4, w * 4, r); Pass(b, a, h, w, w * 4, 4, r); }
        return a;
    }
    static void Pass(byte[] src, byte[] dst, int len, int lines, int step, int line, int r) {
        Parallel.For(0, lines, l => {
            for (int c = 0; c < 3; c++) {
                int o = l * line + c, sum = 0;
                for (int i = -r; i <= r; i++) sum += src[o + Math.Min(len - 1, Math.Max(0, i)) * step];
                for (int i = 0; i < len; i++) {
                    dst[o + i * step] = (byte)(sum / (2 * r + 1));
                    sum += src[o + Math.Min(len - 1, i + r + 1) * step] - src[o + Math.Max(0, i - r) * step];
                }
            }
        });
    }

    // мазки кисти: сначала общая маска мазка, потом одно смешивание с цветом
    static void PaintStrokes(byte[] p, int w, int h, List<Stroke> strokes) {
        int m = Math.Max(w, h);
        foreach (var k in strokes) {
            float r = Math.Max(1.5f, k.Radius * m);
            float minX = w, minY = h, maxX = 0, maxY = 0;
            foreach (var q in k.Points) {
                minX = Math.Min(minX, q.X * w); maxX = Math.Max(maxX, q.X * w);
                minY = Math.Min(minY, q.Y * h); maxY = Math.Max(maxY, q.Y * h);
            }
            int x0 = Math.Max(0, (int)(minX - r)), x1 = Math.Min(w, (int)(maxX + r) + 1);
            int y0 = Math.Max(0, (int)(minY - r)), y1 = Math.Min(h, (int)(maxY + r) + 1);
            if (x1 <= x0 || y1 <= y0) continue;
            var mask = new float[(x1 - x0) * (y1 - y0)];
            for (int n = 0; n < Math.Max(1, k.Points.Count - 1); n++) {
                var a = k.Points[n]; var b = k.Points[Math.Min(n + 1, k.Points.Count - 1)];
                float ax = a.X * w, ay = a.Y * h, dx = b.X * w - ax, dy = b.Y * h - ay, len = dx * dx + dy * dy;
                for (int y = Math.Max(y0, (int)(Math.Min(ay, ay + dy) - r)); y < Math.Min(y1, (int)(Math.Max(ay, ay + dy) + r) + 1); y++)
                    for (int x = Math.Max(x0, (int)(Math.Min(ax, ax + dx) - r)); x < Math.Min(x1, (int)(Math.Max(ax, ax + dx) + r) + 1); x++) {
                        float t = len > 0 ? C(((x - ax) * dx + (y - ay) * dy) / len) : 0;
                        float ex = x - ax - dx * t, ey = y - ay - dy * t;
                        float cover = C((1 - (float)Math.Sqrt(ex * ex + ey * ey) / r) * 2.2f);
                        int i = (y - y0) * (x1 - x0) + x - x0;
                        if (cover > mask[i]) mask[i] = cover;
                    }
            }
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++) {
                    float a = mask[(y - y0) * (x1 - x0) + x - x0] * k.Alpha;
                    if (a <= 0) continue;
                    int o = (y * w + x) * 4;
                    p[o] = (byte)(p[o] + (k.Color.B - p[o]) * a);
                    p[o + 1] = (byte)(p[o + 1] + (k.Color.G - p[o + 1]) * a);
                    p[o + 2] = (byte)(p[o + 2] + (k.Color.R - p[o + 2]) * a);
                }
        }
    }

    static Bitmap Render(Bitmap img, State st) {
        var p = Params(st);
        Func<string, float> v = k => { float x; p.TryGetValue(k, out x); return x; };
        int w = img.Width, h = img.Height, m = Math.Max(w, h);
        var result = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var rect = new Rectangle(0, 0, w, h);
        var src = new byte[w * h * 4];
        var data = img.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(data.Scan0, src, 0, src.Length); img.UnlockBits(data);
        PaintStrokes(src, w, h, st.Strokes);
        var d = (byte[])src.Clone();

        float exposure = v("exposure"), brill = v("brilliance"), shadows = v("shadows"), high = v("highlights"),
            bright = v("brightness"), contrast = v("contrast"), black = v("black"), sat = v("saturation"), vib = v("vibrance"),
            warm = v("warmth"), tint = v("tint"), sharp = v("sharp"), noiseCut = C(v("noise")), clarity = v("clarity"),
            soft = v("soft"), teal = v("teal"), mono = C(v("mono")), sepia = C(v("sepia")), fade = v("fade") * .45f,
            vign = v("vignette"), leak = v("leak"), grain = v("grain");

        byte[] fine = sharp != 0 || noiseCut != 0 ? Blur(src, w, h, 1) : null;
        byte[] wide = clarity != 0 || soft != 0 ? Blur(src, w, h, Math.Max(1, (int)(m * .008))) : null;
        byte[] bg = v("bokeh") > 0 ? Blur(src, w, h, Math.Max(1, (int)(m * .014))) : null;
        float fx = st.FaceX * w, fy = st.FaceY * h, fr = st.Size / 100f * Math.Min(w, h);
        float gain = (float)Math.Pow(2, exposure);
        int cell = Math.Max(1, m / 800), gw = w / cell + 1;
        var rnd = new Random(7);
        var noise = new float[gw * (h / cell + 1)];
        for (int i = 0; i < noise.Length; i++) noise[i] = (float)rnd.NextDouble() - .5f;

        Parallel.For(0, h, y => {
            for (int x = 0; x < w; x++) {
                int i = (y * w + x) * 4;
                float r = src[i + 2] / 255f, g = src[i + 1] / 255f, b = src[i] / 255f;
                if (fine != null) {
                    Func<float, int, float> q = (val, c) => { float o = src[i + c] / 255f, bl = fine[i + c] / 255f; return val + (bl - o) * noiseCut + (o - bl) * sharp * 1.6f; };
                    r = q(r, 2); g = q(g, 1); b = q(b, 0);
                }
                if (wide != null) {
                    float sk = r > g && g > b * .85f ? soft : 0;
                    Func<float, int, float> q = (val, c) => { float df = val - wide[i + c] / 255f; return val + df * (Math.Abs(df) < .15f ? clarity - sk : clarity); };
                    r = q(r, 2); g = q(g, 1); b = q(b, 0);
                }
                if (bg != null) {
                    float t = C(((float)Math.Sqrt((x - fx) * (x - fx) + (y - fy) * (y - fy) / 1.82f) / fr - 1) * 1.4f);
                    r += (bg[i + 2] / 255f - r) * t; g += (bg[i + 1] / 255f - g) * t; b += (bg[i] / 255f - b) * t;
                }
                r *= gain; g *= gain; b *= gain;
                float L = C(.299f * r + .587f * g + .114f * b);
                float lift = (shadows + brill * .7f) * .35f * (1 - L) * (1 - L) + (high - brill * .35f) * .3f * L * L + bright * L * (1 - L);
                float con = 1 + contrast * .7f + brill * .1f, bp = black * .2f;
                r = ((r + lift - .5f) * con + .5f - bp) / (1 - bp);
                g = ((g + lift - .5f) * con + .5f - bp) / (1 - bp);
                b = ((b + lift - .5f) * con + .5f - bp) / (1 - bp);
                L = .299f * r + .587f * g + .114f * b;
                float k2 = 1 + sat + vib * (1 - C(Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b))));
                r = L + (r - L) * k2; g = L + (g - L) * k2; b = L + (b - L) * k2;
                float tl = (L - .5f) * .2f * teal;
                r += warm * .14f + tint * .06f + tl; g -= tint * .08f; b += tint * .06f - warm * .14f - tl;
                r += (L - r) * mono; g += (L - g) * mono; b += (L - b) * mono;
                r += (L * 1.12f + .04f - r) * sepia; g += (L * .95f + .02f - g) * sepia; b += (L * .72f - b) * sepia;
                r = r * (1 - fade) + fade * .55f; g = g * (1 - fade) + fade * .5f; b = b * (1 - fade) + fade * .48f;
                float dx = (float)x / w - .5f, dy = (float)y / h - .5f;
                float shade = 1 - vign * .8f * C(((float)Math.Sqrt(dx * dx + dy * dy) * 1.414f - .35f) / .65f);
                r *= shade; g *= shade; b *= shade;
                float lx = (float)x / w - 1, ly = (float)y / h - .2f;
                float lk = C(1 - (float)Math.Sqrt(lx * lx + ly * ly) * 2) * leak * .6f;
                r += lk * (1 - r); g += lk * .45f * (1 - g); b += lk * .1f * (1 - b);
                float n = noise[(y / cell) * gw + x / cell] * grain * .35f;
                d[i + 2] = (byte)(C(r + n) * 255); d[i + 1] = (byte)(C(g + n) * 255); d[i] = (byte)(C(b + n) * 255);
            }
        });
        data = result.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(d, 0, data.Scan0, d.Length); result.UnlockBits(data);
        if (v("stamp") > 0)
            using (var gr = Graphics.FromImage(result))
            using (var font = new Font(FontFamily.GenericMonospace, m * .035f, FontStyle.Bold, GraphicsUnit.Pixel)) {
                string text = DateTime.Now.ToString("''yy MM dd").Replace("'", "’");
                var size = gr.MeasureString(text, font);
                gr.DrawString(text, font, Brushes.DarkOrange, w - size.Width - m * .03f, h - size.Height - m * .03f);
            }
        return result;
    }

    static Bitmap Scaled(Image img, int max) {
        float k = Math.Min(1f, (float)max / Math.Max(img.Width, img.Height));
        var b = new Bitmap(Math.Max(1, (int)(img.Width * k)), Math.Max(1, (int)(img.Height * k)), PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b)) {
            g.Clear(Color.White);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(img, 0, 0, b.Width, b.Height);
        }
        return b;
    }

    static readonly Color Back = Color.FromArgb(28, 27, 34), Card = Color.FromArgb(39, 37, 49);
    static readonly string[] Tabs = { "Стили", "Фильтры", "Настройки", "Кисть", "Кадр" };

    void Show(Image img) { var old = view.Image; view.Image = img; if (old != null && old != preview && old != img) old.Dispose(); }
    void Changed() { timer.Stop(); timer.Start(); }
    void Draw() { timer.Stop(); if (preview != null) Show(Render(preview, s)); }
    void Prepare() { view.Fit(); view.Picking = false; preview = Scaled(original, 1400); small = Scaled(original, 120); Draw(); Select(tab); }

    Pill Btn(Control parent, string text, Action click) {
        var b = new Pill { Text = text, Width = Measure(text) + 36, Height = 46 };
        b.Click += (o, e) => click();
        parent.Controls.Add(b); return b;
    }
    void Slider(Control parent, string name, int min, int max, int value, Action<int> set) {
        var bar = new Glide(name, min, max, value) { Width = 290, Height = 58 };
        bar.Changed = x => { set(x); Changed(); };
        parent.Controls.Add(bar);
    }
    FlowLayoutPanel Flow(DockStyle dock, bool wrap) {
        return new FlowLayoutPanel { Dock = dock, AutoScroll = true, WrapContents = wrap, BackColor = Card, Padding = new Padding(8) };
    }

    void Select(int index) {
        tab = index;
        view.Brush = index == 3; view.Picking = false; view.Invalidate();
        for (int i = 0; i < nav.Controls.Count; i++) { ((Pill)nav.Controls[i]).Active = i == index; nav.Controls[i].Invalidate(); }
        while (body.Controls.Count > 0) body.Controls[0].Dispose();
        var panel = Flow(DockStyle.Fill, index > 1);
        body.Controls.Add(panel);
        if (index < 2) {
            if (index == 1) {
                var power = Flow(DockStyle.Top, false); power.Height = 74;
                Slider(power, "Сила фильтра", 0, 100, s.Power, x => s.Power = x);
                body.Controls.Add(power);
            }
            if (small == null) return;
            var list = index == 0 ? Styles : Filters;
            for (int n = 0; n < list.Length; n++) {
                int num = n; var st = s.Copy();
                if (index == 0) st.Style = n; else st.Filter = n;
                var tile = new Pill { Text = list[n].Split('|')[0], Picture = Render(small, st), Width = 134, Height = 156,
                    Active = n == (index == 0 ? s.Style : s.Filter) };
                tile.Click += (o, e) => {
                    if (index == 0) s.Style = num; else s.Filter = num;
                    foreach (Control c in panel.Controls) { ((Pill)c).Active = c == tile; c.Invalidate(); }
                    Draw();
                };
                panel.Controls.Add(tile);
            }
        } else if (index == 2) {
            foreach (var line in Sliders) {
                var a = line.Split('|'); int value; s.Adj.TryGetValue(a[0], out value);
                Slider(panel, a[1], a[0] == "noise" || a[0] == "vignette" ? 0 : -100, 100, value, x => s.Adj[a[0]] = x);
            }
        } else if (index == 3) {
            Btn(panel, "Пипетка", () => { view.Picking = true; view.Invalidate(); }).Width = 140;
            Slider(panel, "Размер кисти", 2, 60, s.BrushSize, x => { s.BrushSize = x; view.Invalidate(); });
            Slider(panel, "Плотность", 10, 100, s.BrushPower, x => s.BrushPower = x);
            panel.Controls.Add(new Label { AutoSize = true, Margin = new Padding(8, 14, 0, 0),
                Text = "Возьмите пипеткой чистый участок кожи рядом с пятном и закрасьте пятно.\nCtrl и колесо мыши приближают фото, правая кнопка мыши двигает его." });
        } else {
            Btn(panel, "Повернуть", () => Turn(RotateFlipType.Rotate90FlipNone));
            Btn(panel, "Отразить", () => Turn(RotateFlipType.RotateNoneFlipX));
            Btn(panel, "Обрезать 1:1", () => Crop(1f));
            Btn(panel, "Обрезать 4:5", () => Crop(.8f));
            Btn(panel, "Обрезать 16:9", () => Crop(16f / 9));
        }
    }

    void Bake() {
        if (s.Strokes.Count == 0) return;
        var only = new State(); only.Strokes = s.Strokes;
        original = Render(original, only); s.Strokes = new List<Stroke>();
    }

    PointF Norm(Point at) {
        var r = view.ImageRect();
        return new PointF((at.X - r.X) / r.Width, (at.Y - r.Y) / r.Height);
    }

    void Down(MouseEventArgs e) {
        if (preview == null) return;
        if (e.Button != MouseButtons.Left) { panning = true; last = e.Location; return; }
        var q = Norm(e.Location);
        if (q.X < 0 || q.X >= 1 || q.Y < 0 || q.Y >= 1) return;
        if (tab != 3) { s.FaceX = q.X; s.FaceY = q.Y; s.HasFace = true; Draw(); return; }
        if (view.Picking) {
            var only = new State(); only.Strokes = s.Strokes;
            using (var img = Render(preview, only)) view.Color = img.GetPixel((int)(q.X * img.Width), (int)(q.Y * img.Height));
            view.HasColor = true; view.Picking = false;
        } else if (view.HasColor) {
            stroke = new Stroke { Color = view.Color, Alpha = s.BrushPower / 100f, Radius = s.BrushSize / 1000f };
            stroke.Points.Add(q); s.Strokes.Add(stroke); Draw();
        } else view.Picking = true;
        view.Invalidate();
    }

    void Move_(MouseEventArgs e) {
        view.Mouse = e.Location;
        if (panning) { PointF pan = view.Pan; view.Pan = new PointF(pan.X + e.X - last.X, pan.Y + e.Y - last.Y); last = e.Location; }
        if (stroke != null) { stroke.Points.Add(Norm(e.Location)); if (!timer.Enabled) timer.Start(); }
        view.Invalidate();
    }

    public bool PreFilterMessage(ref Message m) {
        if (m.Msg == 0x202 && IsHandleCreated) BeginInvoke(new Action(Commit));
        if (m.Msg != 0x20A || (ModifierKeys & Keys.Control) == 0 || preview == null) return false;
        var at = view.PointToClient(Cursor.Position);
        if (!view.ClientRectangle.Contains(at)) return false;
        view.ZoomAt(at, (short)((m.WParam.ToInt64() >> 16) & 0xFFFF) > 0 ? 1.2f : 1 / 1.2f);
        return true;
    }

    class Snapshot { public State State; public Bitmap Image; public string Key; }
    List<Snapshot> history = new List<Snapshot>();
    int pos = -1;

    static State Clone(State a) {
        var b = a.Copy();
        b.Adj = new Dictionary<string, int>(a.Adj);
        b.Strokes = new List<Stroke>(a.Strokes);
        return b;
    }
    string Key() {
        var k = s.Style + "," + s.Filter + "," + s.Power + "," + s.HasFace + s.FaceX + "," + s.FaceY + "," + original.GetHashCode();
        foreach (var line in Sliders) { int v; s.Adj.TryGetValue(line.Split('|')[0], out v); k += "," + v; }
        foreach (var stroke in s.Strokes) k += ";" + stroke.GetHashCode();
        return k;
    }
    // запоминает состояние после каждого законченного действия
    void Commit() {
        if (original == null) return;
        var key = Key();
        if (pos >= 0 && history[pos].Key == key) return;
        history.RemoveRange(pos + 1, history.Count - pos - 1);
        history.Add(new Snapshot { State = Clone(s), Image = original, Key = key });
        if (history.Count > 30) history.RemoveAt(0);
        pos = history.Count - 1;
    }
    void Step(int by) {
        if (stroke != null || pos + by < 0 || pos + by >= history.Count) return;
        pos += by;
        var h = history[pos];
        s = Clone(h.State);
        if (original != h.Image) {
            original = h.Image; view.Fit();
            preview = Scaled(original, 1400); small = Scaled(original, 120);
        }
        Select(tab); Draw();
    }
    protected override bool ProcessCmdKey(ref Message m, Keys key) {
        if (key == (Keys.Control | Keys.Z)) { Step(-1); return true; }
        if (key == (Keys.Control | Keys.Y) || key == (Keys.Control | Keys.Shift | Keys.Z)) { Step(1); return true; }
        return base.ProcessCmdKey(ref m, key);
    }

    void Turn(RotateFlipType type) {
        if (original == null) return;
        Bake(); var b = new Bitmap(original); b.RotateFlip(type); original = b; s.HasFace = false; s.FaceX = .5f; s.FaceY = .42f; Prepare();
    }
    void Crop(float aspect) {
        if (original == null) return;
        Bake();
        int w = (int)Math.Min(original.Width, original.Height * aspect), h = Math.Min(original.Height, (int)(w / aspect));
        original = original.Clone(new Rectangle((original.Width - w) / 2, (original.Height - h) / 2, w, h), PixelFormat.Format32bppArgb);
        s.HasFace = false; s.FaceX = .5f; s.FaceY = .42f; Prepare();
    }

    void Open() {
        using (var dialog = new OpenFileDialog { Filter = "Фотографии|*.jpg;*.jpeg;*.png;*.bmp" }) {
            if (dialog.ShowDialog() != DialogResult.OK) return;
            try {
                using (var img = Image.FromFile(dialog.FileName)) {
                    if (Array.IndexOf(img.PropertyIdList, 274) >= 0) {
                        int o = img.GetPropertyItem(274).Value[0];
                        if (o == 3) img.RotateFlip(RotateFlipType.Rotate180FlipNone);
                        if (o == 6) img.RotateFlip(RotateFlipType.Rotate90FlipNone);
                        if (o == 8) img.RotateFlip(RotateFlipType.Rotate270FlipNone);
                    }
                    original = first = Scaled(img, 3000);
                }
                s = new State(); Prepare(); history.Clear(); pos = -1; Commit();
            } catch (Exception) { MessageBox.Show("Файл не открылся. Проверьте, что это фотография JPG, PNG или BMP."); }
        }
    }

    void Save() {
        if (original == null) return;
        using (var dialog = new SaveFileDialog { Filter = "JPEG|*.jpg|PNG|*.png", FileName = "photo.jpg" }) {
            if (dialog.ShowDialog() != DialogResult.OK) return;
            try {
                using (var result = Render(original, s))
                    result.Save(dialog.FileName, dialog.FilterIndex == 2 ? ImageFormat.Png : ImageFormat.Jpeg);
            } catch (Exception) { MessageBox.Show("Не получилось сохранить. Выберите другую папку или имя файла."); }
        }
    }

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    static extern int AddFontResourceEx(string path, uint flags, IntPtr reserved);
    static PrivateFontCollection fontFiles = new PrivateFontCollection();
    static Font AppFont(float size) {
        try {
            if (fontFiles.Families.Length == 0) {
                var path = Path.Combine(Path.GetTempPath(), "PhotoEditorFont.ttf");
                try {
                    using (var from = typeof(Editor).Assembly.GetManifestResourceStream("font.ttf"))
                    using (var to = File.Create(path)) from.CopyTo(to);
                } catch (IOException) { }
                fontFiles.AddFontFile(path);
                try { AddFontResourceEx(path, 0x10, IntPtr.Zero); } catch (Exception) { }
            }
            var font = new Font(fontFiles.Families[0], size, FontStyle.Bold);
            if (font.Height > 0) return font;
            throw new ArgumentException();
        } catch (Exception) { return new Font("Segoe UI", size); }
    }
    int Measure(string text) {
        using (var bmp = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(bmp)) return (int)Math.Ceiling(g.MeasureString(text, Font).Width);
    }

    Editor() {
        Text = "Редактор фотографий"; Size = new Size(1100, 760); MinimumSize = new Size(800, 600);
        Font = AppFont(10.5f); BackColor = Back; ForeColor = Color.FromArgb(238, 234, 242); StartPosition = FormStartPosition.CenterScreen;
        view.Dock = DockStyle.Fill; view.BackColor = Back;
        body.Dock = DockStyle.Bottom; body.Height = 270;
        nav.Dock = DockStyle.Bottom; nav.Height = 60; nav.Padding = new Padding(8, 4, 8, 4);
        for (int i = 0; i < Tabs.Length; i++) { int n = i; Btn(nav, Tabs[i], () => Select(n)); }
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8) };
        Btn(top, "Открыть фото", Open);
        Btn(top, "Сохранить", Save);
        Btn(top, "Сбросить", () => { if (first == null) return; s = new State(); original = first; Prepare(); });
        Btn(top, "Отменить", () => Step(-1));
        Btn(top, "Вернуть", () => Step(1));
        var before = Btn(top, "Удерживать: оригинал", () => { });
        before.MouseDown += (o, e) => { if (preview != null) Show(preview); };
        before.MouseUp += (o, e) => Draw();
        Controls.Add(view); Controls.Add(nav); Controls.Add(body); Controls.Add(top);
        Select(0);
        timer.Interval = 60; timer.Tick += (o, e) => Draw();
        Btn(top, "Весь кадр", () => { view.Fit(); view.Invalidate(); });
        view.MouseDown += (o, e) => Down(e);
        view.MouseMove += (o, e) => Move_(e);
        view.MouseUp += (o, e) => { panning = false; if (stroke != null) { stroke = null; Draw(); } };
        view.MouseLeave += (o, e) => { view.Mouse = new Point(-1000, -1000); view.Invalidate(); };
        view.BrushRadius = () => s.BrushSize / 1000f;
        Application.AddMessageFilter(this);
    }

    [STAThread]
    static void Main() { Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(true); Application.Run(new Editor()); }
}

// холст: фото с приближением, круг кисти и образец взятого цвета у курсора
class Canvas : Control {
    Image image;
    public Image Image { get { return image; } set { image = value; Invalidate(); } }
    public float Zoom = 1;
    public PointF Pan;
    public Point Mouse = new Point(-1000, -1000);
    public bool Brush, Picking, HasColor;
    public Color Color;
    public Canvas() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); }
    public void Fit() { Zoom = 1; Pan = PointF.Empty; }
    public RectangleF ImageRect() {
        if (image == null) return new RectangleF(0, 0, 1, 1);
        float k = Math.Min((float)Width / image.Width, (float)Height / image.Height) * Zoom;
        float w = image.Width * k, h = image.Height * k;
        return new RectangleF((Width - w) / 2 + Pan.X, (Height - h) / 2 + Pan.Y, w, h);
    }
    public void ZoomAt(Point at, float factor) {
        var a = ImageRect();
        float z = Math.Max(1, Math.Min(10, Zoom * factor)), k = z / Zoom;
        Zoom = z;
        if (z == 1) Pan = PointF.Empty;
        else {
            var b = ImageRect();
            Pan = new PointF(Pan.X + at.X - (at.X - a.X) * k - b.X, Pan.Y + at.Y - (at.Y - a.Y) * k - b.Y);
        }
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g = e.Graphics; g.Clear(BackColor);
        if (image == null) return;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        var r = ImageRect();
        g.DrawImage(image, r);
        if (!Brush || Mouse.X < 0) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (!Picking) {
            float rad = Math.Max(r.Width, r.Height) * BrushRadius();
            g.DrawEllipse(Pens.Black, Mouse.X - rad - 1, Mouse.Y - rad - 1, rad * 2 + 2, rad * 2 + 2);
            g.DrawEllipse(Pens.White, Mouse.X - rad, Mouse.Y - rad, rad * 2, rad * 2);
        }
        string text = Picking ? "Щёлкните, чтобы взять цвет" : HasColor ? "#" + (Color.ToArgb() & 0xFFFFFF).ToString("X6") : "Цвет не взят";
        var size = g.MeasureString(text, Font);
        float x = Mouse.X + 18, y = Mouse.Y + 18;
        using (var bg = new SolidBrush(Color.FromArgb(220, 39, 37, 49))) g.FillRectangle(bg, x, y, size.Width + 40, 30);
        if (HasColor) using (var sw = new SolidBrush(Color)) g.FillEllipse(sw, x + 6, y + 5, 20, 20);
        g.DrawEllipse(Pens.White, x + 6, y + 5, 20, 20);
        g.DrawString(text, Font, Brushes.White, x + 32, y + 5);
    }
    public Func<float> BrushRadius = () => .015f;
}

// плавное приближение значения к цели
abstract class Animated : Control {
    protected float now, goal;
    Timer t = new Timer { Interval = 15 };
    protected Animated() {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        t.Tick += (o, e) => { now += (goal - now) * .3f; if (Math.Abs(goal - now) < .02f) { now = goal; t.Stop(); } Invalidate(); };
    }
    protected void Go(float value) { goal = value; t.Start(); }
    protected override void Dispose(bool all) { t.Dispose(); base.Dispose(all); }
    protected static GraphicsPath Round(RectangleF r, float radius) {
        var p = new GraphicsPath(); float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }
    protected static readonly Color Accent = Color.FromArgb(242, 160, 123), Soft = Color.FromArgb(58, 54, 72);
}

// кнопка немного растёт при наведении и увеличивается при нажатии
class Pill : Animated {
    public bool Active; public Image Picture;
    bool over;
    protected override void OnMouseEnter(EventArgs e) { over = true; Go(.4f); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { over = false; Go(0); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { Go(1); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { Go(over ? .4f : 0); base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e) {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent.BackColor);
        float inset = 6 - 5 * now;
        var r = new RectangleF(inset, inset, Width - inset * 2 - 1, Height - inset * 2 - 1);
        using (var path = Round(r, 14))
        using (var fill = new SolidBrush(Active ? Accent : Soft)) g.FillPath(fill, path);
        var text = new RectangleF(0, 0, Width, Height);
        if (Picture != null) {
            float k = Math.Min((r.Width - 16) / Picture.Width, (r.Height - 40) / Picture.Height);
            float w = Picture.Width * k, h = Picture.Height * k;
            g.DrawImage(Picture, (Width - w) / 2, r.Y + 8 + (r.Height - 40 - h) / 2, w, h);
            text = new RectangleF(0, r.Bottom - 30, Width, 28);
        }
        using (var ink = new SolidBrush(Active ? Color.FromArgb(43, 24, 16) : Color.FromArgb(238, 234, 242)))
        using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString(Text, Font, ink, text, fmt);
    }
    protected override void Dispose(bool all) { if (all && Picture != null) Picture.Dispose(); base.Dispose(all); }
}

// ползунок: бегунок плавно едет к новому положению и растёт, пока его тянут
class Glide : Animated {
    readonly string name; readonly int min, max; int value; bool drag;
    public Action<int> Changed;
    public Glide(string name, int min, int max, int value) {
        this.name = name; this.min = min; this.max = max; this.value = value;
        now = goal = value; Cursor = Cursors.Hand;
    }
    void Set(int x) {
        int v = (int)Math.Round(min + Math.Max(0f, Math.Min(1f, (x - 14f) / (Width - 28))) * (max - min));
        if (v == value) return;
        value = v; Go(v); if (Changed != null) Changed(v);
    }
    protected override void OnMouseDown(MouseEventArgs e) { drag = true; Set(e.X); Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (drag) Set(e.X); base.OnMouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { drag = false; Invalidate(); base.OnMouseUp(e); }
    float Pos(float v) { return 14 + (v - min) / (max - min) * (Width - 28); }
    protected override void OnPaint(PaintEventArgs e) {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent.BackColor);
        using (var ink = new SolidBrush(Color.FromArgb(238, 234, 242))) {
            g.DrawString(name, Font, ink, 8, 2);
            g.DrawString(value.ToString(), Font, ink, Width - 46, 2);
        }
        float zero = Pos(Math.Max(min, 0)), x = Pos(now), y = 40, rad = drag ? 11 : 8;
        using (var line = new Pen(Soft, 6) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(line, 14, y, Width - 14, y);
        using (var line = new Pen(Accent, 6)) g.DrawLine(line, zero, y, x, y);
        using (var fill = new SolidBrush(Accent)) g.FillEllipse(fill, x - rad, y - rad, rad * 2, rad * 2);
    }
}
