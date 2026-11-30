using System;
using System.Globalization;
using System.IO;
using System.Windows.Data;

namespace VibeShift;

/// <summary>
/// A game in the Settings lists, by its file name; with ConverterParameter=folder, the folder it is in. A full path
/// in one piece was cut off before it reached the name.
/// </summary>
public sealed class PathPart : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string path = value as string ?? "";
        if (parameter as string == "folder") return Path.GetDirectoryName(path) ?? "";
        return Path.GetFileNameWithoutExtension(path) is { Length: > 0 } name ? name : path;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
