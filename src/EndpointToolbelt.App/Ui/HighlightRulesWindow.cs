using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using EndpointToolbelt.App.Core;

namespace EndpointToolbelt.App.Ui;

/// <summary>
/// The log viewer's highlight rules: a search (as in the search box) and the colour its rows get.
/// The first rule that matches an entry gives the colour. The rules are kept for the next session.
/// </summary>
internal sealed class HighlightRulesWindow : Window
{
    private readonly ObservableCollection<HighlightRule> _rules;
    private readonly ListBox _list;
    private readonly TextBox _search;
    private readonly ComboBox _tone;
    private readonly TextBlock _status;

    public HighlightRulesWindow(IEnumerable<HighlightRule> rules)
    {
        _rules = new ObservableCollection<HighlightRule>((rules ?? Enumerable.Empty<HighlightRule>()).Select(r => new HighlightRule { Search = r.Search, Tone = r.Tone }));
        Title = "Highlight rules";
        Width = 560;
        Height = 420;
        MinWidth = 420;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "WindowBackground");
        SetResourceReference(ForegroundProperty, "TextPrimary");
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        FontSize = 13;
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);

        var grid = new Grid { Margin = new Thickness(16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var intro = new TextBlock
        {
            Text = "Rows that a rule's search matches get its colour; the first rule that matches wins. A rule takes what the search box takes: words, OR, -word, \"phrase\", component:, type: and /pattern/.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        grid.Children.Add(intro);

        _list = new ListBox { ItemsSource = _rules, ItemTemplate = Coloured(nameof(HighlightRule.Tone)), Margin = new Thickness(0, 0, 0, 8) };
        _list.SetResourceReference(BackgroundProperty, "SurfaceBackground");
        _list.SetResourceReference(ForegroundProperty, "TextPrimary");
        AutomationProperties.SetName(_list, "Highlight rules");
        AutomationProperties.SetAutomationId(_list, "HighlightRules");
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete) { Remove(); e.Handled = true; }
        };
        Grid.SetRow(_list, 1);
        grid.Children.Add(_list);

        var add = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _tone = new ComboBox { Width = 110, Margin = new Thickness(8, 0, 0, 0), ItemsSource = Enum.GetValues(typeof(HighlightTone)), SelectedIndex = 0, ItemTemplate = Coloured(null) };
        _tone.SetResourceReference(StyleProperty, "ThemedComboBox");
        AutomationProperties.SetName(_tone, "Color");
        DockPanel.SetDock(_tone, Dock.Right);
        var addButton = new Button { Content = "_Add", Margin = new Thickness(8, 0, 0, 0) };
        addButton.SetResourceReference(StyleProperty, "CompactButton");
        addButton.Click += (_, _) => Add();
        DockPanel.SetDock(addButton, Dock.Right);
        add.Children.Add(addButton);
        add.Children.Add(_tone);
        _search = new TextBox { Padding = new Thickness(6, 4, 6, 4), MaxLength = LogQuery.MaxLength };
        _search.SetResourceReference(BackgroundProperty, "SurfaceBackground");
        _search.SetResourceReference(ForegroundProperty, "TextPrimary");
        _search.SetResourceReference(BorderBrushProperty, "BorderBrush");
        _search.SetResourceReference(TextBox.CaretBrushProperty, "TextPrimary");
        AutomationProperties.SetName(_search, "Search of the new rule");
        AutomationProperties.SetAutomationId(_search, "HighlightSearch");
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Add(); e.Handled = true; }
        };
        var label = new Label { Content = "_Search for:", Target = _search, Padding = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(ForegroundProperty, "TextPrimary");
        add.Children.Add(label);
        add.Children.Add(_search);
        Grid.SetRow(add, 2);
        grid.Children.Add(add);

        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        Grid.SetRow(_status, 3);
        grid.Children.Add(_status);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var remove = new Button { Content = "_Remove", Margin = new Thickness(0, 0, 8, 0) };
        remove.SetResourceReference(StyleProperty, "CompactButton");
        remove.Click += (_, _) => Remove();
        var up = new Button { Content = "Move _up", Margin = new Thickness(0, 0, 8, 0) };
        up.SetResourceReference(StyleProperty, "CompactButton");
        up.Click += (_, _) => MoveBy(-1);
        var down = new Button { Content = "Move _down", Margin = new Thickness(0, 0, 8, 0) };
        down.SetResourceReference(StyleProperty, "CompactButton");
        down.Click += (_, _) => MoveBy(1);
        var close = new Button { Content = "_Close", IsCancel = true };
        close.SetResourceReference(StyleProperty, "CompactButton");
        close.Click += (_, _) => Close();
        buttons.Children.Add(up);
        buttons.Children.Add(down);
        buttons.Children.Add(remove);
        buttons.Children.Add(close);
        Grid.SetRow(buttons, 4);
        grid.Children.Add(buttons);

        // Move and Remove act on the rule chosen: off until one is.
        void Enable()
        {
            var at = _list.SelectedIndex;
            remove.IsEnabled = at >= 0;
            up.IsEnabled = at > 0;
            down.IsEnabled = at >= 0 && at < _rules.Count - 1;
        }
        _list.SelectionChanged += (_, _) => Enable();
        _rules.CollectionChanged += (_, _) => Enable();
        Enable();
        _status.Text = "Your rules are kept for the next time you open the log viewer.";

        Content = grid;
        Loaded += (_, _) => _search.Focus();
    }

    /// <summary>The rules as they stand when the window closes.</summary>
    public IReadOnlyList<HighlightRule> Rules => _rules.ToList();

    private void Add()
    {
        var text = _search.Text.Trim();
        if (text.Length == 0) { _status.Text = "Type the search of the rule first."; return; }
        if (_rules.Count >= LogViewerSettings.MaxRules) { _status.Text = "At most " + LogViewerSettings.MaxRules + " rules: remove one first."; return; }
        var rule = new HighlightRule { Search = text, Tone = _tone.SelectedItem is HighlightTone tone ? tone : HighlightTone.Red };
        if (rule.Query.IsEmpty) { _status.Text = "This search keeps every entry, so it is not a rule."; return; }
        _rules.Add(rule);
        _search.Clear();
        _status.Text = rule.Query.Problem.Length > 0 ? rule.Query.Problem : "Rule added: " + rule + ".";
    }

    private void Remove()
    {
        if (_list.SelectedItem is not HighlightRule rule) { _status.Text = "Choose a rule first."; return; }
        var at = _rules.IndexOf(rule);
        _rules.Remove(rule);
        if (_rules.Count > 0) { _list.SelectedIndex = Math.Min(at, _rules.Count - 1); }
        _status.Text = "Rule removed: " + rule + ".";
    }

    /// <summary>A row of a colour or a rule: a swatch of the colour before its words, which name the colour too.</summary>
    private static DataTemplate Coloured(string tonePath)
    {
        var swatch = new FrameworkElementFactory(typeof(Border));
        swatch.SetValue(WidthProperty, 14.0);
        swatch.SetValue(HeightProperty, 14.0);
        swatch.SetValue(MarginProperty, new Thickness(0, 0, 8, 0));
        swatch.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        swatch.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        swatch.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        swatch.Name = "Swatch";
        var words = new FrameworkElementFactory(typeof(TextBlock));
        words.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        words.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        words.SetBinding(TextBlock.TextProperty, new Binding { Converter = new Words() });
        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.AppendChild(swatch);
        row.AppendChild(words);
        var template = new DataTemplate { VisualTree = row };
        // A reference to the theme's colour, so a swatch follows a theme that changes while the window is open.
        foreach (HighlightTone tone in Enum.GetValues(typeof(HighlightTone)))
        {
            var trigger = new DataTrigger { Binding = new Binding(tonePath), Value = tone };
            trigger.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(LogRow.HighlightBrush(tone)), "Swatch"));
            template.Triggers.Add(trigger);
        }
        return template;
    }

    private sealed class Words : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value?.ToString();

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private void MoveBy(int step)
    {
        if (_list.SelectedItem is not HighlightRule rule) { _status.Text = "Choose a rule first."; return; }
        var at = _rules.IndexOf(rule);
        if (at + step < 0 || at + step >= _rules.Count) { return; }
        _rules.Move(at, at + step);
        _list.SelectedItem = rule;
    }
}
