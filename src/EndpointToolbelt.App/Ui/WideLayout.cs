using System.Windows;
using System.Windows.Controls;

namespace EndpointToolbelt.App.Ui;

/// <summary>
/// The list and its detail side by side on a wide window. Below the breakpoint every page is one
/// column, exactly as on the default window; from the breakpoint on, the pages that hold a list (Home's
/// health checks, the app path, For IT support) show the list on the left and the chosen item on the
/// right, each scrolling on its own and filling the height. The widths are device-independent units
/// of the width the page area has, so the display scale is already in them: a 1920 pixel screen at
/// 150 % (1280 units) stays one column, the same screen at 125 % (1536 units) goes wide.
/// </summary>
internal static class WideLayout
{
    /// <summary>The page area is at least this wide: the list and its detail go side by side.</summary>
    public const double EnterWidth = 1300;

    /// <summary>A wide page area goes back to one column only below this width, so a width at the breakpoint never flips the layout to and fro.</summary>
    public const double LeaveWidth = 1260;

    /// <summary>The column of a page with a list and its detail on a wide window, centered as the readable column is.</summary>
    public const double ContentMaxWidth = 1600;

    /// <summary>The room between the list and its detail.</summary>
    public const double Gap = 24;

    /// <summary>Whether the layout is wide at <paramref name="width"/>, given whether it was: a little hysteresis around the breakpoint.</summary>
    public static bool Wide(bool wasWide, double width)
    {
        if (double.IsNaN(width) || width <= 0) { return wasWide; }
        return wasWide ? width >= LeaveWidth : width >= EnterWidth;
    }

    /// <summary>
    /// Puts a page's two panes side by side (wide) or one below the other (one column, as before).
    /// The page is a grid of two columns and two rows; the list pane is in the first cell. Wide, the
    /// detail pane takes the second column with <paramref name="detailShare"/> of the width, and both
    /// panes fill the height and scroll on their own; in one column the detail pane is the second row
    /// and nothing scrolls but the page itself.
    /// </summary>
    public static void Split(Grid page, ScrollPane list, ScrollPane detail, bool wide, double detailShare, double detailTop = 0)
    {
        page.ColumnDefinitions[0].Width = new GridLength(1 - detailShare, GridUnitType.Star);
        page.ColumnDefinitions[1].Width = wide ? new GridLength(detailShare, GridUnitType.Star) : new GridLength(0);
        page.RowDefinitions[0].Height = wide ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        page.RowDefinitions[1].Height = GridLength.Auto;
        Grid.SetRow(detail, wide ? 0 : 1);
        Grid.SetColumn(detail, wide ? 1 : 0);
        var room = ScrollPane.Room;
        detail.Margin = wide ? new Thickness(Gap - room, detailTop - room, -room, -room) : new Thickness(-room);
        list.Scrolls = wide;
        detail.Scrolls = wide;
    }
}

/// <summary>
/// One pane of a page that can show its list and detail side by side. In one column it is only a
/// frame around its content: no scroll viewer at all (its template is a plain content presenter), so
/// the mouse wheel, the keys and a control brought into view reach the page's own scroll viewer
/// exactly as before, and it is not in the UI Automation tree. Side by side its template holds a
/// scroll viewer that fills the pane and scrolls on its own. The content sits a few units inside the
/// pane, which gives them back with its negative margin, so a focus ring at the edge is never cut off
/// by that scroll viewer's clip.
/// </summary>
public sealed class ScrollPane : ContentControl
{
    /// <summary>The room around the content for focus rings (the content's margin, given back by the pane's negative margin).</summary>
    internal const double Room = 4;

    private const string ScrollPart = "PART_PaneScroll";

    private static readonly ControlTemplate Plain = MakePlain();
    private static readonly ControlTemplate Scrolling = MakeScrolling();

    private bool _scrolls;

    public ScrollPane()
    {
        Focusable = false;
        IsTabStop = false;
        Margin = new Thickness(-Room);
        Template = Plain;
    }

    /// <summary>The pane scrolls on its own (side by side); false in one column, where it holds no scroll viewer.</summary>
    public bool Scrolls
    {
        get => _scrolls;
        set
        {
            if (_scrolls == value) { return; }
            _scrolls = value;
            Template = value ? Scrolling : Plain;
        }
    }

    /// <summary>The pane's own scroll viewer while it scrolls; null in one column.</summary>
    internal ScrollViewer Scroller
    {
        get
        {
            if (!_scrolls) { return null; }
            ApplyTemplate();
            return Template?.FindName(ScrollPart, this) as ScrollViewer;
        }
    }

    /// <summary>Back to the top of the pane (a new choice shows its detail from its start); nothing in one column.</summary>
    public void ScrollToTop() => Scroller?.ScrollToTop();

    // The content sits Room inside the pane: a focus ring at the content's edge stays whole.
    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (newContent is FrameworkElement content) { content.Margin = new Thickness(Room); }
    }

    private static ControlTemplate MakePlain()
    {
        var template = new ControlTemplate(typeof(ScrollPane)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        template.Seal();
        return template;
    }

    private static ControlTemplate MakeScrolling()
    {
        var scroll = new FrameworkElementFactory(typeof(ShownOnlyScrollViewer), ScrollPart);
        scroll.SetValue(FocusableProperty, false);
        scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        scroll.SetValue(ContentProperty, new TemplateBindingExtension(ContentProperty));
        var template = new ControlTemplate(typeof(ScrollPane)) { VisualTree = scroll };
        template.Seal();
        return template;
    }
}
