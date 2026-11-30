using System;
using System.Globalization;
using System.Windows.Data;

namespace VibeShift;

/// <summary>
/// A game in the Settings lists, by its file name, with its folder when that says more (see Format.FileLabel). A full
/// path in one piece was cut off before it reached the name.
/// </summary>
public sealed class PathPart : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        VibeShift.Core.Format.FileLabel(value as string ?? "");

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
