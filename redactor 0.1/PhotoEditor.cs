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
    TabControl tabs = new TabControl();
    FlowLayoutPanel styleStrip, filterStrip;
    Timer timer = new Timer();
    bool building;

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

    static Bitmap Render(Bitmap img, State st) {
        var p = Params(st);
        Func<string, float> v = k => { float x; p.TryGetValue(k, out x); return x; };
        int w = img.Width, h = img.Height, m = Math.Max(w, h);
        var result = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var rect = new Rectangle(0, 0, w, h);
        var src = new byte[w * h * 4];
        var data = img.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(data.Scan0, src, 0, src.Length); img.UnlockBits(data);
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
                if (st.Red) {
                    float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                    if (r == max && r > .25f && max - min > .08f && g >= b * .8f) {
                        float ratio = r / (g + .01f);
                        float k = C((ratio - 1.22f) / .2f) * C((2.3f - ratio) / .4f) * st.RedPower / 100f;
                        if (st.HasFace) k *= C((1.25f - (float)Math.Sqrt((x - fx) * (x - fx) + (y - fy) * (y - fy) / 1.56f) / fr) * 3);
                        if (k > 0) { float cut = (r - g * 1.22f) * k; r -= cut * .8f; g += cut * .22f; b += cut * .12f; }
                    }
                }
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

    void Show(Image img) { var old = view.Image; view.Image = img; if (old != null && old != preview) old.Dispose(); }
    void Changed() { timer.Stop(); timer.Start(); }
    void Draw() { timer.Stop(); if (preview != null) Show(Render(preview, s)); }

    void Prepare() {
        preview = Scaled(original, 1000); small = Scaled(original, 130);
        Draw(); Thumbs();
    }

    void Thumbs() {
        if (small == null || building) return;
        bool isStyle = tabs.SelectedIndex == 0;
        if (!isStyle && tabs.SelectedIndex != 1) return;
        var strip = isStyle ? styleStrip : filterStrip;
        var list = isStyle ? Styles : Filters;
        while (strip.Controls.Count > 0) strip.Controls[0].Dispose();
        for (int n = 0; n < list.Length; n++) {
            int index = n;
            var st = s.Copy();
            if (isStyle) st.Style = n; else st.Filter = n;
            var button = new Button { Text = list[n].Split('|')[0], Image = Render(small, st), Width = 142, Height = 170,
                TextImageRelation = TextImageRelation.ImageAboveText, FlatStyle = FlatStyle.Flat };
            if (n == (isStyle ? s.Style : s.Filter)) button.BackColor = Color.FromArgb(255, 205, 160);
            button.Click += (o, e) => {
                if (isStyle) s.Style = index; else s.Filter = index;
                foreach (Control c in strip.Controls) c.BackColor = SystemColors.Control;
                button.BackColor = Color.FromArgb(255, 205, 160);
                Draw();
            };
            strip.Controls.Add(button);
        }
    }

    FlowLayoutPanel Page(string name) {
        var page = new TabPage(name);
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true };
        page.Controls.Add(panel); tabs.TabPages.Add(page);
        return panel;
    }

    Button Btn(Control parent, string text, Action click) {
        var b = new Button { Text = text, AutoSize = true, Height = 32 };
        b.Click += (o, e) => click();
        parent.Controls.Add(b); return b;
    }

    void Slider(Control parent, string name, int min, int max, int value, Action<int> set) {
        var box = new Panel { Width = 260, Height = 68 };
        var label = new Label { Text = name + ": " + value, Dock = DockStyle.Top, Height = 20 };
        var bar = new TrackBar { Minimum = min, Maximum = max, Value = value, Dock = DockStyle.Bottom, TickStyle = TickStyle.None };
        bar.ValueChanged += (o, e) => { label.Text = name + ": " + bar.Value; set(bar.Value); Changed(); };
        box.Controls.Add(label); box.Controls.Add(bar); parent.Controls.Add(box);
    }

    void BuildTabs() {
        int selected = Math.Max(0, tabs.SelectedIndex);
        building = true;
        while (tabs.TabPages.Count > 0) tabs.TabPages[0].Dispose();
        styleStrip = Page("Стили"); styleStrip.WrapContents = false;
        filterStrip = Page("Фильтры"); filterStrip.WrapContents = false;
        var adjust = Page("Настройки"); var face = Page("Лицо"); var frame = Page("Кадр");
        foreach (var line in Sliders) {
            var a = line.Split('|'); int value; s.Adj.TryGetValue(a[0], out value);
            Slider(adjust, a[1], a[0] == "noise" || a[0] == "vignette" ? 0 : -100, 100, value, x => s.Adj[a[0]] = x);
        }
        var red = new CheckBox { Text = "Убрать покраснения", Appearance = Appearance.Button, AutoSize = true, Checked = s.Red };
        red.CheckedChanged += (o, e) => { s.Red = red.Checked; Draw(); };
        face.Controls.Add(red);
        Slider(face, "Сила эффекта", 0, 100, s.RedPower, x => s.RedPower = x);
        Slider(face, "Размер области", 10, 80, s.Size, x => s.Size = x);
        face.Controls.Add(new Label { AutoSize = true, Text = "Нажмите на лицо на большом фото, чтобы выбрать область." });
        Slider(filterStripHost(), "Сила фильтра", 0, 100, s.Power, x => s.Power = x);
        Btn(frame, "Повернуть", () => Turn(RotateFlipType.Rotate90FlipNone));
        Btn(frame, "Отразить", () => Turn(RotateFlipType.RotateNoneFlipX));
        Btn(frame, "Обрезать 1:1", () => Crop(1f));
        Btn(frame, "Обрезать 4:5", () => Crop(.8f));
        Btn(frame, "Обрезать 16:9", () => Crop(16f / 9));
        tabs.SelectedIndex = selected;
        building = false;
    }

    Control filterStripHost() {
        var host = new Panel { Dock = DockStyle.Top, Height = 68 };
        filterStrip.Parent.Controls.Add(host);
        return host;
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
                s = new State(); BuildTabs(); Prepare();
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
        Font = new Font("Segoe UI", 10); StartPosition = FormStartPosition.CenterScreen;
        view.Dock = DockStyle.Fill; view.SizeMode = PictureBoxSizeMode.Zoom; view.BackColor = Color.FromArgb(32, 34, 38);
        tabs.Dock = DockStyle.Bottom; tabs.Height = 290;
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44 };
        Btn(top, "Открыть фото", Open);
        Btn(top, "Сохранить", Save);
        Btn(top, "Сбросить", () => { if (first == null) return; s = new State(); original = first; BuildTabs(); Prepare(); });
        var before = Btn(top, "Удерживать: оригинал", () => { });
        before.MouseDown += (o, e) => { if (preview != null) Show(preview); };
        before.MouseUp += (o, e) => Draw();
        Controls.Add(view); Controls.Add(tabs); Controls.Add(top);
        BuildTabs();
        tabs.SelectedIndexChanged += (o, e) => Thumbs();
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
