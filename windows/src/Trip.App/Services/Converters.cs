using System.Globalization;
using System.Windows;
using System.Windows.Data;
namespace Trip.App.Services;
public sealed class InverseBoolConverter : IValueConverter { public object Convert(object value, Type t, object p, CultureInfo c) => value is true ? Visibility.Collapsed : Visibility.Visible; public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException(); }
public sealed class EqualsVisibilityConverter : IValueConverter { public object Convert(object value, Type t, object p, CultureInfo c) => Equals(value?.ToString(), p?.ToString()) ? Visibility.Visible : Visibility.Collapsed; public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException(); }
public sealed class CommandParameterConverter : IValueConverter { public object Convert(object value, Type t, object p, CultureInfo c) => p + "|" + value; public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException(); }
