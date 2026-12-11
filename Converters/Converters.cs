using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Markup;
using RepoNotes.Services;

namespace RepoNotes.Converters;

public class MarkdownToFlowDocumentConverter : IValueConverter
{
    private static readonly ConcurrentDictionary<string, string> XamlCache = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var text = value as string ?? "";
        if (text.Length == 0)
            return MarkdownRenderer.Render("", compactImages: true);

        if (XamlCache.TryGetValue(text, out var cachedXaml))
        {
            try
            {
                using var sr = new StringReader(cachedXaml);
                using var xr = System.Xml.XmlReader.Create(sr);
                if (XamlReader.Load(xr) is FlowDocument cachedDoc)
                    return cachedDoc;
            }
            catch { }
        }

        var doc = MarkdownRenderer.Render(text, compactImages: true);
        try
        {
            if (XamlCache.Count > 300) XamlCache.Clear();
            var xaml = XamlWriter.Save(doc);
            XamlCache[text] = xaml;
        }
        catch { }

        return doc;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

public class InverseBoolToVisConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool b = value is bool flag && flag;
        return b ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is Visibility vis) return vis != Visibility.Visible;
        return true;
    }
}
