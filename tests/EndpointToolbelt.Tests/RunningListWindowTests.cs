using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using EndpointToolbelt.Protocol;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The window runs several tools at once: a run in the service that the status area shows moves to
/// the running list when another tool starts, ends there, and shows its result when the user opens
/// it. The list opens from a button in the footer line ("● 2 running · 1 result") and is drawn over
/// the page, so the bottom of the window keeps its height however many runs there are.
/// </summary>
public class RunningListWindowTests
{
    /// <summary>
    /// A service whose runs go on until the test ends them: each connection answers Accepted with a
    /// run ID named after the action, then waits for its action's gate, then Completed.
    /// </summary>
    private sealed class HeldService
    {
        private readonly ConcurrentDictionary<ToolbeltAction, ManualResetEventSlim> _gates = new();

        public ConcurrentQueue<Request> Requests { get; } = new();

        public ManualResetEventSlim Gate(ToolbeltAction action) => _gates.GetOrAdd(action, _ => new ManualResetEventSlim());

        public IServiceConnection Open() => new Connection(this);

        private sealed class Connection : IServiceConnection
        {
            private readonly HeldService _service;
            private Request _request;
            private int _step;

            public Connection(HeldService service) => _service = service;

            public void Send(Request request)
            {
                _request = request;
                _service.Requests.Enqueue(request);
            }

            public Response Receive()
            {
                var action = _request.Action;
                switch (_step++)
                {
                    case 0:
                        return new Response { Type = ResponseType.Accepted, Result = ResultCode.Accepted, Action = action, RunId = "run" + (int)action };
                    case 1:
                        // Each test opens its gates itself (also in finally); the bound only keeps a broken test
                        // from hanging, and is long enough for a full run on a busy machine.
                        _service.Gate(action).Wait(TimeSpan.FromMinutes(2));
                        return new Response { Type = ResponseType.Completed, Result = ResultCode.Completed, ExitCode = 0, Action = action, RunId = "run" + (int)action };
                    default:
                        return null;
                }
            }

            public void Dispose() { }
        }
    }

    private static MainWindow WindowWith(HeldService service)
    {
        var window = MainWindowPagesTests.NewWindow();
        var incoming = Path.Combine(Path.GetTempPath(), "etb-test-incoming-" + Guid.NewGuid().ToString("N").Substring(0, 12));
        MainWindowPagesTests.SetField(window, "_gateway", new ServiceGateway(incoming, _ => service.Open()));
        return window;
    }

    private static ButtonState Buttons(MainWindow window) => (ButtonState)MainWindowPagesTests.Field(window, "_buttons");

    private static RunningList List(MainWindow window) => (RunningList)MainWindowPagesTests.Field(window, "_running");

    [Fact]
    public void A_second_tool_moves_the_first_run_to_the_running_list_and_its_result_is_shown_when_opened()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var service = new HeldService();
            var window = WindowWith(service);
            var checkWu = MainWindowPagesTests.Get<Button>(window, "CheckWuButton");
            var checkDefender = MainWindowPagesTests.Get<Button>(window, "CheckDefenderButton");
            var connectivity = MainWindowPagesTests.Get<Button>(window, "ConnectivityButton");
            var runs = MainWindowPagesTests.Get<Button>(window, "RunsButton");
            try
            {
                MainWindowPagesTests.Call(window, "OnCheckWu", checkWu, new RoutedEventArgs());
                MainWindowPagesTests.WaitFor(() => Buttons(window).Shown == ToolbeltAction.CheckWindowsUpdate);
                // The run in the status area does not hold the other tools: only itself and its repair wait.
                Assert.False(checkWu.IsEnabled);
                Assert.Equal(ButtonRules.AlreadyRunningText, checkWu.ToolTip);
                Assert.False(MainWindowPagesTests.Get<Button>(window, "RepairWuButton").IsEnabled);
                Assert.True(checkDefender.IsEnabled);
                Assert.True(connectivity.IsEnabled);
                Assert.Equal(Visibility.Collapsed, runs.Visibility);

                // A second service tool: the check moves to the Running list and goes on there.
                MainWindowPagesTests.Call(window, "OnCheckDefender", checkDefender, new RoutedEventArgs());
                MainWindowPagesTests.WaitFor(() => Buttons(window).Shown == ToolbeltAction.CheckDefenderBlocks);
                Assert.Equal(Visibility.Visible, runs.Visibility);
                Assert.Equal("\u25CF 1 running", runs.Content);
                Assert.Equal("Running: 1 running", System.Windows.Automation.AutomationProperties.GetName(runs));
                var entry = Assert.Single(List(window).Entries);
                Assert.Equal(ToolbeltAction.CheckWindowsUpdate, entry.Action);
                Assert.False(entry.Ended);
                Assert.Equal(new[] { ToolbeltAction.CheckDefenderBlocks, ToolbeltAction.CheckWindowsUpdate }, Buttons(window).OwnRuns);
                Assert.False(checkWu.IsEnabled);
                Assert.False(checkDefender.IsEnabled);
                // Update Defender may not run beside the Defender check; backing up the recovery key runs beside both checks.
                Assert.False(MainWindowPagesTests.Get<Button>(window, "UpdateDefenderButton").IsEnabled);
                Assert.True(MainWindowPagesTests.Get<Button>(window, "BackupKeyButton").IsEnabled);

                // The check in the list ends: its row says so, and nothing of the status area changes.
                var statusBefore = MainWindowPagesTests.Get<TextBlock>(window, "StatusText").Text;
                service.Gate(ToolbeltAction.CheckWindowsUpdate).Set();
                MainWindowPagesTests.WaitFor(() => entry.Ended);
                Assert.Equal("Show result", entry.ButtonText);
                // The button says a result waits; nothing of the status area changes.
                MainWindowPagesTests.WaitFor(() => (string)runs.Content == "\u25CF 1 result");
                Assert.Equal("Running: 1 result waiting", System.Windows.Automation.AutomationProperties.GetName(runs));
                Assert.Equal(statusBefore, MainWindowPagesTests.Get<TextBlock>(window, "StatusText").Text);
                Assert.True(checkWu.IsEnabled);
                Assert.Equal(new[] { ToolbeltAction.CheckDefenderBlocks }, Buttons(window).OwnRuns);

                // The Defender check ends in the status area as before.
                service.Gate(ToolbeltAction.CheckDefenderBlocks).Set();
                MainWindowPagesTests.WaitFor(() => Buttons(window).Shown == null && !(bool)MainWindowPagesTests.Field(window, "_busy"));
                Assert.True(checkDefender.IsEnabled);

                // Show result in the list brings the check's result into the status area; the row and the button go away.
                MainWindowPagesTests.Call(window, "OnRunsButton", runs, new RoutedEventArgs());
                var show = RowButtons(window).Single();
                Assert.Same(entry, show.DataContext);
                Assert.Equal("Show result", show.Content);
                MainWindowPagesTests.Call(window, "OnRunningShow", show, new RoutedEventArgs());
                MainWindowPagesTests.WaitFor(() => List(window).Entries.Count == 0 && !(bool)MainWindowPagesTests.Field(window, "_busy"));
                Assert.Equal(Visibility.Collapsed, runs.Visibility);
                Assert.Equal(Visibility.Collapsed, MainWindowPagesTests.Get<Border>(window, "RunsFlyout").Visibility);
                Assert.Equal("run" + (int)ToolbeltAction.CheckWindowsUpdate, ((RunOutcome)MainWindowPagesTests.Field(window, "_shownRun")).RunId);
                // The service was asked for each run once, and never twice for the same tool at once. Each
                // request is sent from a worker thread, so the order in which the two arrive is not fixed.
                Assert.Equal(new[] { ToolbeltAction.CheckWindowsUpdate, ToolbeltAction.CheckDefenderBlocks }.OrderBy(a => a), service.Requests.Select(r => r.Action).OrderBy(a => a));
            }
            finally
            {
                service.Gate(ToolbeltAction.CheckWindowsUpdate).Set();
                service.Gate(ToolbeltAction.CheckDefenderBlocks).Set();
            }
        });
    }

    [Fact]
    public void A_tool_of_the_app_starts_beside_a_service_run_which_goes_on_in_the_running_list()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var service = new HeldService();
            var window = WindowWith(service);
            try
            {
                MainWindowPagesTests.Call(window, "OnSyncClock", MainWindowPagesTests.Get<Button>(window, "SyncClockButton"), new RoutedEventArgs());
                MainWindowPagesTests.WaitFor(() => Buttons(window).Shown == ToolbeltAction.SyncClock);
                Assert.True(Buttons(window).CanMoveAside);
                // The compliance check works in the app: the clock's sync moves aside for it.
                MainWindowPagesTests.Call(window, "OnComplianceCheck", MainWindowPagesTests.Get<Button>(window, "ComplianceButton"), new RoutedEventArgs());
                MainWindowPagesTests.WaitFor(() => List(window).Entries.Count == 1);
                Assert.Equal(ToolbeltAction.SyncClock, List(window).Entries[0].Action);
                service.Gate(ToolbeltAction.SyncClock).Set();
                MainWindowPagesTests.WaitFor(() => List(window).Entries[0].Ended);
            }
            finally { service.Gate(ToolbeltAction.SyncClock).Set(); }
        });
    }

    [Fact]
    public void A_service_tool_starts_straight_into_the_running_list_while_a_tool_of_the_app_holds_the_status_area()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var service = new HeldService();
            var window = WindowWith(service);
            try
            {
                // A tool that works in the app holds the status area (as the connectivity test does while it runs).
                MainWindowPagesTests.Call(window, "SetStatus", "Checking the Microsoft connections...", Tone.Neutral, true, true);
                MainWindowPagesTests.SetField(window, "_busy", true);
                Buttons(window).Busy = true;
                MainWindowPagesTests.Call(window, "UpdateButtons");
                Assert.True(Buttons(window).Occupied);
                Assert.True(MainWindowPagesTests.Get<Button>(window, "CheckWuButton").IsEnabled);
                Assert.False(MainWindowPagesTests.Get<Button>(window, "PackageButton").IsEnabled);
                Assert.False(MainWindowPagesTests.Get<Button>(window, "ComplianceButton").IsEnabled);

                MainWindowPagesTests.Call(window, "OnCheckWu", MainWindowPagesTests.Get<Button>(window, "CheckWuButton"), new RoutedEventArgs());
                MainWindowPagesTests.WaitFor(() => List(window).Entries.Count == 1 && service.Requests.Count == 1);
                var entry = List(window).Entries[0];
                Assert.Equal(ToolbeltAction.CheckWindowsUpdate, entry.Action);
                // The status area keeps what the other tool shows.
                Assert.Equal("Checking the Microsoft connections...", MainWindowPagesTests.Get<TextBlock>(window, "StatusText").Text);
                Assert.Null(Buttons(window).Shown);
                Assert.False(MainWindowPagesTests.Get<Button>(window, "CheckWuButton").IsEnabled);

                // A tool that first shows something in the window does not start beside it.
                MainWindowPagesTests.Call(window, "OnPackage", MainWindowPagesTests.Get<Button>(window, "PackageButton"), new RoutedEventArgs());
                MainWindowPagesTests.Drain();
                Assert.Single(service.Requests);

                service.Gate(ToolbeltAction.CheckWindowsUpdate).Set();
                MainWindowPagesTests.WaitFor(() => entry.Ended);
                Assert.Equal("Checking the Microsoft connections...", MainWindowPagesTests.Get<TextBlock>(window, "StatusText").Text);
            }
            finally { service.Gate(ToolbeltAction.CheckWindowsUpdate).Set(); }
        });
    }

    [Fact]
    public void The_running_panel_is_gone_and_the_footer_button_counts_the_runs_and_results()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            Assert.Null(window.FindName("RunningPanel"));
            Assert.Null(window.FindName("RunningHeading"));
            var runs = MainWindowPagesTests.Get<Button>(window, "RunsButton");
            // In the footer line, before About, hidden while the list is empty.
            var line = (Grid)runs.Parent;
            Assert.Same(line, MainWindowPagesTests.Get<Button>(window, "AboutButton").Parent);
            Assert.True(line.Children.IndexOf(runs) < line.Children.IndexOf(MainWindowPagesTests.Get<Button>(window, "AboutButton")));
            Assert.Equal(Visibility.Collapsed, runs.Visibility);
            Assert.Equal(System.Windows.Automation.AutomationLiveSetting.Polite, System.Windows.Automation.AutomationProperties.GetLiveSetting(runs));

            var list = List(window);
            var first = list.Add(new RunOutcome { Action = ToolbeltAction.RepairWU, RunId = "run11", StartedUtc = DateTime.UtcNow, InProgress = true });
            MainWindowPagesTests.Call(window, "SyncRunning");
            Assert.Equal(Visibility.Visible, runs.Visibility);
            Assert.Equal("\u25CF 1 running", runs.Content);
            list.Add(new RunOutcome { Action = ToolbeltAction.CheckDefenderBlocks, RunId = "run12", StartedUtc = DateTime.UtcNow, InProgress = true });
            MainWindowPagesTests.Call(window, "SyncRunning");
            Assert.Equal("\u25CF 2 running", runs.Content);
            first.End(new RunOutcome { Action = ToolbeltAction.RepairWU, RunId = "run11", Result = ResultCode.Completed, ExitCode = 0 }, null);
            MainWindowPagesTests.Call(window, "SyncRunning");
            Assert.Equal("\u25CF 1 running \u00B7 1 result", runs.Content);
            Assert.Equal("Running: 1 running, 1 result waiting", System.Windows.Automation.AutomationProperties.GetName(runs));
            list.Entries[1].End(new RunOutcome { Action = ToolbeltAction.CheckDefenderBlocks, RunId = "run12", Result = ResultCode.Completed, ExitCode = 0 }, null);
            MainWindowPagesTests.Call(window, "SyncRunning");
            Assert.Equal("\u25CF 2 results", runs.Content);
            list.Remove(list.Entries[0]);
            list.Remove(list.Entries[0]);
            MainWindowPagesTests.Call(window, "SyncRunning");
            Assert.Equal(Visibility.Collapsed, runs.Visibility);
        });
    }

    [Fact]
    public void The_running_list_opens_from_its_button_and_Esc_closes_it_with_the_focus_back_on_the_button()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            var list = List(window);
            list.Add(new RunOutcome { Action = ToolbeltAction.CheckWindowsUpdate, RunId = "run21", StartedUtc = DateTime.UtcNow.AddMinutes(-3), InProgress = true });
            list.Add(new RunOutcome { Action = ToolbeltAction.SyncClock, RunId = "run22", StartedUtc = DateTime.UtcNow, InProgress = true });
            list.Tick(DateTime.UtcNow);
            MainWindowPagesTests.Call(window, "SyncRunning");
            var runs = MainWindowPagesTests.Get<Button>(window, "RunsButton");
            var flyout = MainWindowPagesTests.Get<Border>(window, "RunsFlyout");
            Assert.Equal(Visibility.Collapsed, flyout.Visibility);
            Assert.Equal("Collapsed", System.Windows.Automation.AutomationProperties.GetItemStatus(runs));

            // Enter or Space presses the button: the list opens and the focus moves to its first row's button.
            MainWindowPagesTests.Call(window, "OnRunsButton", runs, new RoutedEventArgs());
            CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, WindowLayout.CompactClientHeight);
            MainWindowPagesTests.Drain();
            Assert.Equal(Visibility.Visible, flyout.Visibility);
            Assert.Equal("Expanded", System.Windows.Automation.AutomationProperties.GetItemStatus(runs));
            var buttons = RowButtons(window);
            Assert.Equal(2, buttons.Count);
            Assert.Same(buttons[0], MainWindowPagesTests.Field(window, "_focusRequested"));
            Assert.Equal("Show", buttons[0].Content);
            Assert.Equal("Show Check Windows Update", System.Windows.Automation.AutomationProperties.GetName(buttons[0]));
            Assert.Equal("Check Windows Update: running, 3 min", list.Entries[0].AutomationName);
            // Tab stays in the list while it is open.
            Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(flyout));

            // Esc closes it, the focus back on the button.
            MainWindowPagesTests.Press(buttons[1], System.Windows.Input.Key.Escape);
            Assert.Equal(Visibility.Collapsed, flyout.Visibility);
            Assert.Same(runs, MainWindowPagesTests.Field(window, "_focusRequested"));
            Assert.Equal("Collapsed", System.Windows.Automation.AutomationProperties.GetItemStatus(runs));

            // The button closes it again too, and another page closes it.
            MainWindowPagesTests.Call(window, "OnRunsButton", runs, new RoutedEventArgs());
            MainWindowPagesTests.Call(window, "OnRunsButton", runs, new RoutedEventArgs());
            Assert.Equal(Visibility.Collapsed, flyout.Visibility);
            MainWindowPagesTests.Call(window, "OnRunsButton", runs, new RoutedEventArgs());
            MainWindowPagesTests.Call(window, "ShowPage", MainWindowPagesTests.PageValue("Problems"), false);
            Assert.Equal(Visibility.Collapsed, flyout.Visibility);
        });
    }

    [Fact]
    public void The_running_list_closes_on_Esc_anywhere_when_the_focus_leaves_it_and_when_the_window_is_left()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            var list = List(window);
            list.Add(new RunOutcome { Action = ToolbeltAction.CheckWindowsUpdate, RunId = "run41", StartedUtc = DateTime.UtcNow.AddMinutes(-3), InProgress = true });
            list.Tick(DateTime.UtcNow);
            MainWindowPagesTests.Call(window, "SyncRunning");
            var runs = MainWindowPagesTests.Get<Button>(window, "RunsButton");
            var flyout = MainWindowPagesTests.Get<Border>(window, "RunsFlyout");
            var home = MainWindowPagesTests.Get<Button>(window, "HomeNav");
            void Open()
            {
                MainWindowPagesTests.Call(window, "OnRunsButton", runs, new RoutedEventArgs());
                CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, WindowLayout.CompactClientHeight);
                MainWindowPagesTests.Drain();
                Assert.Equal(Visibility.Visible, flyout.Visibility);
            }

            // Esc closes it from anywhere in the window, the focus back on its button.
            Open();
            MainWindowPagesTests.SetField(window, "_focusRequested", null);
            MainWindowPagesTests.Press(home, System.Windows.Input.Key.Escape);
            Assert.Equal(Visibility.Collapsed, flyout.Visibility);
            Assert.Same(runs, MainWindowPagesTests.Field(window, "_focusRequested"));

            // The focus moving into the list or to its button keeps it open; anywhere else closes it.
            Open();
            MainWindowPagesTests.Call(window, "CloseRunsFlyoutOnFocus", RowButtons(window)[0]);
            MainWindowPagesTests.Call(window, "CloseRunsFlyoutOnFocus", runs);
            Assert.Equal(Visibility.Visible, flyout.Visibility);
            MainWindowPagesTests.Call(window, "CloseRunsFlyoutOnFocus", home);
            Assert.Equal(Visibility.Collapsed, flyout.Visibility);

            // Leaving the window closes it.
            Open();
            MainWindowPagesTests.Call(window, "OnDeactivated", EventArgs.Empty);
            Assert.Equal(Visibility.Collapsed, flyout.Visibility);

            // While its rows cannot be pressed it only shows them: no focus move, and Tab leaves it.
            MainWindowPagesTests.Get<ItemsControl>(window, "RunningList").IsEnabled = false;
            MainWindowPagesTests.SetField(window, "_focusRequested", null);
            Open();
            Assert.Null(MainWindowPagesTests.Field(window, "_focusRequested"));
            Assert.Equal(KeyboardNavigationMode.Continue, KeyboardNavigation.GetTabNavigation(flyout));
            MainWindowPagesTests.Call(window, "CloseRunsFlyout", false);
            MainWindowPagesTests.Get<ItemsControl>(window, "RunningList").IsEnabled = true;
            Open();
            Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(flyout));
        });
    }

    [Fact]
    public void The_running_list_with_three_runs_fits_over_the_page_one_line_each_at_every_scale()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            MainWindowPagesTests.Invoke(window, "ApplyHealth", new StatusInfo(), false, CompactLayoutTests.Health(), new DsregInfo(), false);
            MainWindowPagesTests.Call(window, "SetStatus", "Check Microsoft connections is running...", Tone.Neutral, true, true);
            var before = new Dictionary<double, double>();
            foreach (var scale in new[] { 1.0, 1.25, 1.5 })
            {
                before[scale] = CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, WindowLayout.CompactClientHeight, scale).Viewport;
            }
            var list = List(window);
            var started = DateTime.UtcNow.AddMinutes(-12);
            list.Add(new RunOutcome { Action = ToolbeltAction.RepairWU, RunId = "run11", StartedUtc = started, InProgress = true });
            list.Add(new RunOutcome { Action = ToolbeltAction.CheckDefenderBlocks, RunId = "run12", StartedUtc = started, InProgress = true });
            list.Add(new RunOutcome { Action = ToolbeltAction.DiagnoseApps, RunId = "run13", StartedUtc = started, InProgress = true })
                .End(new RunOutcome { Action = ToolbeltAction.DiagnoseApps, RunId = "run13", Result = ResultCode.Completed, ExitCode = 0 }, null);
            list.Tick(DateTime.UtcNow);
            MainWindowPagesTests.Call(window, "SyncRunning");
            Assert.Equal("\u25CF 2 running \u00B7 1 result", MainWindowPagesTests.Get<Button>(window, "RunsButton").Content);
            MainWindowPagesTests.Call(window, "OpenRunsFlyout");
            var flyout = MainWindowPagesTests.Get<Border>(window, "RunsFlyout");
            var root = (FrameworkElement)window.Content;
            foreach (var scale in new[] { 1.0, 1.25, 1.5 })
            {
                var (_, viewport) = CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, WindowLayout.CompactClientHeight, scale);
                // The runs take no room from the page: the list is drawn over it, the button sits in the footer line.
                Assert.True(Math.Abs(viewport - before[scale]) < 0.5, "the page keeps " + viewport + " of " + before[scale] + " px at " + (scale * 100) + " %");
                // The list lies inside the window, above the footer line.
                var topLeft = flyout.TranslatePoint(new Point(0, 0), root);
                Assert.True(topLeft.X >= 0 && topLeft.Y >= 0, "the list starts at " + topLeft + " at " + (scale * 100) + " %");
                Assert.True(topLeft.X + flyout.ActualWidth <= root.ActualWidth + 0.5, "the list ends at " + (topLeft.X + flyout.ActualWidth) + " of " + root.ActualWidth);
                var footerTop = MainWindowPagesTests.Get<Grid>(window, "FooterLine").TranslatePoint(new Point(0, 0), root).Y;
                Assert.True(topLeft.Y + flyout.ActualHeight <= footerTop + 0.5, "the list covers the footer line at " + (scale * 100) + " %");
                var items = MainWindowPagesTests.Get<ItemsControl>(window, "RunningList");
                Assert.Equal(3, items.Items.Count);
                for (var i = 0; i < items.Items.Count; i++)
                {
                    var row = (FrameworkElement)items.ItemContainerGenerator.ContainerFromIndex(i);
                    Assert.NotNull(row);
                    // One line each, and the row's button inside the list.
                    Assert.True(row.ActualHeight < 34, "row " + i + " is " + row.ActualHeight + " px high at " + (scale * 100) + " %");
                    var button = FindChild<Button>(row);
                    var right = button.TranslatePoint(new Point(button.ActualWidth, 0), flyout).X;
                    Assert.True(right <= flyout.ActualWidth + 0.5, "row " + i + "'s button ends at " + right + " of " + flyout.ActualWidth);
                }
            }
            // Its rows say what runs and how it stands, to a screen reader too; an ended run offers its result.
            var ended = list.Entries[2];
            Assert.Equal("Show result", ended.ButtonText);
            Assert.Equal("Show the result of Check my apps", ended.ButtonName);
            Assert.StartsWith("Repair Windows Update: running, 12 min", list.Entries[0].AutomationName, StringComparison.Ordinal);
            // The runs that go on count for the buttons; the one that ended does not.
            Assert.Equal(new[] { ToolbeltAction.RepairWU, ToolbeltAction.CheckDefenderBlocks }, Buttons(window).OwnRuns);
            Assert.Equal(ButtonBlock.Conflict, Buttons(window).Why(AppButton.BackupKey));
            Assert.Equal(ButtonBlock.AlreadyRunning, Buttons(window).Why(AppButton.RepairWu));
            Assert.True(MainWindowPagesTests.Get<Button>(window, "ReloadAppsButton").IsEnabled);
            Assert.True(MainWindowPagesTests.Get<Button>(window, "ComplianceButton").IsEnabled);
        });
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    [InlineData("HighContrast")]
    public void The_running_list_takes_its_colours_from_the_theme(string theme)
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            var themes = new ResourceDictionary { Source = new Uri("pack://application:,,,/EndpointToolbelt;component/Ui/Themes/" + theme + ".xaml", UriKind.Absolute) };
            window.Resources.MergedDictionaries.Add(themes);
            try
            {
                var flyout = MainWindowPagesTests.Get<Border>(window, "RunsFlyout");
                Assert.Equal(((System.Windows.Media.SolidColorBrush)themes["SurfaceBackground"]).Color, ((System.Windows.Media.SolidColorBrush)flyout.Background).Color);
                Assert.Equal(((System.Windows.Media.SolidColorBrush)themes["BorderBrush"]).Color, ((System.Windows.Media.SolidColorBrush)flyout.BorderBrush).Color);
                Assert.Equal(((System.Windows.Media.SolidColorBrush)themes["LinkText"]).Color, ((System.Windows.Media.SolidColorBrush)MainWindowPagesTests.Get<Button>(window, "RunsButton").Foreground).Color);
            }
            finally { window.Resources.MergedDictionaries.Remove(themes); }
        });
    }

    /// <summary>A service that lists the user's runs in its status and answers each stored result it is asked for as finished.</summary>
    private sealed class ListingService
    {
        public List<OwnRunInfo> Running = new();
        public bool ListsRuns = true;
        public int StatusCalls;
        public readonly List<string> Asked = new();
        public readonly Dictionary<string, ToolbeltAction> Actions = new();
        public readonly Dictionary<string, int> Exits = new();

        public ServiceGateway Gateway()
        {
            var incoming = Path.Combine(Path.GetTempPath(), "etb-test-incoming-" + Guid.NewGuid().ToString("N").Substring(0, 12));
            return new ServiceGateway(incoming, _ => new Connection(this));
        }

        private sealed class Connection : IServiceConnection
        {
            private readonly ListingService _service;
            private Request _request;
            private bool _answered;

            public Connection(ListingService service) => _service = service;

            public void Send(Request request) => _request = request;

            public Response Receive()
            {
                if (_answered) { return null; }
                _answered = true;
                lock (_service)
                {
                    if (_request.Type == RequestType.GetStatus)
                    {
                        _service.StatusCalls++;
                        return new Response { Type = ResponseType.Status, Status = new StatusInfo { OwnRuns = _service.ListsRuns ? _service.Running.ToList() : null } };
                    }
                    var runId = _request.RunId;
                    _service.Asked.Add(runId);
                    var action = _service.Actions.TryGetValue(runId ?? "", out var known) ? known : ToolbeltAction.SyncClock;
                    var exit = _service.Exits.TryGetValue(runId ?? "", out var code) ? code : EngineExitCode.Success;
                    return new Response
                    {
                        Type = ResponseType.LastResult, Result = ResultCode.Completed,
                        LastResult = new LastResultInfo { Action = action, RunId = runId, Result = ResultCode.Completed, ExitCode = exit },
                    };
                }
            }

            public void Dispose() { }
        }
    }

    [Fact]
    public void The_running_list_asks_the_status_once_and_only_fetches_the_results_of_runs_that_ended()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            var gateway = new ListingService();
            MainWindowPagesTests.SetField(window, "_gateway", gateway.Gateway());
            var list = List(window);
            var actions = new[] { ToolbeltAction.CheckWindowsUpdate, ToolbeltAction.CheckDefenderBlocks, ToolbeltAction.SyncClock };
            foreach (var action in actions)
            {
                list.Add(new RunOutcome { Action = action, RunId = "run-" + action, StartedUtc = DateTime.UtcNow, InProgress = true }).Polled = true;
            }
            gateway.Running = actions.Take(2).Select(a => new OwnRunInfo { Action = a, RunId = "run-" + a }).ToList();

            Poll(window);
            // One status for the three runs; only the run that is no longer listed is asked for.
            Assert.Equal(1, gateway.StatusCalls);
            Assert.Equal(new[] { "run-" + ToolbeltAction.SyncClock }, gateway.Asked);
            Assert.False(list.Entries[0].Ended);
            Assert.False(list.Entries[1].Ended);
            var ended = list.Entries[2];
            Assert.True(ended.Ended);
            // Its end is recorded at once (the run history), not when the user shows it.
            MainWindowPagesTests.WaitFor(() => File.Exists(window.HistoryOverride) && File.ReadAllText(window.HistoryOverride).Contains(nameof(ToolbeltAction.SyncClock)));

            // Twenty polls of the runs that go on ask for no result at all.
            for (var i = 0; i < 20; i++) { Poll(window); }
            Assert.Single(gateway.Asked);

            // A service that does not list the runs: each run is asked for.
            gateway.ListsRuns = false;
            Poll(window);
            Assert.Equal(3, gateway.Asked.Count);
            Assert.All(list.Entries, e => Assert.True(e.Ended));
        });
    }

    [Fact]
    public void A_reopened_window_offers_the_newest_unseen_result_of_each_tool_that_asks_for_a_look()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            var gateway = new ListingService();
            MainWindowPagesTests.SetField(window, "_gateway", gateway.Gateway());
            var settings = (AppSettings)MainWindowPagesTests.Field(window, "_settings");
            settings.See("seen-sync");
            gateway.Actions["unseen-check"] = ToolbeltAction.CheckDefenderBlocks;
            gateway.Exits["unseen-check"] = EngineExitCode.Warnings;
            gateway.Actions["older-check"] = ToolbeltAction.CheckDefenderBlocks;
            gateway.Actions["unseen-repair"] = ToolbeltAction.RepairWU;
            gateway.Exits["unseen-repair"] = EngineExitCode.Failed;
            gateway.Actions["ok-defender"] = ToolbeltAction.UpdateDefender;
            var started = DateTime.UtcNow.AddHours(-1);
            string At(int minutes) => started.AddMinutes(-minutes).ToString("o", System.Globalization.CultureInfo.InvariantCulture);
            MainWindowPagesTests.SetField(window, "_status", new StatusInfo
            {
                OwnRuns = new List<OwnRunInfo>(),
                LastResultAction = ToolbeltAction.CheckDefenderBlocks,
                LastResultRunId = "unseen-check",
                // Newest first, as the service lists them.
                EndedRuns = new List<OwnRunInfo>
                {
                    new() { Action = ToolbeltAction.CheckDefenderBlocks, RunId = "unseen-check", StartedUtc = At(0) },
                    new() { Action = ToolbeltAction.SyncClock, RunId = "seen-sync", StartedUtc = At(1) },
                    new() { Action = ToolbeltAction.UpdateDefender, RunId = "ok-defender", StartedUtc = At(2) },
                    new() { Action = ToolbeltAction.RepairWU, RunId = "unseen-repair", StartedUtc = At(3) },
                    // Older runs of a tool whose newest run is listed (or was seen) are not offered.
                    new() { Action = ToolbeltAction.CheckDefenderBlocks, RunId = "older-check", StartedUtc = At(4) },
                    new() { Action = ToolbeltAction.SyncClock, RunId = "older-sync", StartedUtc = At(5) },
                    new() { Action = ToolbeltAction.UpdateDefender, RunId = "older-defender", StartedUtc = At(6) },
                },
            });
            var task = (System.Threading.Tasks.Task)MainWindowPagesTests.Invoke(window, "ShowEarlierRunAsync");
            MainWindowPagesTests.WaitFor(() => task.IsCompleted);
            var list = List(window);
            Assert.Equal(new[] { ToolbeltAction.CheckDefenderBlocks, ToolbeltAction.UpdateDefender, ToolbeltAction.RepairWU }, list.Entries.Select(e => e.Action));
            Assert.All(list.Entries, e => Assert.True(e.Earlier));
            Assert.DoesNotContain("older-check", gateway.Asked);

            // The one that ended OK asks nothing: it leaves the list, counts as seen and keeps its run log.
            MainWindowPagesTests.WaitFor(() => list.Entries.Count == 2 && list.Entries.All(e => e.Ended));
            Assert.Equal(new[] { ToolbeltAction.CheckDefenderBlocks, ToolbeltAction.RepairWU }, list.Entries.Select(e => e.Action));
            Assert.Equal("● 2 results", list.ButtonText);
            var saved = AppSettings.Load(window.SettingsPath);
            Assert.True(saved.Saw("ok-defender"));
            Assert.False(saved.Saw("unseen-check"));
            Assert.Contains(RunLogStore.List(window.RunsFolderOverride), l => l.Action == nameof(ToolbeltAction.UpdateDefender));

            // The others say when they started, so two results are never alike.
            var when = RunningEntry.StartedText(started.AddMinutes(-3), DateTime.Now);
            Assert.Equal("from " + when + ", ended: it did not work", list.Entries[1].State);
            Assert.Equal("Show result", list.Entries[1].ButtonText);
            // An earlier window's run is not written into the run history again.
            MainWindowPagesTests.Drain();
            Assert.False(File.Exists(window.HistoryOverride) && File.ReadAllText(window.HistoryOverride).Contains(nameof(ToolbeltAction.RepairWU)));

            // Shown once, a result is seen: the next start offers only what was not shown.
            MainWindowPagesTests.Call(window, "OnRunningShow", new Button { DataContext = list.Entries[0] }, new RoutedEventArgs());
            MainWindowPagesTests.WaitFor(() => AppSettings.Load(window.SettingsPath).Saw("unseen-check"));
            Assert.False(AppSettings.Load(window.SettingsPath).Saw("unseen-repair"));
            // The log of a run with warnings goes to the test's own folder, never to the user's Downloads.
            MainWindowPagesTests.WaitFor(() => Directory.Exists(window.DownloadsOverride)
                && Directory.GetFiles(window.DownloadsOverride, "EndpointToolbelt_CheckDefenderBlocks_unseen-check*.log").Length == 1);
        });
    }

    [Fact]
    public void A_start_text_says_the_day_only_when_it_is_not_today()
    {
        var now = new DateTime(2030, 3, 5, 9, 30, 0);
        string Text(DateTime local) => RunningEntry.StartedText(local.ToUniversalTime(), now);
        Assert.Equal("08:05", Text(new DateTime(2030, 3, 5, 8, 5, 0)));
        Assert.Equal("yesterday 22:16", Text(new DateTime(2030, 3, 4, 22, 16, 0)));
        Assert.Equal("3 Mar 22:16", Text(new DateTime(2030, 3, 3, 22, 16, 0)));
    }

    [Fact]
    public void A_run_the_window_reads_in_the_background_is_seen_and_not_offered_at_the_next_start()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var service = new HeldService();
            service.Gate(ToolbeltAction.DiagnoseApps).Set();
            service.Gate(ToolbeltAction.CheckWindowsUpdate).Set();
            var window = WindowWith(service);

            // The app check around Retry work apps and settings, and one of the device report's checks.
            var apps = (System.Threading.Tasks.Task)MainWindowPagesTests.Invoke(window, "ReadAppsInBackgroundAsync");
            MainWindowPagesTests.WaitFor(() => apps.IsCompleted);
            apps.GetAwaiter().GetResult();
            var report = (System.Threading.Tasks.Task)MainWindowPagesTests.Invoke(window, "RunServiceForReportAsync", ToolbeltAction.CheckWindowsUpdate);
            MainWindowPagesTests.WaitFor(() => report.IsCompleted);
            report.GetAwaiter().GetResult();

            var appsRun = "run" + (int)ToolbeltAction.DiagnoseApps;
            var reportRun = "run" + (int)ToolbeltAction.CheckWindowsUpdate;
            Assert.Contains(service.Requests, r => r.Action == ToolbeltAction.CheckWindowsUpdate);
            var saved = AppSettings.Load(window.SettingsPath);
            Assert.True(saved.Saw(appsRun));
            Assert.True(saved.Saw(reportRun));

            // The next start: the service lists both as ended; neither is offered in the Running list.
            var next = MainWindowPagesTests.NewWindow();
            MainWindowPagesTests.SetField(next, "_gateway", new ListingService().Gateway());
            MainWindowPagesTests.SetField(next, "_settings", saved);
            var started = DateTime.UtcNow.AddMinutes(-10).ToString("o", System.Globalization.CultureInfo.InvariantCulture);
            MainWindowPagesTests.SetField(next, "_status", new StatusInfo
            {
                OwnRuns = new List<OwnRunInfo>(),
                LastResultAction = ToolbeltAction.CheckWindowsUpdate,
                LastResultRunId = reportRun,
                EndedRuns = new List<OwnRunInfo>
                {
                    new() { Action = ToolbeltAction.DiagnoseApps, RunId = appsRun, StartedUtc = started },
                    new() { Action = ToolbeltAction.CheckWindowsUpdate, RunId = reportRun, StartedUtc = started },
                },
            });
            var task = (System.Threading.Tasks.Task)MainWindowPagesTests.Invoke(next, "ShowEarlierRunAsync");
            MainWindowPagesTests.WaitFor(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
            Assert.Empty(List(next).Entries);
        });
    }

    /// <summary>A service that accepts a run and then loses the connection: the run goes on in the service.</summary>
    private sealed class DroppingService : IServiceConnection
    {
        private Request _request;
        private int _step;

        public void Send(Request request) => _request = request;

        public Response Receive()
        {
            if (_step++ == 0)
            {
                return new Response { Type = ResponseType.Accepted, Result = ResultCode.Accepted, Action = _request.Action, RunId = "going-on" };
            }
            throw new IOException("The pipe has been ended.");
        }

        public void Dispose() { }
    }

    [Fact]
    public void A_background_run_still_going_on_is_not_marked_seen()
    {
        MainWindowPagesTests.OnSta(() =>
        {
            var window = MainWindowPagesTests.NewWindow();
            var incoming = Path.Combine(Path.GetTempPath(), "etb-test-incoming-" + Guid.NewGuid().ToString("N").Substring(0, 12));
            MainWindowPagesTests.SetField(window, "_gateway", new ServiceGateway(incoming, _ => new DroppingService()));

            var apps = (System.Threading.Tasks.Task<bool>)MainWindowPagesTests.Invoke(window, "ReadAppsInBackgroundAsync");
            MainWindowPagesTests.WaitFor(() => apps.IsCompleted);
            Assert.False(apps.GetAwaiter().GetResult());

            var settings = (AppSettings)MainWindowPagesTests.Field(window, "_settings");
            Assert.False(settings.Saw("going-on"));
            Assert.False(File.Exists(window.SettingsPath) && AppSettings.Load(window.SettingsPath).Saw("going-on"));
        });
    }

    private static void Poll(MainWindow window)
    {
        // The test polls by itself: the window's own five-second timer (started by a poll) must not
        // poll in between on a slow machine. A poll that is already going would make this one return
        // at once, and its calls would be counted as this one's; so the timer stops before and after.
        (MainWindowPagesTests.Field(window, "_runningListTimer") as System.Windows.Threading.DispatcherTimer)?.Stop();
        MainWindowPagesTests.WaitFor(() => !(bool)MainWindowPagesTests.Field(window, "_runningListPolling"));
        var task = (System.Threading.Tasks.Task)MainWindowPagesTests.Invoke(window, "PollRunningListAsync");
        MainWindowPagesTests.WaitFor(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
        (MainWindowPagesTests.Field(window, "_runningListTimer") as System.Windows.Threading.DispatcherTimer)?.Stop();
    }

    /// <summary>The Show and Show result buttons of the list's rows, in order.</summary>
    private static List<Button> RowButtons(MainWindow window)
    {
        // The window is never shown: its layout runs when a test asks for it.
        CompactLayoutTests.Fit(window, WindowLayout.DefaultClientWidth, WindowLayout.CompactClientHeight);
        var items = MainWindowPagesTests.Get<ItemsControl>(window, "RunningList");
        return Enumerable.Range(0, items.Items.Count)
            .Select(i => (DependencyObject)items.ItemContainerGenerator.ContainerFromIndex(i))
            .Where(c => c != null)
            .Select(FindChild<Button>)
            .ToList();
    }

    private static T FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T found) { return found; }
            var deeper = FindChild<T>(child);
            if (deeper != null) { return deeper; }
        }
        return null;
    }
}
