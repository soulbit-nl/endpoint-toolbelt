using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EndpointToolbelt.App.Core;

namespace EndpointToolbelt.App.Ui;

/// <summary>
/// The wide layout of the main window (<see cref="WideLayout"/>): below the breakpoint every page is
/// the one column of the default window; from the breakpoint on, Home, the app path and For IT support
/// show their list and the chosen item side by side, in a wider column, each pane filling the height
/// and scrolling on its own. A choice in a list never moves the keyboard focus to the detail.
/// </summary>
public partial class MainWindow
{
    // The room the right pane leaves at its top for the mascot (its size and the gap below it).
    private const double MascotRoom = 60;

    // The disk page: never lower than this, and the room it leaves below itself.
    private const double DiskMinHeight = 420;
    private const double DiskBottomRoom = 12;

    private bool _wide;

    // The health check open on a wide Home (its technical name), kept when the rows are made again.
    private string _homeOpenCheck;

    /// <summary>The list and its detail show side by side (the page area is past the breakpoint).</summary>
    internal bool WideShown => _wide;

    /// <summary>The pages that show their list and its detail side by side on a wide window.</summary>
    private static bool SplitsWhenWide(Page page) => page is Page.Home or Page.Apps or Page.It;

    /// <summary>The pages that take the wider column on a wide window (the split pages and Analyze disk space).</summary>
    private static bool WidensWhenWide(Page page) => SplitsWhenWide(page) || page == Page.Disk;

    /// <summary>The page area changed its width (a resize, the drawer, another display scale): one column or side by side.</summary>
    private void UpdateWide()
    {
        var wide = WideLayout.Wide(_wide, MainScroll.ActualWidth);
        if (wide == _wide) { return; }
        ApplyWide(wide);
    }

    private void ApplyWide(bool wide)
    {
        // The panes change their template and the lists are made again: the keyboard focus goes back to the
        // same app or tool row (or the same element when it is still there) once the new layout is in.
        var focusedApp = (AppList.IsKeyboardFocusWithin || AppGoneList.IsKeyboardFocusWithin) && Keyboard.FocusedElement is FrameworkElement { DataContext: AppRowView appRow } ? appRow.Finding : null;
        var focusedTool = RowFocus(ToolList);
        var focused = focusedApp == null && focusedTool.Tool == null ? Keyboard.FocusedElement as UIElement : null;
        _wide = wide;
        WideLayout.Split(HomePage, HomeMainPane, HomeSidePane, wide, 0.45, MascotRoom);
        WideLayout.Split(AppsPage, AppsListPane, AppsDetailPane, wide, 0.55);
        WideLayout.Split(ItPage, ItMainPane, ItSidePane, wide, 0.5, MascotRoom);
        if (_appDetailView)
        {
            // An app's view in one column hides its list; side by side the list it was chosen from is back beside it.
            if (wide)
            {
                _showAllApps = _appDetailFrom == AppsView.All;
                if (_appDetailFrom == AppsView.Search) { _appSearchOpen = true; }
            }
            else
            {
                _showAllApps = false;
                // Back from the app's view finds its row in the list, not the scroll position of the wide page.
                _appDetailScroll = double.NaN;
            }
        }
        // The health rows open in place in one column, beside the list when wide.
        ShowHealth();
        ShowAppChecks();
        // The app path's parts show by the layout also when it is opened later (its details beside the list).
        if (_page == Page.Apps || _diagnosis != null) { ShowApps(focusList: false); }
        if (_page == Page.It) { ShowIt(); }
        ApplyContentWidth();
        ApplyPageScroll();
        if (focusedApp != null && (AppListHost.Visibility == Visibility.Visible || AppGoneGroup.Visibility == Visibility.Visible) && AppsListPanel.Visibility == Visibility.Visible) { FocusAppRow(focusedApp); }
        else if (focusedTool.Tool != null) { FocusToolRow(focusedTool.Tool, focusedTool.Run); }
        else if (focused != null)
        {
            Dispatcher.BeginInvoke(new Action(() => { if (focused.IsVisible && focused.Focusable && !focused.IsKeyboardFocused) { focused.Focus(); } }), DispatcherPriority.Loaded);
        }
    }

    /// <summary>A split page on a wide window fills the page area and its panes scroll; every other page scrolls as a whole.</summary>
    private void ApplyPageScroll()
    {
        var split = _wide && SplitsWhenWide(_page);
        var wanted = split ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Visible;
        if (MainScroll.VerticalScrollBarVisibility == wanted) { return; }
        MainScroll.VerticalScrollBarVisibility = wanted;
        if (split) { MainScroll.ScrollToVerticalOffset(0); }
    }

    /// <summary>A health row of Home: on a wide window it opens beside the list (one at a time), else below its line.</summary>
    private HealthRow NewHomeRow(HealthResult result)
    {
        var row = NewHealthRow(result);
        row.OpensInline = !_wide;
        if (_wide && result.Name == _homeOpenCheck) { row.Toggle(); }
        // In the health view a check that is not OK is open at once: its reason is what the reader came for.
        else if (!_wide && _showAllHealth && result.Status != HealthStatus.Pass) { row.Toggle(); }
        row.PropertyChanged += OnHomeRowChanged;
        return row;
    }

    private void OnHomeRowChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(HealthRow.IsOpen) || sender is not HealthRow { OpensInline: false } row) { return; }
        if (row.IsOpen)
        {
            _homeOpenCheck = row.Key;
            // A new check's detail shows from the top of the right side; the focus stays on its row.
            HomeSidePane.ScrollToTop();
            // One check's detail at a time beside the list.
            foreach (var other in HomeRows().Where(r => r.IsOpen && !ReferenceEquals(r, row)).ToList()) { other.Toggle(); }
        }
        else if (_homeOpenCheck == row.Key) { _homeOpenCheck = null; }
        ShowHealthDetail();
    }

    private IEnumerable<HealthRow> HomeRows() => HealthList.ItemsSource as IEnumerable<HealthRow> ?? Enumerable.Empty<HealthRow>();

    /// <summary>The detail of the health check open on a wide Home, at the top of the right side; collapsed while none is open.</summary>
    private void ShowHealthDetail()
    {
        var row = _wide && HealthList.Visibility == Visibility.Visible ? HomeRows().FirstOrDefault(r => r.IsOpen && !r.OpensInline) : null;
        HealthDetailCard.Visibility = row == null ? Visibility.Collapsed : Visibility.Visible;
        if (row == null) { return; }
        HealthDetailTitle.Text = row.Name;
        HealthDetailWord.Text = row.BadgeWord;
        HealthDetailWord.Foreground = row.StatusBrush;
        HealthDetailBadge.BorderBrush = row.StatusBrush;
        SetOptional(HealthDetailText, row.Detail);
        SetOptional(HealthDetailHint, row.Hint);
        HealthDetailFix.Content = row.FixText;
        HealthDetailFix.Tag = row.Fix;
        HealthDetailFix.Visibility = row.FixVisibility;
        HealthDetailFix.ToolTip = row.FixHelp;
        AutomationProperties.SetName(HealthDetailFix, row.FixAccessibleName);
        AutomationProperties.SetHelpText(HealthDetailFix, row.FixHelp ?? "");
    }

    /// <summary>The keyboard focus back on an app's row once the list is laid out again (a choice in the list keeps it there).</summary>
    private void FocusAppRow(AppFinding chosen)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (AppRowElement(chosen) is { } element) { RequestFocus(element); }
        }), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// The row of an app in the list, or in the group of apps no longer assigned while that group is open;
    /// null when neither shows it.
    /// </summary>
    private UIElement AppRowElement(AppFinding chosen)
    {
        foreach (var list in AppGoneGroup.Visibility == Visibility.Visible && AppGoneGroup.IsExpanded ? new[] { AppList, AppGoneList } : new[] { AppList })
        {
            list.UpdateLayout();
            for (var i = 0; i < list.Items.Count; i++)
            {
                if (list.Items[i] is AppRowView row && ReferenceEquals(row.Finding, chosen)
                    && list.ItemContainerGenerator.ContainerFromIndex(i) is ContentPresenter container
                    && VisualTreeHelper.GetChildrenCount(container) > 0 && VisualTreeHelper.GetChild(container, 0) is UIElement element)
                {
                    return element;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Analyze disk space takes the height the window shows below its header (at least
    /// <see cref="DiskMinHeight"/>): its tree and lists scroll themselves. Run when the page opens and
    /// whenever the page area's height really changed (its scroll viewer reports it after the layout).
    /// </summary>
    private void FitDiskPage()
    {
        if (_diskView == null || _diskWindow != null) { return; }
        var top = 96 - DiskBottomRoom;
        if (DiskPage.Visibility == Visibility.Visible && DiskPage.ActualWidth > 0 && ContentGrid.IsAncestorOf(DiskPage))
        {
            top = DiskPage.TranslatePoint(new Point(0, 0), ContentGrid).Y;
        }
        var height = Math.Max(DiskMinHeight, Math.Floor(MainScroll.ViewportHeight - top - DiskBottomRoom));
        if (double.IsNaN(_diskView.Height) || Math.Abs(_diskView.Height - height) >= 1) { _diskView.Height = height; }
    }
}
