using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace PadDesk;

internal static class Palette
{
    static readonly Dictionary<string, string> Dark = new()
    {
        ["Bg"] = "#121520",
        ["Rail"] = "#191D2B",
        ["Panel"] = "#1E2333",
        ["Ink"] = "#EFF2FD",
        ["Sub"] = "#B6BFD6",
        ["Quiet"] = "#A0AAC5",
        ["Line"] = "#323A50",
        ["Accent"] = "#7276EF",
        ["AccentText"] = "#B2B6FF",
        ["Tint"] = "#303558",
        ["Hover"] = "#272D40",
        ["Good"] = "#66DFB9",
        ["GoodBg"] = "#183B36",
        ["Warn"] = "#FFBB67",
        ["Danger"] = "#FF919D",
        ["SwitchOff"] = "#505B77",
        ["Grid"] = "#313950",
        ["Plot"] = "#191E2F"
    };
    static bool SystemDark()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; }
        catch { return false; }
    }
    public static bool IsDark { get; private set; }
    public static void Apply(ThemeMode mode)
    {
        IsDark = mode == ThemeMode.Dark || (mode == ThemeMode.System && SystemDark());
        var resources = Application.Current.Resources;
        foreach (var pair in Dark)
        {
            if (IsDark) resources[pair.Key] = Ui.ColorBrush(pair.Value);
            else resources.Remove(pair.Key);
        }
    }
}
internal static class Ui
{
    public static bool English { get; private set; }
    public static void SetLanguage(InterfaceLanguage language) =>
        English = language == InterfaceLanguage.English || (language == InterfaceLanguage.System &&
            System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "zh");
    public static string T(string chinese, string english) => English ? english : chinese;
    public static string ProfileLabel(Profile profile) =>
        profile.Name == "桌面默认" && English ? "Desktop" : profile.Name;
    public static string PadLabel(PadKey key) => English && (key & Pad.Sticks) != 0
        ? string.Join(" + ", Pad.Parts(key).Select(k => k switch
            { PadKey.LeftStick => "Left stick", PadKey.RightStick => "Right stick", _ => Pad.Name(k) }))
        : Pad.Name(key);
    public static Brush ColorBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b;
    }
    public static Brush Brush(string name) => (Brush)Application.Current.FindResource(name);
    public static Style Style(string name) => (Style)Application.Current.FindResource(name);
    public static void Color(FrameworkElement e, DependencyProperty prop, string name) => e.SetResourceReference(prop, name);
    public static T Margin<T>(this T e, double left = 0, double top = 0, double right = 0, double bottom = 0) where T : FrameworkElement
    { e.Margin = new Thickness(left, top, right, bottom); return e; }
    public static T Named<T>(this T e, string name) where T : FrameworkElement
    { AutomationProperties.SetName(e, name); return e; }
    public static T Tip<T>(this T e, string text) where T : FrameworkElement
    { e.ToolTip = text; ToolTipService.SetInitialShowDelay(e, 250); return e; }
    public static TextBlock Text(string message, double size = 14, string color = "Ink", FontWeight? weight = null, bool wrap = false)
    {
        var t = new TextBlock
        {
            Text = message,
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis
        };
        Color(t, TextBlock.ForegroundProperty, color);
        return t;
    }
    public static TextBlock Icon(string glyph, double size = 17, string color = "Sub")
    {
        var t = Text(glyph, size, color); t.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        t.TextTrimming = TextTrimming.None; return t;
    }
    public static Image Logo(double size)
    {
        var frames = BitmapDecoder.Create(new Uri("pack://application:,,,/PadDesk;component/Assets/PadDesk.ico"),
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames;
        var image = new Image { Width = size, Height = size, Source = frames.OrderByDescending(f => f.PixelWidth).First() };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }
    public static Button Btn(string label, Action click, string? style = null)
    {
        var b = new Button { Content = label };
        if (style != null) b.Style = Style(style);
        b.Click += (_, _) => click();
        return b.Named(label);
    }
    public static Button IconBtn(string glyph, string hint, Action click)
    {
        var b = Btn(hint, click, "Flat"); b.Content = Icon(glyph, 16); b.Width = 34; b.Height = 32;
        return b.Tip(hint);
    }
    public static CheckBox Switch(bool initial, Action<bool> on, string name)
    {
        var c = new CheckBox { IsChecked = initial };
        c.Click += (_, _) => on(c.IsChecked == true);
        return c.Named(name);
    }
    public static ComboBox Choice(string[] entries, int selected, Action<int> on, double width = 170)
    {
        var c = new ComboBox { ItemsSource = entries, SelectedIndex = selected, VerticalAlignment = VerticalAlignment.Center };
        if (width > 0) c.Width = width;
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) on(c.SelectedIndex); };
        return c;
    }
    public static StackPanel Stack(params UIElement[] children)
    { var p = new StackPanel(); foreach (var e in children) p.Children.Add(e); return p; }
    public static StackPanel Row(params UIElement[] children)
    { var p = Stack(children); p.Orientation = Orientation.Horizontal; p.VerticalAlignment = VerticalAlignment.Center; return p; }
    public static Grid Split(UIElement a, UIElement b, bool equal = false)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new());
        g.ColumnDefinitions.Add(new() { Width = equal ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        g.Children.Add(a); g.Children.Add(b); Grid.SetColumn(b, 1); return g;
    }
    public static Grid Leading(UIElement a, UIElement b)
    {
        var g = Split(a, b); g.ColumnDefinitions[0].Width = GridLength.Auto;
        g.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star); return g;
    }
    public static Grid Two(UIElement a, UIElement b, double gap = 16)
    {
        if (a is FrameworkElement fa) fa.Margin = new Thickness(0, 0, gap / 2, 0);
        if (b is FrameworkElement fb) fb.Margin = new Thickness(gap / 2, 0, 0, 0);
        return Split(a, b, true);
    }
    public static Border Box(UIElement content, string bg = "Panel", double radius = 14, double padding = 20, bool line = true)
    {
        var b = new Border
        {
            Child = content,
            CornerRadius = new CornerRadius(radius),
            Padding = new Thickness(padding),
            BorderThickness = new Thickness(line ? 1 : 0)
        };
        Color(b, Border.BackgroundProperty, bg);
        if (line) Color(b, Border.BorderBrushProperty, "Line");
        return b;
    }
    public static Border Pill(string label, string color = "AccentText", string bg = "Tint")
    {
        var b = Box(Text(label, 12, color, FontWeights.Medium), bg, 6, 0, false);
        b.Padding = new Thickness(9, 4, 9, 4); b.VerticalAlignment = VerticalAlignment.Center;
        b.HorizontalAlignment = HorizontalAlignment.Left; return b;
    }
    public static Border Line(double margin = 12)
    {
        var b = new Border { Height = 1, Margin = new Thickness(0, margin, 0, margin) };
        Color(b, Border.BackgroundProperty, "Line"); return b;
    }
    public static StackPanel Labels(string title, string? hint = null, double size = 14)
    {
        var p = Stack(Text(title, size, "Ink", FontWeights.SemiBold));
        if (!string.IsNullOrWhiteSpace(hint)) p.Children.Add(Text(hint, 12.5, "Sub", wrap: true).Margin(top: 5));
        p.VerticalAlignment = VerticalAlignment.Center; return p;
    }
    public static FrameworkElement Option(string title, string? hint, FrameworkElement control)
    {
        control.Named(title); control.VerticalAlignment = VerticalAlignment.Center;
        return Split(Labels(title, hint).Margin(right: 18), control);
    }
    public static FrameworkElement Section(string glyph, string title)
        => Row(Icon(glyph, 17, "AccentText").Margin(right: 9), Text(title, 16, "Ink", FontWeights.SemiBold));
    public static Border Group(string glyph, string title, params UIElement[] children)
    {
        var stack = Stack(Section(glyph, title).Margin(bottom: 18));
        foreach (var child in children) { if (stack.Children.Count > 1) stack.Children.Add(Line(14)); stack.Children.Add(child); }
        return Box(stack).Margin(bottom: 16);
    }
    public static ScrollViewer Scroll(UIElement content)
        => new()
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly
        };
    public static void DialogStyle(Window w, Window owner, string title, double width, double height)
    {
        w.Style = (Style)Application.Current.FindResource(typeof(Window));
        w.Owner = owner; w.Title = title; w.ShowInTaskbar = false; w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        w.Width = Math.Min(width, SystemParameters.WorkArea.Width - 32); w.Height = Math.Min(height, SystemParameters.WorkArea.Height - 40);
        w.MinWidth = Math.Min(w.Width, 540); w.MinHeight = Math.Min(w.Height, 380);
        w.Icon = owner.Icon;
    }
    public static bool Confirm(Window owner, string text, string title = "PadDesk") =>
        MessageBox.Show(owner, text, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    public static void Inform(Window owner, string text) => MessageBox.Show(owner, text, "PadDesk", MessageBoxButton.OK, MessageBoxImage.Information);
    public static string? AskName(Window owner, string title, string value)
    {
        var dialog = new Window();
        DialogStyle(dialog, owner, title, 430, 218); dialog.ResizeMode = ResizeMode.NoResize;
        var name = new TextBox { Text = value, MaxLength = 40, FontSize = 14 };
        var submit = Btn("确定", () => { if (!string.IsNullOrWhiteSpace(name.Text)) dialog.DialogResult = true; }, "Primary");
        submit.IsDefault = true;
        var cancel = Btn("取消", () => dialog.Close()); cancel.IsCancel = true;
        var row = Row(cancel, submit.Margin(left: 10)); row.HorizontalAlignment = HorizontalAlignment.Right;
        dialog.Content = Stack(Text("方案名称", 14, "Ink", FontWeights.SemiBold), name.Margin(top: 12, bottom: 20), row).Margin(24, 22, 24, 14);
        dialog.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        return dialog.ShowDialog() == true ? name.Text.Trim() : null;
    }
}
