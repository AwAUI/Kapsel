global using AwAUI.UI;
global using AwA.Arc;
global using Kapsel.Core;
global using AwAUI.Svg;
global using L = AwAUI.Icons.Lucide.LucideIcons;
global using static Kapsel.Desktop.Controls;

namespace Kapsel.Desktop;

internal static class Controls
{
    public static Div Box(string css, params Node[] nodes) => new() { Class = css, Children = new NodeList(nodes) };
    public static Div Col(params Node[] nodes) => Box("kp-stack", nodes);
    public static Div Row(params Node[] nodes) => Box("kp-row", nodes);
    public static Div Pair(params Node[] nodes) => Box("kp-pair", nodes);
    public static Div Grow(params Node[] nodes) => Box("kp-grow kp-col", nodes);
    public static Div Spread(Node first, params Node[] rest) => Row([Grow(first), .. rest]);
    public static Div Line() => Box("kp-separator");
    public static Text T(string text, string css = "kp-label") => new(text) { Class = css };
    public static Text Note(string text) => T(text, "kp-note");
    public static Text Caption(string text) => T(text, "kp-small-note");
    public static Text Heading(string text) => T(text, "kp-section");
    public static Text Clip(string text, string css = "kp-label") => T(text, css + " kp-clip");
    public static Icon Glyph(SvgDocument icon, int size = 17) => new(icon) { Size = size + "px" };
    public static Div Pill(string text, string tone = "", SvgDocument? icon = null) => Box("kp-pill " + tone, icon == null ? [T(text, "")] : [Glyph(icon, 15), T(text, "")]);
    public static Node Button(string label, Action click, bool primary = false, bool disabled = false, string css = "", SvgDocument? icon = null) => new AwA.Arc.Button
    {
        Class = "kp-btn " + (primary ? "kp-primary " : "") + css,
        Variant = primary ? ButtonVariant.Primary : ButtonVariant.Secondary,
        OnClick = _ => click(),
        Disabled = disabled,
        Children = icon == null ? [label] : [Glyph(icon, 16), new Text(label)]
    };
    public static Node Clickable(string label, string cls, Action click, params Node[] children) => new AwAUI.UI.Button
    {
        Class = cls,
        AriaLabel = label,
        Children = new NodeList(children),
        OnClick = _ => click(),
        TabIndex = 0
    };
    public static Node Link(string label, Action click, SvgDocument? icon = null, string css = "") => Clickable(label, "kp-text-btn " + css, click,
        icon == null ? [new Text(label)] : [Glyph(icon, 16), new Text(label)]);
    public static Node IconButton(string label, SvgDocument icon, Action click, string css = "kp-muted") => Clickable(label, "kp-text-btn " + css, click, Glyph(icon));
    public static Node Check(string title, bool selected, Action<bool> set, bool locked = false, bool mixed = false) => new Checkbox
    { Label = title, Checked = selected, CheckedChanged = set, Disabled = locked, Indeterminate = mixed };
    public static Node Toggle(string title, bool selected, Action<bool> set) => new Switch { Label = title, Checked = selected, CheckedChanged = set };
    public static Node Choose(string? value, Action<string> set, params (string Id, string Text)[] choices) => new Select
    {
        Class = "kp-control",
        Value = value ?? "",
        Options = choices.Select(c => new SelectOption(c.Id, c.Text)).ToArray(),
        ValueChanged = set,
        Placeholder = "请选择"
    };
    public static Node Tabs(string value, Action<string> set, params (string Id, string Text)[] items) => Box("kp-tabbar", items.Select(i =>
        Clickable(i.Text, i.Id == value ? "kp-tab kp-tab-active" : "kp-tab", () => set(i.Id), new Text(i.Text))).ToArray());
    public static Node Input(string? value, Action<string> change, string hint = "", bool invalid = false, Action? submit = null) => new AwA.Arc.Input
    { Class = "kp-control", Value = value ?? "", Placeholder = hint, ValueChanged = change, Invalid = invalid, OnSubmit = submit is null ? null : _ => submit() };
    public static Node Field(string label, Node control, string? error = null) => Box("kp-field", error == null ? [T(label), control] : [T(label), control, T(error, "kp-error")]);
    public static Node Blank(SvgDocument icon, string title, string detail, Node button) => Box("kp-blank", Box("kp-box", Glyph(icon, 23)), Heading(title), Note(detail), button);
    public static Node Panel(string title, params Node[] children) => Box("kp-sheet", [Heading(title), .. children]);
    public static Node Card(string title, string detail, SvgDocument icon, Action click, bool active = false) => Clickable(title, "kp-card-btn" + (active ? " kp-current" : ""), click,
        Glyph(icon, 19), Grow(Clip(title, "kp-medium"), Clip(detail, "kp-caption")), Glyph(L.ChevronRight, 16));
    public static string SizeText(long bytes) => bytes switch { < 1024 => $"{bytes} B", < 1048576 => $"{bytes / 1024d:0.#} KB", _ => $"{bytes / 1048576d:0.#} MB" };
    public static SvgDocument Symbol(string path) => SvgDocument.Parse($"<svg viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='1.8' stroke-linecap='round' stroke-linejoin='round'><path d='{path}'/></svg>");
    public static readonly SvgDocument Package = Symbol("M12 2 3 7v10l9 5 9-5V7L12 2Zm-9 5 9 5 9-5m-9 5v10M7.5 4.5l9 5");
    public static readonly SvgDocument Shield = Symbol("M12 2 3.5 5.5V12C3.5 17.2 9 20.7 12 22c3-1.3 8.5-4.8 8.5-10V5.5L12 2Zm-4 10 2.7 2.7 5.5-6");
    public static readonly SvgDocument History = Symbol("M3 11a9 9 0 1 1 2 7M3 5v6h6m3-4v5l4 2");
    public static readonly SvgDocument Install = Symbol("M6 3h12v18H6zM9 8h6m-6 6 2 2 4-5");
    public static readonly SvgDocument ConsoleIcon = Symbol("M3 6l6 6-6 6m9 0h9");
    public static readonly SvgDocument SaveIcon = Symbol("M4 3h12l5 5v13H3V3h1Zm3 0v6h9V3M7 21v-8h10v8");
    public static readonly SvgDocument Play = Symbol("M6 4l14 8-14 8z");
}
