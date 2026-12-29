using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TheCommonersMap
{
    // Appearance shared by Start and End nodes. Null members mean "use the default".
    public class LandmarkStyle
    {
        public string Name { get; set; }
        public string TextColor { get; set; }
        public string OutlineColor { get; set; }
        public double? Width { get; set; }
        public double? Height { get; set; }
        public string ImageId { get; set; }
        public string ImageName { get; set; }
        public string ImageMode { get; set; } = "Fit";

        public LandmarkStyle Clone()
        {
            return (LandmarkStyle)MemberwiseClone();
        }
    }

    // One entry of a row's allowed pool: a single type, a tag ("any type tagged X"), or Random Event.
    public class RowPoolEntry
    {
        public string TypeId { get; set; }
        public string Tag { get; set; }
        public double Weight { get; set; }
    }

    // "On the rows this matches, only these types can appear". Rules are checked top to bottom; the first match wins.
    public class RowRule
    {
        public int Row { get; set; } = 1;                 // the row, the rows-from-end, or N for "every Nth row"
        public bool FromEnd { get; set; }                 // older saves; Mode takes over when present
        public string Mode { get; set; }                  // Row, FromEnd, Every, Odd, Even, Middle
        public int StartRow { get; set; } = 1;            // "every Nth row" counts from here
        public bool SameForWholeRow { get; set; }         // one roll for the whole row
        public List<RowPoolEntry> Pool { get; set; } = new List<RowPoolEntry>();

        public string EffectiveMode()
        {
            return Mode ?? (FromEnd ? "FromEnd" : "Row");
        }

        // row: 1 = first row after Start. endRow = index of the End row.
        public bool Matches(int row, int endRow)
        {
            switch (EffectiveMode())
            {
                case "FromEnd":
                    return endRow - row == Row;
                case "Every":
                    return Row >= 1 && row >= StartRow && (row - StartRow) % Row == 0;
                case "Odd":
                    return row % 2 == 1;
                case "Even":
                    return row % 2 == 0;
                case "Middle":
                    int count = endRow - 1;   // always exactly one row; the higher one when there are two in the middle
                    return row == count / 2 + 1;
                default:
                    return row == Row;
            }
        }

        public RowRule Clone()
        {
            return new RowRule
            {
                Row = Row,
                FromEnd = FromEnd,
                Mode = Mode,
                StartRow = StartRow,
                SameForWholeRow = SameForWholeRow,
                Pool = Pool.Select(x => new RowPoolEntry { TypeId = x.TypeId, Tag = x.Tag, Weight = x.Weight }).ToList()
            };
        }
    }

    // Limits that apply to every type carrying a tag, counted together.
    public class TagRule
    {
        public string Tag { get; set; }
        public int MinRow { get; set; }
        public int MaxRow { get; set; }
        public int KeepClearOfEnd { get; set; }
        public int MaxPerRow { get; set; }
        public int MaxPerMap { get; set; }
        public int MinPerMap { get; set; }
        public bool NoRepeatLinked { get; set; }

        public bool IsEmpty()
        {
            return MinRow == 0 && MaxRow == 0 && KeepClearOfEnd == 0 && MaxPerRow == 0 &&
                   MaxPerMap == 0 && MinPerMap == 0 && !NoRepeatLinked;
        }
    }

    // A precise condition: "<subject> must / must not <relation> <target>".
    // Kinds are Any, Type or Tag. Order in the list = priority when rules conflict.
    public class AdvancedRule
    {
        public string SubjectKind { get; set; } = "Type";
        public string SubjectValue { get; set; }
        public bool MustNot { get; set; }
        public string Relation { get; set; } = "DirectlyBelow";
        public string TargetKind { get; set; } = "Type";
        public string TargetValue { get; set; }
        public int Count { get; set; } = 1;
        public int FromRow { get; set; }   // 0 = no limit
        public int ToRow { get; set; }     // 0 = no limit

        public bool Reshape { get; set; }

        public AdvancedRule Clone()
        {
            return (AdvancedRule)MemberwiseClone();
        }
    }

    public partial class MainWindow
    {
        private const int SaveVersion = 2;

        private List<RowRule> rowRules = new List<RowRule>();
        private const string RandomEventId = "random-event";

        // Look of the Random Event node (name, text color, image). It can be edited but never removed.
        private LandmarkStyle randomEventLook;

        // The Random Event takes part in generation rules like any other type (tags, limits).
        private CustomNodeTypeDefinition randomEventRules = new CustomNodeTypeDefinition { Id = "random-event", Name = "Random Event", Color = "White" };
        private List<TagRule> tagRules = new List<TagRule>();
        private List<AdvancedRule> advancedRules = new List<AdvancedRule>();
        private string lastRuleReport;

        private Dictionary<string, TextBlock> customWeightLabels = new Dictionary<string, TextBlock>();
        private LandmarkStyle startTemplate;   // look of the generated Start, kept across Generate
        private LandmarkStyle endTemplate;     // look of the generated End, kept across Generate
        private int loadingVersion = SaveVersion;

        private class ImageExportOptions
        {
            public bool Transparent;
            public double Scale = 2;
            public double Padding = 30;
            public bool Lines = true;
            public bool Nodes = true;
        }
        private ImageExportOptions imageExportOptions = new ImageExportOptions();

        // =====================================================================
        // Sidebar weights with percentages
        // =====================================================================

        private static string FormatWeightLabel(double weight, double total)
        {
            double percent = total > 0 ? weight / total * 100 : 0;
            return string.Format("{0} \u00B7 {1:0}%", weight, percent);
        }

        void UpdateWeightLabels()
        {
            double total = customNodeTypes.Sum(x => (double)x.Weight);
            if (WeightRandomEvent != null)
                total += (int)WeightRandomEvent.Value;

            foreach (CustomNodeTypeDefinition definition in customNodeTypes)
            {
                TextBlock label;
                if (customWeightLabels.TryGetValue(definition.Id, out label))
                    label.Text = FormatWeightLabel(definition.Weight, total);
            }

            if (WeightRandomEvent != null && WeightRandomEventLabel != null)
                WeightRandomEventLabel.Text = FormatWeightLabel((int)WeightRandomEvent.Value, total);
        }

        private void RefreshCustomWeightControls()
        {
            if (CustomWeightPanel == null)
                return;

            CustomWeightPanel.Children.Clear();
            customWeightSliders.Clear();
            customWeightLabels.Clear();

            foreach (CustomNodeTypeDefinition definition in customNodeTypes)
            {
                StackPanel row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 2, 0, 2)
                };

                row.Children.Add(new TextBlock
                {
                    Text = definition.Name,
                    ToolTip = definition.Name,
                    Foreground = GetBrush(definition.Color),
                    Width = 84,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                });

                Slider slider = new Slider
                {
                    Minimum = 0,
                    Maximum = advancedSettings.WeightMaximum,
                    Value = Math.Max(0, Math.Min(advancedSettings.WeightMaximum, definition.Weight)),
                    Width = 66,
                    Tag = definition
                };

                TextBlock label = new TextBlock
                {
                    Foreground = Brushes.White,
                    FontSize = 11,
                    Width = 56,
                    Margin = new Thickness(4, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };

                slider.ValueChanged += (s, e) =>
                {
                    definition.Weight = (int)e.NewValue;
                    UpdateWeightLabels();
                };

                customWeightSliders[definition.Id] = slider;
                customWeightLabels[definition.Id] = label;
                row.Children.Add(slider);
                row.Children.Add(label);
                CustomWeightPanel.Children.Add(row);
            }

            UpdateWeightLabels();
        }

        // =====================================================================
        // Random Events dialog (special events list, percentages, import/export)
        // =====================================================================

        private class EventRow
        {
            public RandomEventScenario Scenario;
            public string WeightText { get; set; }
            public string Preview
            {
                get { return (Scenario.Text ?? "").Replace("\r\n", " ").Replace("\n", " "); }
            }
        }

        private StackPanel CreateWeightRowWithPercent(string name, TextBox box, out TextBlock percent)
        {
            StackPanel row = CreateWeightRow(name, box);
            percent = new TextBlock
            {
                Foreground = Brushes.Gray,
                Width = 60,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(percent);
            return row;
        }

        // Keeps a percentage label next to each weight box up to date while typing.
        private void WirePercentLabels(IList<TextBox> boxes, IList<TextBlock> labels)
        {
            Action update = delegate
            {
                double[] values = new double[boxes.Count];
                double total = 0;
                for (int i = 0; i < boxes.Count; i++)
                {
                    double v;
                    if (!double.TryParse(boxes[i].Text, out v) || v < 0)
                        v = 0;
                    values[i] = v;
                    total += v;
                }
                for (int i = 0; i < labels.Count; i++)
                    labels[i].Text = total > 0 ? string.Format("{0:0.#}%", values[i] / total * 100) : "0%";
            };

            foreach (TextBox box in boxes)
                box.TextChanged += delegate { update(); };

            update();
        }

        private bool TryReadWeight(string text, Window owner, out double weight)
        {
            if (!double.TryParse(text, out weight))
            {
                MessageBox.Show(owner, "Weight must be a number.", "Invalid Weight", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            if (weight < 0)
            {
                MessageBox.Show(owner, "Weight cannot be negative.", "Invalid Weight", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return true;
        }

        // ---- text format:  "weight | text"  (weight optional, defaults to 1) ----

        private static string ExportEventList(IEnumerable<RandomEventScenario> events)
        {
            return string.Join(Environment.NewLine, events.Select(x =>
                x.Weight.ToString("0.##", CultureInfo.InvariantCulture) + " | " +
                (x.Text ?? "").Replace("\r\n", "\\n").Replace("\n", "\\n")));
        }

        private static List<RandomEventScenario> ParseEventList(string text)
        {
            List<RandomEventScenario> result = new List<RandomEventScenario>();
            if (string.IsNullOrWhiteSpace(text))
                return result;

            foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0)
                    continue;

                if (line.StartsWith("- ") || line.StartsWith("* ") || line.StartsWith("\u2022 "))
                    line = line.Substring(2).Trim();

                double weight = 1;
                string body = line;
                int bar = line.IndexOf('|');

                if (bar > 0)
                {
                    string head = line.Substring(0, bar).Trim();
                    double parsed;
                    if ((double.TryParse(head, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ||
                         double.TryParse(head, out parsed)) && parsed >= 0)
                    {
                        weight = parsed;
                        body = line.Substring(bar + 1).Trim();
                    }
                }

                body = body.Replace("\\n", "\n");
                if (body.Length == 0)
                    continue;

                result.Add(new RandomEventScenario(body, weight));
            }

            return result;
        }

        private void ShowEventListDialog(Window owner, List<RandomEventScenario> working, Action changed)
        {
            Window window = new Window
            {
                Title = "Import / Export Special Events",
                Width = 640,
                Height = 520,
                Owner = owner,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Brushes.Black,
                Foreground = Brushes.White
            };

            Grid grid = new Grid { Margin = new Thickness(10) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock help = new TextBlock
            {
                Text = "One event per line:   weight | text\n" +
                       "The weight is optional - a line without one counts as 1.   Type \\n inside an event for a line break.\n" +
                       "Export: copy the text below.   Import: paste your list over it, then choose Replace or Add.",
                Foreground = Brushes.Gray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(help, 0);
            grid.Children.Add(help);

            TextBox box = new TextBox
            {
                Text = ExportEventList(working),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = Brushes.Black,
                Foreground = Brushes.White,
                BorderBrush = Brushes.Gray,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 13
            };
            Grid.SetRow(box, 1);
            grid.Children.Add(box);

            TextBlock status = new TextBlock { Foreground = Brushes.Gray, Margin = new Thickness(0, 6, 0, 0) };
            Action updateStatus = () =>
            {
                status.Text = ParseEventList(box.Text).Count + " event(s) found in the text";
            };
            box.TextChanged += (s, e) => updateStatus();
            updateStatus();
            Grid.SetRow(status, 2);
            grid.Children.Add(status);

            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 0)
            };
            Button copy = new Button { Content = "Copy All", Width = 90, Margin = new Thickness(0, 0, 6, 0) };
            Button replace = new Button { Content = "Replace List", Width = 100, Margin = new Thickness(0, 0, 6, 0) };
            Button add = new Button { Content = "Add To List", Width = 100, Margin = new Thickness(0, 0, 6, 0) };
            Button close = new Button { Content = "Close", Width = 80 };

            copy.Click += (s, e) =>
            {
                try { Clipboard.SetText(box.Text); }
                catch (Exception ex) { MessageBox.Show(window, ex.Message, "Copy", MessageBoxButton.OK, MessageBoxImage.Warning); }
            };

            replace.Click += (s, e) =>
            {
                List<RandomEventScenario> parsed = ParseEventList(box.Text);
                if (parsed.Count == 0)
                {
                    MessageBox.Show(window, "There are no events in the text.", "Import", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                working.Clear();
                working.AddRange(parsed);
                changed();
                window.Close();
            };

            add.Click += (s, e) =>
            {
                List<RandomEventScenario> parsed = ParseEventList(box.Text);
                if (parsed.Count == 0)
                {
                    MessageBox.Show(window, "There are no events in the text.", "Import", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                working.AddRange(parsed);
                changed();
                window.Close();
            };

            close.Click += (s, e) => window.Close();

            buttons.Children.Add(copy);
            buttons.Children.Add(replace);
            buttons.Children.Add(add);
            buttons.Children.Add(close);
            Grid.SetRow(buttons, 3);
            grid.Children.Add(buttons);

            window.Content = grid;
            window.ShowDialog();
        }

        private void EditRandomEventsV2()
        {
            Window window = new Window
            {
                Title = "Random Events",
                Width = 860,
                Height = 620,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = Brushes.Black,
                Foreground = Brushes.White
            };

            Grid grid = new Grid { Margin = new Thickness(10) };
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TabControl tabs = new TabControl { Background = Brushes.Black, Foreground = Brushes.White };

            // ---------------- TAB 1: Event odds ----------------
            TabItem generalTab = new TabItem { Header = "Event Odds" };
            StackPanel generalPanel = new StackPanel { Margin = new Thickness(10) };

            generalPanel.Children.Add(new TextBlock
            {
                Text = "What happens when a Random Event is revealed?",
                Foreground = Brushes.White,
                FontSize = 16,
                Margin = new Thickness(0, 0, 0, 12)
            });

            TextBox specialWeightBox = CreateWeightBox(randomEventSpecialWeight);
            TextBox nodeWeightBox = CreateWeightBox(randomEventNodeWeight);
            TextBlock specialPercent, nodePercent;
            generalPanel.Children.Add(CreateWeightRowWithPercent("Special Event", specialWeightBox, out specialPercent));
            generalPanel.Children.Add(CreateWeightRowWithPercent("Resolve into Node", nodeWeightBox, out nodePercent));
            WirePercentLabels(new[] { specialWeightBox, nodeWeightBox }, new[] { specialPercent, nodePercent });

            generalPanel.Children.Add(new TextBlock
            {
                Text = "These are relative weights. For example, 3 vs 1 means\nSpecial Events are three times as likely as Node resolutions.",
                Foreground = Brushes.Gray,
                Margin = new Thickness(0, 12, 0, 0)
            });
            generalTab.Content = generalPanel;

            // ---------------- TAB 2: Node resolution ----------------
            TabItem nodeTab = new TabItem { Header = "Node Resolution" };
            StackPanel nodePanel = new StackPanel { Margin = new Thickness(10) };

            nodePanel.Children.Add(new TextBlock
            {
                Text = "Weights used when a Random Event resolves into a node",
                Foreground = Brushes.White,
                FontSize = 16,
                Margin = new Thickness(0, 0, 0, 12)
            });

            Dictionary<string, TextBox> customNodeWeightBoxes = new Dictionary<string, TextBox>();
            List<TextBox> resolutionBoxes = new List<TextBox>();
            List<TextBlock> resolutionLabels = new List<TextBlock>();

            foreach (CustomNodeTypeDefinition customType in customNodeTypes)
            {
                TextBox box = CreateWeightBox(customType.RandomEventWeight);
                TextBlock percent;
                nodePanel.Children.Add(CreateWeightRowWithPercent(customType.Name, box, out percent));
                customNodeWeightBoxes[customType.Id] = box;
                resolutionBoxes.Add(box);
                resolutionLabels.Add(percent);
            }
            WirePercentLabels(resolutionBoxes, resolutionLabels);

            nodePanel.Children.Add(new TextBlock
            {
                Text = "These weights are independent from the normal map weights.",
                Foreground = Brushes.Gray,
                Margin = new Thickness(0, 12, 0, 0)
            });
            nodeTab.Content = nodePanel;

            // ---------------- TAB 3: Special events ----------------
            TabItem eventsTab = new TabItem { Header = "Special Events" };

            // Work on copies so Cancel really cancels.
            List<RandomEventScenario> working = randomEventScenarios
                .Select(x => new RandomEventScenario(x.Text, x.Weight))
                .ToList();
            bool showPercent = false;

            Grid eventsGrid = new Grid { Margin = new Thickness(10) };
            eventsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            eventsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            eventsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            eventsGrid.RowDefinitions.Add(new RowDefinition());
            eventsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            CheckBox percentBox = new CheckBox
            {
                Content = "Show weights as percentages",
                Foreground = Brushes.White,
                Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(percentBox, 0);
            Grid.SetColumnSpan(percentBox, 2);
            eventsGrid.Children.Add(percentBox);

            ListBox listBox = new ListBox
            {
                Background = Brushes.Black,
                Foreground = Brushes.White,
                BorderBrush = Brushes.Gray,
                FontSize = 14
            };

            Style itemStyle = new Style(typeof(ListBoxItem));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Black));
            itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            Trigger selectedTrigger = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            selectedTrigger.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.Black));
            selectedTrigger.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.LightGray));
            itemStyle.Triggers.Add(selectedTrigger);
            listBox.ItemContainerStyle = itemStyle;

            listBox.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            listBox.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);

            // weight (right aligned) | thin grey divider | text (trimmed with an ellipsis)
            listBox.ItemTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(
                "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
                "<Grid>" +
                "<Grid.ColumnDefinitions>" +
                "<ColumnDefinition Width=\"58\"/><ColumnDefinition Width=\"Auto\"/><ColumnDefinition Width=\"*\"/>" +
                "</Grid.ColumnDefinitions>" +
                "<TextBlock Text=\"{Binding WeightText}\" HorizontalAlignment=\"Right\"/>" +
                "<Border Grid.Column=\"1\" Width=\"1\" Height=\"14\" Background=\"#777777\" Margin=\"8,0\" VerticalAlignment=\"Center\"/>" +
                "<TextBlock Grid.Column=\"2\" Text=\"{Binding Preview}\" TextTrimming=\"CharacterEllipsis\" TextWrapping=\"NoWrap\"/>" +
                "</Grid></DataTemplate>");

            Grid.SetRow(listBox, 1);
            Grid.SetColumn(listBox, 0);
            eventsGrid.Children.Add(listBox);

            Grid editorGrid = new Grid { Margin = new Thickness(10, 0, 0, 0) };
            editorGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            editorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBox editor = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = Brushes.Black,
                Foreground = Brushes.White,
                BorderBrush = Brushes.Gray,
                FontSize = 14
            };
            Grid.SetRow(editor, 0);
            editorGrid.Children.Add(editor);

            StackPanel weightPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
            weightPanel.Children.Add(new TextBlock
            {
                Text = "Weight:",
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            TextBox eventWeightBox = CreateWeightBox(1.0);
            weightPanel.Children.Add(eventWeightBox);
            Grid.SetRow(weightPanel, 1);
            editorGrid.Children.Add(weightPanel);

            Grid.SetRow(editorGrid, 1);
            Grid.SetColumn(editorGrid, 1);
            eventsGrid.Children.Add(editorGrid);

            Func<RandomEventScenario> current = () =>
            {
                EventRow row = listBox.SelectedItem as EventRow;
                return row == null ? null : row.Scenario;
            };

            Action<RandomEventScenario> refresh = null;
            refresh = selectScenario =>
            {
                double total = working.Where(x => x.Weight > 0).Sum(x => x.Weight);
                List<EventRow> rows = working.Select(x => new EventRow
                {
                    Scenario = x,
                    WeightText = showPercent
                        ? string.Format("{0:0.#}%", total > 0 ? x.Weight / total * 100 : 0)
                        : x.Weight.ToString("0.##")
                }).ToList();

                listBox.ItemsSource = rows;

                if (selectScenario != null)
                    listBox.SelectedItem = rows.FirstOrDefault(r => r.Scenario == selectScenario);
            };

            percentBox.Checked += (s, e) => { showPercent = true; refresh(current()); };
            percentBox.Unchecked += (s, e) => { showPercent = false; refresh(current()); };

            listBox.SelectionChanged += (s, e) =>
            {
                RandomEventScenario selected = current();
                if (selected == null)
                    return;

                editor.Text = selected.Text;
                eventWeightBox.Text = selected.Weight.ToString();
            };

            StackPanel eventButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            Button addButton = new Button { Content = "Add", Width = 80, Margin = new Thickness(0, 0, 6, 0) };
            Button updateButton = new Button { Content = "Update", Width = 80, Margin = new Thickness(0, 0, 6, 0) };
            Button removeButton = new Button { Content = "Remove", Width = 80, Margin = new Thickness(0, 0, 20, 0) };
            Button importExportButton = new Button { Content = "Import / Export...", Width = 130 };

            addButton.Click += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(editor.Text))
                    return;

                double weight;
                if (!TryReadWeight(eventWeightBox.Text, window, out weight))
                    return;

                working.Add(new RandomEventScenario(editor.Text.Trim(), weight));
                refresh(null);
                editor.Clear();
                eventWeightBox.Text = "1";
            };

            updateButton.Click += (s, e) =>
            {
                RandomEventScenario selected = current();
                if (selected == null || string.IsNullOrWhiteSpace(editor.Text))
                    return;

                double weight;
                if (!TryReadWeight(eventWeightBox.Text, window, out weight))
                    return;

                selected.Text = editor.Text.Trim();
                selected.Weight = weight;
                refresh(selected);
            };

            removeButton.Click += (s, e) =>
            {
                RandomEventScenario selected = current();
                if (selected == null)
                    return;

                working.Remove(selected);
                refresh(null);
                editor.Clear();
                eventWeightBox.Text = "1";
            };

            importExportButton.Click += (s, e) =>
            {
                ShowEventListDialog(window, working, () =>
                {
                    refresh(null);
                    editor.Clear();
                    eventWeightBox.Text = "1";
                });
            };

            eventButtons.Children.Add(addButton);
            eventButtons.Children.Add(updateButton);
            eventButtons.Children.Add(removeButton);
            eventButtons.Children.Add(importExportButton);
            Grid.SetRow(eventButtons, 2);
            Grid.SetColumnSpan(eventButtons, 2);
            eventsGrid.Children.Add(eventButtons);

            refresh(null);
            eventsTab.Content = eventsGrid;

            Action applyLook;
            TabItem lookTab = BuildRandomEventLookTab(window, out applyLook);

            tabs.Items.Add(generalTab);
            tabs.Items.Add(nodeTab);
            tabs.Items.Add(eventsTab);
            tabs.Items.Add(lookTab);
            Grid.SetRow(tabs, 0);
            grid.Children.Add(tabs);

            // ---------------- Save / Cancel ----------------
            StackPanel bottomButtons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 0)
            };
            Button saveButton = new Button { Content = "Save", Width = 80, Margin = new Thickness(0, 0, 6, 0) };
            Button cancelButton = new Button { Content = "Cancel", Width = 80 };

            saveButton.Click += (s, e) =>
            {
                double special;
                if (!double.TryParse(specialWeightBox.Text, out special) || special < 0)
                {
                    MessageBox.Show(window, "Special Event weight must be a non-negative number.");
                    return;
                }

                double resolve;
                if (!double.TryParse(nodeWeightBox.Text, out resolve) || resolve < 0)
                {
                    MessageBox.Show(window, "Node Resolution weight must be a non-negative number.");
                    return;
                }

                randomEventSpecialWeight = special;
                randomEventNodeWeight = resolve;

                foreach (CustomNodeTypeDefinition customType in customNodeTypes)
                {
                    TextBox box;
                    if (customNodeWeightBoxes.TryGetValue(customType.Id, out box))
                        customType.RandomEventWeight = GetNodeWeight(box);
                }

                randomEventScenarios.Clear();
                randomEventScenarios.AddRange(working);

                applyLook();
                PruneUnusedImages();
                RefreshMap();
                window.Close();
            };

            cancelButton.Click += (s, e) => window.Close();

            bottomButtons.Children.Add(saveButton);
            bottomButtons.Children.Add(cancelButton);
            Grid.SetRow(bottomButtons, 1);
            grid.Children.Add(bottomButtons);

            window.Content = grid;
            window.ShowDialog();
        }

        // =====================================================================
        // Start / End ("landmark") nodes
        // =====================================================================

        private static bool IsLandmark(MapNode node)
        {
            return node.Type == NodeType.Start || node.Type == NodeType.End;
        }

        // Called by GenerateMap: the generated Start/End get the saved look.
        private void ApplyLandmarkTemplates(IEnumerable<MapNode> nodes)
        {
            foreach (MapNode node in nodes)
            {
                LandmarkStyle template = null;

                if (node.Type == NodeType.Start)
                    template = startTemplate;
                else if (node.Type == NodeType.End)
                    template = endTemplate;
                else
                    continue;

                node.Generated = true;

                if (template != null)
                {
                    node.Style = template.Clone();
                    node.Name = template.Name;
                }
            }
        }

        // Editing the generated Start/End also updates the look used by future maps.
        private void SyncLandmarkTemplate(MapNode node)
        {
            if (!node.Generated)
                return;

            LandmarkStyle copy = node.Style == null ? null : node.Style.Clone();

            if (node.Type == NodeType.Start)
                startTemplate = copy;
            else if (node.Type == NodeType.End)
                endTemplate = copy;
        }

        private bool IsCircleShape()
        {
            return string.Equals(advancedSettings.NodeShape, "Circle", StringComparison.OrdinalIgnoreCase);
        }

        private Size GetNodeSize(MapNode node)
        {
            bool landmark = IsLandmark(node);
            LandmarkStyle style = landmark ? node.Style : null;

            if (IsCircleShape())
            {
                double diameter = style != null && style.Width.HasValue
                    ? style.Width.Value
                    : advancedSettings.CircleDiameter * (landmark ? 1.25 : 1.0);
                return new Size(diameter, diameter);
            }

            double width = style != null && style.Width.HasValue
                ? style.Width.Value
                : advancedSettings.NormalNodeWidth * (landmark ? 1.25 : 1.0);
            double height = style != null && style.Height.HasValue
                ? style.Height.Value
                : advancedSettings.NormalNodeHeight * (landmark ? 1.2 : 1.0);
            return new Size(width, height);
        }

        private double GetNodeHalfHeight(MapNode node)
        {
            return GetNodeSize(node).Height / 2;
        }

        private Brush GetNodeBrush(MapNode node)
        {
            if (IsHiddenRandomEvent(node) && randomEventLook != null && !string.IsNullOrWhiteSpace(randomEventLook.TextColor))
                return GetBrush(randomEventLook.TextColor);

            if (IsLandmark(node) && node.Style != null && !string.IsNullOrWhiteSpace(node.Style.TextColor))
                return GetBrush(node.Style.TextColor);

            if (!string.IsNullOrWhiteSpace(node.CustomTypeId))
            {
                CustomNodeTypeDefinition customType = FindCustomType(node.CustomTypeId);
                if (customType != null)
                    return GetBrush(customType.Color);
            }

            return TypeColors.ContainsKey(node.Type) ? TypeColors[node.Type] : Brushes.White;
        }

        private Brush GetNodeOutline(MapNode node, bool forExport = false)
        {
            if (!forExport && selectedNodes.Contains(node))
                return Brushes.DeepSkyBlue;

            bool landmark = IsLandmark(node);
            bool customOutline = landmark && node.Style != null && !string.IsNullOrWhiteSpace(node.Style.OutlineColor);

            if (landmark)
                return customOutline
                    ? GetBrush(node.Style.OutlineColor)
                    : (node.Type == NodeType.Start ? Brushes.Cyan : Brushes.Red);

            return GetBrush(advancedSettings.NodeOutlineColor);
        }

        private double GetNodeOutlineThickness(MapNode node, bool forExport = false)
        {
            if (!forExport && selectedNodes.Contains(node))
                return 3;
            return 1;
        }

        private ContextMenu BuildLandmarkContextMenu(MapNode node)
        {
            ContextMenu menu = new ContextMenu();
            string kindName = node.Type == NodeType.Start ? "Start" : "End";

            AddIntegrateItem(menu, node);

            MenuItem edit = new MenuItem { Header = "Customize " + kindName + "..." };
            edit.Click += delegate { EditLandmarkAppearance(node); };
            menu.Items.Add(edit);

            MenuItem noteItem = new MenuItem
            {
                Header = string.IsNullOrWhiteSpace(node.Note) ? "Add Note" : "Change Note"
            };
            noteItem.Click += delegate { EditNodeNote(node); };
            menu.Items.Add(noteItem);

            MenuItem kind = new MenuItem { Header = "Kind" };
            foreach (NodeType t in new[] { NodeType.Start, NodeType.End })
            {
                NodeType target = t;
                MenuItem item = new MenuItem
                {
                    Header = target == NodeType.Start ? "Start" : "End",
                    IsCheckable = false,
                    IsChecked = node.Type == target
                };
                item.Click += delegate
                {
                    if (node.Type == target)
                        return;
                    node.Type = target;
                    node.Generated = false;   // no longer the map's generated Start/End
                    RefreshMap();
                };
                kind.Items.Add(item);
            }
            menu.Items.Add(kind);

            menu.Items.Add(new Separator());

            MenuItem addConnection = new MenuItem { Header = "Add Connection" };
            addConnection.Click += (s, e) => BeginAddConnection(node);
            menu.Items.Add(addConnection);

            MenuItem removeConnection = new MenuItem { Header = "Remove Connection" };
            removeConnection.Click += (s, e) => BeginRemoveConnection(node);
            menu.Items.Add(removeConnection);

            menu.Items.Add(new Separator());

            MenuItem deleteNode = new MenuItem { Header = "Delete Node" };
            deleteNode.Click += (s, e) => DeleteNode(node);
            menu.Items.Add(deleteNode);

            return menu;
        }

        private void EditLandmarkAppearance(MapNode node)
        {
            bool isStart = node.Type == NodeType.Start;
            bool circle = IsCircleShape();
            LandmarkStyle style = node.Style != null ? node.Style.Clone() : new LandmarkStyle();
            bool saved = false;

            Window window = new Window
            {
                Title = "Customize " + (isStart ? "Start" : "End"),
                Width = 400,
                SizeToContent = SizeToContent.Height,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Brushes.Black,
                ResizeMode = ResizeMode.NoResize
            };

            StackPanel panel = new StackPanel { Margin = new Thickness(12) };

            Action<string, UIElement> addField = (label, control) =>
            {
                panel.Children.Add(new TextBlock { Text = label, Foreground = Brushes.White, Margin = new Thickness(0, 6, 0, 2) });
                panel.Children.Add(control);
            };

            TextBox name = new TextBox { Text = node.Name ?? "" };
            TextBox textColor = new TextBox { Text = style.TextColor ?? "" };
            TextBox outlineColor = new TextBox { Text = style.OutlineColor ?? "" };
            TextBox width = new TextBox { Text = style.Width.HasValue ? style.Width.Value.ToString() : "" };
            TextBox height = new TextBox { Text = style.Height.HasValue ? style.Height.Value.ToString() : "" };

            addField("Name (blank = " + (isStart ? "Start" : "End") + ")", name);
            addField("Text color (blank = default, e.g. Cyan or #FF00FF00)", textColor);
            addField("Outline color (blank = default)", outlineColor);
            addField(circle ? "Diameter (blank = default)" : "Width (blank = default)", width);
            if (!circle)
                addField("Height (blank = default)", height);

            // ---- image ----
            string workingImageId = style.ImageId;
            byte[] workingImageData = null;
            string workingImageName = style.ImageName;

            Image preview = new Image
            {
                Height = 56,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 6, 0, 4)
            };
            TextBlock imageLabel = new TextBlock { Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap };
            ComboBox modeBox = new ComboBox
            {
                ItemsSource = new[] { "Scale to fit (show everything)", "Crop to fill (no empty space)" },
                SelectedIndex = string.Equals(style.ImageMode, "Crop", StringComparison.OrdinalIgnoreCase) ? 1 : 0,
                Background = Brushes.White,
                Foreground = Brushes.Black,
                Margin = new Thickness(0, 6, 0, 0)
            };
            Button chooseImage = new Button { Content = "Choose Image...", Width = 110, Margin = new Thickness(0, 0, 6, 0) };
            Button clearImage = new Button { Content = "Use Text", Width = 80 };

            Action refreshImageUi = () =>
            {
                BitmapImage currentImage = workingImageData != null
                    ? DecodeImage(workingImageData)
                    : GetTypeImage(workingImageId);

                preview.Source = currentImage;
                imageLabel.Text = currentImage == null
                    ? "No image - the node shows its name as text."
                    : (string.IsNullOrEmpty(workingImageName) ? "Image selected" : workingImageName);
                modeBox.IsEnabled = currentImage != null;
                clearImage.IsEnabled = currentImage != null;
            };

            chooseImage.Click += (s, e) =>
            {
                OpenFileDialog picker = new OpenFileDialog
                {
                    Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.ico|All files|*.*"
                };
                if (picker.ShowDialog(window) != true)
                    return;

                byte[] data;
                try { data = File.ReadAllBytes(picker.FileName); }
                catch (Exception ex)
                {
                    MessageBox.Show(window, ex.Message, "Could not read image", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (DecodeImage(data) == null)
                {
                    MessageBox.Show(window, "That file could not be read as an image.", "Unsupported image", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                workingImageData = data;
                workingImageName = System.IO.Path.GetFileName(picker.FileName);
                refreshImageUi();
            };

            clearImage.Click += (s, e) =>
            {
                workingImageData = null;
                workingImageId = null;
                workingImageName = null;
                refreshImageUi();
            };

            panel.Children.Add(new TextBlock { Text = "Image (shown instead of the text)", Foreground = Brushes.White, Margin = new Thickness(0, 12, 0, 0) });
            StackPanel imageButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            imageButtons.Children.Add(chooseImage);
            imageButtons.Children.Add(clearImage);
            panel.Children.Add(imageButtons);
            panel.Children.Add(preview);
            panel.Children.Add(imageLabel);
            panel.Children.Add(modeBox);
            refreshImageUi();

            // ---- buttons ----
            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };
            Button save = new Button { Content = "Save", Width = 80, Margin = new Thickness(0, 0, 6, 0) };
            Button reset = new Button { Content = "Reset to Default", Width = 110, Margin = new Thickness(0, 0, 6, 0) };
            Button cancel = new Button { Content = "Cancel", Width = 80 };

            save.Click += (s, e) =>
            {
                double? newWidth = null, newHeight = null;
                double parsed;

                if (!string.IsNullOrWhiteSpace(width.Text))
                {
                    if (!double.TryParse(width.Text, out parsed) || parsed <= 0)
                    {
                        MessageBox.Show(window, "Size must be a positive number, or blank for the default.", "Invalid size", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    newWidth = parsed;
                }

                if (!circle && !string.IsNullOrWhiteSpace(height.Text))
                {
                    if (!double.TryParse(height.Text, out parsed) || parsed <= 0)
                    {
                        MessageBox.Show(window, "Size must be a positive number, or blank for the default.", "Invalid size", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    newHeight = parsed;
                }
                else if (circle)
                {
                    newHeight = style.Height;   // keep a box-shape height if one was set earlier
                }

                style.Name = string.IsNullOrWhiteSpace(name.Text) ? null : name.Text.Trim();
                style.TextColor = string.IsNullOrWhiteSpace(textColor.Text) ? null : textColor.Text.Trim();
                style.OutlineColor = string.IsNullOrWhiteSpace(outlineColor.Text) ? null : outlineColor.Text.Trim();
                style.Width = newWidth;
                style.Height = newHeight;
                style.ImageMode = modeBox.SelectedIndex == 1 ? "Crop" : "Fit";

                if (workingImageData != null)
                {
                    string newImageId = Guid.NewGuid().ToString("N");
                    imageStore[newImageId] = workingImageData;
                    style.ImageId = newImageId;
                    style.ImageName = workingImageName;
                }
                else
                {
                    style.ImageId = workingImageId;
                    style.ImageName = workingImageId == null ? null : workingImageName;
                }

                node.Name = style.Name;
                node.Style = style;
                SyncLandmarkTemplate(node);

                saved = true;
                window.Close();
            };

            reset.Click += (s, e) =>
            {
                node.Style = null;
                node.Name = null;
                SyncLandmarkTemplate(node);
                saved = true;
                window.Close();
            };

            cancel.Click += (s, e) => window.Close();

            buttons.Children.Add(save);
            buttons.Children.Add(reset);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);

            window.Content = panel;
            window.ShowDialog();

            if (saved)
            {
                PruneUnusedImages();
                RefreshMap();
            }
        }

        // =====================================================================
        // Loose nodes and levels
        // =====================================================================

        private class LevelAxis
        {
            public double RefY;
            public int RefLevel;
            public double Dir;       // +1 = levels grow downward, -1 = upward
            public double Spacing;

            public double ToY(int level) { return RefY + Dir * (level - RefLevel) * Spacing; }
            public double ToLevel(double y) { return RefLevel + Dir * (y - RefY) / Spacing; }
        }

        // Works out where levels sit from the nodes that are really on a level.
        private LevelAxis GetLevelAxis()
        {
            List<MapNode> placed = currentNodes.Where(n => !n.Loose).ToList();
            if (placed.Count == 0)
                return null;

            MapNode first = placed.OrderBy(n => n.Level).First();
            MapNode last = placed.OrderByDescending(n => n.Level).First();

            double dir = advancedSettings.StartAtBottom ? -1 : 1;
            double spacing = Math.Max(1, advancedSettings.LevelSpacing);

            if (last.Level != first.Level)
            {
                dir = last.Position.Y >= first.Position.Y ? 1 : -1;
                spacing = Math.Max(1, Math.Abs(last.Position.Y - first.Position.Y) / (last.Level - first.Level));
            }

            return new LevelAxis
            {
                RefY = first.Position.Y,
                RefLevel = first.Level,
                Dir = dir,
                Spacing = spacing
            };
        }

        private int GetMaxPlacedLevel()
        {
            return currentNodes.Where(n => !n.Loose).Select(n => n.Level).DefaultIfEmpty(0).Max();
        }

        // Keeps the Depth slider matching the real number of levels.
        private void SyncDepthSlider()
        {
            int depth = GetMaxPlacedLevel();

            if (depth > DepthSlider.Maximum)
            {
                advancedSettings.DepthMaximum = depth;
                DepthSlider.Maximum = depth;
            }

            DepthSlider.Value = Math.Max(DepthSlider.Minimum, depth);
        }

        private void AddIntegrateItem(ContextMenu menu, MapNode node)
        {
            if (!node.Loose)
                return;

            MenuItem item = new MenuItem
            {
                Header = "Integrate Node",
                ToolTip = "Snap this node into the nearest level"
            };
            item.Click += delegate { IntegrateNode(node); };
            menu.Items.Add(item);
            menu.Items.Add(new Separator());
        }

        private void IntegrateNode(MapNode node)
        {
            LevelAxis axis = GetLevelAxis();
            if (axis == null)
            {
                MessageBox.Show("There are no levels to integrate into yet.", "Integrate Node", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            int level = (int)Math.Round(axis.ToLevel(node.Position.Y));
            level = Math.Max(0, Math.Min(GetMaxPlacedLevel(), level));

            List<MapNode> row = currentNodes
                .Where(n => !n.Loose && n != node && n.Level == level)
                .OrderBy(n => n.Position.X)
                .ToList();

            int index = row.Count(n => n.Position.X < node.Position.X);
            int oldCount = row.Count;
            double y = axis.ToY(level);

            double center = node.Position.X;
            double gap = 0;
            if (oldCount > 0)
            {
                double minX = row[0].Position.X;
                double maxX = row[oldCount - 1].Position.X;
                center = (minX + maxX) / 2;
                gap = oldCount >= 2 ? (maxX - minX) / (oldCount - 1) : advancedSettings.HorizontalSpacing;
                gap = Math.Max(gap, GetNodeSize(node).Width + 20);
            }

            node.Loose = false;
            node.Level = level;
            row.Insert(index, node);

            if (oldCount == 0)
            {
                node.Position = new Point(node.Position.X, y);
            }
            else
            {
                for (int i = 0; i < row.Count; i++)
                {
                    double x = center + (i - (row.Count - 1) / 2.0) * gap;
                    row[i].Position = new Point(x, y);
                }
            }

            RelayoutCurrentMap();
        }

        private void AddLevelAt(double mouseY)
        {
            LevelAxis axis = GetLevelAxis();
            if (axis == null)
                return;

            double mouseLevel = axis.ToLevel(mouseY);
            int newLevel = (int)Math.Floor(mouseLevel) + 1;
            newLevel = Math.Max(1, Math.Min(GetMaxPlacedLevel(), newLevel));
            double shift = axis.Dir * axis.Spacing;

            // Everything farther from the Start than the mouse moves one level out.
            foreach (MapNode node in currentNodes)
            {
                bool farther = node.Loose
                    ? axis.ToLevel(node.Position.Y) > mouseLevel
                    : node.Level >= newLevel;

                if (!farther)
                    continue;

                if (!node.Loose)
                    node.Level++;
                node.Position = new Point(node.Position.X, node.Position.Y + shift);
            }

            SyncDepthSlider();
            RelayoutCurrentMap();
        }

        private void DeleteNearestLevel(double mouseY)
        {
            LevelAxis axis = GetLevelAxis();
            if (axis == null)
                return;

            int level = (int)Math.Round(axis.ToLevel(mouseY));
            level = Math.Max(0, Math.Min(GetMaxPlacedLevel(), level));

            List<MapNode> doomed = currentNodes.Where(n => !n.Loose && n.Level == level).ToList();

            if (doomed.Any(n => n.Type == NodeType.Start) &&
                currentNodes.Count(n => n.Type == NodeType.Start) <= 1)
            {
                MessageBox.Show("That level holds the only Start node, so it can't be deleted.", "Delete Level", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            foreach (MapNode node in doomed)
            {
                if (node.ButtonControl == null)
                    continue;
                node.ButtonControl.BorderBrush = Brushes.Red;
                node.ButtonControl.BorderThickness = new Thickness(3);
                node.ButtonControl.Background = Brushes.DarkRed;
            }

            int choice = AskDeleteLevel(level, doomed.Count);
            ResetNodeBorders();

            if (choice == 0)
                return;

            bool reconnect = choice == 1;

            foreach (MapNode dead in doomed)
            {
                List<MapNode> parents = currentNodes.Where(p => p.Children.Contains(dead) && !doomed.Contains(p)).ToList();

                if (reconnect)
                {
                    foreach (MapNode parent in parents)
                        foreach (MapNode child in dead.Children)
                            if (child != parent && !doomed.Contains(child) && !parent.Children.Contains(child))
                                parent.Children.Add(child);
                }

                foreach (MapNode child in dead.Children)
                    if (child.Parent == dead)
                        child.Parent = reconnect ? parents.FirstOrDefault() : null;

                foreach (MapNode other in currentNodes)
                    other.Children.Remove(dead);
            }

            foreach (MapNode dead in doomed)
                currentNodes.Remove(dead);

            // Everything farther out than the deleted level moves one step closer.
            double shift = -axis.Dir * axis.Spacing;
            foreach (MapNode node in currentNodes)
            {
                bool farther = node.Loose
                    ? axis.ToLevel(node.Position.Y) > level
                    : node.Level > level;

                if (!farther)
                    continue;

                if (!node.Loose)
                    node.Level--;
                node.Position = new Point(node.Position.X, node.Position.Y + shift);
            }

            SyncDepthSlider();
            RelayoutCurrentMap();
        }

        // 0 = cancel, 1 = delete and reconnect, 2 = delete and sever
        private int AskDeleteLevel(int level, int count)
        {
            int result = 0;

            Window window = new Window
            {
                Title = "Delete Level",
                Width = 470,
                SizeToContent = SizeToContent.Height,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Brushes.Black,
                ResizeMode = ResizeMode.NoResize
            };

            StackPanel panel = new StackPanel { Margin = new Thickness(14) };
            panel.Children.Add(new TextBlock
            {
                Text = count == 0
                    ? "Level " + level + " is empty. Remove it and pull every level after it one step closer?"
                    : "Delete level " + level + "? The " + count + " node(s) highlighted in red will be deleted and every level after it moves one step closer. Are you sure?",
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            Button reconnect = new Button { Content = "Delete and reconnect (parents take over the children)", Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 0, 6) };
            Button sever = new Button { Content = "Delete and just sever the connections", Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 0, 6) };
            Button cancel = new Button { Content = "Cancel", Padding = new Thickness(8, 4, 8, 4) };

            reconnect.Click += (s, e) => { result = 1; window.Close(); };
            sever.Click += (s, e) => { result = 2; window.Close(); };
            cancel.Click += (s, e) => { result = 0; window.Close(); };

            panel.Children.Add(reconnect);
            panel.Children.Add(sever);
            panel.Children.Add(cancel);

            window.Content = panel;
            window.ShowDialog();
            return result;
        }

        private void AddManualNode(NodeType type, Point position)
        {
            MapNode node = new MapNode
            {
                Type = type,
                Position = position,
                Level = 0,
                Children = new List<MapNode>(),
                Note = "",
                Loose = true
            };

            currentNodes.Add(node);
            RefreshMap();
        }

        private void AddManualCustomNode(string customTypeId, Point position)
        {
            MapNode node = new MapNode
            {
                Type = NodeType.Battle,
                CustomTypeId = customTypeId,
                Position = position,
                Level = 0,
                Children = new List<MapNode>(),
                Note = "",
                Loose = true
            };

            currentNodes.Add(node);
            RefreshMap();
        }

        private void MapCanvas_MouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // Right-clicks on a node belong to that node's own menu.
            DependencyObject source = e.OriginalSource as DependencyObject;
            while (source != null)
            {
                if (source is Button)
                    return;
                source = VisualTreeHelper.GetParent(source);
            }

            Point position = e.GetPosition(MapCanvas);
            ContextMenu menu = new ContextMenu();

            MenuItem addNodeItem = new MenuItem { Header = "Add Node" };

            foreach (CustomNodeTypeDefinition customType in customNodeTypes)
            {
                CustomNodeTypeDefinition type = customType;
                MenuItem customItem = new MenuItem { Header = type.Name };
                customItem.Click += delegate { AddManualCustomNode(type.Id, position); };
                addNodeItem.Items.Add(customItem);
            }

            MenuItem randomEventItem = new MenuItem { Header = RandomEventDisplayName() };
            randomEventItem.Click += delegate { AddManualNode(NodeType.RandomEvent, position); };
            addNodeItem.Items.Add(randomEventItem);

            MenuItem startItem = new MenuItem { Header = "Start" };
            startItem.Click += delegate { AddManualNode(NodeType.Start, position); };
            addNodeItem.Items.Add(startItem);

            MenuItem endItem = new MenuItem { Header = "End" };
            endItem.Click += delegate { AddManualNode(NodeType.End, position); };
            addNodeItem.Items.Add(endItem);

            menu.Items.Add(addNodeItem);
            menu.Items.Add(new Separator());

            MenuItem addLevel = new MenuItem { Header = "Add Level Here" };
            addLevel.Click += delegate { AddLevelAt(position.Y); };
            menu.Items.Add(addLevel);

            MenuItem deleteLevel = new MenuItem { Header = "Delete Nearest Level..." };
            deleteLevel.Click += delegate { DeleteNearestLevel(position.Y); };
            menu.Items.Add(deleteLevel);

            menu.Items.Add(new Separator());

            MenuItem selectAllItem = new MenuItem { Header = "Select All Nodes" };
            selectAllItem.Click += delegate { SelectAllNodes(); };
            menu.Items.Add(selectAllItem);

            menu.Items.Add(new Separator());

            MenuItem integrateAll = new MenuItem { Header = "Integrate All..." };
            integrateAll.Click += delegate { IntegrateCommand(null); };
            menu.Items.Add(integrateAll);

            MenuItem integrateRow = new MenuItem { Header = "Integrate Nearest Row..." };
            integrateRow.Click += delegate { IntegrateCommand(NearestLevel(position.Y)); };
            menu.Items.Add(integrateRow);

            MenuItem untangleAll = new MenuItem { Header = "Untangle and Reorganize..." };
            untangleAll.Click += delegate { UntangleCommand(null); };
            menu.Items.Add(untangleAll);

            MenuItem untangleRow = new MenuItem { Header = "Untangle Nearest Row..." };
            untangleRow.Click += delegate { UntangleCommand(NearestLevel(position.Y)); };
            menu.Items.Add(untangleRow);

            menu.IsOpen = true;
            e.Handled = true;
        }

        // =====================================================================
        // Node buttons and images
        // =====================================================================

        void AddNodeButton(MapNode node, Canvas canvas = null, Vector offset = default(Vector), bool forExport = false)
        {
            Size size = GetNodeSize(node);
            bool landmark = IsLandmark(node);
            bool circle = IsCircleShape();

            var btn = new Button
            {
                Width = size.Width,
                Height = size.Height,
                Tag = node,
                FontWeight = landmark ? FontWeights.Bold : FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand
            };

            btn.Background = GetBrush(advancedSettings.NodeBackgroundColor);
            btn.BorderBrush = GetNodeOutline(node, forExport);
            btn.BorderThickness = new Thickness(GetNodeOutlineThickness(node, forExport));
            btn.Padding = new Thickness(4, 2, 4, 2);
            btn.Content = NodeLabel(node);
            if (IsHiddenRandomEvent(node) && string.IsNullOrWhiteSpace(node.Name) &&
                randomEventLook != null && !string.IsNullOrWhiteSpace(randomEventLook.Name))
                btn.Content = randomEventLook.Name;
            btn.Foreground = GetNodeBrush(node);

            if (!forExport)
            {
                btn.Click += NodeButton_Click;
                btn.ContextMenu = BuildNodeContextMenu(node);
                node.ButtonControl = btn;
                AttachDragHandlers(btn, node);
            }

            if (node.Type == NodeType.RandomEvent)
                btn.ToolTip = "Random Event (click to resolve)";

            if (circle)
            {
                double radius = size.Width / 2;

                ControlTemplate circleTemplate = new ControlTemplate(typeof(Button));
                FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
                border.Name = "circleBorder";
                border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
                border.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
                border.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
                border.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });

                FrameworkElementFactory content = new FrameworkElementFactory(typeof(ContentPresenter));
                content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
                content.SetBinding(ContentPresenter.ContentProperty, new Binding("Content") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
                content.SetBinding(ContentPresenter.ContentTemplateProperty, new Binding("ContentTemplate") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
                border.AppendChild(content);
                circleTemplate.VisualTree = border;

                Trigger hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0xBE, 0xE6, 0xFD)), "circleBorder"));
                hoverTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(0x3C, 0x7F, 0xB1)), "circleBorder"));
                Trigger pressedTrigger = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
                pressedTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0xC4, 0xE5, 0xF6)), "circleBorder"));
                pressedTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(0x2C, 0x62, 0x8B)), "circleBorder"));
                circleTemplate.Triggers.Add(hoverTrigger);
                circleTemplate.Triggers.Add(pressedTrigger);
                btn.Template = circleTemplate;
            }

            ApplyNodeImage(node, btn);

            if (node.Loose && !forExport)
                btn.ToolTip = "Loose node - right-click it and choose Integrate Node to snap it into a level";

            Canvas.SetLeft(btn, node.Position.X + offset.X - btn.Width / 2);
            Canvas.SetTop(btn, node.Position.Y + offset.Y - btn.Height / 2);

            (canvas ?? MapCanvas).Children.Add(btn);
        }

        private void ResetNodeBorders()
        {
            foreach (MapNode node in currentNodes)
            {
                if (node.ButtonControl == null)
                    continue;

                node.ButtonControl.BorderThickness = new Thickness(GetNodeOutlineThickness(node));
                node.ButtonControl.BorderBrush = GetNodeOutline(node);
                node.ButtonControl.Background = GetBrush(advancedSettings.NodeBackgroundColor);
            }

            UpdateWindowTitle();
        }

        private void PruneUnusedImages()
        {
            HashSet<string> used = new HashSet<string>(
                customNodeTypes
                    .Where(x => !string.IsNullOrEmpty(x.ImageId))
                    .Select(x => x.ImageId));

            foreach (MapNode node in currentNodes)
                if (node.Style != null && !string.IsNullOrEmpty(node.Style.ImageId))
                    used.Add(node.Style.ImageId);

            if (randomEventLook != null && !string.IsNullOrEmpty(randomEventLook.ImageId))
                used.Add(randomEventLook.ImageId);
            if (startTemplate != null && !string.IsNullOrEmpty(startTemplate.ImageId))
                used.Add(startTemplate.ImageId);
            if (endTemplate != null && !string.IsNullOrEmpty(endTemplate.ImageId))
                used.Add(endTemplate.ImageId);

            foreach (string id in imageStore.Keys.ToList())
            {
                if (!used.Contains(id))
                {
                    imageStore.Remove(id);
                    imageCache.Remove(id);
                }
            }
        }

        private bool ResolveNodeImage(MapNode node, out string imageId, out string imageMode, out string tip)
        {
            imageId = null;
            imageMode = null;
            tip = null;

            if (IsLandmark(node))
            {
                LandmarkStyle style = node.Style;
                if (style == null || string.IsNullOrEmpty(style.ImageId))
                    return false;

                imageId = style.ImageId;
                imageMode = style.ImageMode;
                tip = string.IsNullOrWhiteSpace(node.Name)
                    ? (node.Type == NodeType.Start ? "Start" : "End")
                    : node.Name;
                return true;
            }

            if (node.Type == NodeType.RandomEvent)
            {
                if (!IsHiddenRandomEvent(node) || randomEventLook == null || string.IsNullOrEmpty(randomEventLook.ImageId))
                    return false;

                imageId = randomEventLook.ImageId;
                imageMode = randomEventLook.ImageMode;
                tip = string.IsNullOrWhiteSpace(node.Name) ? RandomEventDisplayName() : node.Name;
                return true;
            }

            if (string.IsNullOrWhiteSpace(node.CustomTypeId))
                return false;

            CustomNodeTypeDefinition type = FindCustomType(node.CustomTypeId);
            if (type == null || string.IsNullOrEmpty(type.ImageId))
                return false;

            imageId = type.ImageId;
            imageMode = type.ImageMode;
            tip = string.IsNullOrWhiteSpace(node.Name) ? type.Name : node.Name;
            return true;
        }

        // Replaces the button's text with the node's image, if it has one.
        private void ApplyNodeImage(MapNode node, Button btn)
        {
            string imageId, imageMode, tip;
            if (!ResolveNodeImage(node, out imageId, out imageMode, out tip))
                return;

            BitmapImage image = GetTypeImage(imageId);
            if (image == null || image.PixelWidth <= 0 || image.PixelHeight <= 0)
                return;

            bool circle = IsCircleShape();
            bool crop = string.Equals(imageMode, "Crop", StringComparison.OrdinalIgnoreCase);

            double innerWidth = Math.Max(1, btn.Width - 2 * btn.BorderThickness.Left);
            double innerHeight = Math.Max(1, btn.Height - 2 * btn.BorderThickness.Top);
            double imageWidth = image.PixelWidth;
            double imageHeight = image.PixelHeight;

            double scale;
            if (crop)
            {
                scale = Math.Max(innerWidth / imageWidth, innerHeight / imageHeight);
            }
            else if (circle)
            {
                double diameter = Math.Min(innerWidth, innerHeight);
                scale = diameter / Math.Sqrt(imageWidth * imageWidth + imageHeight * imageHeight);
            }
            else
            {
                scale = Math.Min(innerWidth / imageWidth, innerHeight / imageHeight);
            }

            Image picture = new Image
            {
                Source = image,
                Width = imageWidth * scale,
                Height = imageHeight * scale,
                Stretch = Stretch.Fill
            };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
            Canvas.SetLeft(picture, (innerWidth - picture.Width) / 2);
            Canvas.SetTop(picture, (innerHeight - picture.Height) / 2);

            Canvas host = new Canvas
            {
                Width = innerWidth,
                Height = innerHeight,
                ClipToBounds = true,
                Background = Brushes.Transparent,
                IsHitTestVisible = false
            };

            if (circle)
                host.Clip = new EllipseGeometry(new Rect(0, 0, innerWidth, innerHeight));

            host.Children.Add(picture);

            btn.Padding = new Thickness(0);
            btn.Content = host;
            btn.ToolTip = tip;
        }

        // =====================================================================
        // Editing: selection, dragging, undo / redo, integrate and untangle tools
        // =====================================================================

        private const double DragThreshold = 4;

        private MapNode dragNode;
        private bool dragging;
        private Point dragStartMouse;
        private Dictionary<MapNode, Point> dragStarts = new Dictionary<MapNode, Point>();
        private LevelAxis dragAxis;

        private bool editingHooked;
        private System.Windows.Threading.DispatcherTimer changeTimer;

        private HashSet<MapNode> selectedNodes = new HashSet<MapNode>();
        private bool marqueeActive;
        private bool marqueeAdditive;
        private Point marqueeStart;
        private System.Windows.Shapes.Rectangle marqueeRect;
        private Point? clearCandidate;

        // The window-level hooks are attached the first time a node button is built,
        // so none of this needs changes in the constructor.
        private void EnsureEditingHooks()
        {
            if (editingHooked)
                return;
            editingHooked = true;

            changeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            changeTimer.Tick += (s, e) => CheckForChanges();
            changeTimer.Start();

            PreviewKeyDown += HandleEditingKeys;
            PreviewMouseLeftButtonDown += Selection_PreviewMouseDown;
            PreviewMouseMove += Selection_PreviewMouseMove;
            PreviewMouseLeftButtonUp += Selection_PreviewMouseUp;
        }

        private List<MapNode> SelectedList()
        {
            return selectedNodes.Where(n => currentNodes.Contains(n)).ToList();
        }

        private void SelectAllNodes()
        {
            selectedNodes = new HashSet<MapNode>(currentNodes);
            ResetNodeBorders();
        }

        private void ClearSelection()
        {
            if (selectedNodes.Count == 0)
                return;
            selectedNodes.Clear();
            ResetNodeBorders();
        }

        private void HandleEditingKeys(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox)
                return;   // text boxes keep their own undo

            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

            if (ctrl && e.Key == Key.Z && !shift)
            {
                Undo();
                e.Handled = true;
            }
            else if (ctrl && (e.Key == Key.Y || (e.Key == Key.Z && shift)))
            {
                Redo();
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.A)
            {
                SelectAllNodes();
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && SelectedList().Count > 0)
            {
                DeleteNodes(SelectedList());
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && selectedNodes.Count > 0)
            {
                ClearSelection();
                e.Handled = true;
            }
        }

        // ---------------- drag (one node or the whole selection) ----------------

        private void AttachDragHandlers(Button btn, MapNode node)
        {
            EnsureEditingHooks();
            ContextMenu singleMenu = btn.ContextMenu;

            btn.PreviewMouseRightButtonDown += (s, e) =>
            {
                List<MapNode> selection = SelectedList();
                btn.ContextMenu = selection.Count > 1 && selection.Contains(node)
                    ? BuildSelectionContextMenu()
                    : singleMenu;
            };

            btn.PreviewMouseLeftButtonDown += (s, e) =>
            {
                // While picking a connection target, clicks must stay clicks.
                if (pendingAddConnectionNode != null || pendingRemoveConnectionNode != null)
                    return;

                if (!selectedNodes.Contains(node) && selectedNodes.Count > 0)
                {
                    selectedNodes.Clear();
                    ResetNodeBorders();
                }

                List<MapNode> group = selectedNodes.Contains(node)
                    ? SelectedList()
                    : new List<MapNode> { node };

                dragNode = node;
                dragging = false;
                dragStartMouse = e.GetPosition(MapCanvas);
                dragStarts = group.ToDictionary(n => n, n => n.Position);
                dragAxis = GetLevelAxis();   // levels as they were before this drag
            };

            btn.PreviewMouseMove += (s, e) =>
            {
                if (dragNode != node)
                    return;

                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    FinishDrag(btn, null);
                    return;
                }

                Vector delta = e.GetPosition(MapCanvas) - dragStartMouse;

                if (!dragging)
                {
                    if (Math.Abs(delta.X) < DragThreshold && Math.Abs(delta.Y) < DragThreshold)
                        return;
                    dragging = true;
                    btn.Cursor = Cursors.SizeAll;
                }

                // keep every dragged node inside the canvas
                double minDx = double.NegativeInfinity, maxDx = double.PositiveInfinity;
                double minDy = double.NegativeInfinity, maxDy = double.PositiveInfinity;
                foreach (KeyValuePair<MapNode, Point> start in dragStarts)
                {
                    minDx = Math.Max(minDx, 60 - start.Value.X);
                    maxDx = Math.Min(maxDx, MapCanvas.Width - 30 - start.Value.X);
                    minDy = Math.Max(minDy, 60 - start.Value.Y);
                    maxDy = Math.Min(maxDy, MapCanvas.Height - 30 - start.Value.Y);
                }
                double dx = Math.Max(minDx, Math.Min(maxDx, delta.X));
                double dy = Math.Max(minDy, Math.Min(maxDy, delta.Y));

                foreach (KeyValuePair<MapNode, Point> start in dragStarts)
                {
                    MapNode n = start.Key;
                    n.Position = new Point(start.Value.X + dx, start.Value.Y + dy);
                    if (n.ButtonControl != null)
                    {
                        Canvas.SetLeft(n.ButtonControl, n.Position.X - n.ButtonControl.Width / 2);
                        Canvas.SetTop(n.ButtonControl, n.Position.Y - n.ButtonControl.Height / 2);
                    }
                }

                RedrawConnectionsOnly();
                e.Handled = true;
            };

            btn.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (dragNode == node)
                    FinishDrag(btn, e);
            };
        }

        // Only the lines are rebuilt while dragging; the node buttons stay put.
        private void RedrawConnectionsOnly()
        {
            foreach (System.Windows.Shapes.Line line in MapCanvas.Children.OfType<System.Windows.Shapes.Line>().ToList())
                MapCanvas.Children.Remove(line);

            Canvas temp = new Canvas();
            foreach (MapNode n in currentNodes)
                foreach (MapNode child in n.Children)
                    DrawConnection(n, child, temp);

            int index = 0;
            foreach (UIElement element in temp.Children.Cast<UIElement>().ToList())
            {
                temp.Children.Remove(element);
                MapCanvas.Children.Insert(index++, element);   // lines stay behind the nodes
            }
        }

        // A node left well off its level becomes loose; a small nudge snaps back to the level's line.
        private void SnapToLevelOrLoosen(MapNode node, LevelAxis axis)
        {
            if (node.Loose || axis == null)
                return;

            double levelY = axis.ToY(node.Level);
            if (Math.Abs(node.Position.Y - levelY) > axis.Spacing * 0.3)
                node.Loose = true;
            else
                node.Position = new Point(node.Position.X, levelY);
        }

        private void FinishDrag(Button btn, MouseButtonEventArgs e)
        {
            bool wasDragging = dragging;
            LevelAxis axis = dragAxis;
            List<MapNode> moved = dragStarts.Keys.ToList();

            dragNode = null;
            dragging = false;
            dragAxis = null;
            dragStarts = new Dictionary<MapNode, Point>();
            btn.Cursor = Cursors.Hand;

            if (!wasDragging)
                return;   // an ordinary click: the button's own Click handler runs

            if (e != null)
                e.Handled = true;   // don't also fire Click
            btn.ReleaseMouseCapture();

            foreach (MapNode n in moved)
                SnapToLevelOrLoosen(n, axis);

            Dispatcher.BeginInvoke(new Action(RelayoutCurrentMap));
        }

        // ---------------- selection (Shift+drag box, Shift/Ctrl+click) ----------------

        private static Button FindNodeButton(DependencyObject source)
        {
            while (source != null)
            {
                Button b = source as Button;
                if (b != null && b.Tag is MapNode)
                    return b;
                source = VisualTreeHelper.GetParent(source);
            }
            return null;
        }

        private bool IsInsideMapView(DependencyObject source)
        {
            while (source != null)
            {
                if (source is System.Windows.Controls.Primitives.ScrollBar)
                    return false;
                if (source == MainScroll)
                    return true;
                source = VisualTreeHelper.GetParent(source);
            }
            return false;
        }

        private void Selection_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            DependencyObject source = e.OriginalSource as DependencyObject;
            if (!IsInsideMapView(source))
                return;

            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            Button nodeButton = FindNodeButton(source);

            if (nodeButton != null)
            {
                if (shift || ctrl)
                {
                    MapNode node = (MapNode)nodeButton.Tag;
                    if (!selectedNodes.Remove(node))
                        selectedNodes.Add(node);
                    ResetNodeBorders();
                    e.Handled = true;   // a selection click, not a node click
                }
                return;
            }

            if (shift)
            {
                marqueeActive = true;
                marqueeAdditive = ctrl;
                marqueeStart = e.GetPosition(MapCanvas);
                marqueeRect = new System.Windows.Shapes.Rectangle
                {
                    Stroke = Brushes.DeepSkyBlue,
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                    Fill = new SolidColorBrush(Color.FromArgb(40, 30, 144, 255)),
                    IsHitTestVisible = false,
                    Width = 0,
                    Height = 0
                };
                Canvas.SetLeft(marqueeRect, marqueeStart.X);
                Canvas.SetTop(marqueeRect, marqueeStart.Y);
                MapCanvas.Children.Add(marqueeRect);
                MapCanvas.CaptureMouse();
                e.Handled = true;
                return;
            }

            clearCandidate = e.GetPosition(this);   // a click on empty space (not a pan) clears the selection
        }

        private void Selection_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!marqueeActive)
                return;

            Point now = e.GetPosition(MapCanvas);
            Rect rect = new Rect(marqueeStart, now);
            Canvas.SetLeft(marqueeRect, rect.X);
            Canvas.SetTop(marqueeRect, rect.Y);
            marqueeRect.Width = rect.Width;
            marqueeRect.Height = rect.Height;
            e.Handled = true;
        }

        private void Selection_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (marqueeActive)
            {
                Rect rect = new Rect(marqueeStart, e.GetPosition(MapCanvas));
                marqueeActive = false;
                MapCanvas.ReleaseMouseCapture();
                MapCanvas.Children.Remove(marqueeRect);
                marqueeRect = null;

                if (!marqueeAdditive)
                    selectedNodes.Clear();

                foreach (MapNode n in currentNodes)
                {
                    Size size = GetNodeSize(n);
                    Rect box = new Rect(n.Position.X - size.Width / 2, n.Position.Y - size.Height / 2, size.Width, size.Height);
                    if (rect.IntersectsWith(box))
                        selectedNodes.Add(n);
                }

                ResetNodeBorders();
                e.Handled = true;
                return;
            }

            if (clearCandidate.HasValue)
            {
                Vector moved = e.GetPosition(this) - clearCandidate.Value;
                clearCandidate = null;
                if (Math.Abs(moved.X) < DragThreshold && Math.Abs(moved.Y) < DragThreshold)
                    ClearSelection();
            }
        }

        private void SetSelectionType(List<MapNode> nodes, NodeType type, string customTypeId)
        {
            foreach (MapNode n in nodes)
            {
                if (IsLandmark(n))
                    continue;

                n.Type = type;
                n.CustomTypeId = customTypeId;
                n.RandomEventResolved = false;
                n.RandomEventRevealed = false;
                n.RandomEventResolvedType = NodeType.RandomEvent;
                n.RandomEventResolvedCustomTypeId = null;
                n.RandomEventScenario = null;
            }
            RefreshMap();
        }

        private void DeleteNodes(List<MapNode> nodes)
        {
            int starts = currentNodes.Count(n => n.Type == NodeType.Start);

            foreach (MapNode n in nodes.ToList())
            {
                if (n.Type == NodeType.Start)
                {
                    if (starts <= 1)
                        continue;   // the last Start stays
                    starts--;
                }

                foreach (MapNode other in currentNodes)
                {
                    other.Children.Remove(n);
                    if (other.Parent == n)
                        other.Parent = null;
                }
                currentNodes.Remove(n);
                selectedNodes.Remove(n);
            }

            RefreshMap();
        }

        private void SettleAfterMove(List<MapNode> nodes)
        {
            LevelAxis axis = GetLevelAxis();
            foreach (MapNode n in nodes)
                SnapToLevelOrLoosen(n, axis);
            RelayoutCurrentMap();
        }

        private ContextMenu BuildSelectionContextMenu()
        {
            List<MapNode> sel = SelectedList();
            ContextMenu menu = new ContextMenu();

            menu.Items.Add(new MenuItem { Header = sel.Count + " nodes selected", IsEnabled = false });
            menu.Items.Add(new Separator());

            MenuItem change = new MenuItem { Header = "Change Type" };
            foreach (CustomNodeTypeDefinition customType in customNodeTypes)
            {
                CustomNodeTypeDefinition type = customType;
                MenuItem item = new MenuItem { Header = type.Name };
                item.Click += delegate { SetSelectionType(sel, NodeType.Battle, type.Id); };
                change.Items.Add(item);
            }
            MenuItem randomEvent = new MenuItem { Header = RandomEventDisplayName() };
            randomEvent.Click += delegate { SetSelectionType(sel, NodeType.RandomEvent, null); };
            change.Items.Add(randomEvent);
            menu.Items.Add(change);

            MenuItem lineUp = new MenuItem { Header = "Line Up Horizontally" };
            lineUp.Click += delegate
            {
                double y = sel.Average(n => n.Position.Y);
                foreach (MapNode n in sel)
                    n.Position = new Point(n.Position.X, y);
                SettleAfterMove(sel);
            };
            menu.Items.Add(lineUp);

            MenuItem distribute = new MenuItem { Header = "Space Out Evenly" };
            distribute.Click += delegate
            {
                List<MapNode> ordered = sel.OrderBy(n => n.Position.X).ToList();
                if (ordered.Count < 3)
                    return;
                double left = ordered[0].Position.X;
                double step = (ordered[ordered.Count - 1].Position.X - left) / (ordered.Count - 1);
                for (int i = 0; i < ordered.Count; i++)
                    ordered[i].Position = new Point(left + i * step, ordered[i].Position.Y);
                SettleAfterMove(sel);
            };
            menu.Items.Add(distribute);

            menu.Items.Add(new Separator());

            MenuItem makeLoose = new MenuItem { Header = "Make Loose" };
            makeLoose.Click += delegate
            {
                foreach (MapNode n in sel)
                    n.Loose = true;
                RefreshMap();
            };
            menu.Items.Add(makeLoose);

            MenuItem integrate = new MenuItem { Header = "Integrate Selected" };
            integrate.Click += delegate
            {
                foreach (MapNode n in sel.Where(x => x.Loose).ToList())
                    IntegrateNode(n);
            };
            menu.Items.Add(integrate);

            menu.Items.Add(new Separator());

            MenuItem delete = new MenuItem { Header = "Delete Selected" };
            delete.Click += delegate { DeleteNodes(sel); };
            menu.Items.Add(delete);

            MenuItem clear = new MenuItem { Header = "Clear Selection" };
            clear.Click += delegate { ClearSelection(); };
            menu.Items.Add(clear);

            return menu;
        }

        // ---------------- undo / redo ----------------
        // The map is compared with its last settled state a few times a second. When it differs,
        // the old state becomes an undo step, so every kind of edit is covered without hooks.

        private class NodeState
        {
            public NodeType Type;
            public string CustomTypeId, Name, Note;
            public Point Position;
            public int Level;
            public bool Loose, Generated;
            public LandmarkStyle Style;
            public List<int> Children;
            public bool EventResolved, EventRevealed;
            public NodeType EventType;
            public string EventCustomTypeId, EventScenario;
        }

        private class GraphSnapshot
        {
            public List<NodeState> Nodes = new List<NodeState>();
            public string Key;
        }

        private GraphSnapshot lastSnapshot;
        private readonly List<GraphSnapshot> undoList = new List<GraphSnapshot>();
        private readonly List<GraphSnapshot> redoList = new List<GraphSnapshot>();
        private const int MaxUndoSteps = 100;

        private GraphSnapshot CaptureSnapshot()
        {
            GraphSnapshot snap = new GraphSnapshot();
            System.Text.StringBuilder key = new System.Text.StringBuilder();
            Dictionary<MapNode, int> index = new Dictionary<MapNode, int>();
            for (int i = 0; i < currentNodes.Count; i++)
                index[currentNodes[i]] = i;

            foreach (MapNode n in currentNodes)
            {
                NodeState s = new NodeState
                {
                    Type = n.Type,
                    CustomTypeId = n.CustomTypeId,
                    Name = n.Name,
                    Note = n.Note,
                    Position = n.Position,
                    Level = n.Level,
                    Loose = n.Loose,
                    Generated = n.Generated,
                    Style = n.Style == null ? null : n.Style.Clone(),
                    Children = n.Children.Where(c => index.ContainsKey(c)).Select(c => index[c]).ToList(),
                    EventResolved = n.RandomEventResolved,
                    EventRevealed = n.RandomEventRevealed,
                    EventType = n.RandomEventResolvedType,
                    EventCustomTypeId = n.RandomEventResolvedCustomTypeId,
                    EventScenario = n.RandomEventScenario
                };
                snap.Nodes.Add(s);

                key.Append((int)s.Type).Append('|').Append(s.CustomTypeId).Append('|').Append(s.Name).Append('|').Append(s.Note).Append('|')
                   .Append(s.Position.X.ToString("0.#", CultureInfo.InvariantCulture)).Append(',')
                   .Append(s.Position.Y.ToString("0.#", CultureInfo.InvariantCulture)).Append('|')
                   .Append(s.Level).Append(s.Loose ? 'L' : 'p').Append(s.Generated ? 'G' : 'n').Append('|')
                   .Append(string.Join(",", s.Children)).Append('|')
                   .Append(s.EventResolved ? 1 : 0).Append(s.EventRevealed ? 1 : 0).Append((int)s.EventType).Append(s.EventCustomTypeId).Append(s.EventScenario);

                if (s.Style != null)
                    key.Append('|').Append(s.Style.Name).Append(',').Append(s.Style.TextColor).Append(',').Append(s.Style.OutlineColor)
                       .Append(',').Append(s.Style.Width).Append(',').Append(s.Style.Height).Append(',').Append(s.Style.ImageId).Append(',').Append(s.Style.ImageMode);

                key.Append('\n');
            }

            snap.Key = key.ToString();
            return snap;
        }

        private void RestoreSnapshot(GraphSnapshot snap)
        {
            pendingAddConnectionNode = null;
            pendingRemoveConnectionNode = null;
            selectedNodes.Clear();

            List<MapNode> nodes = snap.Nodes.Select(s => new MapNode
            {
                Type = s.Type,
                CustomTypeId = s.CustomTypeId,
                Name = s.Name,
                Note = s.Note,
                Position = s.Position,
                Level = s.Level,
                Loose = s.Loose,
                Generated = s.Generated,
                Style = s.Style == null ? null : s.Style.Clone(),
                Children = new List<MapNode>(),
                RandomEventResolved = s.EventResolved,
                RandomEventRevealed = s.EventRevealed,
                RandomEventResolvedType = s.EventType,
                RandomEventResolvedCustomTypeId = s.EventCustomTypeId,
                RandomEventScenario = s.EventScenario
            }).ToList();

            for (int i = 0; i < nodes.Count; i++)
            {
                foreach (int childIndex in snap.Nodes[i].Children)
                {
                    MapNode child = nodes[childIndex];
                    nodes[i].Children.Add(child);
                    if (child.Parent == null)
                        child.Parent = nodes[i];
                }
            }

            currentNodes = nodes;
            RelayoutCurrentMap();
            SyncDepthSlider();
            UpdateWindowTitle();
        }

        private void CheckForChanges()
        {
            if (dragging || marqueeActive || currentNodes == null)
                return;

            GraphSnapshot now = CaptureSnapshot();

            if (lastSnapshot == null)
            {
                lastSnapshot = now;
                return;
            }

            if (now.Key == lastSnapshot.Key)
                return;

            if (lastSnapshot.Nodes.Count > 0)
            {
                undoList.Add(lastSnapshot);
                if (undoList.Count > MaxUndoSteps)
                    undoList.RemoveAt(0);
                redoList.Clear();
            }

            lastSnapshot = now;
        }

        private void Undo()
        {
            if (dragging)
                return;

            CheckForChanges();   // record anything that happened since the last tick
            if (undoList.Count == 0)
                return;

            GraphSnapshot target = undoList[undoList.Count - 1];
            undoList.RemoveAt(undoList.Count - 1);
            redoList.Add(CaptureSnapshot());

            RestoreSnapshot(target);
            lastSnapshot = CaptureSnapshot();
        }

        private void Redo()
        {
            if (dragging)
                return;

            CheckForChanges();
            if (redoList.Count == 0)
                return;

            GraphSnapshot target = redoList[redoList.Count - 1];
            redoList.RemoveAt(redoList.Count - 1);
            undoList.Add(CaptureSnapshot());

            RestoreSnapshot(target);
            lastSnapshot = CaptureSnapshot();
        }

        // ---------------- integrate all / untangle ----------------

        private bool Confirm(string text, string title)
        {
            return MessageBox.Show(this, text, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        }

        private int? NearestLevel(double y)
        {
            LevelAxis axis = GetLevelAxis();
            if (axis == null)
                return null;
            int level = (int)Math.Round(axis.ToLevel(y));
            return Math.Max(0, Math.Min(GetMaxPlacedLevel(), level));
        }

        private Dictionary<int, List<MapNode>> BuildRows()
        {
            return currentNodes
                .Where(n => !n.Loose)
                .GroupBy(n => n.Level)
                .ToDictionary(g => g.Key, g => g.OrderBy(n => n.Position.X).ToList());
        }

        private double GetPlacedCenterX()
        {
            List<MapNode> placed = currentNodes.Where(n => !n.Loose).ToList();
            return placed.Count == 0 ? 0 : (placed.Min(n => n.Position.X) + placed.Max(n => n.Position.X)) / 2;
        }

        // Spaces each row out the way a freshly generated map does, in the order the row is given.
        private void LayoutRows(Dictionary<int, List<MapNode>> rows, LevelAxis axis, double centerX, IEnumerable<int> levels)
        {
            if (rows.Count == 0)
                return;

            int widest = rows.Values.Max(r => r.Count);
            double maxWidth = rows.Values.SelectMany(r => r).Max(n => GetNodeSize(n).Width);
            double slot = Math.Max(advancedSettings.HorizontalSpacing, maxWidth + 20);
            double width = Math.Max(800, widest * slot + 200);

            foreach (int level in levels)
            {
                List<MapNode> row;
                if (!rows.TryGetValue(level, out row))
                    continue;

                double y = axis.ToY(level);
                for (int i = 0; i < row.Count; i++)
                    row[i].Position = new Point(centerX - width / 2 + width / (row.Count + 1) * (i + 1), y);
            }
        }

        private void IntegrateCommand(int? onlyLevel)
        {
            if (GetLevelAxis() == null)
                return;
            if (onlyLevel == null && currentNodes.Count == 0)
                return;

            string text = onlyLevel.HasValue
                ? "Snap the loose nodes near level " + onlyLevel.Value + " into that row and space the row out evenly?\n\nCtrl+Z undoes this."
                : "Snap every loose node into its nearest level and space all rows out evenly, like a freshly generated map?\n\nCtrl+Z undoes this.";

            if (!Confirm(text, onlyLevel.HasValue ? "Integrate Row" : "Integrate All"))
                return;

            IntegrateLoose(onlyLevel);
        }

        private void IntegrateLoose(int? onlyLevel)
        {
            LevelAxis axis = GetLevelAxis();
            if (axis == null)
                return;

            double centerX = GetPlacedCenterX();
            int maxLevel = GetMaxPlacedLevel();

            foreach (MapNode n in currentNodes.Where(x => x.Loose).OrderBy(x => x.Position.Y).ThenBy(x => x.Position.X).ToList())
            {
                int level = Math.Max(0, Math.Min(maxLevel, (int)Math.Round(axis.ToLevel(n.Position.Y))));
                if (onlyLevel.HasValue && level != onlyLevel.Value)
                    continue;

                n.Loose = false;
                n.Level = level;
            }

            Dictionary<int, List<MapNode>> rows = BuildRows();
            LayoutRows(rows, axis, centerX, onlyLevel.HasValue ? new[] { onlyLevel.Value } : rows.Keys.ToArray());
            RelayoutCurrentMap();
        }

        private int CountCrossings(Dictionary<int, List<MapNode>> rows, int? onlyLevel)
        {
            Dictionary<MapNode, int> index = new Dictionary<MapNode, int>();
            foreach (List<MapNode> row in rows.Values)
                for (int i = 0; i < row.Count; i++)
                    index[row[i]] = i;

            int total = 0;
            foreach (int level in rows.Keys)
            {
                if (onlyLevel.HasValue && level != onlyLevel.Value && level + 1 != onlyLevel.Value)
                    continue;

                List<KeyValuePair<int, int>> edges = new List<KeyValuePair<int, int>>();
                foreach (MapNode u in rows[level])
                    foreach (MapNode v in u.Children)
                        if (!v.Loose && v.Level == level + 1 && index.ContainsKey(v))
                            edges.Add(new KeyValuePair<int, int>(index[u], index[v]));

                for (int i = 0; i < edges.Count; i++)
                    for (int j = i + 1; j < edges.Count; j++)
                        if ((long)(edges[i].Key - edges[j].Key) * (edges[i].Value - edges[j].Value) < 0)
                            total++;
            }
            return total;
        }

        // Barycenter step: order a row by where its neighbours in the other rows sit.
        private void ReorderRow(Dictionary<int, List<MapNode>> rows, int level, bool useParents, bool useChildren,
                                Dictionary<MapNode, List<MapNode>> parentsOf)
        {
            List<MapNode> row = rows[level];
            if (row.Count < 2)
                return;

            Dictionary<MapNode, double> rank = new Dictionary<MapNode, double>();
            foreach (List<MapNode> r in rows.Values)
                for (int i = 0; i < r.Count; i++)
                    rank[r[i]] = (i + 0.5) / r.Count;

            Dictionary<MapNode, double> keys = new Dictionary<MapNode, double>();
            foreach (MapNode n in row)
            {
                List<double> values = new List<double>();
                if (useParents && parentsOf.ContainsKey(n))
                    foreach (MapNode p in parentsOf[n])
                        if (p.Level < level && rank.ContainsKey(p))
                            values.Add(rank[p]);
                if (useChildren)
                    foreach (MapNode c in n.Children)
                        if (c.Level > level && rank.ContainsKey(c))
                            values.Add(rank[c]);

                keys[n] = values.Count > 0 ? values.Average() : rank[n];
            }

            rows[level] = row.OrderBy(n => keys[n]).ToList();
        }

        private static Dictionary<int, List<MapNode>> CopyRows(Dictionary<int, List<MapNode>> rows)
        {
            return rows.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
        }

        private void UntangleCommand(int? onlyLevel)
        {
            if (GetLevelAxis() == null)
                return;

            string text = onlyLevel.HasValue
                ? "Reorder the nodes in the row near level " + onlyLevel.Value + " so fewer lines cross, and space the row out evenly? Connections stay exactly the same.\n\nCtrl+Z undoes this."
                : "Reorder the nodes in every row so fewer lines cross, and space the rows out evenly? Connections and levels stay exactly the same. Loose nodes are left alone.\n\nCtrl+Z undoes this.";

            if (!Confirm(text, onlyLevel.HasValue ? "Untangle Row" : "Untangle and Reorganize"))
                return;

            UntangleMap(onlyLevel);
        }

        private void UntangleMap(int? onlyLevel)
        {
            LevelAxis axis = GetLevelAxis();
            if (axis == null)
                return;

            Dictionary<int, List<MapNode>> rows = BuildRows();
            if (onlyLevel.HasValue && !rows.ContainsKey(onlyLevel.Value))
                return;

            double centerX = GetPlacedCenterX();

            Dictionary<MapNode, List<MapNode>> parentsOf = new Dictionary<MapNode, List<MapNode>>();
            foreach (MapNode p in currentNodes.Where(n => !n.Loose))
                foreach (MapNode c in p.Children)
                {
                    List<MapNode> list;
                    if (!parentsOf.TryGetValue(c, out list))
                        parentsOf[c] = list = new List<MapNode>();
                    list.Add(p);
                }

            int before = CountCrossings(rows, onlyLevel);
            int bestCount = before;
            Dictionary<int, List<MapNode>> best = CopyRows(rows);
            List<int> levels = rows.Keys.OrderBy(x => x).ToList();

            if (onlyLevel.HasValue)
            {
                for (int pass = 0; pass < 3; pass++)
                {
                    ReorderRow(rows, onlyLevel.Value, true, true, parentsOf);
                    int count = CountCrossings(rows, onlyLevel);
                    if (count < bestCount)
                    {
                        bestCount = count;
                        best = CopyRows(rows);
                    }
                }
            }
            else
            {
                for (int pass = 0; pass < 8; pass++)
                {
                    foreach (int level in levels)
                        ReorderRow(rows, level, true, false, parentsOf);
                    foreach (int level in Enumerable.Reverse(levels))
                        ReorderRow(rows, level, false, true, parentsOf);

                    int count = CountCrossings(rows, null);
                    if (count < bestCount)
                    {
                        bestCount = count;
                        best = CopyRows(rows);
                    }
                }
            }

            LayoutRows(best, axis, centerX, onlyLevel.HasValue ? new[] { onlyLevel.Value } : levels.ToArray());
            RelayoutCurrentMap();

            MessageBox.Show(this,
                bestCount < before
                    ? "Line crossings reduced from " + before + " to " + bestCount + "."
                    : (before == 0 ? "There were no crossing lines to fix; the layout was just tidied." : "No better ordering was found (" + before + " crossings); the layout was just tidied."),
                "Untangle", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // =====================================================================
        // Generation rules (per-type limits and per-row pools)
        // =====================================================================

        private void GenerationRulesBtn_Click(object sender, RoutedEventArgs e)
        {
            ShowGenerationRulesDialog();
        }

        private List<CustomNodeTypeDefinition> AllRuleTypes()
        {
            List<CustomNodeTypeDefinition> all = new List<CustomNodeTypeDefinition>(customNodeTypes);
            randomEventRules.Id = RandomEventId;
            randomEventRules.Name = RandomEventDisplayName();
            randomEventRules.Weight = WeightRandomEvent == null ? 0 : (int)WeightRandomEvent.Value;
            all.Add(randomEventRules);
            return all;
        }

        private bool HasGenerationRules()
        {
            return rowRules.Count > 0 || advancedRules.Count > 0 || tagRules.Any(x => !x.IsEmpty()) ||
                   AllRuleTypes().Any(t => t.MinRow > 0 || t.MaxRow > 0 || t.KeepClearOfEnd > 0 ||
                                           t.MaxPerRow > 0 || t.MaxPerMap > 0 || t.MinPerMap > 0 || t.NoRepeatLinked);
        }

        private void AssignGeneratedType(MapNode node, string id)
        {
            if (id == RandomEventId)
            {
                node.Type = NodeType.RandomEvent;
                node.CustomTypeId = null;
            }
            else
            {
                node.Type = NodeType.Battle;
                node.CustomTypeId = id;
            }
        }

        // The id rules use for a node: Start/End/Random Event have fixed ids, everything else its custom type.
        private static string RuleTypeId(MapNode node)
        {
            if (node.Type == NodeType.Start) return "start";
            if (node.Type == NodeType.End) return "end";
            if (node.Type == NodeType.RandomEvent) return RandomEventId;
            return node.CustomTypeId;
        }

        private static List<string> ParseTags(string text)
        {
            return (text ?? "")
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static bool HasTag(CustomNodeTypeDefinition type, string tag)
        {
            return ParseTags(type.Tags).Any(x => string.Equals(x, tag, StringComparison.OrdinalIgnoreCase));
        }

        // Inside a tag the types keep their own odds: picked in proportion to their normal weights (0 counts as 1).
        private List<KeyValuePair<string, double>> TagOdds(string tag)
        {
            return AllRuleTypes()
                .Where(x => HasTag(x, tag))
                .Select(x => new KeyValuePair<string, double>(x.Id, x.Weight > 0 ? x.Weight : 1))
                .ToList();
        }

        private string ResolvePoolKey(string key)
        {
            if (key == null || !key.StartsWith("#"))
                return key;

            List<KeyValuePair<string, double>> options = TagOdds(key.Substring(1));
            return options.Count == 0 ? null : PickWeighted(options);
        }

        private string RandomEventDisplayName()
        {
            return randomEventLook != null && !string.IsNullOrWhiteSpace(randomEventLook.Name)
                ? randomEventLook.Name
                : "Random Event";
        }

        // An unrevealed Random Event: the only state that uses the custom look.
        private static bool IsHiddenRandomEvent(MapNode node)
        {
            return node.Type == NodeType.RandomEvent && !(node.RandomEventResolved && node.RandomEventRevealed);
        }

        private string PickWeighted(List<KeyValuePair<string, double>> options)
        {
            double total = options.Sum(x => x.Value);
            double roll = rng.NextDouble() * total;
            double acc = 0;
            foreach (KeyValuePair<string, double> o in options)
            {
                acc += o.Value;
                if (roll < acc)
                    return o.Key;
            }
            return options[options.Count - 1].Key;
        }

        private void Shuffle<T>(IList<T> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                T tmp = list[i];
                list[i] = list[j];
                list[j] = tmp;
            }
        }

        // ---------------- generation engine ----------------

        // One set of limits, from a type or from a tag. MatchesType says which types it covers.
        private class RuleLimits
        {
            public int MinRow, MaxRow, KeepClearOfEnd, MaxPerRow, MaxPerMap, MinPerMap;
            public bool NoRepeat;
            public Func<string, bool> MatchesType;
        }

        private class GenContext
        {
            public List<List<MapNode>> Levels;
            public int EndRow;
            public List<MapNode> AllNodes = new List<MapNode>();
            public Dictionary<MapNode, int> RowOf = new Dictionary<MapNode, int>();
            public Dictionary<MapNode, int> IndexOf = new Dictionary<MapNode, int>();
            public Dictionary<MapNode, List<MapNode>> Parents = new Dictionary<MapNode, List<MapNode>>();
            public Dictionary<MapNode, HashSet<MapNode>> Ancestors = new Dictionary<MapNode, HashSet<MapNode>>();
            public Dictionary<MapNode, HashSet<MapNode>> Descendants = new Dictionary<MapNode, HashSet<MapNode>>();
            public Dictionary<string, HashSet<string>> TagsById = new Dictionary<string, HashSet<string>>();
            public List<RuleLimits> Limits = new List<RuleLimits>();
            public List<AdvancedRule> Advanced = new List<AdvancedRule>();
            public HashSet<MapNode> Final = new HashSet<MapNode>();
            public HashSet<int> RuleRows = new HashSet<int>();
        }

        private bool IsUsableAdvancedRule(AdvancedRule r)
        {
            if (r.SubjectKind != "Any" && string.IsNullOrEmpty(r.SubjectValue))
                return false;
            if (RelationNeedsTarget(r.Relation) && r.TargetKind != "Any" && string.IsNullOrEmpty(r.TargetValue))
                return false;
            return true;
        }

        private GenContext BuildGenContext(List<List<MapNode>> levels)
        {
            GenContext c = new GenContext { Levels = levels, EndRow = levels.Count - 1 };
            List<CustomNodeTypeDefinition> all = AllRuleTypes();

            foreach (CustomNodeTypeDefinition type in all)
                c.TagsById[type.Id] = new HashSet<string>(ParseTags(type.Tags).Select(x => x.ToLowerInvariant()));

            for (int row = 0; row < levels.Count; row++)
                for (int i = 0; i < levels[row].Count; i++)
                {
                    MapNode node = levels[row][i];
                    c.AllNodes.Add(node);
                    c.RowOf[node] = row;
                    c.IndexOf[node] = i;
                    c.Parents[node] = new List<MapNode>();
                }

            foreach (MapNode node in c.AllNodes)
                foreach (MapNode child in node.Children)
                    if (c.Parents.ContainsKey(child))
                        c.Parents[child].Add(node);

            for (int row = 0; row < levels.Count; row++)
                foreach (MapNode node in levels[row])
                {
                    HashSet<MapNode> anc = new HashSet<MapNode>();
                    foreach (MapNode p in c.Parents[node])
                    {
                        anc.Add(p);
                        HashSet<MapNode> up;
                        if (c.Ancestors.TryGetValue(p, out up))
                            anc.UnionWith(up);
                    }
                    c.Ancestors[node] = anc;
                }

            for (int row = levels.Count - 1; row >= 0; row--)
                foreach (MapNode node in levels[row])
                {
                    HashSet<MapNode> desc = new HashSet<MapNode>();
                    foreach (MapNode child in node.Children)
                    {
                        desc.Add(child);
                        HashSet<MapNode> down;
                        if (c.Descendants.TryGetValue(child, out down))
                            desc.UnionWith(down);
                    }
                    c.Descendants[node] = desc;
                }

            foreach (CustomNodeTypeDefinition type in all)
            {
                if (!(type.MinRow > 0 || type.MaxRow > 0 || type.KeepClearOfEnd > 0 || type.MaxPerRow > 0 ||
                      type.MaxPerMap > 0 || type.MinPerMap > 0 || type.NoRepeatLinked))
                    continue;

                string id = type.Id;
                c.Limits.Add(new RuleLimits
                {
                    MinRow = type.MinRow,
                    MaxRow = type.MaxRow,
                    KeepClearOfEnd = type.KeepClearOfEnd,
                    MaxPerRow = type.MaxPerRow,
                    MaxPerMap = type.MaxPerMap,
                    MinPerMap = type.MinPerMap,
                    NoRepeat = type.NoRepeatLinked,
                    MatchesType = x => x == id
                });
            }

            foreach (TagRule tr in tagRules.Where(x => !x.IsEmpty() && !string.IsNullOrWhiteSpace(x.Tag)))
            {
                string tag = tr.Tag.Trim().ToLowerInvariant();
                Dictionary<string, HashSet<string>> tags = c.TagsById;
                c.Limits.Add(new RuleLimits
                {
                    MinRow = tr.MinRow,
                    MaxRow = tr.MaxRow,
                    KeepClearOfEnd = tr.KeepClearOfEnd,
                    MaxPerRow = tr.MaxPerRow,
                    MaxPerMap = tr.MaxPerMap,
                    MinPerMap = tr.MinPerMap,
                    NoRepeat = tr.NoRepeatLinked,
                    MatchesType = x => x != null && tags.ContainsKey(x) && tags[x].Contains(tag)
                });
            }

            c.Advanced = advancedRules.Where(IsUsableAdvancedRule).ToList();
            return c;
        }

        private int CountIn(RuleLimits limit, IEnumerable<MapNode> nodes, GenContext c, bool finalOnly, MapNode exclude)
        {
            int n = 0;
            foreach (MapNode node in nodes)
            {
                if (node == exclude)
                    continue;
                if (finalOnly && !c.Final.Contains(node))
                    continue;
                if (limit.MatchesType(RuleTypeId(node)))
                    n++;
            }
            return n;
        }

        // Would putting typeId on this node respect every limit that covers it?
        private bool LimitsAllow(GenContext c, int row, string typeId, MapNode node, bool finalOnly, bool rangeOnly)
        {
            foreach (RuleLimits limit in c.Limits)
            {
                if (!limit.MatchesType(typeId))
                    continue;

                if (limit.MinRow > 0 && row < limit.MinRow) return false;
                if (limit.MaxRow > 0 && row > limit.MaxRow) return false;
                if (limit.KeepClearOfEnd > 0 && c.EndRow - row <= limit.KeepClearOfEnd) return false;
                if (rangeOnly)
                    continue;

                if (limit.MaxPerRow > 0 && CountIn(limit, c.Levels[row], c, finalOnly, node) >= limit.MaxPerRow) return false;
                if (limit.MaxPerMap > 0 && CountIn(limit, c.AllNodes, c, finalOnly, node) >= limit.MaxPerMap) return false;

                if (limit.NoRepeat)
                {
                    if (c.Parents[node].Any(p => limit.MatchesType(RuleTypeId(p)))) return false;
                    if (!finalOnly && node.Children.Any(ch => limit.MatchesType(RuleTypeId(ch)))) return false;
                }
            }
            return true;
        }

        // strictness 2 = every limit, 1 = only the row range, 0 = weights only
        private string PickType(GenContext c, MapNode node, int row, int strictness)
        {
            List<KeyValuePair<string, double>> options = new List<KeyValuePair<string, double>>();

            foreach (CustomNodeTypeDefinition t in AllRuleTypes())
            {
                if (t.Weight <= 0)
                    continue;
                if (strictness >= 1 && !LimitsAllow(c, row, t.Id, node, true, strictness == 1))
                    continue;
                options.Add(new KeyValuePair<string, double>(t.Id, t.Weight));
            }

            return options.Count == 0 ? null : PickWeighted(options);
        }

        private void ApplyRowRule(RowRule rule, List<MapNode> nodes)
        {
            List<KeyValuePair<string, double>> pool = new List<KeyValuePair<string, double>>();

            foreach (RowPoolEntry entry in rule.Pool)
            {
                if (entry.Weight <= 0)
                    continue;

                if (!string.IsNullOrEmpty(entry.Tag))
                {
                    if (TagOdds(entry.Tag).Count > 0)
                        pool.Add(new KeyValuePair<string, double>("#" + entry.Tag, entry.Weight));
                }
                else if (entry.TypeId == RandomEventId || FindCustomType(entry.TypeId) != null)
                {
                    pool.Add(new KeyValuePair<string, double>(entry.TypeId, entry.Weight));
                }
            }

            if (pool.Count == 0)
                return;   // nothing usable: leave the row as it was generated

            string shared = rule.SameForWholeRow ? ResolvePoolKey(PickWeighted(pool)) : null;

            foreach (MapNode node in nodes)
            {
                string id = shared ?? ResolvePoolKey(PickWeighted(pool));
                if (id != null)
                    AssignGeneratedType(node, id);
            }
        }

        // Re-decides every node's type while honouring the rules. The map's shape is not touched.
        private void ApplyGenerationRules(List<List<MapNode>> levels)
        {
            lastRuleReport = null;

            if (!HasGenerationRules())
                return;   // no rules: maps generate exactly as before

            if (levels.Count - 1 < 2)
                return;

            GenContext c = BuildGenContext(levels);
            c.Final.UnionWith(levels[0]);
            c.Final.UnionWith(levels[c.EndRow]);

            for (int row = 1; row < c.EndRow; row++)
            {
                int thisRow = row;
                RowRule rule = rowRules.FirstOrDefault(r => r.Matches(thisRow, c.EndRow));

                if (rule != null)
                {
                    ApplyRowRule(rule, levels[row]);
                    c.RuleRows.Add(row);
                    c.Final.UnionWith(levels[row]);
                    continue;
                }

                foreach (MapNode node in levels[row])
                {
                    string id = null;
                    for (int strictness = 2; strictness >= 0 && id == null; strictness--)
                        id = PickType(c, node, row, strictness);

                    if (id != null)
                        AssignGeneratedType(node, id);
                    c.Final.Add(node);
                }
            }

            EnforceMinimums(c);
            RepairAdvancedRules(c);
            ReshapeStructure(levels, c);
        }

        // Applies a type change only if every limit still holds; otherwise puts the old type back.
        private bool TryChange(GenContext c, MapNode node, string newId)
        {
            string oldId = RuleTypeId(node);
            int row;
            if (oldId == newId || !c.RowOf.TryGetValue(node, out row) || row < 1 || row >= c.EndRow || c.RuleRows.Contains(row))
                return false;

            AssignGeneratedType(node, newId);

            bool ok = LimitsAllow(c, row, newId, node, false, false);
            if (ok)
            {
                foreach (RuleLimits limit in c.Limits)
                {
                    if (limit.MinPerMap > 0 && limit.MatchesType(oldId) && !limit.MatchesType(newId) &&
                        CountIn(limit, c.AllNodes, c, false, null) < limit.MinPerMap)
                    {
                        ok = false;   // would drop another type below its guaranteed minimum
                        break;
                    }
                }
            }

            if (!ok)
                AssignGeneratedType(node, oldId);
            return ok;
        }

        // "Min / map": swap nodes of other types for the required type or tag, wherever the rules allow it.
        private void EnforceMinimums(GenContext c)
        {
            foreach (RuleLimits limit in c.Limits.Where(x => x.MinPerMap > 0))
            {
                int guard = 0;
                while (CountIn(limit, c.AllNodes, c, false, null) < limit.MinPerMap && guard++ < 100)
                {
                    List<string> kinds = AllRuleTypes().Where(t => limit.MatchesType(t.Id)).Select(t => t.Id).ToList();
                    if (kinds.Count == 0)
                        break;

                    List<KeyValuePair<MapNode, string>> pairs = new List<KeyValuePair<MapNode, string>>();
                    for (int row = 1; row < c.EndRow; row++)
                    {
                        if (c.RuleRows.Contains(row))
                            continue;
                        foreach (MapNode node in c.Levels[row])
                            foreach (string kind in kinds)
                                if (RuleTypeId(node) != kind)
                                    pairs.Add(new KeyValuePair<MapNode, string>(node, kind));
                    }

                    Shuffle(pairs);
                    bool done = false;
                    foreach (KeyValuePair<MapNode, string> pair in pairs.Take(300))
                    {
                        if (TryChange(c, pair.Key, pair.Value))
                        {
                            done = true;
                            break;
                        }
                    }

                    if (!done)
                        break;
                }
            }
        }

        // ---------------- advanced (conditional) rules ----------------

        private static readonly string[] RelationCodes =
        {
            "DirectlyAbove", "DirectlyBelow", "SomewhereAbove", "SomewhereBelow", "LinkedTo", "Beside", "InRow",
            "FirstInRow", "LastInRow", "LinksOut", "LinksIn", "RowAtLeast", "RowAtMost"
        };

        private static readonly string[] RelationNames =
        {
            "have a node directly above it (linking into it)",
            "have a node directly below it (that it links to)",
            "have a node somewhere above it (earlier on its path)",
            "have a node somewhere below it (later on its path)",
            "have a node linked to it (above or below)",
            "have a node right beside it in its row",
            "have another node in its row",
            "be first in its row",
            "be last in its row",
            "have at least N links going down",
            "have at least N links coming in from above",
            "be in a row of at least N nodes",
            "be in a row of at most N nodes"
        };

        private static bool RelationNeedsTarget(string relation)
        {
            int i = Array.IndexOf(RelationCodes, relation);
            return i >= 0 && i <= 6;
        }

        private static bool RelationUsesNumber(string relation)
        {
            int i = Array.IndexOf(RelationCodes, relation);
            return (i >= 0 && i <= 6) || i >= 9;
        }

        private bool SelectorMatches(GenContext c, string kind, string value, string typeId)
        {
            if (kind == "Any")
                return true;
            if (typeId == null)
                return false;
            if (kind == "Tag")
            {
                HashSet<string> tags;
                return c.TagsById.TryGetValue(typeId, out tags) && tags.Contains((value ?? "").ToLowerInvariant());
            }
            return typeId == value;
        }

        private IEnumerable<MapNode> RelatedNodes(GenContext c, string relation, MapNode n)
        {
            switch (relation)
            {
                case "DirectlyAbove": return c.Parents[n];
                case "DirectlyBelow": return n.Children;
                case "SomewhereAbove": return c.Ancestors[n];
                case "SomewhereBelow": return c.Descendants[n];
                case "LinkedTo": return c.Parents[n].Concat(n.Children).Distinct();
                case "Beside":
                    {
                        List<MapNode> row = c.Levels[c.RowOf[n]];
                        int i = c.IndexOf[n];
                        List<MapNode> list = new List<MapNode>();
                        if (i > 0) list.Add(row[i - 1]);
                        if (i < row.Count - 1) list.Add(row[i + 1]);
                        return list;
                    }
                case "InRow": return c.Levels[c.RowOf[n]].Where(x => x != n);
                default: return new List<MapNode>();
            }
        }

        private bool IsViolated(GenContext c, AdvancedRule r, MapNode n)
        {
            int row = c.RowOf[n];
            if (row < 1 || row >= c.EndRow)
                return false;
            if (r.FromRow > 0 && row < r.FromRow) return false;
            if (r.ToRow > 0 && row > r.ToRow) return false;
            if (!SelectorMatches(c, r.SubjectKind, r.SubjectValue, RuleTypeId(n)))
                return false;

            int need = Math.Max(1, r.Count);

            if (RelationNeedsTarget(r.Relation))
            {
                int matches = RelatedNodes(c, r.Relation, n)
                    .Count(m => SelectorMatches(c, r.TargetKind, r.TargetValue, RuleTypeId(m)));
                return r.MustNot ? matches > 0 : matches < need;
            }

            bool holds;
            switch (r.Relation)
            {
                case "FirstInRow": holds = c.IndexOf[n] == 0; break;
                case "LastInRow": holds = c.IndexOf[n] == c.Levels[row].Count - 1; break;
                case "LinksOut": holds = n.Children.Count >= (r.Reshape && !r.MustNot ? Math.Min(need, c.Levels[row + 1].Count) : need); break;
                case "LinksIn": holds = c.Parents[n].Count >= (r.Reshape && !r.MustNot ? Math.Min(need, c.Levels[row - 1].Count) : need); break;
                case "RowAtLeast": holds = c.Levels[row].Count >= need; break;
                case "RowAtMost": holds = c.Levels[row].Count <= need; break;
                default: holds = true; break;
            }
            return r.MustNot ? holds : !holds;
        }

        private List<KeyValuePair<int, MapNode>> FindViolations(GenContext c)
        {
            List<KeyValuePair<int, MapNode>> bad = new List<KeyValuePair<int, MapNode>>();
            for (int i = 0; i < c.Advanced.Count; i++)
                for (int row = 1; row < c.EndRow; row++)
                    foreach (MapNode n in c.Levels[row])
                        if (IsViolated(c, c.Advanced[i], n))
                            bad.Add(new KeyValuePair<int, MapNode>(i, n));
            return bad;
        }

        // Earlier rules count for more, so they win when rules conflict.
        private int WeightedViolations(GenContext c)
        {
            int total = 0;
            foreach (KeyValuePair<int, MapNode> v in FindViolations(c))
                total += c.Advanced.Count - v.Key;
            return total;
        }

        // Possible fixes for one broken rule: change the node itself, or change the nodes it is related to.
        private List<KeyValuePair<MapNode, string>> ProposeMoves(GenContext c, AdvancedRule rule, MapNode subject)
        {
            List<KeyValuePair<MapNode, string>> moves = new List<KeyValuePair<MapNode, string>>();
            List<CustomNodeTypeDefinition> usable = AllRuleTypes().Where(t => t.Weight > 0).ToList();

            foreach (CustomNodeTypeDefinition t in usable)
                if (!rule.Reshape) moves.Add(new KeyValuePair<MapNode, string>(subject, t.Id));

            if (RelationNeedsTarget(rule.Relation))
            {
                List<MapNode> related = RelatedNodes(c, rule.Relation, subject).ToList();

                if (rule.MustNot)
                {
                    foreach (MapNode m in related.Where(x => SelectorMatches(c, rule.TargetKind, rule.TargetValue, RuleTypeId(x))))
                        foreach (CustomNodeTypeDefinition t in usable)
                            if (!SelectorMatches(c, rule.TargetKind, rule.TargetValue, t.Id))
                                moves.Add(new KeyValuePair<MapNode, string>(m, t.Id));
                }
                else
                {
                    List<string> wanted = AllRuleTypes()
                        .Where(t => rule.TargetKind != "Any" && SelectorMatches(c, rule.TargetKind, rule.TargetValue, t.Id))
                        .Select(t => t.Id)
                        .ToList();

                    foreach (MapNode m in related)
                        foreach (string id in wanted)
                            moves.Add(new KeyValuePair<MapNode, string>(m, id));
                }
            }

            return moves;
        }

        private void RepairAdvancedRules(GenContext c)
        {
            if (c.Advanced.Count == 0)
                return;

            int total = WeightedViolations(c);
            int stalls = 0;

            for (int iteration = 0; iteration < 400 && total > 0 && stalls < 60; iteration++)
            {
                List<KeyValuePair<int, MapNode>> bad = FindViolations(c);
                if (bad.Count == 0)
                    break;

                KeyValuePair<int, MapNode> pick = bad[rng.Next(bad.Count)];
                List<KeyValuePair<MapNode, string>> moves = ProposeMoves(c, c.Advanced[pick.Key], pick.Value);
                Shuffle(moves);

                bool improved = false;
                foreach (KeyValuePair<MapNode, string> move in moves.Take(60))
                {
                    string oldId = RuleTypeId(move.Key);
                    if (!TryChange(c, move.Key, move.Value))
                        continue;

                    int now = WeightedViolations(c);
                    if (now < total)
                    {
                        total = now;
                        improved = true;
                        break;
                    }
                    AssignGeneratedType(move.Key, oldId);   // no better: undo
                }

                stalls = improved ? 0 : stalls + 1;
            }

            int left = FindViolations(c).Count;
            if (left > 0)
                lastRuleReport = left + " advanced-rule violation(s) could not be fixed on the last generated map. " +
                                 "The rules may conflict with each other, or with limits and row rules.";
        }

        // ---------------- the dialog ----------------

        private class RuleRow
        {
            public RowRule Rule;
            public string Text { get; set; }
        }

        private class Choice
        {
            public string Id { get; set; }
            public string Name { get; set; }
        }

        private string TypeNameById(string id)
        {
            if (id == "start") return "Start";
            if (id == "end") return "End";
            if (id == RandomEventId) return RandomEventDisplayName();
            CustomNodeTypeDefinition type = FindCustomType(id);
            return type == null ? "(removed type)" : type.Name;
        }

        private string DescribeRowRule(RowRule rule)
        {
            string where;
            switch (rule.EffectiveMode())
            {
                case "FromEnd":
                    where = rule.Row == 1 ? "Last row before End" : "Row " + rule.Row + " from the end";
                    break;
                case "Every":
                    where = (rule.Row == 1 ? "Every row" : "Every " + rule.Row + " rows") + (rule.StartRow > 1 ? " from row " + rule.StartRow : "");
                    break;
                case "Odd":
                    where = "Odd rows";
                    break;
                case "Even":
                    where = "Even rows";
                    break;
                case "Middle":
                    where = "Middle row";
                    break;
                default:
                    where = "Row " + rule.Row;
                    break;
            }

            List<RowPoolEntry> active = rule.Pool.Where(x => x.Weight > 0).ToList();
            double total = active.Sum(x => x.Weight);

            string pool = string.Join(", ", active.Select(x =>
            {
                string name = !string.IsNullOrEmpty(x.Tag) ? "#" + x.Tag : TypeNameById(x.TypeId);
                return active.Count > 1 ? string.Format("{0} {1:0}%", name, x.Weight / total * 100) : name;
            }));

            return where + (rule.SameForWholeRow ? " (whole row the same)" : "") + ": " + pool;
        }

        private string SelectorText(string kind, string value, bool plural)
        {
            if (kind == "Any")
                return plural ? "nodes" : "any node";
            if (kind == "Tag")
                return "#" + value;
            return TypeNameById(value);
        }

        private string DescribeAdvancedRule(AdvancedRule r)
        {
            string subject = SelectorText(r.SubjectKind, r.SubjectValue, false);
            string must = r.MustNot ? "must not" : "must";
            int n = Math.Max(1, r.Count);
            string rows = (r.FromRow > 0 || r.ToRow > 0)
                ? "   (rows " + (r.FromRow > 0 ? r.FromRow.ToString() : "1") + (r.ToRow > 0 ? "-" + r.ToRow : "+") + ")"
                : "";

            string body;
            string target = SelectorText(r.TargetKind, r.TargetValue, true);
            string amount = (!r.MustNot && n > 1) ? "at least " + n + " " : (r.MustNot ? "" : "a ");

            switch (r.Relation)
            {
                case "DirectlyAbove": body = "have " + amount + target + " directly above it"; break;
                case "DirectlyBelow": body = "have " + amount + target + " directly below it"; break;
                case "SomewhereAbove": body = "have " + amount + target + " somewhere above it"; break;
                case "SomewhereBelow": body = "have " + amount + target + " somewhere below it"; break;
                case "LinkedTo": body = "have " + amount + target + " linked to it"; break;
                case "Beside": body = "have " + amount + target + " right beside it"; break;
                case "InRow": body = "have " + amount + target + " elsewhere in its row"; break;
                case "FirstInRow": body = "be first in its row"; break;
                case "LastInRow": body = "be last in its row"; break;
                case "LinksOut": body = "have at least " + n + " links going down"; break;
                case "LinksIn": body = "have at least " + n + " links coming in"; break;
                case "RowAtLeast": body = "be in a row of at least " + n + " nodes"; break;
                case "RowAtMost": body = "be in a row of at most " + n + " nodes"; break;
                default: body = r.Relation; break;
            }

            return subject + " " + must + " " + body + rows + (r.Reshape ? "  [reshapes]" : "");
        }

        private static TextBox NumBox(string value)
        {
            return new TextBox
            {
                Text = value,
                Width = 56,
                Margin = new Thickness(2),
                Background = Brushes.Black,
                Foreground = Brushes.White,
                BorderBrush = Brushes.Gray,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
        }

        // The "Appearance" tab of the Random Events dialog. apply() commits the changes.
        private TabItem BuildRandomEventLookTab(Window window, out Action apply)
        {
            LandmarkStyle look = randomEventLook != null ? randomEventLook.Clone() : new LandmarkStyle();

            StackPanel panel = new StackPanel { Margin = new Thickness(10) };
            panel.Children.Add(new TextBlock
            {
                Text = "How the Random Event node looks until it is revealed. It can be renamed and restyled, but it can't be removed.",
                Foreground = Brushes.Gray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            Action<string, UIElement> addField = (label, control) =>
            {
                panel.Children.Add(new TextBlock { Text = label, Foreground = Brushes.White, Margin = new Thickness(0, 6, 0, 2) });
                panel.Children.Add(control);
            };

            TextBox name = new TextBox { Text = look.Name ?? "", Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
            TextBox color = new TextBox { Text = look.TextColor ?? "", Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
            addField("Name (blank = \"?\" on the node, \"Random Event\" in menus and rules)", name);
            addField("Text color (blank = default, e.g. Cyan or #FF00FF00)", color);

            string workingImageId = look.ImageId;
            byte[] workingImageData = null;
            string workingImageName = look.ImageName;

            Image preview = new Image
            {
                Height = 56,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 6, 0, 4)
            };
            TextBlock imageLabel = new TextBlock { Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap };
            ComboBox modeBox = new ComboBox
            {
                ItemsSource = new[] { "Scale to fit (show everything)", "Crop to fill (no empty space)" },
                SelectedIndex = string.Equals(look.ImageMode, "Crop", StringComparison.OrdinalIgnoreCase) ? 1 : 0,
                Background = Brushes.White,
                Foreground = Brushes.Black,
                Width = 300,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 6, 0, 0)
            };
            Button chooseImage = new Button { Content = "Choose Image...", Width = 110, Margin = new Thickness(0, 0, 6, 0) };
            Button clearImage = new Button { Content = "Use Text", Width = 80 };

            Action refreshImageUi = () =>
            {
                BitmapImage currentImage = workingImageData != null ? DecodeImage(workingImageData) : GetTypeImage(workingImageId);
                preview.Source = currentImage;
                imageLabel.Text = currentImage == null
                    ? "No image - the node shows its name as text."
                    : (string.IsNullOrEmpty(workingImageName) ? "Image selected" : workingImageName);
                modeBox.IsEnabled = currentImage != null;
                clearImage.IsEnabled = currentImage != null;
            };

            chooseImage.Click += (s, e) =>
            {
                OpenFileDialog picker = new OpenFileDialog
                {
                    Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.ico|All files|*.*"
                };
                if (picker.ShowDialog(window) != true)
                    return;

                byte[] data;
                try { data = File.ReadAllBytes(picker.FileName); }
                catch (Exception ex)
                {
                    MessageBox.Show(window, ex.Message, "Could not read image", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (DecodeImage(data) == null)
                {
                    MessageBox.Show(window, "That file could not be read as an image.", "Unsupported image", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                workingImageData = data;
                workingImageName = System.IO.Path.GetFileName(picker.FileName);
                refreshImageUi();
            };

            clearImage.Click += (s, e) =>
            {
                workingImageData = null;
                workingImageId = null;
                workingImageName = null;
                refreshImageUi();
            };

            panel.Children.Add(new TextBlock { Text = "Image (shown instead of the text)", Foreground = Brushes.White, Margin = new Thickness(0, 12, 0, 0) });
            StackPanel imageButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            imageButtons.Children.Add(chooseImage);
            imageButtons.Children.Add(clearImage);
            panel.Children.Add(imageButtons);
            panel.Children.Add(preview);
            panel.Children.Add(imageLabel);
            panel.Children.Add(modeBox);
            refreshImageUi();

            Action applyAction = () =>
            {
                look.Name = string.IsNullOrWhiteSpace(name.Text) ? null : name.Text.Trim();
                look.TextColor = string.IsNullOrWhiteSpace(color.Text) ? null : color.Text.Trim();
                look.ImageMode = modeBox.SelectedIndex == 1 ? "Crop" : "Fit";

                if (workingImageData != null)
                {
                    string newImageId = Guid.NewGuid().ToString("N");
                    imageStore[newImageId] = workingImageData;
                    look.ImageId = newImageId;
                    look.ImageName = workingImageName;
                }
                else
                {
                    look.ImageId = workingImageId;
                    look.ImageName = workingImageId == null ? null : workingImageName;
                }

                bool plain = look.Name == null && look.TextColor == null && string.IsNullOrEmpty(look.ImageId);
                randomEventLook = plain ? null : look;
            };

            apply = applyAction;
            return new TabItem { Header = "Appearance", Content = panel };
        }

        private void ShowGenerationRulesDialog()
        {
            Window window = new Window
            {
                Title = "Generation Rules",
                Width = 1000,
                Height = 720,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Brushes.Black,
                Foreground = Brushes.White
            };

            Grid root = new Grid { Margin = new Thickness(10) };
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TabControl tabs = new TabControl { Background = Brushes.Black, Foreground = Brushes.White };

            List<CustomNodeTypeDefinition> ruleTypes = AllRuleTypes();   // custom types + the Random Event

            string[] heads = { "First row", "Last row", "Not in last", "Max / row", "Max / map", "Min / map", "No repeat" };
            string[] tips =
            {
                "Can't appear before this row (e.g. 4 = from row 4 onward).",
                "Can't appear after this row.",
                "Keeps it out of the last N rows before the End.",
                "At most this many per row (e.g. 1 = one Chest per row).",
                "At most this many on the whole map.",
                "Guaranteed at least this many on the map, where the other rules allow.",
                "A node can't be directly linked to another one covered by this rule."
            };

            // =============== TAB 1: tags and per-type limits ===============
            TabItem typeTab = new TabItem { Header = "Type Rules" };
            ScrollViewer typeScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel typePanel = new StackPanel { Margin = new Thickness(10) };
            typeScroll.Content = typePanel;

            typePanel.Children.Add(new TextBlock
            {
                Text = "Tags group types so rules can treat a whole group together (e.g. tag Battle and Mini Boss as \"combat\"). " +
                       "Separate tags with commas. Limits apply while a map is generated.  0 = no limit.  " +
                       "Rows are counted from 1 = the first row after Start.",
                Foreground = Brushes.Gray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            Grid table = new Grid();
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            for (int i = 0; i < heads.Length; i++)
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock tagHead = new TextBlock { Text = "Tags", Foreground = Brushes.White, Margin = new Thickness(2, 0, 0, 6) };
            Grid.SetColumn(tagHead, 1);
            table.Children.Add(tagHead);

            for (int i = 0; i < heads.Length; i++)
            {
                TextBlock head = new TextBlock
                {
                    Text = heads[i],
                    ToolTip = tips[i],
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                Grid.SetColumn(head, i + 2);
                table.Children.Add(head);
            }

            Dictionary<string, TextBox> tagBoxes = new Dictionary<string, TextBox>();
            Dictionary<string, TextBox[]> numBoxes = new Dictionary<string, TextBox[]>();
            Dictionary<string, CheckBox> repeatBoxes = new Dictionary<string, CheckBox>();

            int tableRow = 1;
            foreach (CustomNodeTypeDefinition type in ruleTypes)
            {
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                TextBlock name = new TextBlock
                {
                    Text = type.Name,
                    Foreground = GetBrush(type.Color),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetRow(name, tableRow);
                table.Children.Add(name);

                TextBox tags = new TextBox
                {
                    Text = type.Tags ?? "",
                    Margin = new Thickness(2),
                    Background = Brushes.Black,
                    Foreground = Brushes.White,
                    BorderBrush = Brushes.Gray
                };
                Grid.SetRow(tags, tableRow);
                Grid.SetColumn(tags, 1);
                table.Children.Add(tags);
                tagBoxes[type.Id] = tags;

                TextBox[] boxes =
                {
                    NumBox(type.MinRow.ToString()), NumBox(type.MaxRow.ToString()), NumBox(type.KeepClearOfEnd.ToString()),
                    NumBox(type.MaxPerRow.ToString()), NumBox(type.MaxPerMap.ToString()), NumBox(type.MinPerMap.ToString())
                };
                for (int i = 0; i < boxes.Length; i++)
                {
                    Grid.SetRow(boxes[i], tableRow);
                    Grid.SetColumn(boxes[i], i + 2);
                    table.Children.Add(boxes[i]);
                }
                numBoxes[type.Id] = boxes;

                CheckBox repeat = new CheckBox
                {
                    IsChecked = type.NoRepeatLinked,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetRow(repeat, tableRow);
                Grid.SetColumn(repeat, 8);
                table.Children.Add(repeat);
                repeatBoxes[type.Id] = repeat;

                tableRow++;
            }

            typePanel.Children.Add(table);
            typeTab.Content = typeScroll;

            Func<List<string>> currentTags = () => tagBoxes.Values
                .SelectMany(b => ParseTags(b.Text))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // =============== TAB 2: tag rules ===============
            TabItem tagTab = new TabItem { Header = "Tag Rules" };
            ScrollViewer tagScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel tagPanel = new StackPanel { Margin = new Thickness(10) };
            tagScroll.Content = tagPanel;
            tagTab.Content = tagScroll;

            Dictionary<string, TagRule> tagState = new Dictionary<string, TagRule>(StringComparer.OrdinalIgnoreCase);
            foreach (TagRule tr in tagRules)
                if (!string.IsNullOrWhiteSpace(tr.Tag))
                    tagState[tr.Tag.Trim()] = tr;

            Dictionary<string, TextBox[]> tagNumBoxes = new Dictionary<string, TextBox[]>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, CheckBox> tagRepeatBoxes = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);

            Func<bool, bool> captureTagRules = report =>
            {
                foreach (KeyValuePair<string, TextBox[]> kv in tagNumBoxes)
                {
                    int[] v = new int[kv.Value.Length];
                    for (int i = 0; i < v.Length; i++)
                    {
                        if (!int.TryParse(kv.Value[i].Text, out v[i]) || v[i] < 0)
                        {
                            if (report)
                            {
                                MessageBox.Show(window, "Tag \"" + kv.Key + "\": every limit must be a whole number, 0 or more.", "Generation Rules", MessageBoxButton.OK, MessageBoxImage.Warning);
                                return false;
                            }
                            v[i] = 0;
                        }
                    }
                    tagState[kv.Key] = new TagRule
                    {
                        Tag = kv.Key,
                        MinRow = v[0],
                        MaxRow = v[1],
                        KeepClearOfEnd = v[2],
                        MaxPerRow = v[3],
                        MaxPerMap = v[4],
                        MinPerMap = v[5],
                        NoRepeatLinked = tagRepeatBoxes[kv.Key].IsChecked == true
                    };
                }
                return true;
            };

            Action buildTagRules = () =>
            {
                captureTagRules(false);
                tagNumBoxes.Clear();
                tagRepeatBoxes.Clear();
                tagPanel.Children.Clear();

                tagPanel.Children.Add(new TextBlock
                {
                    Text = "Limits for a whole tag, counted across every type that carries it. For example, Max / row 1 on the tag \"special\" " +
                           "allows one special node per row no matter which type it is; No repeat stops two linked nodes sharing the tag. " +
                           "Tags come from the Type Rules tab.  0 = no limit.",
                    Foreground = Brushes.Gray,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 10)
                });

                List<string> tags = currentTags();
                if (tags.Count == 0)
                {
                    tagPanel.Children.Add(new TextBlock { Text = "No tags yet. Add tags to your types in the Type Rules tab first.", Foreground = Brushes.White });
                    return;
                }

                Grid grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
                for (int i = 0; i < heads.Length; i++)
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                for (int i = 0; i < heads.Length; i++)
                {
                    TextBlock head = new TextBlock { Text = heads[i], ToolTip = tips[i], Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
                    Grid.SetColumn(head, i + 1);
                    grid.Children.Add(head);
                }

                int r = 1;
                foreach (string tag in tags)
                {
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    TagRule state;
                    if (!tagState.TryGetValue(tag, out state))
                        state = new TagRule { Tag = tag };

                    TextBlock label = new TextBlock { Text = "#" + tag, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetRow(label, r);
                    grid.Children.Add(label);

                    TextBox[] boxes =
                    {
                        NumBox(state.MinRow.ToString()), NumBox(state.MaxRow.ToString()), NumBox(state.KeepClearOfEnd.ToString()),
                        NumBox(state.MaxPerRow.ToString()), NumBox(state.MaxPerMap.ToString()), NumBox(state.MinPerMap.ToString())
                    };
                    for (int i = 0; i < boxes.Length; i++)
                    {
                        Grid.SetRow(boxes[i], r);
                        Grid.SetColumn(boxes[i], i + 1);
                        grid.Children.Add(boxes[i]);
                    }

                    CheckBox repeat = new CheckBox { IsChecked = state.NoRepeatLinked, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetRow(repeat, r);
                    Grid.SetColumn(repeat, 7);
                    grid.Children.Add(repeat);

                    tagNumBoxes[tag] = boxes;
                    tagRepeatBoxes[tag] = repeat;
                    r++;
                }
                tagPanel.Children.Add(grid);
            };

            // =============== TAB 3: row rules ===============
            TabItem rowTab = new TabItem { Header = "Row Rules" };

            List<RowRule> working = rowRules.Select(x => x.Clone()).ToList();

            Grid rowGrid = new Grid { Margin = new Thickness(10) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rowGrid.RowDefinitions.Add(new RowDefinition());
            rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock rowHelp = new TextBlock
            {
                Text = "A row rule limits the rows it matches to a pool of types and tags, ignoring the normal weights. " +
                       "Rules are checked from the top of the list down and the first one that matches a row wins, so order = priority. " +
                       "Put specific rules (like the middle row) above general ones (like every odd row). " +
                       "The middle row is always a single row (the higher one if the map has two in the middle).",
                Foreground = Brushes.Gray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(rowHelp, 0);
            Grid.SetColumnSpan(rowHelp, 2);
            rowGrid.Children.Add(rowHelp);

            Style listItemStyle = new Style(typeof(ListBoxItem));
            listItemStyle.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            listItemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Black));
            Trigger listSelected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            listSelected.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.Black));
            listSelected.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.LightGray));
            listItemStyle.Triggers.Add(listSelected);

            ListBox rulesList = new ListBox
            {
                Background = Brushes.Black,
                Foreground = Brushes.White,
                BorderBrush = Brushes.Gray,
                DisplayMemberPath = "Text",
                ItemContainerStyle = listItemStyle
            };
            Grid.SetRow(rulesList, 1);
            rowGrid.Children.Add(rulesList);

            StackPanel editor = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
            ScrollViewer editorScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = editor };
            Grid.SetRow(editorScroll, 1);
            Grid.SetColumn(editorScroll, 1);
            rowGrid.Children.Add(editorScroll);

            string[] modeCodes = { "Row", "FromEnd", "Every", "Odd", "Even", "Middle" };
            string[] modeNames =
            {
                "A specific row", "A row counted from the End", "Every Nth row",
                "Every odd row", "Every even row", "The middle row"
            };

            editor.Children.Add(new TextBlock { Text = "Applies to", Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 2) });
            ComboBox modeBox = new ComboBox
            {
                ItemsSource = modeNames,
                SelectedIndex = 0,
                Background = Brushes.White,
                Foreground = Brushes.Black,
                Width = 260,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 6)
            };
            editor.Children.Add(modeBox);

            StackPanel numberLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            TextBlock numberLabel = new TextBlock { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            TextBox rowBox = NumBox("1");
            TextBlock numberHint = new TextBlock { Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            numberLine.Children.Add(numberLabel);
            numberLine.Children.Add(rowBox);
            numberLine.Children.Add(numberHint);
            editor.Children.Add(numberLine);

            StackPanel startLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            startLine.Children.Add(new TextBlock { Text = "Starting at row", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            TextBox startBox = NumBox("1");
            startLine.Children.Add(startBox);
            editor.Children.Add(startLine);

            Action updateModeUi = () =>
            {
                string mode = modeCodes[Math.Max(0, modeBox.SelectedIndex)];
                numberLine.Visibility = (mode == "Row" || mode == "FromEnd" || mode == "Every") ? Visibility.Visible : Visibility.Collapsed;
                startLine.Visibility = mode == "Every" ? Visibility.Visible : Visibility.Collapsed;
                numberLabel.Text = mode == "Every" ? "Every" : "Row";
                numberHint.Text = mode == "FromEnd" ? "(1 = the last row before End)"
                                : mode == "Every" ? "rows (3 = rows 3, 6, 9...)"
                                : "(1 = the first row after Start)";
            };
            modeBox.SelectionChanged += (s, e) => updateModeUi();
            updateModeUi();

            CheckBox sameBox = new CheckBox
            {
                Content = "Every node in the row gets the same type (one roll for the row)",
                Foreground = Brushes.White,
                Margin = new Thickness(0, 4, 0, 10)
            };
            editor.Children.Add(sameBox);

            editor.Children.Add(new TextBlock
            {
                Text = "Types and tags allowed (weight, 0 = not allowed)",
                Foreground = Brushes.White,
                Margin = new Thickness(0, 0, 0, 4)
            });

            StackPanel poolPanel = new StackPanel();
            editor.Children.Add(poolPanel);

            Dictionary<string, TextBox> poolBoxes = new Dictionary<string, TextBox>();
            Dictionary<string, string> poolValues = new Dictionary<string, string>();

            Action buildPool = () =>
            {
                foreach (KeyValuePair<string, TextBox> kv in poolBoxes)
                    poolValues[kv.Key] = kv.Value.Text;

                poolBoxes.Clear();
                poolPanel.Children.Clear();

                List<TextBox> boxList = new List<TextBox>();
                List<TextBlock> percentList = new List<TextBlock>();

                Action<string, string> addRow = (key, label) =>
                {
                    string text;
                    if (!poolValues.TryGetValue(key, out text))
                        text = "0";

                    TextBox box = CreateWeightBox(0);
                    box.Text = text;
                    TextBlock percent;
                    poolPanel.Children.Add(CreateWeightRowWithPercent(label, box, out percent));
                    poolBoxes[key] = box;
                    boxList.Add(box);
                    percentList.Add(percent);
                };

                foreach (CustomNodeTypeDefinition type in customNodeTypes)
                    addRow(type.Id, type.Name);
                addRow(RandomEventId, RandomEventDisplayName());

                foreach (string tag in currentTags())
                {
                    // typed-in tags count immediately, so work out the odds from the boxes, not from saved data
                    List<string> members = ruleTypes
                        .Where(x => ParseTags(tagBoxes[x.Id].Text).Any(y => string.Equals(y, tag, StringComparison.OrdinalIgnoreCase)))
                        .Select(x => x.Name + " " + string.Format("{0:0}%",
                            (x.Weight > 0 ? x.Weight : 1) * 100.0 /
                            ruleTypes.Where(z => ParseTags(tagBoxes[z.Id].Text).Any(y => string.Equals(y, tag, StringComparison.OrdinalIgnoreCase)))
                                     .Sum(z => z.Weight > 0 ? z.Weight : 1)))
                        .ToList();
                    addRow("#" + tag, "#" + tag + "  (" + string.Join(", ", members) + ")");
                }

                WirePercentLabels(boxList, percentList);
            };
            buildPool();

            Action<RowRule> loadEditor = rule =>
            {
                int modeIndex = Array.IndexOf(modeCodes, rule.EffectiveMode());
                modeBox.SelectedIndex = modeIndex < 0 ? 0 : modeIndex;
                rowBox.Text = rule.Row.ToString();
                startBox.Text = rule.StartRow.ToString();
                sameBox.IsChecked = rule.SameForWholeRow;

                foreach (KeyValuePair<string, TextBox> kv in poolBoxes)
                {
                    RowPoolEntry entry = kv.Key.StartsWith("#")
                        ? rule.Pool.FirstOrDefault(x => !string.IsNullOrEmpty(x.Tag) && string.Equals(x.Tag, kv.Key.Substring(1), StringComparison.OrdinalIgnoreCase))
                        : rule.Pool.FirstOrDefault(x => string.IsNullOrEmpty(x.Tag) && x.TypeId == kv.Key);
                    kv.Value.Text = entry == null ? "0" : entry.Weight.ToString();
                }
            };

            Func<RowRule> readEditor = () =>
            {
                string mode = modeCodes[Math.Max(0, modeBox.SelectedIndex)];
                int row = 1, start = 1;

                if (mode == "Row" || mode == "FromEnd" || mode == "Every")
                {
                    if (!int.TryParse(rowBox.Text, out row) || row < 1)
                    {
                        MessageBox.Show(window, "That number must be a whole number, 1 or more.", "Row Rule", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return null;
                    }
                }
                if (mode == "Every" && (!int.TryParse(startBox.Text, out start) || start < 1))
                {
                    MessageBox.Show(window, "\"Starting at row\" must be a whole number, 1 or more.", "Row Rule", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return null;
                }

                RowRule rule = new RowRule
                {
                    Mode = mode,
                    FromEnd = mode == "FromEnd",
                    Row = row,
                    StartRow = start,
                    SameForWholeRow = sameBox.IsChecked == true
                };

                foreach (KeyValuePair<string, TextBox> kv in poolBoxes)
                {
                    double weight;
                    if (!double.TryParse(kv.Value.Text, out weight) || weight < 0)
                    {
                        MessageBox.Show(window, "Weights must be numbers, 0 or more.", "Row Rule", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return null;
                    }
                    if (weight <= 0)
                        continue;

                    if (kv.Key.StartsWith("#"))
                        rule.Pool.Add(new RowPoolEntry { Tag = kv.Key.Substring(1), Weight = weight });
                    else
                        rule.Pool.Add(new RowPoolEntry { TypeId = kv.Key, Weight = weight });
                }

                if (rule.Pool.Count == 0)
                {
                    MessageBox.Show(window, "Give at least one type or tag a weight above 0.", "Row Rule", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return null;
                }
                return rule;
            };

            Action<RowRule> refreshList = select =>
            {
                List<RuleRow> items = working
                    .Select((r, i) => new RuleRow { Rule = r, Text = (i + 1) + ".  " + DescribeRowRule(r) })
                    .ToList();
                rulesList.ItemsSource = items;
                if (select != null)
                    rulesList.SelectedItem = items.FirstOrDefault(i => i.Rule == select);
            };

            Func<RowRule> currentRule = () =>
            {
                RuleRow item = rulesList.SelectedItem as RuleRow;
                return item == null ? null : item.Rule;
            };

            rulesList.SelectionChanged += (s, e) =>
            {
                RowRule rule = currentRule();
                if (rule != null)
                    loadEditor(rule);
            };

            StackPanel ruleButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            Button addRule = new Button { Content = "Add Rule", Width = 84, Margin = new Thickness(0, 0, 6, 0) };
            Button updateRule = new Button { Content = "Update Rule", Width = 84, Margin = new Thickness(0, 0, 6, 0) };
            Button removeRule = new Button { Content = "Remove", Width = 84, Margin = new Thickness(0, 0, 20, 0) };
            Button moveUp = new Button { Content = "Move Up", Width = 84, Margin = new Thickness(0, 0, 6, 0) };
            Button moveDown = new Button { Content = "Move Down", Width = 84 };

            addRule.Click += (s, e) =>
            {
                RowRule rule = readEditor();
                if (rule == null)
                    return;
                working.Add(rule);
                refreshList(rule);
            };
            updateRule.Click += (s, e) =>
            {
                RowRule old = currentRule();
                RowRule rule = readEditor();
                if (old == null || rule == null)
                    return;
                working[working.IndexOf(old)] = rule;
                refreshList(rule);
            };
            removeRule.Click += (s, e) =>
            {
                RowRule old = currentRule();
                if (old == null)
                    return;
                working.Remove(old);
                refreshList(null);
            };
            moveUp.Click += (s, e) =>
            {
                RowRule rule = currentRule();
                int index = rule == null ? -1 : working.IndexOf(rule);
                if (index <= 0)
                    return;
                working.RemoveAt(index);
                working.Insert(index - 1, rule);
                refreshList(rule);
            };
            moveDown.Click += (s, e) =>
            {
                RowRule rule = currentRule();
                int index = rule == null ? -1 : working.IndexOf(rule);
                if (index < 0 || index >= working.Count - 1)
                    return;
                working.RemoveAt(index);
                working.Insert(index + 1, rule);
                refreshList(rule);
            };

            ruleButtons.Children.Add(addRule);
            ruleButtons.Children.Add(updateRule);
            ruleButtons.Children.Add(removeRule);
            ruleButtons.Children.Add(moveUp);
            ruleButtons.Children.Add(moveDown);
            Grid.SetRow(ruleButtons, 2);
            Grid.SetColumnSpan(ruleButtons, 2);
            rowGrid.Children.Add(ruleButtons);

            refreshList(null);
            rowTab.Content = rowGrid;

            // =============== TAB 4: advanced rules ===============
            TabItem advTab = new TabItem { Header = "Advanced Rules" };

            List<AdvancedRule> advWorking = advancedRules.Select(x => x.Clone()).ToList();

            Grid advGrid = new Grid { Margin = new Thickness(10) };
            advGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            advGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            advGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            advGrid.RowDefinitions.Add(new RowDefinition());
            advGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock advHelp = new TextBlock
            {
                Text = "Precise conditions, checked on the finished map and fixed by swapping node types. \"Above\" means toward the Start, " +
                       "\"below\" toward the End. When rules conflict, the ones higher in the list win. " +
                       "Example: Shop must have a Campfire directly below it; Chest must not have a Chest directly above it." +
                       (lastRuleReport == null ? "" : "\n\nLast generation: " + lastRuleReport),
                Foreground = Brushes.Gray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(advHelp, 0);
            Grid.SetColumnSpan(advHelp, 2);
            advGrid.Children.Add(advHelp);

            ListBox advList = new ListBox
            {
                Background = Brushes.Black,
                Foreground = Brushes.White,
                BorderBrush = Brushes.Gray,
                DisplayMemberPath = "Text",
                ItemContainerStyle = listItemStyle
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(advList, ScrollBarVisibility.Disabled);
            Grid.SetRow(advList, 1);
            advGrid.Children.Add(advList);

            StackPanel advEditor = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
            ScrollViewer advScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = advEditor };
            Grid.SetRow(advScroll, 1);
            Grid.SetColumn(advScroll, 1);
            advGrid.Children.Add(advScroll);

            string[] kindCodes = { "Any", "Type", "Tag" };
            string[] kindNames = { "Any node", "A type", "A tag" };

            Func<string, bool, List<Choice>> choicesFor = (kind, includeEnds) =>
            {
                List<Choice> list = new List<Choice>();
                if (kind == "Type")
                {
                    if (includeEnds)
                        list.Add(new Choice { Id = "start", Name = "Start" });
                    foreach (CustomNodeTypeDefinition type in customNodeTypes)
                        list.Add(new Choice { Id = type.Id, Name = type.Name });
                    list.Add(new Choice { Id = RandomEventId, Name = RandomEventDisplayName() });
                    if (includeEnds)
                        list.Add(new Choice { Id = "end", Name = "End" });
                }
                else if (kind == "Tag")
                {
                    foreach (string tag in currentTags())
                        list.Add(new Choice { Id = tag, Name = "#" + tag });
                }
                return list;
            };

            // subject / target pickers: a kind box and a value box that follows it
            Func<string, bool, StackPanel> makePicker = null;
            Dictionary<string, ComboBox> pickerKind = new Dictionary<string, ComboBox>();
            Dictionary<string, ComboBox> pickerValue = new Dictionary<string, ComboBox>();
            Dictionary<string, bool> pickerEnds = new Dictionary<string, bool>();

            Action<string> refillValues = name =>
            {
                ComboBox kindBox = pickerKind[name];
                ComboBox valueBox = pickerValue[name];
                string kind = kindCodes[Math.Max(0, kindBox.SelectedIndex)];
                string previous = (valueBox.SelectedItem as Choice) == null ? null : ((Choice)valueBox.SelectedItem).Id;

                List<Choice> choices = choicesFor(kind, pickerEnds[name]);
                valueBox.ItemsSource = choices;
                valueBox.DisplayMemberPath = "Name";
                valueBox.Visibility = kind == "Any" ? Visibility.Collapsed : Visibility.Visible;
                valueBox.SelectedItem = choices.FirstOrDefault(x => x.Id == previous) ?? choices.FirstOrDefault();
            };

            makePicker = (name, includeEnds) =>
            {
                StackPanel line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
                ComboBox kindBox = new ComboBox { ItemsSource = kindNames, SelectedIndex = 1, Width = 110, Background = Brushes.White, Foreground = Brushes.Black, Margin = new Thickness(0, 0, 6, 0) };
                ComboBox valueBox = new ComboBox { Width = 170, Background = Brushes.White, Foreground = Brushes.Black };
                pickerKind[name] = kindBox;
                pickerValue[name] = valueBox;
                pickerEnds[name] = includeEnds;
                kindBox.SelectionChanged += (s, e) => refillValues(name);
                line.Children.Add(kindBox);
                line.Children.Add(valueBox);
                refillValues(name);
                return line;
            };

            advEditor.Children.Add(new TextBlock { Text = "Subject (the node the rule is about)", Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 2) });
            advEditor.Children.Add(makePicker("subject", false));

            StackPanel mustLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            ComboBox mustBox = new ComboBox { ItemsSource = new[] { "must", "must not" }, SelectedIndex = 0, Width = 80, Background = Brushes.White, Foreground = Brushes.Black, Margin = new Thickness(0, 0, 6, 0) };
            ComboBox relationBox = new ComboBox { ItemsSource = RelationNames, SelectedIndex = 1, Width = 330, Background = Brushes.White, Foreground = Brushes.Black };
            mustLine.Children.Add(mustBox);
            mustLine.Children.Add(relationBox);
            advEditor.Children.Add(mustLine);

            StackPanel targetBlock = new StackPanel();
            targetBlock.Children.Add(new TextBlock { Text = "...of this kind of node", Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 2) });
            targetBlock.Children.Add(makePicker("target", true));
            advEditor.Children.Add(targetBlock);

            StackPanel countLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            TextBlock countLabel = new TextBlock { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            TextBox countBox = NumBox("1");
            countLine.Children.Add(countLabel);
            countLine.Children.Add(countBox);
            advEditor.Children.Add(countLine);

            StackPanel scopeLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 6) };
            scopeLine.Children.Add(new TextBlock { Text = "Only for rows", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            TextBox fromBox = NumBox("0");
            scopeLine.Children.Add(fromBox);
            scopeLine.Children.Add(new TextBlock { Text = "to", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) });
            TextBox toBox = NumBox("0");
            scopeLine.Children.Add(toBox);
            scopeLine.Children.Add(new TextBlock { Text = "(0 = no limit)", Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            advEditor.Children.Add(scopeLine);
            CheckBox reshapeBox = new CheckBox { Content = "Allow this rule to change the map structure (add/remove nodes and links)", Foreground = Brushes.White, Margin = new Thickness(0, 4, 0, 6) };
            advEditor.Children.Add(reshapeBox);

            Action updateAdvUi = () =>
            {
                string relation = RelationCodes[Math.Max(0, relationBox.SelectedIndex)];
                targetBlock.Visibility = RelationNeedsTarget(relation) ? Visibility.Visible : Visibility.Collapsed;
                countLine.Visibility = RelationUsesNumber(relation) ? Visibility.Visible : Visibility.Collapsed;
                countLabel.Text = RelationNeedsTarget(relation) ? "At least how many (when it must)" : "N =";
            };
            relationBox.SelectionChanged += (s, e) => updateAdvUi();
            updateAdvUi();

            Action<string, string, string> setPicker = (name, kind, value) =>
            {
                int k = Array.IndexOf(kindCodes, kind);
                pickerKind[name].SelectedIndex = k < 0 ? 1 : k;
                refillValues(name);
                ComboBox valueBox = pickerValue[name];
                List<Choice> choices = valueBox.ItemsSource as List<Choice>;
                if (choices != null)
                    valueBox.SelectedItem = choices.FirstOrDefault(x => x.Id == value) ?? valueBox.SelectedItem;
            };

            Func<string, string> pickerKindOf = name => kindCodes[Math.Max(0, pickerKind[name].SelectedIndex)];
            Func<string, string> pickerValueOf = name =>
            {
                Choice c = pickerValue[name].SelectedItem as Choice;
                return c == null ? null : c.Id;
            };

            Action<AdvancedRule> loadAdv = rule =>
            {
                setPicker("subject", rule.SubjectKind, rule.SubjectValue);
                setPicker("target", rule.TargetKind, rule.TargetValue);
                mustBox.SelectedIndex = rule.MustNot ? 1 : 0;
                int ri = Array.IndexOf(RelationCodes, rule.Relation);
                relationBox.SelectedIndex = ri < 0 ? 1 : ri;
                countBox.Text = rule.Count.ToString();
                fromBox.Text = rule.FromRow.ToString();
                toBox.Text = rule.ToRow.ToString();
                reshapeBox.IsChecked = rule.Reshape;
                updateAdvUi();
            };

            Func<AdvancedRule> readAdv = () =>
            {
                AdvancedRule rule = new AdvancedRule
                {
                    SubjectKind = pickerKindOf("subject"),
                    SubjectValue = pickerValueOf("subject"),
                    TargetKind = pickerKindOf("target"),
                    TargetValue = pickerValueOf("target"),
                    Reshape = reshapeBox.IsChecked == true,
                    MustNot = mustBox.SelectedIndex == 1,
                    Relation = RelationCodes[Math.Max(0, relationBox.SelectedIndex)]
                };

                int count, from, to;
                if (!int.TryParse(countBox.Text, out count) || count < 1) count = rule.Relation == "RowAtMost" ? -1 : 1;
                if (count < 1)
                {
                    MessageBox.Show(window, "N must be a whole number, 1 or more.", "Advanced Rule", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return null;
                }
                if (!int.TryParse(fromBox.Text, out from) || from < 0 || !int.TryParse(toBox.Text, out to) || to < 0)
                {
                    MessageBox.Show(window, "The row limits must be whole numbers, 0 or more.", "Advanced Rule", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return null;
                }
                rule.Count = count;
                rule.FromRow = from;
                rule.ToRow = to;

                if (rule.SubjectKind != "Any" && string.IsNullOrEmpty(rule.SubjectValue))
                {
                    MessageBox.Show(window, "Pick the subject type or tag first (add tags in the Type Rules tab).", "Advanced Rule", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return null;
                }
                if (RelationNeedsTarget(rule.Relation) && rule.TargetKind != "Any" && string.IsNullOrEmpty(rule.TargetValue))
                {
                    MessageBox.Show(window, "Pick the target type or tag first (add tags in the Type Rules tab).", "Advanced Rule", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return null;
                }
                return rule;
            };

            Action<AdvancedRule> refreshAdv = select =>
            {
                List<RuleRow> items = advWorking
                    .Select((r, i) => new RuleRow { Rule = null, Text = (i + 1) + ".  " + DescribeAdvancedRule(r) })
                    .ToList();
                // keep the rule object next to its text through the list index
                advList.ItemsSource = items;
                if (select != null)
                {
                    int index = advWorking.IndexOf(select);
                    if (index >= 0)
                        advList.SelectedIndex = index;
                }
            };

            advList.SelectionChanged += (s, e) =>
            {
                int index = advList.SelectedIndex;
                if (index >= 0 && index < advWorking.Count)
                    loadAdv(advWorking[index]);
            };

            StackPanel advButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            Button addAdv = new Button { Content = "Add Rule", Width = 84, Margin = new Thickness(0, 0, 6, 0) };
            Button updateAdv = new Button { Content = "Update Rule", Width = 84, Margin = new Thickness(0, 0, 6, 0) };
            Button removeAdv = new Button { Content = "Remove", Width = 84, Margin = new Thickness(0, 0, 20, 0) };
            Button advUp = new Button { Content = "Move Up", Width = 84, Margin = new Thickness(0, 0, 6, 0) };
            Button advDown = new Button { Content = "Move Down", Width = 84 };

            addAdv.Click += (s, e) =>
            {
                AdvancedRule rule = readAdv();
                if (rule == null)
                    return;
                advWorking.Add(rule);
                refreshAdv(rule);
            };
            updateAdv.Click += (s, e) =>
            {
                int index = advList.SelectedIndex;
                AdvancedRule rule = readAdv();
                if (index < 0 || index >= advWorking.Count || rule == null)
                    return;
                advWorking[index] = rule;
                refreshAdv(rule);
            };
            removeAdv.Click += (s, e) =>
            {
                int index = advList.SelectedIndex;
                if (index < 0 || index >= advWorking.Count)
                    return;
                advWorking.RemoveAt(index);
                refreshAdv(null);
            };
            advUp.Click += (s, e) =>
            {
                int index = advList.SelectedIndex;
                if (index <= 0 || index >= advWorking.Count)
                    return;
                AdvancedRule rule = advWorking[index];
                advWorking.RemoveAt(index);
                advWorking.Insert(index - 1, rule);
                refreshAdv(rule);
            };
            advDown.Click += (s, e) =>
            {
                int index = advList.SelectedIndex;
                if (index < 0 || index >= advWorking.Count - 1)
                    return;
                AdvancedRule rule = advWorking[index];
                advWorking.RemoveAt(index);
                advWorking.Insert(index + 1, rule);
                refreshAdv(rule);
            };

            advButtons.Children.Add(addAdv);
            advButtons.Children.Add(updateAdv);
            advButtons.Children.Add(removeAdv);
            advButtons.Children.Add(advUp);
            advButtons.Children.Add(advDown);
            Grid.SetRow(advButtons, 2);
            Grid.SetColumnSpan(advButtons, 2);
            advGrid.Children.Add(advButtons);

            refreshAdv(null);
            advTab.Content = advGrid;

            // tag-dependent tabs follow whatever is typed in the Type Rules tab
            buildTagRules();
            tabs.SelectionChanged += (s, e) =>
            {
                if (e.OriginalSource != tabs)
                    return;

                if (tabs.SelectedItem == tagTab)
                    buildTagRules();
                else if (tabs.SelectedItem == rowTab)
                {
                    buildPool();
                }
                else if (tabs.SelectedItem == advTab)
                {
                    refillValues("subject");
                    refillValues("target");
                }
            };

            tabs.Items.Add(typeTab);
            tabs.Items.Add(tagTab);
            tabs.Items.Add(rowTab);
            tabs.Items.Add(advTab);
            Grid.SetRow(tabs, 0);
            root.Children.Add(tabs);

            // =============== Save / Cancel ===============
            StackPanel bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            Button save = new Button { Content = "Save", Width = 80, Margin = new Thickness(0, 0, 6, 0) };
            Button cancel = new Button { Content = "Cancel", Width = 80 };

            save.Click += (s, e) =>
            {
                Dictionary<string, int[]> parsed = new Dictionary<string, int[]>();

                foreach (CustomNodeTypeDefinition type in ruleTypes)
                {
                    TextBox[] boxes = numBoxes[type.Id];
                    int[] values = new int[boxes.Length];
                    for (int i = 0; i < boxes.Length; i++)
                    {
                        if (!int.TryParse(boxes[i].Text, out values[i]) || values[i] < 0)
                        {
                            MessageBox.Show(window, type.Name + ": every limit must be a whole number, 0 or more.", "Generation Rules", MessageBoxButton.OK, MessageBoxImage.Warning);
                            return;
                        }
                    }
                    if (values[0] > 0 && values[1] > 0 && values[1] < values[0])
                    {
                        MessageBox.Show(window, type.Name + ": \"Last row\" can't be before \"First row\".", "Generation Rules", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    parsed[type.Id] = values;
                }

                int ai = advList.SelectedIndex;
                if (ai >= 0 && ai < advWorking.Count)
                {
                    AdvancedRule editedAdv = readAdv();
                    if (editedAdv == null) return;
                    advWorking[ai] = editedAdv;
                }
                RowRule selectedRow = currentRule();
                if (selectedRow != null)
                {
                    RowRule editedRow = readEditor();
                    if (editedRow == null) return;
                    working[working.IndexOf(selectedRow)] = editedRow;
                }

                if (!captureTagRules(true))
                    return;

                foreach (CustomNodeTypeDefinition type in ruleTypes)
                {
                    int[] v = parsed[type.Id];
                    type.MinRow = v[0];
                    type.MaxRow = v[1];
                    type.KeepClearOfEnd = v[2];
                    type.MaxPerRow = v[3];
                    type.MaxPerMap = v[4];
                    type.MinPerMap = v[5];
                    type.NoRepeatLinked = repeatBoxes[type.Id].IsChecked == true;
                    type.Tags = string.Join(", ", ParseTags(tagBoxes[type.Id].Text));
                }

                // keep rules only for tags that still exist
                List<string> liveTags = currentTags();
                tagRules = tagState.Values
                    .Where(x => !x.IsEmpty() && liveTags.Any(y => string.Equals(y, x.Tag, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                rowRules.Clear();
                rowRules.AddRange(working);

                advancedRules = advWorking.Select(x => x.Clone()).ToList();
                window.Close();
            };
            cancel.Click += (s, e) => window.Close();

            bottom.Children.Add(save);
            bottom.Children.Add(cancel);
            Grid.SetRow(bottom, 1);
            root.Children.Add(bottom);

            window.Content = root;
            window.ShowDialog();
        }

        // =====================================================================
        // Save Image with options
        // =====================================================================

        private bool ShowImageExportDialog()
        {
            ImageExportOptions options = imageExportOptions;
            bool accepted = false;

            Window window = new Window
            {
                Title = "Save Image",
                Width = 390,
                SizeToContent = SizeToContent.Height,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Brushes.Black,
                ResizeMode = ResizeMode.NoResize
            };

            StackPanel panel = new StackPanel { Margin = new Thickness(14) };

            CheckBox transparent = new CheckBox
            {
                Content = "Transparent background",
                IsChecked = options.Transparent,
                Foreground = Brushes.White,
                Margin = new Thickness(0, 0, 0, 10)
            };
            panel.Children.Add(transparent);

            panel.Children.Add(new TextBlock { Text = "Resolution", Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 2) });
            ComboBox scaleBox = new ComboBox
            {
                ItemsSource = new[] { "1x (on-screen size)", "2x (sharp)", "3x", "4x (very large)" },
                SelectedIndex = Math.Max(0, Math.Min(3, (int)Math.Round(options.Scale) - 1)),
                Background = Brushes.White,
                Foreground = Brushes.Black,
                Margin = new Thickness(0, 0, 0, 10)
            };
            panel.Children.Add(scaleBox);

            panel.Children.Add(new TextBlock { Text = "Margin around the map (pixels)", Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 2) });
            TextBox padBox = new TextBox { Text = options.Padding.ToString(), Margin = new Thickness(0, 0, 0, 10) };
            panel.Children.Add(padBox);

            CheckBox lines = new CheckBox { Content = "Include connection lines", IsChecked = options.Lines, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 4) };
            CheckBox nodes = new CheckBox { Content = "Include nodes", IsChecked = options.Nodes, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 10) };
            panel.Children.Add(lines);
            panel.Children.Add(nodes);

            TextBlock sizeLabel = new TextBlock { Foreground = Brushes.Gray, Margin = new Thickness(0, 0, 0, 10) };
            panel.Children.Add(sizeLabel);

            Action updateSize = () =>
            {
                double pad;
                if (!double.TryParse(padBox.Text, out pad) || pad < 0)
                    pad = 0;

                Rect bounds = GetMapBounds(pad);
                double scale = Math.Min(scaleBox.SelectedIndex + 1, 16000.0 / Math.Max(bounds.Width, bounds.Height));
                sizeLabel.Text = string.Format("Output size: {0} x {1} px",
                    (int)Math.Ceiling(bounds.Width * scale),
                    (int)Math.Ceiling(bounds.Height * scale));
            };
            scaleBox.SelectionChanged += (s, e) => updateSize();
            padBox.TextChanged += (s, e) => updateSize();
            updateSize();

            StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button save = new Button { Content = "Choose File...", Width = 110, Margin = new Thickness(0, 0, 6, 0) };
            Button cancel = new Button { Content = "Cancel", Width = 80 };

            save.Click += (s, e) =>
            {
                double pad;
                if (!double.TryParse(padBox.Text, out pad) || pad < 0)
                {
                    MessageBox.Show(window, "The margin must be a number of pixels (0 or more).", "Save Image", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (lines.IsChecked != true && nodes.IsChecked != true)
                {
                    MessageBox.Show(window, "Include at least the lines or the nodes.", "Save Image", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                options.Transparent = transparent.IsChecked == true;
                options.Scale = scaleBox.SelectedIndex + 1;
                options.Padding = pad;
                options.Lines = lines.IsChecked == true;
                options.Nodes = nodes.IsChecked == true;
                accepted = true;
                window.Close();
            };
            cancel.Click += (s, e) => window.Close();

            buttons.Children.Add(save);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);

            window.Content = panel;
            window.ShowDialog();
            return accepted;
        }

        private void SaveImageBtn_Click(object sender, RoutedEventArgs e)
        {
            if (currentNodes == null || currentNodes.Count == 0)
            {
                MessageBox.Show("There is no map to save yet.", "Save Image", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!ShowImageExportDialog())
                return;

            SaveFileDialog dialog = new SaveFileDialog
            {
                Filter = "PNG Image (*.png)|*.png",
                DefaultExt = ".png"
            };

            if (dialog.ShowDialog(this) != true)
                return;

            try
            {
                // Rebuild the map on its own canvas, exactly the size of the map, and render that.
                Rect bounds = GetMapBounds(imageExportOptions.Padding);
                Vector offset = new Vector(-bounds.X, -bounds.Y);

                double scale = Math.Min(imageExportOptions.Scale, 16000.0 / Math.Max(bounds.Width, bounds.Height));
                int pixelWidth = Math.Max(1, (int)Math.Ceiling(bounds.Width * scale));
                int pixelHeight = Math.Max(1, (int)Math.Ceiling(bounds.Height * scale));

                Canvas exportCanvas = new Canvas
                {
                    Width = pixelWidth / scale,
                    Height = pixelHeight / scale,
                    Background = imageExportOptions.Transparent
                        ? Brushes.Transparent
                        : GetBrush(advancedSettings.BackgroundColor)
                };

                if (imageExportOptions.Lines)
                    foreach (MapNode node in currentNodes)
                        foreach (MapNode child in node.Children)
                            DrawConnection(node, child, exportCanvas, offset);

                if (imageExportOptions.Nodes)
                    foreach (MapNode node in currentNodes)
                        AddNodeButton(node, exportCanvas, offset, true);

                Size size = new Size(exportCanvas.Width, exportCanvas.Height);
                exportCanvas.Measure(size);
                exportCanvas.Arrange(new Rect(size));
                exportCanvas.UpdateLayout();

                RenderTargetBitmap bitmap = new RenderTargetBitmap(
                    pixelWidth, pixelHeight, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                bitmap.Render(exportCanvas);

                PngBitmapEncoder encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (FileStream stream = File.Create(dialog.FileName))
                    encoder.Save(stream);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not save the image:\n" + ex.Message, "Save Image", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}