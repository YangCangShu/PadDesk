using System.Globalization;
using System.Windows.Input;
using static PadDesk.Core.PadKey;

namespace PadDesk;

internal sealed class ControllerView : FrameworkElement
{
    static readonly Dictionary<string, Brush> Paints = [];
    static readonly Dictionary<string, Geometry> Paths = [];
    static Brush Paint(string value)
    {
        if (value[0] != '#') return Ui.Brush(value);
        if (!Paints.TryGetValue(value, out var b)) Paints[value] = b = Ui.ColorBrush(value);
        return b;
    }
    static Pen Stroke(string color, double width = 1)
    {
        var p = new Pen(Paint(color), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        p.Freeze(); return p;
    }
    static Brush Fade(string top, string bottom)
    {
        var b = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top),
            (Color)ColorConverter.ConvertFromString(bottom), 90);
        b.Freeze(); return b;
    }
    static Geometry Path(string value)
    {
        if (!Paths.TryGetValue(value, out var g)) { g = Geometry.Parse(value); g.Freeze(); Paths[value] = g; }
        return g;
    }
    static readonly Brush Body = Fade("#444A5D", "#202432"), Rim = Fade("#111522", "#353A4B"),
        Cap = Fade("#484F63", "#292E3F"), Trigger = Fade("#555C72", "#24293B");
    static readonly Geometry Outline = Path("M 311,65 C 333,63 348,70 370,71 L 470,71 C 492,70 507,63 529,65 C 566,67 582,90 598,129 C 614,171 637,246 622,289 C 618,302 610,309 596,309 C 575,309 559,281 539,258 Q 521,234 500,234 L 340,234 Q 319,234 301,258 C 281,281 265,309 244,309 C 230,309 222,302 218,289 C 203,246 226,171 242,129 C 258,90 274,67 311,65 Z");
    static readonly Typeface Regular = new(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
    static readonly Typeface Bold = new(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    readonly List<(PadKey Key, Rect Hit)> regions = [];
    readonly Profile profile;
    readonly Action<PadKey> edit;
    InputSnapshot state = InputSnapshot.Empty;
    PadKey hover, active;
    public ControllerView(Profile profile, Action<PadKey> edit)
    {
        this.profile = profile; this.edit = edit;
        Width = 840; Height = 330; Focusable = false;
        MouseMove += (_, e) => Change(Hit(e.GetPosition(this)));
        MouseLeave += (_, _) => Change(None);
        MouseLeftButtonUp += (_, e) => { var k = Hit(e.GetPosition(this)); if (k != None) edit(k); };
        this.Named(Ui.T("手柄示意图，点击按键更改绑定", "Controller. Select a button to remap it."));
    }
    public Viewbox Visual(double max = 364) => new() { Child = this, MaxHeight = max, Stretch = Stretch.Uniform };
    void Change(PadKey key)
    {
        if (key == hover) return;
        hover = key; Cursor = key == None ? Cursors.Arrow : Cursors.Hand;
        ToolTip = key == None ? null : Ui.PadLabel(key) + "  ·  " + ActionLibrary.Bound(profile, key) + Ui.T("    点击改键", "    Click to edit");
        InvalidateVisual();
    }
    PadKey Hit(Point p)
    {
        foreach (var (key, box) in regions) if (box.Contains(p)) return key;
        return None;
    }
    public void Update(InputSnapshot value)
    {
        if (state.Frame != value.Frame || state.Buttons != value.Buttons || state.Connected != value.Connected) InvalidateVisual();
        state = value;
        active = value.Active(profile);
    }
    bool Lit(PadKey key) => hover == key || (active & key) != 0;
    void TextAt(DrawingContext d, string text, double x, double y, double size, string color, bool bold = false, double max = 200)
    {
        var f = new FormattedText(text, CultureInfo.GetCultureInfo(Ui.English ? "en-US" : "zh-CN"), FlowDirection.LeftToRight,
            bold ? Bold : Regular, size, Paint(color), VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = max, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };
        d.DrawText(f, new(x - max / 2, y - f.Height / 2));
    }
    void Button(DrawingContext d, PadKey k, double x, double y, string name, string ink, double r = 14)
    {
        bool lit = Lit(k);
        var center = new Point(x, y);
        d.DrawEllipse(Paint("#1A1D28"), null, new(x, y + 2), r + 2, r + 2);
        d.DrawEllipse(lit ? Paint("Accent") : Cap, Stroke(lit ? "#D8DAFF" : "#555B6B", 1.2), center, r, r);
        if (name.Length > 0) TextAt(d, name, x, y, r + 1, lit ? "#FFFFFF" : ink, true);
        regions.Add((k, new Rect(x - r - 1, y - r - 1, r * 2 + 2, r * 2 + 2)));
    }
    void Stick(DrawingContext d, double x, double y, PadKey axis, PadKey button, System.Numerics.Vector2 movement)
    {
        var center = new Point(x, y);
        var lit = Lit(axis) || Lit(button);
        d.DrawEllipse(Paint("#1D2030"), Stroke("#55596A", 1.4), center, 34, 34);
        d.DrawEllipse(Rim, Stroke(lit ? "#969BFF" : "#141822", 2), center, 30.5, 30.5);
        var head = new Point(x + movement.X * 9, y - movement.Y * 9);
        d.DrawEllipse(Paint("#141721"), null, new(head.X, head.Y + 1), 24, 24);
        d.DrawEllipse(Lit(button) ? Paint("Accent") : Cap, Stroke(lit ? "#C5C9FF" : "#606677", 1.5), head, 23, 23);
        d.DrawEllipse(Paint(Lit(button) ? "#6367D6" : "#2D3242"), Stroke("#222635", 1.4), head, 17.8, 17.8);
        for (int j = 0; j < 16; j++)
        {
            double a = j * Math.PI / 8;
            d.DrawEllipse(Paint("#5A6071"), null, new(head.X + Math.Sin(a) * 20.6, head.Y + Math.Cos(a) * 20.6), .85, .85);
        }
        regions.Add((button, new Rect(x - 15, y - 15, 30, 30)));
        regions.Add((axis, new Rect(x - 34, y - 34, 68, 68)));
    }
    void Shoulder(DrawingContext d, bool right)
    {
        var t = right ? RT : LT;
        var b = right ? RB : LB;
        var val = right ? state.Frame.RT : state.Frame.LT;
        double x = right ? 535 : 305;
        var trigger = new Rect(x - 29, 17 + val * 7, 58, 52);
        d.DrawRoundedRectangle(Lit(t) ? Paint("Accent") : Trigger, Stroke("#262938"), trigger, 19, 19);
        TextAt(d, Ui.PadLabel(t), x, 33 + val * 7, 12.5, "#F2F3FF", true);
        var shoulder = new Rect(x - 46, 48, 92, 42);
        d.DrawRoundedRectangle(Lit(b) ? Paint("Accent") : Trigger, Stroke("#191B27"), shoulder, 20, 20);
        TextAt(d, Ui.PadLabel(b), x, 57.5, 11.5, "#F2F3FF", true);
        regions.Add((b, new Rect(x - 47, 48, 94, 34)));
        regions.Add((t, new Rect(x - 31, 12, 62, 36)));
    }
    void Callout(DrawingContext d, PadKey key, string symbol, double y, bool right, Point end)
    {
        bool lit = Lit(key);
        var x = right ? 680 : 6;
        double from = right ? x : x + 154;
        double elbow = right ? 654 : 186;
        string line = lit ? "Accent" : "SwitchOff";
        var geom = new StreamGeometry();
        using (var g = geom.Open())
        {
            g.BeginFigure(new(from, y), false, false);
            g.LineTo(new(elbow, y), true, false);
            g.LineTo(new((elbow + end.X) / 2, end.Y), true, false);
            g.LineTo(end, true, false);
        }
        geom.Freeze();
        d.DrawGeometry(null, Stroke(line, 1.15), geom);
        d.DrawEllipse(Paint(line), null, new(from, y), 2.6, 2.6);
        var hit = new Rect(x, y - 19, 154, 38);
        d.DrawRoundedRectangle(Paint(lit ? "Tint" : "Panel"), Stroke(lit ? "Accent" : "Line"), hit, 9, 9);
        d.DrawRoundedRectangle(Paint(lit ? "Accent" : "Hover"), null, new Rect(x + 7, y - 13, 35, 26), 6, 6);
        TextAt(d, symbol, x + 24.5, y, 12.5, lit ? "#FFFFFF" : "Sub", true);
        TextAt(d, ActionLibrary.Bound(profile, key), x + 96, y, 14, lit ? "AccentText" : "Ink", false, 101);
        regions.Add((key, hit));
    }
    protected override void OnRender(DrawingContext d)
    {
        regions.Clear();
        d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 840, 330));
        Callout(d, LT, "LT", 42, false, new(283, 33));
        Callout(d, LB, "LB", 120, false, new(270, 64));
        Callout(d, LeftStick, "L", 198, false, new(302, 146));
        Callout(d, L3, "L3", 276, false, new(317, 188));
        Callout(d, RT, "RT", 42, true, new(557, 33));
        Callout(d, RB, "RB", 120, true, new(570, 64));
        Callout(d, RightStick, "R", 198, true, new(509, 207));
        Callout(d, R3, "R3", 276, true, new(485, 224));
        d.PushTransform(new TranslateTransform(0, 8));
        d.DrawGeometry(Paint(Palette.IsDark ? "#30101420" : "#120D1835"), null, Outline);
        d.Pop();
        Shoulder(d, false); Shoulder(d, true);
        d.DrawGeometry(Body, Stroke("#181D2A", 2.3), Outline);
        d.DrawGeometry(null, Stroke("#666B80", 1.2), Path("M 250,115 Q 270,67 311,67 Q 335,66 368,73 L472,73 Q505,66 529,67 Q570,67 590,115"));
        d.DrawGeometry(Paint("#30212A3B"), null, Path("M224,261 Q228,203 254,143 Q250,204 304,244 Q291,260 265,294 Q234,324 224,261 M616,261 Q612,203 586,143 Q590,204 536,244 Q549,260 575,294 Q606,324 616,261"));
        d.DrawGeometry(null, Stroke("#51576A", 1.1), Path("M254,146 Q253,203 306,243 M586,146 Q587,203 534,243"));
        d.DrawEllipse(Paint("#171C2A"), Stroke("#62687B"), new(420, 99), 17, 17);
        d.DrawEllipse(Paint(state.Connected ? "#E1FFF6" : "#BDC6DA"), null, new(420, 99), 13.2, 13.2);
        d.DrawGeometry(Paint("#343B54"), null, Path("M409,105 Q410,93 417,99 Q420,100 423,99 Q430,93 431,105 L427,105 L424,102 L416,102 L413,105 Z"));
        d.DrawEllipse(Paint("#454C62"), null, new(420, 94), 2.1, 2.1);
        Button(d, View, 387, 140, "", "", 11);
        Button(d, PadKey.Menu, 453, 140, "", "", 11);
        d.DrawRectangle(null, Stroke("#F3F5FF", 1.2), new(382, 136, 7, 6));
        d.DrawRectangle(Paint(Lit(View) ? "Accent" : "#393F54"), Stroke("#F3F5FF", 1.2), new(385, 139, 7, 6));
        for (int y = 137; y <= 143; y += 3) d.DrawLine(Stroke("#E3E6F2", 1.3), new(448, y), new(458, y));
        d.DrawRoundedRectangle(Paint("#242939"), Stroke("#575D72"), new(405, 164, 30, 13), 6, 6);
        d.DrawLine(Stroke("#868EA6", 1.3), new(415, 170), new(425, 170));
        Stick(d, 306, 139, LeftStick, L3, state.Frame.Left);
        Stick(d, 479, 201, RightStick, R3, state.Frame.Right);
        d.DrawEllipse(Paint("#24293B"), Stroke("#575E70", 1.3), new(361, 201), 32, 32);
        d.DrawGeometry(Cap, Stroke("#181B29", 1.6), Path("M352,174 H370 V192 H388 V210 H370 V228 H352 V210 H334 V192 H352 Z"));
        foreach (var (k, x, y, angle) in new[] { (Up, 361, 184, 0), (Down, 361, 218, 180), (Left, 344, 201, -90), (Right, 378, 201, 90) })
        {
            d.PushTransform(new TranslateTransform(x, y));
            d.PushTransform(new RotateTransform(angle));
            if (Lit(k)) d.DrawRoundedRectangle(Paint("Accent"), null, new(-8, -9, 16, 17), 3, 3);
            d.DrawGeometry(Paint(Lit(k) ? "#FFFFFF" : "#9099B3"), null, Path("M-4,1 L0,-3 L4,1 Z"));
            d.Pop(); d.Pop();
            regions.Add((k, new(x - 9, y - 9, 18, 18)));
        }
        Button(d, Y, 531, 107, "Y", "#F6CC59");
        Button(d, A, 531, 167, "A", "#75E3A2");
        Button(d, X, 501, 137, "X", "#7DBDFF");
        Button(d, B, 561, 137, "B", "#FF858D");
    }
}
