using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;
using Karvon.Claude;

namespace Karvon.Views;

/// <summary><c>{v:L 'English text'}</c>: a text in Karvon's language (English, Russian or Uzbek).</summary>
public sealed class LExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    // Bound to Language with the key as the parameter, so it changes when the language does.
    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new ReflectionBinding(nameof(ClaudeLanguage.Language))
        {
            Source = ClaudeLanguage.Instance,
            Mode = BindingMode.OneWay,
            Converter = KeyConverter.Instance,
            ConverterParameter = Key,
        };

    sealed class KeyConverter : IValueConverter
    {
        public static readonly KeyConverter Instance = new();

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => ClaudeLanguage.Instance.Translate(parameter as string);

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}

/// <summary><c>{v:Tr Path}</c>: a text from the view model ("Working... (3s)", a setting's title) in Karvon's language.</summary>
public sealed class TrExtension(string path) : MarkupExtension
{
    public string Path { get; set; } = path;

    public override object ProvideValue(IServiceProvider serviceProvider) => new MultiBinding
    {
        Converter = TranslateConverter.Instance,
        Mode = BindingMode.OneWay,
        Bindings =
        {
            new ReflectionBinding(Path) { Mode = BindingMode.OneWay },
            new ReflectionBinding(nameof(ClaudeLanguage.Language)) { Source = ClaudeLanguage.Instance },
        },
    };

    sealed class TranslateConverter : IMultiValueConverter
    {
        public static readonly TranslateConverter Instance = new();

        public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
            ClaudeLanguage.Instance.Translate(values.Count > 0 ? values[0]?.ToString() : null);
    }
}

/// <summary>
/// A control's text in Karvon's language, written in English where it is: <c>v:Loc.Text="Build"</c> for <c>Text="Build"</c>,
/// and <c>Header</c>, <c>Content</c>, <c>Tip</c> (the tooltip), <c>PlaceholderText</c>, <c>Watermark</c>, <c>Title</c>. It
/// follows the language as it changes. From code, <c>Loc.SetText(textBlock, "Build")</c>.
/// </summary>
public static class Loc
{
    public static readonly AttachedProperty<string?> TextProperty = Register("Text");
    public static readonly AttachedProperty<string?> HeaderProperty = Register("Header");
    public static readonly AttachedProperty<string?> ContentProperty = Register("Content");
    public static readonly AttachedProperty<string?> TipProperty = Register("Tip", ToolTip.TipProperty);
    public static readonly AttachedProperty<string?> PlaceholderTextProperty = Register("PlaceholderText");
    public static readonly AttachedProperty<string?> WatermarkProperty = Register("Watermark", alias: "PlaceholderText");
    public static readonly AttachedProperty<string?> TitleProperty = Register("Title");

    /// <summary>
    /// One for the target's property of the same name (or <paramref name="target"/>, or <paramref name="alias"/>: Avalonia 12 calls
    /// a TextBox's Watermark PlaceholderText), bound to the text's translation.
    /// </summary>
    static AttachedProperty<string?> Register(string name, AvaloniaProperty? target = null, string? alias = null)
    {
        var property = AvaloniaProperty.RegisterAttached<AvaloniaObject, string?>(name, typeof(Loc));
        property.Changed.AddClassHandler<AvaloniaObject>((element, e) =>
        {
            var to = target ?? AvaloniaPropertyRegistry.Instance.FindRegistered(element, name)
                ?? (alias is null ? null : AvaloniaPropertyRegistry.Instance.FindRegistered(element, alias))
                ?? throw new InvalidOperationException($"{element.GetType().Name} has no {name} to put a text in.");
            if (e.NewValue is string text)
                element.Bind(to, new LExtension(text).ProvideValue(null!) as BindingBase ?? throw new InvalidOperationException());
            else
                element.ClearValue(to);
        });
        return property;
    }

    public static string? GetText(AvaloniaObject element) => element.GetValue(TextProperty);

    public static void SetText(AvaloniaObject element, string? text) => element.SetValue(TextProperty, text);

    public static string? GetHeader(AvaloniaObject element) => element.GetValue(HeaderProperty);

    public static void SetHeader(AvaloniaObject element, string? text) => element.SetValue(HeaderProperty, text);

    public static string? GetContent(AvaloniaObject element) => element.GetValue(ContentProperty);

    public static void SetContent(AvaloniaObject element, string? text) => element.SetValue(ContentProperty, text);

    public static string? GetTip(AvaloniaObject element) => element.GetValue(TipProperty);

    public static void SetTip(AvaloniaObject element, string? text) => element.SetValue(TipProperty, text);

    public static string? GetPlaceholderText(AvaloniaObject element) => element.GetValue(PlaceholderTextProperty);

    public static void SetPlaceholderText(AvaloniaObject element, string? text) => element.SetValue(PlaceholderTextProperty, text);

    public static string? GetWatermark(AvaloniaObject element) => element.GetValue(WatermarkProperty);

    public static void SetWatermark(AvaloniaObject element, string? text) => element.SetValue(WatermarkProperty, text);

    public static string? GetTitle(AvaloniaObject element) => element.GetValue(TitleProperty);

    public static void SetTitle(AvaloniaObject element, string? text) => element.SetValue(TitleProperty, text);
}

/// <summary>A value shown in Karvon's language where the value itself stays English (a list's "All languages", compared in code).</summary>
public static class LocConverters
{
    public static readonly IValueConverter Translate = new FuncValueConverter<string?, string?>(text => text is null ? null : L.T(text));
}
