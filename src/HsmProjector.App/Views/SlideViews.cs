using System.Globalization;
using System.Windows;
using System.Windows.Data;
using HsmProjector.Core.Projection;

namespace HsmProjector.App.Views;

/// <summary>View-models bound by the slide DataTemplates.</summary>
public sealed record ScriptureView(string Reference, string Text, string Translation, int Page, int TotalPages)
{
    public string PageLabel => TotalPages > 1 ? $"{Page + 1} / {TotalPages}" : "";
}

public sealed record LogoView(string ChurchName, bool Standby)
{
    public Visibility StandbyVisibility => Standby ? Visibility.Visible : Visibility.Collapsed;
}

public sealed record BlankView;

public static class SlideViewFactory
{
    /// <summary>Maps the controller's current state to what the SlideHost should render.</summary>
    public static object ToView(ProjectionController p, string churchName)
    {
        switch (p.Current)
        {
            case ScriptureSlide s:
                return new ScriptureView(s.Reference, p.CurrentPageText ?? s.Text, s.Translation.ToUpperInvariant(), p.Page, p.PageCount);
            case LyricSlide l:
                return new LyricView(l);
            case AnnouncementSlide a:
                return a;
            case BlankSlide:
            case MediaSlide:                                   // the clip layer covers the slide
                return new BlankView();
            case LogoSlide:
                return new LogoView(churchName, Standby: false);
            default:
                return new LogoView(churchName, Standby: true);
        }
    }
}

/// <summary>Lyric slide plus a precomputed "2 / 6" counter.</summary>
public sealed class LyricView
{
    public LyricView(LyricSlide s) { Slide = s; }
    public LyricSlide Slide { get; }
    public string Title => Slide.Title;
    public string Section => Slide.Section;
    public string Text => Slide.Text;
    public string Counter => Slide.Total > 1 ? $"{Slide.Index + 1} / {Slide.Total}" : "";
}

/// <summary>Inserts thin spaces between characters (WPF has no letter-spacing) and upper-cases.</summary>
public sealed class TrackedTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var s = (value as string ?? "").ToUpperInvariant();
        if (s.Length == 0) return "";
        return string.Join(" ", s.Select(c => c.ToString()));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class NotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
