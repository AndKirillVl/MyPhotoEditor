using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

class State {
    public int Style, Filter, Power = 100, RedPower = 70, Size = 35;
    public bool Red, HasFace;
    public float FaceX = .5f, FaceY = .42f;
    public Dictionary<string, int> Adj = new Dictionary<string, int>();
    public State Copy() { return (State)MemberwiseClone(); }
}

class Editor : Form {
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
    PictureBox view = new PictureBox();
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

    // Берёт тон кожи внутри выбранной области, выравнивает красноту и закрашивает мелкие пятна соседней кожей
    static void Heal(byte[] p, int w, int h, State st) {
        float fr = st.Size / 100f * Math.Min(w, h), fx = st.FaceX * w, fy = st.FaceY * h, power = st.RedPower / 100f;
        int x0 = Math.Max(0, (int)(fx - fr)), x1 = Math.Min(w, (int)(fx + fr) + 1);
        int y0 = Math.Max(0, (int)(fy - fr * 1.3f)), y1 = Math.Min(h, (int)(fy + fr * 1.3f) + 1);
        int bw = x1 - x0, bh = y1 - y0, n = bw * bh;
        if (bw < 3 || bh < 3) return;
        float[] Y = new float[n], Cb = new float[n], Cr = new float[n], area = new float[n];
        bool[] skin = new bool[n];
        var hist = new int[256]; var histB = new int[256]; int count = 0;
        for (int i = 0; i < n; i++) {
            int x = x0 + i % bw, y = y0 + i / bw, o = (y * w + x) * 4;
            float b = p[o], g = p[o + 1], r = p[o + 2];
            Y[i] = .299f * r + .587f * g + .114f * b;
            Cb[i] = 128 - .169f * r - .331f * g + .5f * b;
            Cr[i] = 128 + .5f * r - .419f * g - .081f * b;
            float dx = (x - fx) / fr, dy = (y - fy) / (fr * 1.3f);
            area[i] = C((1 - (float)Math.Sqrt(dx * dx + dy * dy)) * 5);
            skin[i] = area[i] > 0 && Y[i] > 45 && Cr[i] > 134 && Cr[i] < 190 && Cb[i] > 75 && Cb[i] < 133;
            if (skin[i]) { hist[(int)Cr[i]]++; histB[(int)Cb[i]]++; count++; }
        }
        if (count < 50) return;
        float tone = Median(hist, count), toneB = Median(histB, count);
        int rad = Math.Max(3, (int)(fr / 9));
        float[] my = Average(Y, skin, bw, bh, rad), mr = Average(Cr, skin, bw, bh, rad);
        var spot = new bool[n];
        for (int i = 0; i < n; i++)
            spot[i] = skin[i] && (Cr[i] - mr[i] > 5 || (my[i] - Y[i] > 12 && Cr[i] > tone + 2));
        // крупные участки (губы, брови, ноздри) пятнами не считаются
        var seen = new bool[n]; var mask = new bool[n];
        int limit = (int)(fr * fr * .03f) + 6;
        var list = new List<int>();
        for (int start = 0; start < n; start++) {
            if (!spot[start] || seen[start]) continue;
            list.Clear(); list.Add(start); seen[start] = true;
            for (int k = 0; k < list.Count; k++) {
                int i = list[k], x = i % bw;
                foreach (int j in new[] { x > 0 ? i - 1 : -1, x < bw - 1 ? i + 1 : -1, i - bw, i + bw })
                    if (j >= 0 && j < n && spot[j] && !seen[j]) { seen[j] = true; list.Add(j); }
            }
            if (list.Count <= limit) foreach (int i in list) mask[i] = true;
        }
        int grow = Math.Max(1, (int)(fr / 90));
        var soft = new float[n];
        for (int i = 0; i < n; i++) soft[i] = mask[i] ? 1 : 0;
        var all = new bool[n]; for (int i = 0; i < n; i++) all[i] = true;
        soft = Average(soft, all, bw, bh, grow);
        var clean = new bool[n];
        for (int i = 0; i < n; i++) clean[i] = skin[i] && soft[i] == 0;
        float[] fy2 = Average(Y, clean, bw, bh, rad), fb = Average(Cb, clean, bw, bh, rad), fc = Average(Cr, clean, bw, bh, rad);
        for (int i = 0; i < n; i++) {
            float m = skin[i] || soft[i] > 0 ? C(soft[i] * 3) * area[i] * power : 0;
            float ex = Cr[i] - tone;
            float even = skin[i] ? C((ex - 2) / 6) * C((20 - ex) / 6) * area[i] * power : 0;
            if (m <= 0 && even <= 0) continue;
            float lum = Y[i], cb = Cb[i], cr = Cr[i];
            cr += (tone - cr) * even * .85f; cb += (toneB - cb) * even * .5f;
            if (fc[i] > 0) { lum += (fy2[i] - lum) * m * .9f; cb += (fb[i] - cb) * m; cr += (Math.Min(fc[i], tone + 3) - cr) * m; }
            int x = x0 + i % bw, y = y0 + i / bw, o = (y * w + x) * 4;
            p[o + 2] = Byte(lum + 1.402f * (cr - 128));
            p[o + 1] = Byte(lum - .344f * (cb - 128) - .714f * (cr - 128));
            p[o] = Byte(lum + 1.772f * (cb - 128));
        }
    }
    static byte Byte(float v) { return (byte)Math.Max(0, Math.Min(255, v + .5f)); }
    static float Median(int[] hist, int count) {
        int sum = 0; for (int i = 0; i < 256; i++) { sum += hist[i]; if (sum * 2 >= count) return i; } return 128;
    }
    static float[] Average(float[] v, bool[] use, int w, int h, int r) {
        var sum = new double[(w + 1) * (h + 1)]; var num = new int[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) {
            int i = y * w + x, k = (y + 1) * (w + 1) + x + 1, u = k - w - 1;
            sum[k] = sum[k - 1] + sum[u] - sum[u - 1] + (use[i] ? v[i] : 0);
            num[k] = num[k - 1] + num[u] - num[u - 1] + (use[i] ? 1 : 0);
        }
        var res = new float[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) {
            int a = Math.Max(0, x - r), b = Math.Min(w, x + r + 1), c = Math.Max(0, y - r) * (w + 1), d = Math.Min(h, y + r + 1) * (w + 1);
            int cnt = num[d + b] - num[d + a] - num[c + b] + num[c + a];
            if (cnt > 0) res[y * w + x] = (float)((sum[d + b] - sum[d + a] - sum[c + b] + sum[c + a]) / cnt);
        }
        return res;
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
        if (st.Red) Heal(src, w, h, st);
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
    static readonly string[] Tabs = { "Стили", "Фильтры", "Настройки", "Лицо", "Кадр" };

    void Show(Image img) { var old = view.Image; view.Image = img; if (old != null && old != preview && old != img) old.Dispose(); }
    void Changed() { timer.Stop(); timer.Start(); }
    void Draw() { timer.Stop(); if (preview != null) Show(Render(preview, s)); }
    void Prepare() { preview = Scaled(original, 1000); small = Scaled(original, 120); Draw(); Select(tab); }

    Pill Btn(Control parent, string text, Action click) {
        var b = new Pill { Text = text, Width = TextRenderer.MeasureText(text, Font).Width + 44, Height = 46 };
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
            Pill red = null;
            red = Btn(panel, s.Red ? "Вернуть как было" : "Убрать покраснения", () => {
                s.Red = !s.Red; red.Active = s.Red; red.Text = s.Red ? "Вернуть как было" : "Убрать покраснения"; red.Invalidate(); Draw();
            });
            red.Width = 230; red.Active = s.Red;
            Slider(panel, "Сила эффекта", 0, 100, s.RedPower, x => s.RedPower = x);
            Slider(panel, "Размер области", 10, 80, s.Size, x => s.Size = x);
            panel.Controls.Add(new Label { AutoSize = true, Margin = new Padding(8, 16, 0, 0), Text = "Сначала щёлкните по середине лица на большом фото." });
        } else {
            Btn(panel, "Повернуть", () => Turn(RotateFlipType.Rotate90FlipNone));
            Btn(panel, "Отразить", () => Turn(RotateFlipType.RotateNoneFlipX));
            Btn(panel, "Обрезать 1:1", () => Crop(1f));
            Btn(panel, "Обрезать 4:5", () => Crop(.8f));
            Btn(panel, "Обрезать 16:9", () => Crop(16f / 9));
        }
    }

    void Turn(RotateFlipType type) {
        if (original == null) return;
        var b = new Bitmap(original); b.RotateFlip(type); original = b; s.HasFace = false; s.FaceX = .5f; s.FaceY = .42f; Prepare();
    }
    void Crop(float aspect) {
        if (original == null) return;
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
                s = new State(); Prepare();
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

    Editor() {
        Text = "Редактор фотографий"; Size = new Size(1100, 760); MinimumSize = new Size(800, 600);
        Font = new Font("Candara", 11.5f); BackColor = Back; ForeColor = Color.FromArgb(238, 234, 242); StartPosition = FormStartPosition.CenterScreen;
        view.Dock = DockStyle.Fill; view.SizeMode = PictureBoxSizeMode.Zoom; view.BackColor = Back;
        body.Dock = DockStyle.Bottom; body.Height = 270;
        nav.Dock = DockStyle.Bottom; nav.Height = 60; nav.Padding = new Padding(8, 4, 8, 4);
        for (int i = 0; i < Tabs.Length; i++) { int n = i; Btn(nav, Tabs[i], () => Select(n)); }
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 62, Padding = new Padding(8) };
        Btn(top, "Открыть фото", Open);
        Btn(top, "Сохранить", Save);
        Btn(top, "Сбросить", () => { if (first == null) return; s = new State(); original = first; Prepare(); });
        var before = Btn(top, "Удерживать: оригинал", () => { });
        before.MouseDown += (o, e) => { if (preview != null) Show(preview); };
        before.MouseUp += (o, e) => Draw();
        Controls.Add(view); Controls.Add(nav); Controls.Add(body); Controls.Add(top);
        Select(0);
        timer.Interval = 60; timer.Tick += (o, e) => Draw();
        view.MouseClick += (o, e) => {
            if (preview == null) return;
            float k = Math.Min((float)view.Width / preview.Width, (float)view.Height / preview.Height);
            float x = (e.X - (view.Width - preview.Width * k) / 2) / (preview.Width * k);
            float y = (e.Y - (view.Height - preview.Height * k) / 2) / (preview.Height * k);
            if (x < 0 || x > 1 || y < 0 || y > 1) return;
            s.FaceX = x; s.FaceY = y; s.HasFace = true; Draw();
        };
    }

    [STAThread]
    static void Main() { Application.EnableVisualStyles(); Application.Run(new Editor()); }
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
