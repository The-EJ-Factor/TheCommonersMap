using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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

    public partial class MainWindow
    {
        private const int SaveVersion = 2;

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

            tabs.Items.Add(generalTab);
            tabs.Items.Add(nodeTab);
            tabs.Items.Add(eventsTab);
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
            bool landmark = IsLandmark(node);
            bool customOutline = landmark && node.Style != null && !string.IsNullOrWhiteSpace(node.Style.OutlineColor);

            if (node.Loose && !forExport && !customOutline)
                return Brushes.Orchid;

            if (landmark)
                return customOutline
                    ? GetBrush(node.Style.OutlineColor)
                    : (node.Type == NodeType.Start ? Brushes.Cyan : Brushes.Red);

            return GetBrush(advancedSettings.NodeOutlineColor);
        }

        private double GetNodeOutlineThickness(MapNode node, bool forExport = false)
        {
            return node.Loose && !forExport ? 2 : 1;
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

            MenuItem randomEventItem = new MenuItem { Header = "Random Event" };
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
            btn.Foreground = GetNodeBrush(node);

            if (!forExport)
            {
                btn.Click += NodeButton_Click;
                btn.ContextMenu = BuildNodeContextMenu(node);
                node.ButtonControl = btn;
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