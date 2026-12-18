using Microsoft.Win32;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Data;

namespace TheCommonersMap
{
    public partial class MainWindow : Window
    {
        private List<MapNode> currentNodes = new List<MapNode>();

        private MapNode pendingAddConnectionNode;
        private MapNode pendingRemoveConnectionNode;
        enum NodeType { Start, Battle, MiniBoss, Chest, Shop, Anvil, Scientist, Campfire, RandomEvent, End }
        Dictionary<NodeType, string> customNodeNames = new Dictionary<NodeType, string>();

        private List<CustomNodeTypeDefinition> customNodeTypes = new List<CustomNodeTypeDefinition>();
        private Dictionary<string, Slider> customWeightSliders = new Dictionary<string, Slider>();
        private AdvancedSettings advancedSettings = new AdvancedSettings();
        private bool isPanning;
        private Point lastPanPoint;
        private const double CameraMargin = 1000;

        // Currently open .cmap file (null = unsaved map). Ctrl+S saves here.
        private string currentFilePath;

        // Node-type images: raw file bytes by id (saved at the bottom of the .cmap) and decoded cache.
        private Dictionary<string, byte[]> imageStore = new Dictionary<string, byte[]>();
        private Dictionary<string, BitmapImage> imageCache = new Dictionary<string, BitmapImage>();

        public class CustomNodeTypeDefinition
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public string Color { get; set; }
            public int Weight { get; set; }
            public double RandomEventWeight { get; set; }

            // Optional image shown instead of text. ImageMode is "Fit" or "Crop".
            public string ImageId { get; set; }
            public string ImageName { get; set; }
            public string ImageMode { get; set; } = "Fit";
        }

        public class AdvancedSettings
        {
            public double DepthMinimum { get; set; } = 2;
            public double DepthMaximum { get; set; } = 20;
            public double WidthMaximum { get; set; } = 9;
            public double BranchMaximum { get; set; } = 4;
            public double WeightMaximum { get; set; } = 10;
            public string BackgroundColor { get; set; } = "Black";
            public string NodeBackgroundColor { get; set; } = "Transparent";
            public string NodeOutlineColor { get; set; } = "Gray";
            public string ConnectionColor { get; set; } = "White";
            public string ConnectionLineStyle { get; set; } = "Dashed";
            public double ConnectionThickness { get; set; } = 2;
            public double ConnectionDashLength { get; set; } = 4;
            public double ConnectionDashGap { get; set; } = 4;
            public string ConnectionTarget { get; set; } = "Edges";
            public double HorizontalSpacing { get; set; } = 160;
            public string NodeShape { get; set; } = "Box";
            public double CircleDiameter { get; set; } = 72;
            public double NormalNodeWidth { get; set; } = 120;
            public double NormalNodeHeight { get; set; } = 36;
            public double StartNodeWidth { get; set; } = 140;
            public double StartNodeHeight { get; set; } = 36;
            public double EndNodeWidth { get; set; } = 160;
            public double EndNodeHeight { get; set; } = 36;
            public double LevelSpacing { get; set; } = 140;
            public bool StartAtBottom { get; set; }
        }

        private class GeneratedNodeType
        {
            public NodeType BuiltInType { get; set; }
            public string CustomTypeId { get; set; }
            public int Weight { get; set; }
        }

        class MapNode
        {
            public NodeType Type;
            public string CustomTypeId;
            public string Name;
            public Point Position;
            public List<MapNode> Children = new List<MapNode>();
            public MapNode Parent;
            public int ParentCount;
            public Button ButtonControl;
            public int Level;
            public string Note { get; set; }

            public bool RandomEventResolved;
            public bool RandomEventRevealed;
            public NodeType RandomEventResolvedType;
            public string RandomEventResolvedCustomTypeId;
            public string RandomEventScenario;

        }


        readonly Dictionary<NodeType, Brush> TypeColors = new Dictionary<NodeType, Brush>()
        {
            { NodeType.Start, Brushes.Cyan },
            { NodeType.Battle, Brushes.LightBlue },
            { NodeType.MiniBoss, Brushes.Orange },
            { NodeType.Chest, Brushes.Gold },
            { NodeType.Shop, Brushes.LightGreen },
            { NodeType.Anvil, Brushes.Violet },
            { NodeType.Scientist, Brushes.Green },
            { NodeType.Campfire, Brushes.LightSalmon },
            { NodeType.RandomEvent, Brushes.White },
            { NodeType.End, Brushes.Red }
        };

        Random rng = new Random();
        int seed = Environment.TickCount;


        double randomEventSpecialWeight = 1.0;
        double randomEventNodeWeight = 1.0;

        double randomEventBattleWeight = 1.0;
        double randomEventMiniBossWeight = 1.0;
        double randomEventChestWeight = 1.0;
        double randomEventShopWeight = 1.0;
        double randomEventAnvilWeight = 1.0;
        double randomEventScientistWeight = 1.0;
        double randomEventCampfireWeight = 1.0;
        // editable scenario list for Random Event (extend in code)
        class RandomEventScenario
        {
            public string Text;
            public double Weight;

            public RandomEventScenario(string text, double weight)
            {
                Text = text;
                Weight = weight;
            }

            public override string ToString()
            {
                return Text + "   (Weight: " + Weight + ")";
            }
        }

        List<RandomEventScenario> randomEventScenarios = new List<RandomEventScenario>()
        {
            new RandomEventScenario("You find a lost traveler who offers a useful item.", 1.0),
            new RandomEventScenario("A trap! Avoid or take damage.", 1.0),
            new RandomEventScenario("An NPC asks for help — choose reward.", 1.0)
        };

        //private void EditRandomEvents()
        //{
        //    Window window = new Window
        //    {
        //        Title = "Random Events",
        //        Width = 650,
        //        Height = 450,
        //        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        //        Owner = this,
        //        Background = Brushes.Black
        //    };

        //    Grid grid = new Grid
        //    {
        //        Margin = new Thickness(10)
        //    };

        //    grid.ColumnDefinitions.Add(new ColumnDefinition
        //    {
        //        Width = new GridLength(2, GridUnitType.Star)
        //    });

        //    grid.ColumnDefinitions.Add(new ColumnDefinition
        //    {
        //        Width = new GridLength(3, GridUnitType.Star)
        //    });

        //    grid.RowDefinitions.Add(new RowDefinition());
        //    grid.RowDefinitions.Add(new RowDefinition
        //    {
        //        Height = GridLength.Auto
        //    });

        //    ListBox listBox = new ListBox
        //    {
        //        Background = Brushes.Black,
        //        Foreground = Brushes.White,
        //        BorderBrush = Brushes.Gray
        //    };

        //    foreach (string scenario in randomEventScenarios)
        //    {
        //        listBox.Items.Add(scenario);
        //    }

        //    Grid.SetColumn(listBox, 0);
        //    Grid.SetRow(listBox, 0);
        //    grid.Children.Add(listBox);

        //    TextBox editor = new TextBox
        //    {
        //        AcceptsReturn = true,
        //        TextWrapping = TextWrapping.Wrap,
        //        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        //        Background = Brushes.Black,
        //        Foreground = Brushes.White,
        //        BorderBrush = Brushes.Gray,
        //        Margin = new Thickness(10, 0, 0, 0)
        //    };

        //    Grid.SetColumn(editor, 1);
        //    Grid.SetRow(editor, 0);
        //    grid.Children.Add(editor);

        //    listBox.SelectionChanged += (s, e) =>
        //    {
        //        if (listBox.SelectedIndex >= 0)
        //            editor.Text = listBox.SelectedItem.ToString();
        //    };

        //    StackPanel buttons = new StackPanel
        //    {
        //        Orientation = Orientation.Horizontal,
        //        Margin = new Thickness(0, 10, 0, 0)
        //    };

        //    Button addButton = new Button
        //    {
        //        Content = "Add",
        //        Width = 80,
        //        Margin = new Thickness(0, 0, 6, 0)
        //    };

        //    Button updateButton = new Button
        //    {
        //        Content = "Update",
        //        Width = 80,
        //        Margin = new Thickness(0, 0, 6, 0)
        //    };

        //    Button removeButton = new Button
        //    {
        //        Content = "Remove",
        //        Width = 80,
        //        Margin = new Thickness(0, 0, 6, 0)
        //    };

        //    Button closeButton = new Button
        //    {
        //        Content = "Close",
        //        Width = 80,
        //        Margin = new Thickness(20, 0, 0, 0)
        //    };

        //    addButton.Click += (s, e) =>
        //    {
        //        if (string.IsNullOrWhiteSpace(editor.Text))
        //            return;

        //        listBox.Items.Add(editor.Text.Trim());
        //        listBox.SelectedIndex = listBox.Items.Count - 1;
        //        editor.Clear();
        //    };

        //    updateButton.Click += (s, e) =>
        //    {
        //        if (listBox.SelectedIndex < 0)
        //            return;

        //        if (string.IsNullOrWhiteSpace(editor.Text))
        //            return;

        //        int index = listBox.SelectedIndex;
        //        listBox.Items[index] = editor.Text.Trim();
        //        listBox.SelectedIndex = index;
        //    };

        //    removeButton.Click += (s, e) =>
        //    {
        //        if (listBox.SelectedIndex < 0)
        //            return;

        //        int index = listBox.SelectedIndex;
        //        listBox.Items.RemoveAt(index);

        //        if (listBox.Items.Count > 0)
        //            listBox.SelectedIndex = Math.Min(index, listBox.Items.Count - 1);
        //        else
        //            editor.Clear();
        //    };

        //    closeButton.Click += (s, e) =>
        //    {
        //        randomEventScenarios.Clear();

        //        foreach (object item in listBox.Items)
        //        {
        //            randomEventScenarios.Add(item.ToString());
        //        }

        //        window.Close();
        //    };

        //    buttons.Children.Add(addButton);
        //    buttons.Children.Add(updateButton);
        //    buttons.Children.Add(removeButton);
        //    buttons.Children.Add(closeButton);

        //    Grid.SetColumnSpan(buttons, 2);
        //    Grid.SetRow(buttons, 1);
        //    grid.Children.Add(buttons);

        //    window.Content = grid;

        //    window.ShowDialog();
        //}
        private void EditRandomEvents()
        {
            Window window = new Window
            {
                Title = "Random Events",
                Width = 800,
                Height = 600,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = Brushes.Black,
                Foreground = Brushes.White
            };

            Grid grid = new Grid
            {
                Margin = new Thickness(10)
            };

            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = GridLength.Auto
            });

            TabControl tabs = new TabControl();
            tabs.Background = Brushes.Black;
            tabs.Foreground = Brushes.White;

            // ------------------------------------------------------------
            // TAB 1: GENERAL WEIGHTS
            // ------------------------------------------------------------

            TabItem generalTab = new TabItem
            {
                Header = "Event Odds"
            };

            StackPanel generalPanel = new StackPanel
            {
                Margin = new Thickness(10)
            };

            generalPanel.Children.Add(new TextBlock
            {
                Text = "What happens when a Random Event is revealed?",
                Foreground = Brushes.White,
                FontSize = 16,
                Margin = new Thickness(0, 0, 0, 12)
            });

            TextBox specialWeightBox = CreateWeightBox(
                randomEventSpecialWeight);

            TextBox nodeWeightBox = CreateWeightBox(
                randomEventNodeWeight);

            generalPanel.Children.Add(
                CreateWeightRow(
                    "Special Event",
                    specialWeightBox));

            generalPanel.Children.Add(
                CreateWeightRow(
                    "Resolve into Node",
                    nodeWeightBox));

            generalPanel.Children.Add(new TextBlock
            {
                Text =
                    "These are relative weights. For example, 3 vs 1 means\n" +
                    "Special Events are three times as likely as Node resolutions.",
                Foreground = Brushes.Gray,
                Margin = new Thickness(0, 12, 0, 0)
            });

            generalTab.Content = generalPanel;

            // ------------------------------------------------------------
            // TAB 2: NODE RESOLUTION
            // ------------------------------------------------------------

            TabItem nodeTab = new TabItem
            {
                Header = "Node Resolution"
            };

            StackPanel nodePanel = new StackPanel
            {
                Margin = new Thickness(10)
            };

            nodePanel.Children.Add(new TextBlock
            {
                Text = "Weights used when a Random Event resolves into a node",
                Foreground = Brushes.White,
                FontSize = 16,
                Margin = new Thickness(0, 0, 0, 12)
            });

            Dictionary<string, TextBox> customNodeWeightBoxes =
                new Dictionary<string, TextBox>();

            foreach (CustomNodeTypeDefinition customType in customNodeTypes)
            {
                AddRandomNodeWeightRow(
                    nodePanel,
                    customNodeWeightBoxes,
                    customType.Id,
                    customType.Name,
                    customType.RandomEventWeight);
            }

            nodePanel.Children.Add(new TextBlock
            {
                Text =
                    "These weights are independent from the normal map weights.",
                Foreground = Brushes.Gray,
                Margin = new Thickness(0, 12, 0, 0)
            });

            nodeTab.Content = nodePanel;

            // ------------------------------------------------------------
            // TAB 3: SPECIAL EVENTS
            // ------------------------------------------------------------

            TabItem eventsTab = new TabItem
            {
                Header = "Special Events"
            };

            Grid eventsGrid = new Grid
            {
                Margin = new Thickness(10)
            };

            eventsGrid.ColumnDefinitions.Add(
                new ColumnDefinition
                {
                    Width = new GridLength(2, GridUnitType.Star)
                });

            eventsGrid.ColumnDefinitions.Add(
                new ColumnDefinition
                {
                    Width = new GridLength(3, GridUnitType.Star)
                });

            eventsGrid.RowDefinitions.Add(
                new RowDefinition());

            eventsGrid.RowDefinitions.Add(
                new RowDefinition
                {
                    Height = GridLength.Auto
                });

            ListBox listBox = new ListBox
            {
                Background = Brushes.Black,
                Foreground = Brushes.White,
                BorderBrush = Brushes.Gray,
                FontSize = 14
            };

            listBox.ItemContainerStyle = new Style(typeof(ListBoxItem));
            listBox.ItemContainerStyle.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            listBox.ItemContainerStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Black));
            Trigger selectedTrigger = new Trigger
            {
                Property = ListBoxItem.IsSelectedProperty,
                Value = true
            };
            selectedTrigger.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.Black));
            selectedTrigger.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.LightGray));
            listBox.ItemContainerStyle.Triggers.Add(selectedTrigger);

            listBox.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            listBox.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);

            DataTemplate eventTemplate = new DataTemplate();
            FrameworkElementFactory eventRow = new FrameworkElementFactory(typeof(StackPanel));
            eventRow.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

            FrameworkElementFactory weightPreview = new FrameworkElementFactory(typeof(TextBlock));
            weightPreview.SetValue(TextBlock.ForegroundProperty, Brushes.White);
            weightPreview.SetValue(TextBlock.WidthProperty, 55.0);
            weightPreview.SetBinding(TextBlock.TextProperty, new Binding("Weight")
            {
                StringFormat = "{0:0} | "
            });
            eventRow.AppendChild(weightPreview);

            FrameworkElementFactory textPreview = new FrameworkElementFactory(typeof(TextBlock));
            textPreview.SetValue(TextBlock.ForegroundProperty, Brushes.White);
            textPreview.SetValue(TextBlock.WidthProperty, 260.0);
            textPreview.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            textPreview.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
            textPreview.SetBinding(TextBlock.TextProperty, new Binding("Text"));
            eventRow.AppendChild(textPreview);

            eventTemplate.VisualTree = eventRow;
            listBox.ItemTemplate = eventTemplate;

            foreach (RandomEventScenario scenario in randomEventScenarios)
            {
                listBox.Items.Add(scenario);
            }

            Grid.SetColumn(listBox, 0);
            Grid.SetRow(listBox, 0);
            eventsGrid.Children.Add(listBox);

            Grid editorGrid = new Grid
            {
                Margin = new Thickness(10, 0, 0, 0)
            };

            editorGrid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1, GridUnitType.Star)
            });
            editorGrid.RowDefinitions.Add(new RowDefinition
            {
                Height = GridLength.Auto
            });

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

            StackPanel weightPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 8, 0, 8)
            };

            weightPanel.Children.Add(new TextBlock
            {
                Text = "Weight:",
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });

            TextBox eventWeightBox = CreateWeightBox(1.0);
            eventWeightBox.Width = 100;

            weightPanel.Children.Add(eventWeightBox);

            Grid.SetRow(weightPanel, 1);
            editorGrid.Children.Add(weightPanel);

            Grid.SetRow(editorGrid, 0);
            Grid.SetColumn(editorGrid, 1);
            eventsGrid.Children.Add(editorGrid);

            listBox.SelectionChanged += (s, e) =>
            {
                RandomEventScenario selected =
                    listBox.SelectedItem as RandomEventScenario;

                if (selected == null)
                    return;

                editor.Text = selected.Text;
                eventWeightBox.Text = selected.Weight.ToString();
            };

            StackPanel eventButtons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 10, 0, 0)
            };

            Button addButton = new Button
            {
                Content = "Add",
                Width = 80,
                Margin = new Thickness(0, 0, 6, 0)
            };

            Button updateButton = new Button
            {
                Content = "Update",
                Width = 80,
                Margin = new Thickness(0, 0, 6, 0)
            };

            Button removeButton = new Button
            {
                Content = "Remove",
                Width = 80,
                Margin = new Thickness(0, 0, 6, 0)
            };

            addButton.Click += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(editor.Text))
                    return;

                double weight;

                if (!double.TryParse(
                    eventWeightBox.Text,
                    out weight))
                {
                    MessageBox.Show(
                        "Weight must be a number.",
                        "Invalid Weight",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                if (weight < 0)
                {
                    MessageBox.Show(
                        "Weight cannot be negative.",
                        "Invalid Weight",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                RandomEventScenario scenario =
                    new RandomEventScenario(
                        editor.Text.Trim(),
                        weight);

                listBox.Items.Add(scenario);
                listBox.SelectedItem = scenario;

                editor.Clear();
                eventWeightBox.Text = "1";
            };

            updateButton.Click += (s, e) =>
            {
                RandomEventScenario selected =
                    listBox.SelectedItem as RandomEventScenario;

                if (selected == null)
                    return;

                if (string.IsNullOrWhiteSpace(editor.Text))
                    return;

                double weight;

                if (!double.TryParse(
                    eventWeightBox.Text,
                    out weight))
                {
                    MessageBox.Show(
                        "Weight must be a number.",
                        "Invalid Weight",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                if (weight < 0)
                {
                    MessageBox.Show(
                        "Weight cannot be negative.",
                        "Invalid Weight",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                selected.Text = editor.Text.Trim();
                selected.Weight = weight;

                listBox.Items.Refresh();
            };

            removeButton.Click += (s, e) =>
            {
                if (listBox.SelectedIndex < 0)
                    return;

                listBox.Items.RemoveAt(
                    listBox.SelectedIndex);

                editor.Clear();
                eventWeightBox.Text = "1";
            };

            eventButtons.Children.Add(addButton);
            eventButtons.Children.Add(updateButton);
            eventButtons.Children.Add(removeButton);

            Grid.SetRow(eventButtons, 1);
            Grid.SetColumnSpan(eventButtons, 2);
            eventsGrid.Children.Add(eventButtons);

            eventsTab.Content = eventsGrid;

            tabs.Items.Add(generalTab);
            tabs.Items.Add(nodeTab);
            tabs.Items.Add(eventsTab);

            Grid.SetRow(tabs, 0);
            grid.Children.Add(tabs);

            // ------------------------------------------------------------
            // SAVE / CANCEL
            // ------------------------------------------------------------

            StackPanel bottomButtons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 0)
            };

            Button saveButton = new Button
            {
                Content = "Save",
                Width = 80,
                Margin = new Thickness(0, 0, 6, 0)
            };

            Button cancelButton = new Button
            {
                Content = "Cancel",
                Width = 80
            };

            saveButton.Click += (s, e) =>
            {
                double value;

                if (!double.TryParse(
                    specialWeightBox.Text,
                    out value) || value < 0)
                {
                    MessageBox.Show(
                        "Special Event weight must be a non-negative number.");

                    return;
                }

                randomEventSpecialWeight = value;

                if (!double.TryParse(
                    nodeWeightBox.Text,
                    out value) || value < 0)
                {
                    MessageBox.Show(
                        "Node Resolution weight must be a non-negative number.");

                    return;
                }

                randomEventNodeWeight = value;

                foreach (CustomNodeTypeDefinition customType in customNodeTypes)
                {
                    TextBox box;
                    if (customNodeWeightBoxes.TryGetValue(customType.Id, out box))
                        customType.RandomEventWeight = GetNodeWeight(box);
                }

                randomEventScenarios.Clear();

                foreach (object item in listBox.Items)
                {
                    RandomEventScenario scenario =
                        item as RandomEventScenario;

                    if (scenario != null)
                        randomEventScenarios.Add(scenario);
                }

                window.Close();
            };

            cancelButton.Click += (s, e) =>
            {
                window.Close();
            };

            bottomButtons.Children.Add(saveButton);
            bottomButtons.Children.Add(cancelButton);

            Grid.SetRow(bottomButtons, 1);
            grid.Children.Add(bottomButtons);

            window.Content = grid;

            window.ShowDialog();
        }
        private TextBox CreateWeightBox(double value)
        {
            return new TextBox
            {
                Text = value.ToString(),
                Width = 100,
                Background = Brushes.Black,
                Foreground = Brushes.White,
                BorderBrush = Brushes.Gray
            };
        }
        private StackPanel CreateWeightRow(string name, TextBox weightBox)
        {
            StackPanel row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 4, 0, 4)
            };

            row.Children.Add(new TextBlock
            {
                Text = name,
                Foreground = Brushes.White,
                Width = 180,
                VerticalAlignment = VerticalAlignment.Center
            });

            row.Children.Add(weightBox);

            return row;
        }

        private void AddRandomNodeWeightRow(
        StackPanel panel,
        Dictionary<NodeType, TextBox> boxes,
        NodeType type,
        string name,
        double weight)
        {
            TextBox box = CreateWeightBox(weight);

            boxes[type] = box;

            panel.Children.Add(
                CreateWeightRow(name, box));
        }

        private double GetNodeWeight(
            Dictionary<NodeType, TextBox> boxes,
            NodeType type)
        {
            return GetNodeWeight(boxes[type]);
        }

        private double GetNodeWeight(TextBox box)
        {
            double value;

            if (!double.TryParse(box.Text, out value))
            {
                MessageBox.Show(
                    "All node weights must be numbers.",
                    "Invalid Weight",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return 0;
            }

            return Math.Max(0, value);
        }

        private void AddRandomNodeWeightRow(
            StackPanel panel,
            Dictionary<string, TextBox> boxes,
            string id,
            string name,
            double weight)
        {
            TextBox box = CreateWeightBox(weight);
            boxes[id] = box;
            panel.Children.Add(CreateWeightRow(name, box));
        }
        public MainWindow()
        {
            InitializeComponent();
            EnsureDefaultNodeTypes();
            ApplyAdvancedSettingsToControls();
            DepthLabel.Text = DepthSlider.Value.ToString();
            MaxBranchLabel.Text = MaxBranchSlider.Value.ToString();
            Loaded += (s, e) => UpdateWeightLabels();
            DepthSlider.ValueChanged += (s, e) => DepthLabel.Text = DepthSlider.Value.ToString();
            MaxBranchSlider.ValueChanged += (s, e) => MaxBranchLabel.Text = MaxBranchSlider.Value.ToString();

            Loaded += (s, e) =>
            {
                RandomizeSeedBtn_Click(null, null);
                RefreshCustomWeightControls();
                GenerateMap();
            };
        }

        private void ApplyAdvancedSettingsToControls()
        {
            DepthSlider.Minimum = advancedSettings.DepthMinimum;
            DepthSlider.Maximum = advancedSettings.DepthMaximum;
            MaxNodesPerLevelSlider.Maximum = advancedSettings.WidthMaximum;
            MaxBranchSlider.Maximum = advancedSettings.BranchMaximum;
            WeightRandomEvent.Maximum = advancedSettings.WeightMaximum;

            DepthSlider.Value = Math.Max(DepthSlider.Minimum, Math.Min(DepthSlider.Maximum, DepthSlider.Value));
            MaxNodesPerLevelSlider.Value = Math.Max(MaxNodesPerLevelSlider.Minimum, Math.Min(MaxNodesPerLevelSlider.Maximum, MaxNodesPerLevelSlider.Value));
            MaxBranchSlider.Value = Math.Max(MaxBranchSlider.Minimum, Math.Min(MaxBranchSlider.Maximum, MaxBranchSlider.Value));
            WeightRandomEvent.Value = Math.Max(WeightRandomEvent.Minimum, Math.Min(WeightRandomEvent.Maximum, WeightRandomEvent.Value));

            MapCanvas.Background = GetBrush(advancedSettings.BackgroundColor);
        }

        private void EnsureDefaultNodeTypes()
        {
            if (customNodeTypes.Count > 0)
                return;

            customNodeTypes.Add(new CustomNodeTypeDefinition { Id = "battle", Name = "Battle", Color = "LightBlue", Weight = 6, RandomEventWeight = 1 });
            customNodeTypes.Add(new CustomNodeTypeDefinition { Id = "mini-boss", Name = "Mini Boss", Color = "Orange", Weight = 1, RandomEventWeight = 1 });
            customNodeTypes.Add(new CustomNodeTypeDefinition { Id = "chest", Name = "Chest", Color = "Gold", Weight = 3, RandomEventWeight = 1 });
            customNodeTypes.Add(new CustomNodeTypeDefinition { Id = "shop", Name = "Shop", Color = "LightGreen", Weight = 2, RandomEventWeight = 1 });
            customNodeTypes.Add(new CustomNodeTypeDefinition { Id = "campfire", Name = "Campfire", Color = "LightSalmon", Weight = 2, RandomEventWeight = 1 });
        }

        private void RefreshCustomWeightControls()
        {
            if (CustomWeightPanel == null)
                return;

            CustomWeightPanel.Children.Clear();
            customWeightSliders.Clear();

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
                    Foreground = GetBrush(definition.Color),
                    Width = 110
                });

                Slider slider = new Slider
                {
                    Minimum = 0,
                    Maximum = advancedSettings.WeightMaximum,
                    Value = Math.Max(0, Math.Min(advancedSettings.WeightMaximum, definition.Weight)),
                    Width = 90,
                    Tag = definition
                };

                TextBlock label = new TextBlock
                {
                    Text = ((int)slider.Value).ToString(),
                    Foreground = Brushes.White,
                    Width = 30
                };

                slider.ValueChanged += (s, e) =>
                {
                    definition.Weight = (int)e.NewValue;
                    label.Text = definition.Weight.ToString();
                };

                customWeightSliders[definition.Id] = slider;
                row.Children.Add(slider);
                row.Children.Add(label);
                CustomWeightPanel.Children.Add(row);
            }
        }

        private Brush GetBrush(string color)
        {
            try
            {
                return new BrushConverter().ConvertFromString(color ?? "White") as Brush ?? Brushes.White;
            }
            catch
            {
                return Brushes.White;
            }
        }

        private void WeightSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateWeightLabels();
        }

        void UpdateWeightLabels()
        {
            var pairs = new (Slider slider, TextBlock label)[]
            {
        (WeightRandomEvent, WeightRandomEventLabel)
            };

            foreach (var (slider, label) in pairs)
            {
                if (slider == null || label == null) continue;
                label.Text = ((int)slider.Value).ToString();
            }
        }


        private void RandomizeSeedBtn_Click(object sender, RoutedEventArgs e)
        {
            seed = Environment.TickCount ^ (int)DateTime.Now.Ticks;
            SeedBox.Text = seed.ToString();
        }

        private void GenerateBtn_Click(object sender, RoutedEventArgs e)
        {
            if (SeedBox.Text.Trim().ToLower() == "random")
            {
                seed = Environment.TickCount ^ (int)DateTime.Now.Ticks;
            }
            else
            {
                if (!int.TryParse(SeedBox.Text, out seed))
                {
                    // hash the string deterministically
                    seed = SeedBox.Text.Aggregate(0, (acc, ch) => acc * 31 + ch);
                }
            }
            rng = new Random(seed);
            GenerateMap();

            // A freshly generated map is a new document: Ctrl+S should ask where to save it
            // instead of silently overwriting the file that was open before.
            currentFilePath = null;
            UpdateWindowTitle();
        }

        private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            ApplyZoom();
        }

        private void ApplyZoom()
        {
            if (MapCanvas == null) return; // Prevent crash
            double s = ZoomSlider.Value;
            MapCanvas.LayoutTransform = new ScaleTransform(s, s);
        }

        private void Sidebar_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (WeightScrollViewer == null || SidebarControls == null)
                return;

            double availableHeight = e.NewSize.Height - SidebarControls.ActualHeight - 8;
            WeightScrollViewer.MaxHeight = Math.Max(0, availableHeight);
        }

        private void MainScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!Keyboard.IsKeyDown(Key.LeftCtrl) && !Keyboard.IsKeyDown(Key.RightCtrl))
                return;

            ZoomSlider.Value = Math.Max(
                ZoomSlider.Minimum,
                Math.Min(ZoomSlider.Maximum, ZoomSlider.Value + (e.Delta > 0 ? 0.1 : -0.1)));
            e.Handled = true;
        }

        private void MainScroll_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            DependencyObject source = e.OriginalSource as DependencyObject;
            while (source != null)
            {
                if (source is Button)
                    return;
                source = VisualTreeHelper.GetParent(source);
            }

            isPanning = true;
            lastPanPoint = e.GetPosition(MainScroll);
            MainScroll.CaptureMouse();
            MainScroll.Cursor = System.Windows.Input.Cursors.Hand;
            e.Handled = true;
        }

        private void MainScroll_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!isPanning)
                return;

            Point currentPoint = e.GetPosition(MainScroll);
            Vector delta = currentPoint - lastPanPoint;
            MainScroll.ScrollToHorizontalOffset(MainScroll.HorizontalOffset - delta.X);
            MainScroll.ScrollToVerticalOffset(MainScroll.VerticalOffset - delta.Y);
            lastPanPoint = currentPoint;
            e.Handled = true;
        }

        private void MainScroll_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!isPanning)
                return;

            isPanning = false;
            MainScroll.ReleaseMouseCapture();
            MainScroll.Cursor = System.Windows.Input.Cursors.Arrow;
            e.Handled = true;
        }

        private void GenerateMap()
        {
            // clear canvas
            MapCanvas.Children.Clear();

            // setup RNG from seed box

            int maxNodesPerLevel = (int)MaxNodesPerLevelSlider.Value;


            if (SeedBox.Text.Trim().ToLower() == "random")
            {
                seed = Environment.TickCount ^ (int)DateTime.Now.Ticks;
            }
            else
            {
                if (!int.TryParse(SeedBox.Text, out seed))
                {
                    seed = SeedBox.Text.Aggregate(0, (acc, ch) => acc * 31 + ch);
                }
            }
            rng = new Random(seed);

            int depth = (int)DepthSlider.Value;
            int maxBranches = (int)MaxBranchSlider.Value;

            // assemble weight table (ignore Start & End)
            var weights = new Dictionary<NodeType, int>
            {
                { NodeType.RandomEvent, (int)WeightRandomEvent.Value }
            };

            // Build level-by-level nodes (levels 0..depth-1), End at level depth
            var levels = new List<List<MapNode>>();
            for (int i = 0; i <= depth - 1; i++) levels.Add(new List<MapNode>());


            // create the real start node at level 0
            levels[0] = new List<MapNode>
            {
                new MapNode { Type = NodeType.Start, Level = 0 }
            };

            double linearity = LinearitySlider.Value; // 0 = chaotic, 1 = linear

            // --- LEVEL-BY-LEVEL NODES ---
            for (int lvl = 1; lvl <= depth - 1; lvl++)
            {
                var prevLevel = levels[lvl - 1];
                var thisLevelList = new List<MapNode>();

                // --- Compute min/max nodes for this level based on next layer ---
                int minNodes = (int)Math.Ceiling(prevLevel.Count / (double)maxBranches);
                int maxNodes = Math.Min(prevLevel.Count * maxBranches, maxNodesPerLevel);

                // Apply layer size constraints relative to the next layer (prevent boss overload)
                if (lvl == depth - 2) // third-to-last layer (above boss)
                {
                    minNodes = Math.Max(minNodes, prevLevel.Count); // ensure every parent can have at least 1 child
                }
                if (lvl == depth - 1) // layer directly above boss
                {
                    maxNodes = Math.Min(maxNodes, maxBranches); // boss cannot have more than maxBranches parents
                }

                // Safety check
                minNodes = Math.Min(minNodes, maxNodes);

                // Pick actual node count
                int nextLevelCount = rng.Next(minNodes, maxNodes + 1);

                // Create nodes with weighted types
                for (int i = 0; i < nextLevelCount; i++)
                {
                    var node = new MapNode { Level = lvl };
                    GeneratedNodeType generatedType = PickGeneratedNodeType(weights);
                    node.Type = generatedType.BuiltInType;
                    node.CustomTypeId = generatedType.CustomTypeId;
                    thisLevelList.Add(node);
                }

                // Track child counts per parent and parent counts per child
                var childCountMap = prevLevel.ToDictionary(p => p, p => p.Children.Count);
                var parentCountMap = thisLevelList.ToDictionary(n => n, n => 0);
                int maxParentsPerNode = maxBranches;

                // --- Ensure every child has at least 1 parent ---
                foreach (var child in thisLevelList)
                {
                    var availableParents = prevLevel.Where(p => childCountMap[p] < maxBranches).ToList();
                    if (availableParents.Count == 0)
                        availableParents = prevLevel.ToList();

                    // Proximity bias based on linearity
                    var weightedParents = availableParents
                        .Select(p => new
                        {
                            Parent = p,
                            Distance = Math.Abs(prevLevel.IndexOf(p) - thisLevelList.IndexOf(child))
                        })
                        .OrderBy(x =>
                        {
                            double randomFactor = rng.NextDouble() * (1 - linearity); // randomness decreases as linearity increases
                            return (x.Distance * linearity) + randomFactor;
                        })
                        .Select(x => x.Parent)
                        .ToList();

                    var parent = weightedParents.First();
                    parent.Children.Add(child);
                    child.Parent = parent;
                    childCountMap[parent]++;
                    parentCountMap[child]++;
                }

                // --- Ensure every parent has at least 1 child ---
                foreach (var parent in prevLevel)
                {
                    while (childCountMap[parent] < 1)
                    {
                        var weightedChildren = thisLevelList
                            .Where(c => parentCountMap[c] < maxBranches)
                            .Select(c => new
                            {
                                Child = c,
                                Distance = Math.Abs(prevLevel.IndexOf(parent) - thisLevelList.IndexOf(c))
                            })
                            .OrderBy(x =>
                            {
                                double randomFactor = rng.NextDouble() * (1 - linearity);
                                return (x.Distance * linearity) + randomFactor;
                            })
                            .Select(x => x.Child)
                            .ToList();

                        if (weightedChildren.Count == 0)
                            break;

                        var child = weightedChildren.First();
                        if (!parent.Children.Contains(child))
                        {
                            parent.Children.Add(child);
                            child.Parent = child.Parent ?? parent;
                            childCountMap[parent]++;
                            parentCountMap[child]++;
                        }
                    }
                }



                levels[lvl] = thisLevelList;
            }

            // --- End ---
            var End = new MapNode { Level = depth, Type = NodeType.End };
            levels.Add(new List<MapNode> { End });

            // Track how many parents the boss has
            int bossParentCount = 0;

            foreach (var parent in levels[depth - 1])
            {
                if (parent.Children.Count < maxBranches && bossParentCount < maxBranches)
                {
                    parent.Children.Add(End);
                    if (End.Parent == null)
                        End.Parent = parent;
                    bossParentCount++;
                }
            }

            // Ensure the boss has at least 1 parent
            if (End.Parent == null && levels[depth - 1].Count > 0)
            {
                End.Parent = levels[depth - 1][0];
                levels[depth - 1][0].Children.Add(End);
            }



            // Add End as its own single level (we will use levelsCount = depth+1 for layout)
            var allLevels = new List<List<MapNode>>(levels);

            // layout: compute width per level and set canvas size
            double horizontalSpacing = advancedSettings.HorizontalSpacing;
            double verticalSpacing = advancedSettings.LevelSpacing;
            int widest = allLevels.Max(l => l.Count);
            double canvasWidth = Math.Max(800, widest * horizontalSpacing + 200);
            double canvasHeight = Math.Max(
                600,
                (allLevels.Count + 1) * verticalSpacing + 600);

            MapCanvas.Width = canvasWidth;
            MapCanvas.Height = canvasHeight;
            MapCanvas.Margin = new Thickness(CameraMargin);
            MapCanvas.Background = GetBrush(advancedSettings.BackgroundColor);

            // position nodes in each deapth centered horizontally
            for (int lvl = 0; lvl < allLevels.Count; lvl++)
            {
                var list = allLevels[lvl];
                double y = advancedSettings.StartAtBottom
                    ? canvasHeight - 60 - lvl * verticalSpacing
                    : 60 + lvl * verticalSpacing;
                int count = list.Count;
                for (int i = 0; i < count; i++)
                {
                    double x;
                    if (list[i].Type == NodeType.Start || list[i].Type == NodeType.End)
                        x = canvasWidth / 2;
                    else if (count == 1)
                        x = canvasWidth / 2;
                    else
                        x = (canvasWidth / (count + 1)) * (i + 1);
                    list[i].Position = new Point(x, y);
                }
            }

            // draw lines (parents -> children)
            var nodes = allLevels.SelectMany(l => l).ToList();

            // draw connections
            foreach (var node in nodes)
            {
                foreach (var child in node.Children)
                {
                    DrawConnection(node, child);
                }
            }

            // add buttons
            foreach (var node in nodes)
            {
                AddNodeButton(node);
            }
            currentNodes = nodes;
            MapCanvas.UpdateLayout();
            MainScroll.UpdateLayout();
            PositionCameraAtStart();
        }

        private void RelayoutCurrentMap()
        {
            if (currentNodes == null || currentNodes.Count == 0)
                return;
            ResizeCanvasForCurrentNodes();
            RefreshMap();
        }

        private void ResizeCanvasForCurrentNodes()
        {
            if (currentNodes == null || currentNodes.Count == 0)
                return;

            const double cameraSpace = 2000;
            double minX = currentNodes.Min(x => x.Position.X);
            double minY = currentNodes.Min(x => x.Position.Y);
            double maxX = currentNodes.Max(x => x.Position.X);
            double maxY = currentNodes.Max(x => x.Position.Y);

            double shiftX = minX < 60 ? 60 - minX : 0;
            double shiftY = minY < 60 ? 60 - minY : 0;
            if (shiftX != 0 || shiftY != 0)
            {
                foreach (MapNode node in currentNodes)
                    node.Position = new Point(node.Position.X + shiftX, node.Position.Y + shiftY);
                maxX += shiftX;
                maxY += shiftY;
            }

            MapCanvas.Width = Math.Max(800, maxX + cameraSpace);
            MapCanvas.Height = Math.Max(600, maxY + cameraSpace);
            MapCanvas.Margin = new Thickness(CameraMargin);
            MapCanvas.Background = GetBrush(advancedSettings.BackgroundColor);
        }

        private void PositionCameraAtStart()
        {
            MapNode start = currentNodes.FirstOrDefault(x => x.Type == NodeType.Start);
            if (start == null)
                return;

            MainScroll.UpdateLayout();
            double horizontalOffset = CameraMargin + start.Position.X - MainScroll.ViewportWidth / 2;
            double verticalOffset = advancedSettings.StartAtBottom
                ? CameraMargin + start.Position.Y - MainScroll.ViewportHeight + 100
                : CameraMargin + start.Position.Y - 100;

            MainScroll.ScrollToHorizontalOffset(Math.Max(0, horizontalOffset));
            MainScroll.ScrollToVerticalOffset(Math.Max(0, verticalOffset));
        }

        private void MirrorCurrentMapVertically()
        {
            if (currentNodes == null || currentNodes.Count == 0)
                return;

            double minY = currentNodes.Min(x => x.Position.Y);
            double maxY = currentNodes.Max(x => x.Position.Y);
            foreach (MapNode node in currentNodes)
                node.Position = new Point(node.Position.X, minY + maxY - node.Position.Y);
        }

        NodeType PickNodeTypeByWeight(Dictionary<NodeType, int> weights)
        {
            var pickList = new List<(NodeType type, int weight)>();
            foreach (var kv in weights)
            {
                if (kv.Value > 0) pickList.Add((kv.Key, kv.Value));
            }
            if (pickList.Count == 0) return NodeType.Battle;
            int total = pickList.Sum(p => p.weight);
            int r = rng.Next(total);
            int acc = 0;
            foreach (var p in pickList)
            {
                acc += p.weight;
                if (r < acc) return p.type;
            }
            return pickList[0].type;
        }

        private GeneratedNodeType PickGeneratedNodeType(Dictionary<NodeType, int> weights)
        {
            List<GeneratedNodeType> choices = weights
                .Where(x => x.Value > 0)
                .Select(x => new GeneratedNodeType
                {
                    BuiltInType = x.Key,
                    Weight = x.Value
                })
                .ToList();

            choices.AddRange(customNodeTypes
                .Where(x => x.Weight > 0)
                .Select(x => new GeneratedNodeType
                {
                    BuiltInType = NodeType.Battle,
                    CustomTypeId = x.Id,
                    Weight = x.Weight
                }));

            if (choices.Count == 0)
                return new GeneratedNodeType { BuiltInType = NodeType.Battle };

            int roll = rng.Next(choices.Sum(x => x.Weight));
            int accumulated = 0;

            foreach (GeneratedNodeType choice in choices)
            {
                accumulated += choice.Weight;
                if (roll < accumulated)
                    return choice;
            }

            return choices[choices.Count - 1];
        }

        private GeneratedNodeType PickRandomGeneratedNodeType(Dictionary<NodeType, double> weights)
        {
            List<GeneratedNodeType> choices = weights
                .Where(x => x.Value > 0)
                .Select(x => new GeneratedNodeType
                {
                    BuiltInType = x.Key,
                    Weight = Math.Max(1, (int)Math.Round(x.Value * 100))
                })
                .ToList();

            choices.AddRange(customNodeTypes
                .Where(x => x.RandomEventWeight > 0)
                .Select(x => new GeneratedNodeType
                {
                    BuiltInType = NodeType.Battle,
                    CustomTypeId = x.Id,
                    Weight = Math.Max(1, (int)Math.Round(x.RandomEventWeight * 100))
                }));

            if (choices.Count == 0)
                return new GeneratedNodeType { BuiltInType = NodeType.Battle };

            int roll = rng.Next(choices.Sum(x => x.Weight));
            int accumulated = 0;
            foreach (GeneratedNodeType choice in choices)
            {
                accumulated += choice.Weight;
                if (roll < accumulated)
                    return choice;
            }

            return choices[choices.Count - 1];
        }
        private T PickByDoubleWeight<T>(Dictionary<T, double> weights)
        {
            List<KeyValuePair<T, double>> valid =
                weights.Where(x => x.Value > 0).ToList();

            if (valid.Count == 0)
                return default(T);

            double total = valid.Sum(x => x.Value);
            double roll = rng.NextDouble() * total;

            double accumulated = 0;

            foreach (KeyValuePair<T, double> item in valid)
            {
                accumulated += item.Value;

                if (roll < accumulated)
                    return item.Key;
            }

            return valid[valid.Count - 1].Key;
        }


        void DrawConnection(MapNode source, MapNode target, Canvas canvas = null, Vector offset = default(Vector))
        {
            Point a = source.Position + offset;
            Point b = target.Position + offset;
            bool connectToCenter = string.Equals(
                advancedSettings.ConnectionTarget,
                "Centers",
                StringComparison.OrdinalIgnoreCase);
            double sourceOffset = connectToCenter ? 0 : GetNodeHalfHeight(source);
            double targetOffset = connectToCenter ? 0 : GetNodeHalfHeight(target);

            var line = new Line
            {
                X1 = a.X,
                Y1 = b.Y >= a.Y ? a.Y + sourceOffset : a.Y - sourceOffset,
                X2 = b.X,
                Y2 = b.Y >= a.Y ? b.Y - targetOffset : b.Y + targetOffset,
                Stroke = GetBrush(advancedSettings.ConnectionColor),
                StrokeThickness = advancedSettings.ConnectionThickness,
                Opacity = 0.9
            };

            if (!string.Equals(advancedSettings.ConnectionLineStyle, "Solid", StringComparison.OrdinalIgnoreCase))
            {
                bool dotted = string.Equals(advancedSettings.ConnectionLineStyle, "Dotted", StringComparison.OrdinalIgnoreCase);
                line.StrokeDashArray = new DoubleCollection
                {
                    dotted ? 0.1 : Math.Max(0.1, advancedSettings.ConnectionDashLength),
                    Math.Max(0.1, advancedSettings.ConnectionDashGap)
                };
                line.StrokeDashCap = dotted ? PenLineCap.Round : PenLineCap.Flat;
                line.StrokeStartLineCap = line.StrokeDashCap;
                line.StrokeEndLineCap = line.StrokeDashCap;
            }

            (canvas ?? MapCanvas).Children.Add(line);
        }

        private double GetNodeHalfHeight(MapNode node)
        {
            if (string.Equals(advancedSettings.NodeShape, "Circle", StringComparison.OrdinalIgnoreCase))
                return advancedSettings.CircleDiameter / 2;

            if (node.Type == NodeType.Start)
                return advancedSettings.StartNodeHeight / 2;
            if (node.Type == NodeType.End)
                return advancedSettings.EndNodeHeight / 2;
            return advancedSettings.NormalNodeHeight / 2;
        }

        void AddNodeButton(MapNode node, Canvas canvas = null, Vector offset = default(Vector), bool forExport = false)
        {
            var btn = new Button
            {
                Width = advancedSettings.NormalNodeWidth,
                Height = advancedSettings.NormalNodeHeight,
                Tag = node,
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand
            };

            // style: transparent background so canvas black shows through, border subtle
            btn.Background = GetBrush(advancedSettings.NodeBackgroundColor);
            btn.BorderBrush = GetBrush(advancedSettings.NodeOutlineColor);
            btn.BorderThickness = new Thickness(1);
            btn.Padding = new Thickness(4, 2, 4, 2);

            string label = NodeLabel(node);
            btn.Content = label;

            // set text color depending on type
            btn.Foreground = GetNodeBrush(node);

            if (!forExport)
            {
                btn.Click += NodeButton_Click;
                btn.ContextMenu = BuildNodeContextMenu(node);
                node.ButtonControl = btn;
            }

            // special visual for Start and End
            if (node.Type == NodeType.Start)
            {
                btn.BorderBrush = Brushes.Cyan;
                btn.FontWeight = FontWeights.Bold;
                btn.Width = advancedSettings.StartNodeWidth;
                btn.Height = advancedSettings.StartNodeHeight;
            }
            else if (node.Type == NodeType.End)
            {
                btn.BorderBrush = Brushes.Red;
                btn.Width = advancedSettings.EndNodeWidth;
                btn.Height = advancedSettings.EndNodeHeight;
                btn.FontWeight = FontWeights.Bold;
            }
            else if (node.Type == NodeType.RandomEvent)
            {
                btn.Content = NodeLabel(node);
                btn.ToolTip = "Random Event (click to resolve)";
            }

            if (string.Equals(advancedSettings.NodeShape, "Circle", StringComparison.OrdinalIgnoreCase))
            {
                btn.Width = advancedSettings.CircleDiameter;
                btn.Height = advancedSettings.CircleDiameter;

                ControlTemplate circleTemplate = new ControlTemplate(typeof(Button));
                FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
                border.Name = "circleBorder";
                border.SetValue(Border.CornerRadiusProperty, new CornerRadius(advancedSettings.CircleDiameter / 2));
                border.SetBinding(Border.BackgroundProperty, new Binding("Background")
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
                });
                border.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush")
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
                });
                border.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness")
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
                });

                FrameworkElementFactory content = new FrameworkElementFactory(typeof(ContentPresenter));
                content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
                content.SetBinding(ContentPresenter.ContentProperty, new Binding("Content")
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
                });
                content.SetBinding(ContentPresenter.ContentTemplateProperty, new Binding("ContentTemplate")
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
                });
                border.AppendChild(content);
                circleTemplate.VisualTree = border;

                // The custom template has no built-in hover/press look, so add the same
                // colors the normal square buttons use.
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

            Canvas.SetLeft(btn, node.Position.X + offset.X - btn.Width / 2);
            Canvas.SetTop(btn, node.Position.Y + offset.Y - btn.Height / 2);

            (canvas ?? MapCanvas).Children.Add(btn);
        }

        string NodeLabel(MapNode node)
        {
            if (!string.IsNullOrWhiteSpace(node.CustomTypeId))
            {
                CustomNodeTypeDefinition customType = FindCustomType(node.CustomTypeId);
                if (customType != null)
                    return string.IsNullOrWhiteSpace(node.Name) ? customType.Name : node.Name;
            }

            if (node.Type == NodeType.RandomEvent && node.RandomEventResolved && node.RandomEventRevealed)
            {
                return GetTypeDisplayName(
                    node.RandomEventResolvedType,
                    node.RandomEventResolvedCustomTypeId) + "?";
            }

            if (!string.IsNullOrWhiteSpace(node.Name))
            {
                return node.Name;
            }

            string customName;

            if (customNodeNames.TryGetValue(node.Type, out customName) &&
                !string.IsNullOrWhiteSpace(customName))
            {
                return customName;
            }

            switch (node.Type)
            {
                case NodeType.Start:
                    return "Start";

                case NodeType.Battle:
                    return "Battle";

                case NodeType.MiniBoss:
                    return "Mini Boss";

                case NodeType.Chest:
                    return "Chest";

                case NodeType.Shop:
                    return "Shop";

                case NodeType.Anvil:
                    return "Anvil";

                case NodeType.Scientist:
                    return "Scientist";

                case NodeType.Campfire:
                    return "Campfire";

                case NodeType.RandomEvent:
                    return "?";

                case NodeType.End:
                    return "End";

                default:
                    return node.Type.ToString();
            }
        }

        private Brush GetNodeBrush(MapNode node)
        {
            if (!string.IsNullOrWhiteSpace(node.CustomTypeId))
            {
                CustomNodeTypeDefinition customType = FindCustomType(node.CustomTypeId);
                if (customType != null)
                    return GetBrush(customType.Color);
            }

            return TypeColors.ContainsKey(node.Type) ? TypeColors[node.Type] : Brushes.White;
        }

        private CustomNodeTypeDefinition FindCustomType(string id)
        {
            return customNodeTypes.FirstOrDefault(x => x.Id == id);
        }

        private string GetTypeDisplayName(NodeType type, string customTypeId)
        {
            CustomNodeTypeDefinition customType = FindCustomType(customTypeId);
            return customType == null ? GetTypeDisplayName(type) : customType.Name;
        }

        private void NodeButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button b)) return;
            var node = b.Tag as MapNode;
            if (pendingAddConnectionNode != null)
            {
                FinishAddConnection(node);
                return;
            }

            if (pendingRemoveConnectionNode != null)
            {
                FinishRemoveConnection(node);
                return;
            }
            if (node == null) return;

            //switch (node.Type)
            //{
            //    case NodeType.RandomEvent:
            //        ResolveRandomEvent(node, b);
            //        break;
            //case NodeType.Battle:
            //case NodeType.MiniBoss:
            //case NodeType.Chest:
            //case NodeType.Shop:
            //case NodeType.Anvil:
            //case NodeType.Scientist:
            //case NodeType.Campfire:
            //    MessageBox.Show($"Node: {NodeLabel(node)}\n(Level {node.Level})", "Node Info", MessageBoxButton.OK, MessageBoxImage.Information);
            //    break;
            //case NodeType.Start:
            //    MessageBox.Show("Start node. Prepare for the journey!", "Start", MessageBoxButton.OK, MessageBoxImage.Information);
            //    break;
            //case NodeType.End:
            //    MessageBox.Show("End!\nThis ends the run.", "End", MessageBoxButton.OK, MessageBoxImage.Warning);
            //    break;
            //}
            //if (node.RandomEventResolved && node.Type != NodeType.RandomEvent)
            //{
            //    NodeType newType = PickNodeTypeByWeight(weights);

            //    node.RandomEventResolved = true;
            //    node.RandomEventResolvedType = newType;
            //    node.RandomEventScenario = null;

            //    RefreshMap();

            //    ShowRandomEventMessage(
            //        node,
            //        "Random Event: " + GetTypeDisplayName(newType));
            //}

            if (node.Type == NodeType.RandomEvent)
            {
                ResolveRandomEvent(node);
                return;
            }
            ShowNodeNote(node);
        }

        //private void ResolveRandomEvent(MapNode node, Button button)
        //{
        //    int choice = rng.Next(100);
        //    if (choice < 30)
        //    {
        //        // convert into one of the other types (weighted by same weights)
        //        var weights = new Dictionary<NodeType, int>
        //        {
        //            { NodeType.Battle, (int)WeightBattle.Value },
        //            { NodeType.MiniBoss, (int)WeightMiniBoss.Value },
        //            { NodeType.Chest, (int)WeightChest.Value },
        //            { NodeType.Shop, (int)WeightShop.Value },
        //            { NodeType.Anvil, (int)WeightAnvil.Value },
        //            { NodeType.Scientist, (int)WeightScientist.Value },
        //            { NodeType.Campfire, (int)WeightCampfire.Value },
        //            { NodeType.RandomEvent, (int)WeightRandomEvent.Value } // could convert to another random event
        //        };
        //        var newType = PickNodeTypeByWeight(weights);
        //        node.Type = newType;

        //        // update visual
        //        button.Foreground = TypeColors[newType];
        //        button.Content = NodeLabel(node);
        //        button.ToolTip = null;
        //        MessageBox.Show($"Random Event resolved into: {NodeLabel(node)}", "Random Event", MessageBoxButton.OK, MessageBoxImage.Information);
        //    }
        //    else
        //    {
        //        // Show a random scenario from list
        //        int i = rng.Next(randomEventScenarios.Count);
        //        MessageBox.Show(randomEventScenarios[i], "Random Event", MessageBoxButton.OK, MessageBoxImage.Information);
        //    }
        //} 
        // This ? has already rolled an event.
        // Always give the same result.
        //if (node.RandomEventResolved)
        //{
        //    if (node.RandomEventResolvedType == NodeType.RandomEvent)
        //    {
        //        ShowRandomEventMessage(
        //            node,
        //            node.RandomEventScenario);
        //    }
        //    else
        //    {
        //        string result =
        //            "Random Event resolved into: " +
        //            NodeLabel(new MapNode
        //            {
        //                Type = node.RandomEventResolvedType
        //            });

        //        ShowRandomEventMessage(node, result);
        //    }

        //    return;
        //}
        private void ResolveRandomEvent(MapNode node)
        {
            // Already rolled: just reveal/hide the same result.
            if (node.RandomEventResolved)
            {
                node.RandomEventRevealed = !node.RandomEventRevealed;

                RefreshMap();

                if (node.RandomEventRevealed)
                {
                    if (!string.IsNullOrWhiteSpace(node.RandomEventScenario))
                    {
                        ShowRandomEventMessage(
                            node,
                            node.RandomEventScenario);
                    }
                    else
                    {
                        ShowRandomEventMessage(
                            node,
                            "Random Event resolved into: " +
                            GetTypeDisplayName(
                                node.RandomEventResolvedType,
                                node.RandomEventResolvedCustomTypeId));
                    }
                }

                return;
            }

            // Decide whether this is a special event or a node resolution.
            Dictionary<string, double> categoryWeights =
                new Dictionary<string, double>
                {
            { "Special", randomEventSpecialWeight },
            { "Node", randomEventNodeWeight }
                };

            string category = PickByDoubleWeight(categoryWeights);

            if (category == "Node")
            {
                Dictionary<NodeType, double> nodeWeights =
                    new Dictionary<NodeType, double>();

                GeneratedNodeType generatedType = PickRandomGeneratedNodeType(nodeWeights);
                NodeType newType = generatedType.BuiltInType;

                node.RandomEventResolved = true;
                node.RandomEventRevealed = true;
                node.RandomEventResolvedType = newType;
                node.RandomEventResolvedCustomTypeId = generatedType.CustomTypeId;
                node.RandomEventScenario = null;

                RefreshMap();

                ShowRandomEventMessage(
                    node,
                    "Random Event resolved into: " +
                            GetTypeDisplayName(newType, generatedType.CustomTypeId));
            }
            else
            {
                RandomEventScenario scenario =
                    PickRandomEventScenario();

                if (scenario == null)
                {
                    // No custom events exist, so fall back to a node resolution.
                    Dictionary<NodeType, double> nodeWeights =
                        new Dictionary<NodeType, double>();

                    GeneratedNodeType generatedType = PickRandomGeneratedNodeType(nodeWeights);
                    NodeType newType = generatedType.BuiltInType;

                    node.RandomEventResolved = true;
                    node.RandomEventRevealed = true;
                    node.RandomEventResolvedType = newType;
                    node.RandomEventResolvedCustomTypeId = generatedType.CustomTypeId;
                    node.RandomEventScenario = null;

                    RefreshMap();

                    ShowRandomEventMessage(
                        node,
                        "Random Event resolved into: " +
                        GetTypeDisplayName(newType, generatedType.CustomTypeId));

                    return;
                }

                node.RandomEventResolved = true;
                node.RandomEventRevealed = true;
                node.RandomEventResolvedType = NodeType.RandomEvent;
                node.RandomEventScenario = scenario.Text;

                RefreshMap();

                ShowRandomEventMessage(
                    node,
                    scenario.Text);
            }
        }
        private RandomEventScenario PickRandomEventScenario()
        {
            List<RandomEventScenario> valid =
                randomEventScenarios
                    .Where(x => x.Weight > 0)
                    .ToList();

            if (valid.Count == 0)
                return null;

            double total = valid.Sum(x => x.Weight);
            double roll = rng.NextDouble() * total;

            double accumulated = 0;

            foreach (RandomEventScenario scenario in valid)
            {
                accumulated += scenario.Weight;

                if (roll < accumulated)
                    return scenario;
            }

            return valid[valid.Count - 1];
        }
        private void ShowRandomEventMessage(MapNode node, string eventText)
        {
            string text = eventText;

            if (!string.IsNullOrWhiteSpace(node.Note))
            {
                text += "\n\n" + node.Note;
            }

            MessageBox.Show(
                text,
                "Random Event",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        private ContextMenu BuildNodeContextMenu(MapNode node)
        {
            ContextMenu menu = new ContextMenu();

            AddTypeMenuItem(menu, node, NodeType.RandomEvent);

            foreach (CustomNodeTypeDefinition customType in customNodeTypes)
                AddCustomTypeMenuItem(menu, node, customType);

            menu.Items.Add(new Separator());

            MenuItem renameItem = new MenuItem();
            renameItem.Header = "Rename " + NodeLabel(node);

            renameItem.Click += delegate
            {
                if (node.Type == NodeType.End || !string.IsNullOrWhiteSpace(node.CustomTypeId))
                {
                    RenameNode(node);
                }
                else
                {
                    RenameNodeType(node.Type);
                }
            };

            menu.Items.Add(renameItem);

            MenuItem noteItem = new MenuItem();
            noteItem.Header = string.IsNullOrWhiteSpace(node.Note)
                ? "Add Note"
                : "Change Note";

            noteItem.Click += delegate
            {
                EditNodeNote(node);
            };

            menu.Items.Add(noteItem);

            menu.Items.Add(new Separator());

            MenuItem addConnection = new MenuItem
            {
                Header = "Add Connection"
            };

            addConnection.Click += (s, e) =>
            {
                BeginAddConnection(node);
            };

            menu.Items.Add(addConnection);

            MenuItem removeConnection = new MenuItem
            {
                Header = "Remove Connection"
            };

            removeConnection.Click += (s, e) =>
            {
                BeginRemoveConnection(node);
            };

            menu.Items.Add(removeConnection);

            menu.Items.Add(new Separator());

            MenuItem deleteNode = new MenuItem
            {
                Header = "Delete Node"
            };

            deleteNode.Click += (s, e) =>
            {
                DeleteNode(node);
            };

            menu.Items.Add(deleteNode);

            return menu;
        }
        private void AddTypeMenuItem(
        ContextMenu menu,
        MapNode node,
        NodeType type)
        {
            MenuItem item = new MenuItem
            {
                Header = GetTypeDisplayName(type)
            };

            item.Click += (s, e) =>
            {
                if (node.Type == NodeType.Start)
                {
                    MessageBox.Show("Start cannot be replaced");
                    return;
                }

                if (node.Type == NodeType.End)
                {
                    MessageBox.Show("End cannot be replaced");
                    return;
                }

                node.Type = type;
                node.CustomTypeId = null;

                // Changing a node type always creates a fresh state.
                node.RandomEventResolved = false;
                node.RandomEventRevealed = false;
                node.RandomEventResolvedType = NodeType.RandomEvent;
                node.RandomEventResolvedCustomTypeId = null;
                node.RandomEventScenario = null;

                RefreshMap();
            };

            menu.Items.Add(item);
        }

        private void AddCustomTypeMenuItem(
            ContextMenu menu,
            MapNode node,
            CustomNodeTypeDefinition customType)
        {
            MenuItem item = new MenuItem
            {
                Header = customType.Name
            };

            item.Click += (s, e) =>
            {
                if (node.Type == NodeType.Start || node.Type == NodeType.End)
                {
                    MessageBox.Show("Start and End cannot be replaced");
                    return;
                }

                node.Type = NodeType.Battle;
                node.CustomTypeId = customType.Id;
                node.RandomEventResolved = false;
                node.RandomEventRevealed = false;
                node.RandomEventResolvedCustomTypeId = null;
                node.RandomEventScenario = null;
                RefreshMap();
            };

            menu.Items.Add(item);
        }
        private string GetTypeDisplayName(NodeType type)
        {
            switch (type)
            {
                case NodeType.Battle: return "Battle";
                case NodeType.MiniBoss: return "Mini Boss";
                case NodeType.Chest: return "Chest";
                case NodeType.Shop: return "Shop";
                case NodeType.Anvil: return "Anvil";
                case NodeType.Scientist: return "Scientist";
                case NodeType.Campfire: return "Campfire";
                case NodeType.RandomEvent: return "Random Event";
                default: return type.ToString();
            }
        }
        private void BeginAddConnection(MapNode node)
        {
            pendingRemoveConnectionNode = null;
            pendingAddConnectionNode = node;

            HighlightValidConnectionTargets(node);
            UpdateWindowTitle();

            //MessageBox.Show(
            //    "Click another node to create a connection.",
            //    "Add Connection");
        }
        private void BeginRemoveConnection(MapNode node)
        {
            pendingAddConnectionNode = null;
            pendingRemoveConnectionNode = node;

            HighlightConnectedTargets(node);
            UpdateWindowTitle();

            //MessageBox.Show(
            //    "Click a connected node to remove the connection.",
            //    "Remove Connection");
        }
        private void HighlightValidConnectionTargets(MapNode source)
        {
            foreach (var node in currentNodes)
            {
                if (node == source)
                    continue;

                //if (node.Level == source.Level)
                //    continue;
                if (source.Children.Contains(node))
                    continue;

                node.ButtonControl.BorderBrush = Brushes.Yellow;
                node.ButtonControl.BorderThickness = new Thickness(3);
                node.ButtonControl.Background = Brushes.DarkGoldenrod;
            }
        }
        private void HighlightConnectedTargets(MapNode source)
        {
            foreach (var node in currentNodes)
            {
                bool connected =
                    source.Children.Contains(node) ||
                    node.Children.Contains(source);

                if (!connected)
                    continue;

                node.ButtonControl.BorderBrush = Brushes.Orange;
                node.ButtonControl.BorderThickness = new Thickness(3);
                node.ButtonControl.Background = Brushes.DarkOrange;
            }
        }
        private void ResetNodeBorders()
        {
            foreach (var node in currentNodes)
            {
                if (node.ButtonControl == null)
                    continue;

                node.ButtonControl.BorderThickness = new Thickness(1);

                if (node.Type == NodeType.Start)
                    node.ButtonControl.BorderBrush = Brushes.Cyan;
                else if (node.Type == NodeType.End)
                    node.ButtonControl.BorderBrush = Brushes.Red;
                else
                    node.ButtonControl.BorderBrush = GetBrush(advancedSettings.NodeOutlineColor);

                node.ButtonControl.Background = GetBrush(advancedSettings.NodeBackgroundColor);
            }

            UpdateWindowTitle();
        }
        //private void FinishAddConnection(MapNode target)
        //{
        //    MapNode source = pendingAddConnectionNode;

        //    pendingAddConnectionNode = null;

        //    if (source == target)
        //    {
        //        ResetNodeBorders();
        //        return;
        //    }

        //    MapNode parent;
        //    MapNode child;

        //    if (source.Level < target.Level)
        //    {
        //        parent = source;
        //        child = target;
        //    }
        //    else
        //    {
        //        parent = target;
        //        child = source;
        //    }

        //    if (!parent.Children.Contains(child))
        //    {
        //        parent.Children.Add(child);
        //    }

        //    ResetNodeBorders();
        //    RefreshMap();
        //}
        private void FinishAddConnection(MapNode target)
        {
            MapNode source = pendingAddConnectionNode;

            pendingAddConnectionNode = null;

            if (source == null || target == null)
            {
                ResetNodeBorders();
                return;
            }

            if (source == target)
            {
                ResetNodeBorders();
                return;
            }

            // The node we started from is ALWAYS the parent.
            // The node we clicked is ALWAYS the child.
            if (!source.Children.Contains(target))
            {
                source.Children.Add(target);
                target.ParentCount++;

                if (target.Parent == null)
                {
                    target.Parent = source;
                }
            }

            ResetNodeBorders();
            RefreshMap();
        }

        private void ExpandCanvasAroundLoadedMap()
        {
            if (currentNodes == null || currentNodes.Count == 0)
                return;

            const double horizontalCameraPadding = 600;
            double verticalCameraPadding = advancedSettings.StartAtBottom ? 600 : 60;
            // Normalize instead of adding a fixed offset, so saving and loading repeatedly
            // never moves the map or grows the canvas.
            double shiftX = horizontalCameraPadding - currentNodes.Min(x => x.Position.X);
            double shiftY = verticalCameraPadding - currentNodes.Min(x => x.Position.Y);

            foreach (MapNode node in currentNodes)
                node.Position = new Point(node.Position.X + shiftX, node.Position.Y + shiftY);

            double maxX = currentNodes.Max(x => x.Position.X);
            double maxY = currentNodes.Max(x => x.Position.Y);
            MapCanvas.Width = Math.Max(800, maxX + CameraMargin);
            MapCanvas.Height = Math.Max(600, maxY + CameraMargin);
            MapCanvas.Margin = new Thickness(CameraMargin);
            MapCanvas.Background = GetBrush(advancedSettings.BackgroundColor);
            RefreshMap();
        }

        private void FinishRemoveConnection(MapNode target)
        {
            MapNode source = pendingRemoveConnectionNode;

            pendingRemoveConnectionNode = null;

            if (source.Children.Contains(target))
                source.Children.Remove(target);

            if (target.Children.Contains(source))
                target.Children.Remove(source);

            ResetNodeBorders();
            RefreshMap();
        }
        private void DeleteNode(MapNode node)
        {
            if (node.Type == NodeType.Start)
            {
                MessageBox.Show("Start cannot be deleted");
                return;
            }
            RemoveNodeFromMap(node);
        }

        private void RemoveNodeFromMap(MapNode node)
        {
            foreach (MapNode other in currentNodes)
            {
                other.Children.Remove(node);
                if (node.Parent == other)
                    node.Parent = null;
            }

            currentNodes.Remove(node);
            RefreshMap();
        }
        private void RefreshMap()
        {
            MapCanvas.Children.Clear();

            foreach (var node in currentNodes)
            {
                foreach (var child in node.Children)
                {
                    DrawConnection(node, child);
                }
            }

            foreach (var node in currentNodes)
            {
                AddNodeButton(node);
            }
        }
        private void RenameNode(MapNode node)
        {
            Window window = new Window
            {
                Title = "Rename Node",
                Width = 350,
                Height = 150,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = Brushes.Black,
                ResizeMode = ResizeMode.NoResize
            };

            Grid grid = new Grid
            {
                Margin = new Thickness(10)
            };

            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition());

            TextBox textBox = new TextBox
            {
                Text = node.Name ?? "",
                Margin = new Thickness(0, 0, 0, 10),
                FontSize = 16
            };

            Grid.SetRow(textBox, 0);
            grid.Children.Add(textBox);

            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            Button okButton = new Button
            {
                Content = "OK",
                Width = 70,
                Margin = new Thickness(0, 0, 6, 0)
            };

            Button cancelButton = new Button
            {
                Content = "Cancel",
                Width = 70
            };

            okButton.Click += (s, e) =>
            {
                node.Name = textBox.Text.Trim();
                window.DialogResult = true;
                window.Close();
            };

            cancelButton.Click += (s, e) =>
            {
                window.DialogResult = false;
                window.Close();
            };

            buttons.Children.Add(okButton);
            buttons.Children.Add(cancelButton);

            Grid.SetRow(buttons, 1);
            grid.Children.Add(buttons);

            window.Content = grid;

            window.ShowDialog();

            RefreshMap();
        }
        private void EditRandomEventsBtn_Click(object sender, RoutedEventArgs e)
        {
            EditRandomEvents();
        }
        void RenameNodeType(NodeType type)
        {
            string currentName = NodeLabel(new MapNode { Type = type });

            Window window = new Window();
            window.Title = "Rename " + currentName;
            window.Width = 350;
            window.Height = 150;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.Owner = this;

            StackPanel panel = new StackPanel();
            panel.Margin = new Thickness(10);

            TextBox textBox = new TextBox();
            textBox.Text = currentName;
            textBox.Margin = new Thickness(0, 0, 0, 10);

            Button button = new Button();
            button.Content = "Rename";
            button.Height = 30;

            button.Click += delegate
            {
                if (string.IsNullOrWhiteSpace(textBox.Text))
                {
                    customNodeNames.Remove(type);
                }
                else
                {
                    customNodeNames[type] = textBox.Text.Trim();
                }

                window.DialogResult = true;
                window.Close();
            };

            panel.Children.Add(textBox);
            panel.Children.Add(button);

            window.Content = panel;

            window.ShowDialog();

            RefreshMap();
        }

        private void EditNodeTypesBtn_Click(object sender, RoutedEventArgs e)
        {
            Window window = new Window
            {
                Title = "Node Types",
                Width = 500,
                Height = 450,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Brushes.Black
            };

            Grid grid = new Grid { Margin = new Thickness(10) };
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            ListBox list = new ListBox
            {
                ItemsSource = customNodeTypes,
                DisplayMemberPath = "Name",
                Background = Brushes.Black,
                Foreground = Brushes.White
            };
            Grid.SetRow(list, 0);
            grid.Children.Add(list);

            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 0)
            };

            Button add = new Button { Content = "Add", Width = 80, Margin = new Thickness(0, 0, 6, 0) };
            Button edit = new Button { Content = "Edit", Width = 80, Margin = new Thickness(0, 0, 6, 0) };
            Button remove = new Button { Content = "Remove", Width = 80, Margin = new Thickness(0, 0, 6, 0) };
            Button close = new Button { Content = "Close", Width = 80 };

            add.Click += (s2, e2) => EditCustomNodeType(null);
            edit.Click += (s2, e2) => EditCustomNodeType(list.SelectedItem as CustomNodeTypeDefinition);
            remove.Click += (s2, e2) =>
            {
                CustomNodeTypeDefinition selected = list.SelectedItem as CustomNodeTypeDefinition;
                if (selected == null)
                    return;

                if (currentNodes.Any(x => x.CustomTypeId == selected.Id))
                {
                    AskToReplaceAndRemoveType(selected, list);
                    return;
                }

                customNodeTypes.Remove(selected);
                list.Items.Refresh();
                RefreshCustomWeightControls();
                RefreshMap();
            };
            close.Click += (s2, e2) => window.Close();

            buttons.Children.Add(add);
            buttons.Children.Add(edit);
            buttons.Children.Add(remove);
            buttons.Children.Add(close);
            Grid.SetRow(buttons, 1);
            grid.Children.Add(buttons);
            window.Content = grid;
            window.ShowDialog();
        }

        private void AskToReplaceAndRemoveType(
            CustomNodeTypeDefinition typeToRemove,
            ListBox typeList)
        {
            Window window = new Window
            {
                Title = "Node Type In Use",
                Width = 430,
                Height = 190,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Brushes.Black
            };

            StackPanel panel = new StackPanel { Margin = new Thickness(12) };
            panel.Children.Add(new TextBlock
            {
                Text = "This type is used by one or more nodes. Choose a replacement before removing it.",
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            ComboBox replacementBox = new ComboBox
            {
                Background = Brushes.White,
                Foreground = Brushes.Black,
                Margin = new Thickness(0, 0, 0, 10)
            };

            List<CustomNodeTypeDefinition> replacementTypes =
                customNodeTypes.Where(x => x.Id != typeToRemove.Id).ToList();
            replacementBox.ItemsSource = replacementTypes;
            replacementBox.DisplayMemberPath = "Name";
            if (replacementBox.Items.Count > 0)
                replacementBox.SelectedIndex = 0;
            panel.Children.Add(replacementBox);

            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Button cancel = new Button { Content = "Cancel", Width = 75, Margin = new Thickness(0, 0, 6, 0) };
            Button replace = new Button { Content = "Replace", Width = 75, Margin = new Thickness(0, 0, 6, 0) };

            cancel.Click += (s, e) => window.Close();
            replace.Click += (s, e) =>
            {
                CustomNodeTypeDefinition replacement =
                    replacementBox.SelectedItem as CustomNodeTypeDefinition;

                if (replacement == null)
                    return;

                foreach (MapNode node in currentNodes.Where(x => x.CustomTypeId == typeToRemove.Id))
                    node.CustomTypeId = replacement.Id;

                customNodeTypes.Remove(typeToRemove);
                typeList.Items.Refresh();
                RefreshCustomWeightControls();
                RefreshMap();
                window.Close();
            };

            buttons.Children.Add(cancel);
            buttons.Children.Add(replace);
            panel.Children.Add(buttons);
            window.Content = panel;
            window.ShowDialog();
        }

        private void EditCustomNodeType(CustomNodeTypeDefinition definition)
        {
            bool isNew = definition == null;
            definition = definition ?? new CustomNodeTypeDefinition
            {
                Id = Guid.NewGuid().ToString("N"),
                Color = "White",
                Weight = 1,
                RandomEventWeight = 1
            };

            Window window = new Window
            {
                Title = isNew ? "Add Node Type" : "Edit Node Type",
                Width = 380,
                Height = 470,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Brushes.Black
            };

            StackPanel panel = new StackPanel { Margin = new Thickness(10) };
            TextBox name = new TextBox { Text = definition.Name ?? "", Margin = new Thickness(0, 0, 0, 8) };
            TextBox color = new TextBox { Text = definition.Color ?? "White", Margin = new Thickness(0, 0, 0, 8) };
            Slider weight = new Slider { Minimum = 0, Maximum = 10, Value = definition.Weight, TickFrequency = 1, IsSnapToTickEnabled = true };
            TextBlock weightLabel = new TextBlock { Foreground = Brushes.White };
            weight.ValueChanged += (s, e) => weightLabel.Text = "Generation weight: " + ((int)e.NewValue);
            weightLabel.Text = "Generation weight: " + definition.Weight;

            // ---- image selection (applied only when Save is pressed) ----
            string workingImageId = definition.ImageId;
            byte[] workingImageData = null;
            string workingImageName = definition.ImageName;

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
                SelectedIndex = string.Equals(definition.ImageMode, "Crop", StringComparison.OrdinalIgnoreCase) ? 1 : 0,
                Background = Brushes.White,
                Foreground = Brushes.Black,
                Margin = new Thickness(0, 6, 0, 0)
            };
            Button chooseImage = new Button { Content = "Choose Image...", Width = 110, Margin = new Thickness(0, 0, 6, 0) };
            Button clearImage = new Button { Content = "Use Text", Width = 80 };

            Action refreshImageUi = () =>
            {
                BitmapImage current = workingImageData != null
                    ? DecodeImage(workingImageData)
                    : GetTypeImage(workingImageId);

                preview.Source = current;
                imageLabel.Text = current == null
                    ? "No image - the node shows its name as text."
                    : (string.IsNullOrEmpty(workingImageName) ? "Image selected" : workingImageName);
                modeBox.IsEnabled = current != null;
                clearImage.IsEnabled = current != null;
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
                try
                {
                    data = File.ReadAllBytes(picker.FileName);
                }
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

            Button save = new Button { Content = "Save", Height = 28, Margin = new Thickness(0, 10, 0, 0) };

            save.Click += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(name.Text))
                    return;

                definition.Name = name.Text.Trim();
                definition.Color = string.IsNullOrWhiteSpace(color.Text) ? "White" : color.Text.Trim();
                definition.Weight = (int)weight.Value;
                definition.ImageMode = modeBox.SelectedIndex == 1 ? "Crop" : "Fit";

                if (workingImageData != null)
                {
                    string newImageId = Guid.NewGuid().ToString("N");
                    imageStore[newImageId] = workingImageData;
                    definition.ImageId = newImageId;
                    definition.ImageName = workingImageName;
                }
                else
                {
                    definition.ImageId = workingImageId;
                    definition.ImageName = workingImageId == null ? null : workingImageName;
                }

                if (isNew)
                    customNodeTypes.Add(definition);

                PruneUnusedImages();
                window.Close();
            };

            StackPanel imageButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            imageButtons.Children.Add(chooseImage);
            imageButtons.Children.Add(clearImage);

            panel.Children.Add(new TextBlock { Text = "Name", Foreground = Brushes.White });
            panel.Children.Add(name);
            panel.Children.Add(new TextBlock { Text = "Color (for example: Cyan or #FF00FF00)", Foreground = Brushes.White });
            panel.Children.Add(color);
            panel.Children.Add(weight);
            panel.Children.Add(weightLabel);
            panel.Children.Add(new TextBlock { Text = "Image (shown on the map instead of the text)", Foreground = Brushes.White, Margin = new Thickness(0, 12, 0, 0) });
            panel.Children.Add(imageButtons);
            panel.Children.Add(preview);
            panel.Children.Add(imageLabel);
            panel.Children.Add(modeBox);
            panel.Children.Add(save);

            refreshImageUi();

            window.Content = panel;
            window.ShowDialog();

            RefreshCustomWeightControls();
            RefreshMap();
        }

        private TextBox CreateAdvancedTextBox(string value)
        {
            return new TextBox
            {
                Text = value,
                Width = 120,
                Margin = new Thickness(0, 0, 0, 6),
                Background = Brushes.Black,
                Foreground = Brushes.White,
                BorderBrush = Brushes.Gray
            };
        }

        private StackPanel AddAdvancedSetting(
            StackPanel panel,
            Dictionary<string, TextBox> boxes,
            string key,
            string label,
            string value)
        {
            StackPanel row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 2, 0, 2)
            };

            row.Children.Add(new TextBlock
            {
                Text = label,
                Foreground = Brushes.White,
                Width = 230,
                VerticalAlignment = VerticalAlignment.Center
            });

            TextBox box = CreateAdvancedTextBox(value);
            boxes[key] = box;
            row.Children.Add(box);
            panel.Children.Add(row);
            return row;
        }

        private void AdvancedSettingsBtn_Click(object sender, RoutedEventArgs e)
        {
            Window window = new Window
            {
                Title = "Advanced Settings",
                Width = 520,
                Height = 650,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = Brushes.Black,
                Foreground = Brushes.White
            };

            Grid grid = new Grid { Margin = new Thickness(10) };
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            StackPanel panel = new StackPanel();
            ScrollViewer scroll = new ScrollViewer
            {
                Content = panel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            Grid.SetRow(scroll, 0);
            grid.Children.Add(scroll);

            panel.Children.Add(new TextBlock
            {
                Text = "These settings affect future map generation and are saved with the map.",
                Foreground = Brushes.Gray,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            Dictionary<string, TextBox> boxes = new Dictionary<string, TextBox>();
            AddAdvancedSetting(panel, boxes, "depthMin", "Depth minimum", advancedSettings.DepthMinimum.ToString());
            AddAdvancedSetting(panel, boxes, "depthMax", "Depth maximum", advancedSettings.DepthMaximum.ToString());
            AddAdvancedSetting(panel, boxes, "widthMax", "Width maximum", advancedSettings.WidthMaximum.ToString());
            AddAdvancedSetting(panel, boxes, "branchMax", "Max branches maximum", advancedSettings.BranchMaximum.ToString());
            AddAdvancedSetting(panel, boxes, "weightMax", "Node weight maximum", advancedSettings.WeightMaximum.ToString());
            AddAdvancedSetting(panel, boxes, "levelSpacing", "Level spacing", advancedSettings.LevelSpacing.ToString());
            AddAdvancedSetting(panel, boxes, "background", "Map background color", advancedSettings.BackgroundColor);
            AddAdvancedSetting(panel, boxes, "nodeBackground", "Node background color", advancedSettings.NodeBackgroundColor);
            AddAdvancedSetting(panel, boxes, "nodeOutline", "Node outline color", advancedSettings.NodeOutlineColor);
            AddAdvancedSetting(panel, boxes, "connectionColor", "Connection line color", advancedSettings.ConnectionColor);

            StackPanel lineStyleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 2, 0, 2)
            };
            lineStyleRow.Children.Add(new TextBlock
            {
                Text = "Connection line style",
                Foreground = Brushes.White,
                Width = 230,
                VerticalAlignment = VerticalAlignment.Center
            });
            ComboBox lineStyleBox = new ComboBox
            {
                Width = 120,
                Background = Brushes.White,
                Foreground = Brushes.Black,
                ItemsSource = new[] { "Solid", "Dashed", "Dotted" },
                SelectedItem = advancedSettings.ConnectionLineStyle
            };
            lineStyleRow.Children.Add(lineStyleBox);
            panel.Children.Add(lineStyleRow);

            AddAdvancedSetting(panel, boxes, "connectionThickness", "Connection line thickness", advancedSettings.ConnectionThickness.ToString());
            StackPanel dashLengthRow = AddAdvancedSetting(panel, boxes, "dashLength", "Dash length", advancedSettings.ConnectionDashLength.ToString());
            StackPanel dashGapRow = AddAdvancedSetting(panel, boxes, "dashGap", "Dash gap", advancedSettings.ConnectionDashGap.ToString());

            StackPanel targetRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 2, 0, 2)
            };
            targetRow.Children.Add(new TextBlock
            {
                Text = "Connection target",
                Foreground = Brushes.White,
                Width = 230,
                VerticalAlignment = VerticalAlignment.Center
            });
            ComboBox targetBox = new ComboBox
            {
                Width = 120,
                Background = Brushes.White,
                Foreground = Brushes.Black,
                ItemsSource = new[] { "Edges", "Centers" },
                SelectedItem = advancedSettings.ConnectionTarget
            };
            targetRow.Children.Add(targetBox);
            panel.Children.Add(targetRow);

            AddAdvancedSetting(panel, boxes, "horizontalSpacing", "Horizontal spacing", advancedSettings.HorizontalSpacing.ToString());

            StackPanel shapeRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 2, 0, 2)
            };
            shapeRow.Children.Add(new TextBlock
            {
                Text = "Node shape",
                Foreground = Brushes.White,
                Width = 230,
                VerticalAlignment = VerticalAlignment.Center
            });
            ComboBox shapeBox = new ComboBox
            {
                Width = 120,
                Background = Brushes.White,
                Foreground = Brushes.Black,
                ItemsSource = new[] { "Box", "Circle" },
                SelectedItem = advancedSettings.NodeShape
            };
            shapeRow.Children.Add(shapeBox);
            panel.Children.Add(shapeRow);
            StackPanel circleDiameterRow = AddAdvancedSetting(panel, boxes, "circleDiameter", "Circle diameter", advancedSettings.CircleDiameter.ToString());
            StackPanel normalWidthRow = AddAdvancedSetting(panel, boxes, "normalWidth", "Normal node width", advancedSettings.NormalNodeWidth.ToString());
            StackPanel normalHeightRow = AddAdvancedSetting(panel, boxes, "normalHeight", "Normal node height", advancedSettings.NormalNodeHeight.ToString());
            StackPanel startWidthRow = AddAdvancedSetting(panel, boxes, "startWidth", "Start node width", advancedSettings.StartNodeWidth.ToString());
            StackPanel startHeightRow = AddAdvancedSetting(panel, boxes, "startHeight", "Start node height", advancedSettings.StartNodeHeight.ToString());
            StackPanel endWidthRow = AddAdvancedSetting(panel, boxes, "endWidth", "End node width", advancedSettings.EndNodeWidth.ToString());
            StackPanel endHeightRow = AddAdvancedSetting(panel, boxes, "endHeight", "End node height", advancedSettings.EndNodeHeight.ToString());

            Action updateAdvancedVisibility = () =>
            {
                bool solid = string.Equals(lineStyleBox.SelectedItem as string, "Solid", StringComparison.OrdinalIgnoreCase);
                bool boxShape = string.Equals(shapeBox.SelectedItem as string, "Box", StringComparison.OrdinalIgnoreCase);
                dashGapRow.Visibility = solid ? Visibility.Collapsed : Visibility.Visible;
                dashLengthRow.Visibility = string.Equals(lineStyleBox.SelectedItem as string, "Dashed", StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                circleDiameterRow.Visibility = boxShape ? Visibility.Collapsed : Visibility.Visible;
                normalWidthRow.Visibility = boxShape ? Visibility.Visible : Visibility.Collapsed;
                normalHeightRow.Visibility = boxShape ? Visibility.Visible : Visibility.Collapsed;
                startWidthRow.Visibility = boxShape ? Visibility.Visible : Visibility.Collapsed;
                startHeightRow.Visibility = boxShape ? Visibility.Visible : Visibility.Collapsed;
                endWidthRow.Visibility = boxShape ? Visibility.Visible : Visibility.Collapsed;
                endHeightRow.Visibility = boxShape ? Visibility.Visible : Visibility.Collapsed;
            };
            lineStyleBox.SelectionChanged += (s, args) => updateAdvancedVisibility();
            shapeBox.SelectionChanged += (s, args) => updateAdvancedVisibility();
            updateAdvancedVisibility();

            CheckBox startAtBottom = new CheckBox
            {
                Content = "Generate the Start node at the bottom",
                IsChecked = advancedSettings.StartAtBottom,
                Foreground = Brushes.White,
                Margin = new Thickness(0, 8, 0, 8)
            };
            panel.Children.Add(startAtBottom);

            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 0)
            };
            Button save = new Button { Content = "Save", Width = 80, Margin = new Thickness(0, 0, 6, 0) };
            Button cancel = new Button { Content = "Cancel", Width = 80 };
            bool previousStartAtBottom = advancedSettings.StartAtBottom;

            save.Click += (s, args) =>
            {
                double value;
                if (!TryGetAdvancedValue(boxes, "depthMin", out value) || value < 1) return;
                advancedSettings.DepthMinimum = value;
                if (!TryGetAdvancedValue(boxes, "depthMax", out value) || value < advancedSettings.DepthMinimum) return;
                advancedSettings.DepthMaximum = value;
                if (!TryGetAdvancedValue(boxes, "widthMax", out value) || value < 1) return;
                advancedSettings.WidthMaximum = value;
                if (!TryGetAdvancedValue(boxes, "branchMax", out value) || value < 1) return;
                advancedSettings.BranchMaximum = value;
                if (!TryGetAdvancedValue(boxes, "weightMax", out value) || value < 1) return;
                advancedSettings.WeightMaximum = value;
                if (!TryGetAdvancedValue(boxes, "levelSpacing", out value) || value < 1) return;
                advancedSettings.LevelSpacing = value;
                if (!TryGetAdvancedValue(boxes, "connectionThickness", out value) || value <= 0) return;
                advancedSettings.ConnectionThickness = value;
                if (!TryGetAdvancedValue(boxes, "dashLength", out value) || value <= 0) return;
                advancedSettings.ConnectionDashLength = value;
                if (!TryGetAdvancedValue(boxes, "dashGap", out value) || value <= 0) return;
                advancedSettings.ConnectionDashGap = value;
                if (!TryGetAdvancedValue(boxes, "horizontalSpacing", out value) || value <= 0) return;
                advancedSettings.HorizontalSpacing = value;
                if (!TryGetAdvancedValue(boxes, "circleDiameter", out value) || value <= 0) return;
                advancedSettings.CircleDiameter = value;
                if (!TryGetAdvancedValue(boxes, "normalWidth", out value) || value <= 0) return;
                advancedSettings.NormalNodeWidth = value;
                if (!TryGetAdvancedValue(boxes, "normalHeight", out value) || value <= 0) return;
                advancedSettings.NormalNodeHeight = value;
                if (!TryGetAdvancedValue(boxes, "startWidth", out value) || value <= 0) return;
                advancedSettings.StartNodeWidth = value;
                if (!TryGetAdvancedValue(boxes, "startHeight", out value) || value <= 0) return;
                advancedSettings.StartNodeHeight = value;
                if (!TryGetAdvancedValue(boxes, "endWidth", out value) || value <= 0) return;
                advancedSettings.EndNodeWidth = value;
                if (!TryGetAdvancedValue(boxes, "endHeight", out value) || value <= 0) return;
                advancedSettings.EndNodeHeight = value;

                advancedSettings.BackgroundColor = boxes["background"].Text.Trim();
                advancedSettings.NodeBackgroundColor = boxes["nodeBackground"].Text.Trim();
                advancedSettings.NodeOutlineColor = boxes["nodeOutline"].Text.Trim();
                advancedSettings.ConnectionColor = boxes["connectionColor"].Text.Trim();
                advancedSettings.ConnectionLineStyle = lineStyleBox.SelectedItem == null
                    ? "Dashed"
                    : lineStyleBox.SelectedItem.ToString();
                advancedSettings.ConnectionTarget = targetBox.SelectedItem == null
                    ? "Edges"
                    : targetBox.SelectedItem.ToString();
                advancedSettings.NodeShape = shapeBox.SelectedItem == null
                    ? "Box"
                    : shapeBox.SelectedItem.ToString();
                advancedSettings.StartAtBottom = startAtBottom.IsChecked == true;
                if (previousStartAtBottom != advancedSettings.StartAtBottom)
                    MirrorCurrentMapVertically();
                ApplyAdvancedSettingsToControls();
                RefreshCustomWeightControls();
                RelayoutCurrentMap();
                MapCanvas.UpdateLayout();
                MainScroll.UpdateLayout();
                PositionCameraAtStart();
                window.Close();
            };

            cancel.Click += (s, args) => window.Close();
            buttons.Children.Add(save);
            buttons.Children.Add(cancel);
            Grid.SetRow(buttons, 1);
            grid.Children.Add(buttons);
            window.Content = grid;
            window.ShowDialog();
        }

        private bool TryGetAdvancedValue(Dictionary<string, TextBox> boxes, string key, out double value)
        {
            if (!double.TryParse(boxes[key].Text, out value))
            {
                MessageBox.Show("The advanced setting values must be valid numbers.", "Invalid setting", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return true;
        }

        // Bounding box (canvas coordinates) of every node button, plus padding.
        private Rect GetMapBounds(double padding)
        {
            Rect bounds = Rect.Empty;

            foreach (MapNode node in currentNodes)
            {
                double w = node.ButtonControl != null && node.ButtonControl.ActualWidth > 0
                    ? node.ButtonControl.ActualWidth
                    : advancedSettings.NormalNodeWidth;
                double h = node.ButtonControl != null && node.ButtonControl.ActualHeight > 0
                    ? node.ButtonControl.ActualHeight
                    : advancedSettings.NormalNodeHeight;

                bounds.Union(new Rect(node.Position.X - w / 2, node.Position.Y - h / 2, w, h));
            }

            if (bounds.IsEmpty)
                return new Rect(0, 0, 100, 100);

            bounds.Inflate(padding, padding);
            return bounds;
        }

        private void SaveImageBtn_Click(object sender, RoutedEventArgs e)
        {
            if (currentNodes == null || currentNodes.Count == 0)
            {
                MessageBox.Show("There is no map to save yet.", "Save Image", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SaveFileDialog dialog = new SaveFileDialog
            {
                Filter = "PNG Image (*.png)|*.png",
                DefaultExt = ".png"
            };

            if (dialog.ShowDialog(this) != true)
                return;

            try
            {
                // Rebuild the whole map on a separate canvas that is exactly the size of the
                // map, then render that. It is independent of the on-screen canvas, its camera
                // margin, scrolling, zoom and window size.
                Rect bounds = GetMapBounds(30);
                Vector offset = new Vector(-bounds.X, -bounds.Y);

                // 2x resolution for crisp text, capped so huge maps stay renderable.
                double scale = Math.Min(2.0, 16000.0 / Math.Max(bounds.Width, bounds.Height));
                int pixelWidth = Math.Max(1, (int)Math.Ceiling(bounds.Width * scale));
                int pixelHeight = Math.Max(1, (int)Math.Ceiling(bounds.Height * scale));

                Canvas exportCanvas = new Canvas
                {
                    Width = pixelWidth / scale,
                    Height = pixelHeight / scale,
                    Background = GetBrush(advancedSettings.BackgroundColor)
                };

                foreach (MapNode node in currentNodes)
                    foreach (MapNode child in node.Children)
                        DrawConnection(node, child, exportCanvas, offset);

                foreach (MapNode node in currentNodes)
                    AddNodeButton(node, exportCanvas, offset, true);

                Size size = new Size(exportCanvas.Width, exportCanvas.Height);
                exportCanvas.Measure(size);
                exportCanvas.Arrange(new Rect(size));
                exportCanvas.UpdateLayout();

                RenderTargetBitmap bitmap = new RenderTargetBitmap(
                    pixelWidth,
                    pixelHeight,
                    96 * scale,
                    96 * scale,
                    PixelFormats.Pbgra32);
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


        // Collects everything that belongs in a .cmap file. No dialogs, no disk access,
        // so it can be reused later for autosave and undo snapshots.
        private MapSaveData BuildSaveData()
        {
            MapSaveData saveData = new MapSaveData();

            saveData.Depth = (int)DepthSlider.Value;
            saveData.MaxBranches = (int)MaxBranchSlider.Value;

            saveData.SeedText = SeedBox.Text;
            saveData.Seed = seed;

            saveData.Zoom = ZoomSlider.Value;
            saveData.Linearity = LinearitySlider.Value;
            saveData.MaxNodesPerLevel = (int)MaxNodesPerLevelSlider.Value;
            saveData.AdvancedSettings = advancedSettings;

            saveData.NodeWeights = new Dictionary<int, int>();

            saveData.NodeWeights[(int)NodeType.RandomEvent] =
                (int)WeightRandomEvent.Value;

            saveData.CustomNodeNames =
                new Dictionary<int, string>();

            foreach (KeyValuePair<NodeType, string> pair in customNodeNames)
            {
                saveData.CustomNodeNames[(int)pair.Key] = pair.Value;
            }

            saveData.Nodes = new List<SavedNode>();

            foreach (MapNode node in currentNodes)
            {
                SavedNode savedNode = new SavedNode();

                savedNode.Type = (int)node.Type;
                savedNode.CustomTypeId = node.CustomTypeId;
                savedNode.Name = node.Name;
                savedNode.X = node.Position.X;
                savedNode.Y = node.Position.Y;
                savedNode.Level = node.Level;
                savedNode.Note = node.Note;
                savedNode.Children = new List<int>();

                savedNode.RandomEventResolved = node.RandomEventResolved;
                savedNode.RandomEventResolvedType = (int)node.RandomEventResolvedType;
                savedNode.RandomEventResolvedCustomTypeId = node.RandomEventResolvedCustomTypeId;
                savedNode.RandomEventScenario = node.RandomEventScenario;
                savedNode.RandomEventRevealed = node.RandomEventRevealed;

                foreach (MapNode child in node.Children)
                {
                    int childIndex = currentNodes.IndexOf(child);

                    if (childIndex >= 0)
                    {
                        savedNode.Children.Add(childIndex);
                    }
                }

                saveData.Nodes.Add(savedNode);
            }

            saveData.RandomEventSpecialWeight = randomEventSpecialWeight;
            saveData.RandomEventNodeWeight = randomEventNodeWeight;

            saveData.RandomEventBattleWeight = randomEventBattleWeight;
            saveData.RandomEventMiniBossWeight = randomEventMiniBossWeight;
            saveData.RandomEventChestWeight = randomEventChestWeight;
            saveData.RandomEventShopWeight = randomEventShopWeight;
            saveData.RandomEventAnvilWeight = randomEventAnvilWeight;
            saveData.RandomEventScientistWeight = randomEventScientistWeight;
            saveData.RandomEventCampfireWeight = randomEventCampfireWeight;

            saveData.RandomEvents = new List<RandomEventSaveData>();

            saveData.CustomNodeTypes = customNodeTypes;

            foreach (RandomEventScenario scenario in randomEventScenarios)
            {
                saveData.RandomEvents.Add(
                    new RandomEventSaveData
                    {
                        Text = scenario.Text,
                        Weight = scenario.Weight
                    });
            }

            // Images go last; MapSaveData declares Images as its final property so the
            // data ends up at the bottom of the file.
            PruneUnusedImages();
            saveData.Images = new Dictionary<string, byte[]>(imageStore);

            return saveData;
        }

        // forceDialog = true is "Save As". Otherwise saves straight to the open file,
        // asking for a location only if the map has never been saved.
        private bool SaveMap(bool forceDialog)
        {
            string path = currentFilePath;

            if (forceDialog || string.IsNullOrEmpty(path))
            {
                SaveFileDialog dialog = new SaveFileDialog();
                dialog.Filter = "Commoners Map (*.cmap)|*.cmap|JSON Files (*.json)|*.json";
                dialog.DefaultExt = ".cmap";

                if (!string.IsNullOrEmpty(path))
                {
                    dialog.InitialDirectory = System.IO.Path.GetDirectoryName(path);
                    dialog.FileName = System.IO.Path.GetFileName(path);
                }

                if (dialog.ShowDialog(this) != true)
                    return false;

                path = dialog.FileName;
            }

            try
            {
                string json = JsonConvert.SerializeObject(
                    BuildSaveData(),
                    Newtonsoft.Json.Formatting.Indented);

                File.WriteAllText(path, json);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not save the map:\n" + ex.Message, "Save", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            currentFilePath = path;
            UpdateWindowTitle();
            return true;
        }

        private void UpdateWindowTitle()
        {
            string title = "The Commoners Map";

            if (!string.IsNullOrEmpty(currentFilePath))
                title += " - " + System.IO.Path.GetFileName(currentFilePath);

            if (pendingAddConnectionNode != null)
                title += "   [Add Connection: click the target node, Esc to cancel]";
            else if (pendingRemoveConnectionNode != null)
                title += "   [Remove Connection: click a connected node, Esc to cancel]";

            Title = title;
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

            if (ctrl && e.Key == Key.S)
            {
                SaveMap(shift);          // Ctrl+S = Save, Ctrl+Shift+S = Save As
                e.Handled = true;
                return;
            }

            if (ctrl && e.Key == Key.O)
            {
                LoadMap();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape &&
                (pendingAddConnectionNode != null || pendingRemoveConnectionNode != null))
            {
                pendingAddConnectionNode = null;
                pendingRemoveConnectionNode = null;
                ResetNodeBorders();
                e.Handled = true;
                return;
            }

            base.OnPreviewKeyDown(e);
        }

        // ---------------- node type images ----------------

        private static BitmapImage DecodeImage(byte[] data)
        {
            if (data == null || data.Length == 0)
                return null;

            try
            {
                BitmapImage image = new BitmapImage();

                using (MemoryStream stream = new MemoryStream(data))
                {
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                }

                image.Freeze();
                return image;
            }
            catch
            {
                return null;
            }
        }

        private BitmapImage GetTypeImage(string imageId)
        {
            if (string.IsNullOrEmpty(imageId))
                return null;

            BitmapImage cached;
            if (imageCache.TryGetValue(imageId, out cached))
                return cached;

            byte[] data;
            if (!imageStore.TryGetValue(imageId, out data))
                return null;

            BitmapImage image = DecodeImage(data);
            imageCache[imageId] = image;
            return image;
        }

        private void PruneUnusedImages()
        {
            HashSet<string> used = new HashSet<string>(
                customNodeTypes
                    .Where(x => !string.IsNullOrEmpty(x.ImageId))
                    .Select(x => x.ImageId));

            foreach (string id in imageStore.Keys.ToList())
            {
                if (!used.Contains(id))
                {
                    imageStore.Remove(id);
                    imageCache.Remove(id);
                }
            }
        }

        // Replaces the button's text with the node type's image, if it has one.
        private void ApplyNodeImage(MapNode node, Button btn)
        {
            if (string.IsNullOrWhiteSpace(node.CustomTypeId))
                return;

            CustomNodeTypeDefinition type = FindCustomType(node.CustomTypeId);
            if (type == null || string.IsNullOrEmpty(type.ImageId))
                return;

            BitmapImage image = GetTypeImage(type.ImageId);
            if (image == null || image.PixelWidth <= 0 || image.PixelHeight <= 0)
                return;

            bool circle = string.Equals(advancedSettings.NodeShape, "Circle", StringComparison.OrdinalIgnoreCase);
            bool crop = string.Equals(type.ImageMode, "Crop", StringComparison.OrdinalIgnoreCase);

            // Space inside the 1px border.
            double innerWidth = Math.Max(1, btn.Width - 2);
            double innerHeight = Math.Max(1, btn.Height - 2);
            double imageWidth = image.PixelWidth;
            double imageHeight = image.PixelHeight;

            double scale;
            if (crop)
            {
                // Smallest size that still covers the whole node: no empty space, centered.
                scale = Math.Max(innerWidth / imageWidth, innerHeight / imageHeight);
            }
            else if (circle)
            {
                // Largest size where the whole image (its corners) still fits inside the circle.
                double diameter = Math.Min(innerWidth, innerHeight);
                scale = diameter / Math.Sqrt(imageWidth * imageWidth + imageHeight * imageHeight);
            }
            else
            {
                // Largest size where the whole image fits inside the box.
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
            btn.ToolTip = string.IsNullOrWhiteSpace(node.Name) ? type.Name : node.Name;
        }


        private void SaveBtn_Click(object sender, RoutedEventArgs e)
        {
            SaveMap(false);
        }

        private void SaveAsBtn_Click(object sender, RoutedEventArgs e)
        {
            SaveMap(true);
        }

        private void LoadMap()
        {
            OpenFileDialog dialog = new OpenFileDialog();
            dialog.Filter = "Commoners Map (*.cmap)|*.cmap|JSON Files (*.json)|*.json";

            if (dialog.ShowDialog(this) != true)
                return;

            MapSaveData saveData;

            try
            {
                string json = File.ReadAllText(dialog.FileName);
                saveData = JsonConvert.DeserializeObject<MapSaveData>(json);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not open the map:\n" + ex.Message, "Load", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (saveData == null)
                return;

            ApplySaveData(saveData);

            currentFilePath = dialog.FileName;
            UpdateWindowTitle();
        }

        private void ApplySaveData(MapSaveData saveData)
        {
            // Images must be in place before any node buttons are built.
            imageStore = saveData.Images ?? new Dictionary<string, byte[]>();
            imageCache.Clear();

            advancedSettings = saveData.AdvancedSettings ?? new AdvancedSettings();
            ApplyAdvancedSettingsToControls();

            DepthSlider.Value = saveData.Depth;
            MaxBranchSlider.Value = saveData.MaxBranches;

            SeedBox.Text = saveData.SeedText;
            seed = saveData.Seed;

            ZoomSlider.Value = saveData.Zoom;
            LinearitySlider.Value = saveData.Linearity;
            MaxNodesPerLevelSlider.Value = saveData.MaxNodesPerLevel;

            if (saveData.NodeWeights != null)
            {
                if (saveData.NodeWeights.ContainsKey((int)NodeType.RandomEvent))
                    WeightRandomEvent.Value =
                        saveData.NodeWeights[(int)NodeType.RandomEvent];
            }

            customNodeTypes = saveData.CustomNodeTypes ?? new List<MainWindow.CustomNodeTypeDefinition>();
            EnsureDefaultNodeTypes();
            RefreshCustomWeightControls();

            randomEventSpecialWeight =
                saveData.RandomEventSpecialWeight;

            randomEventNodeWeight =
                saveData.RandomEventNodeWeight;

            randomEventBattleWeight =
                saveData.RandomEventBattleWeight;

            randomEventMiniBossWeight =
                saveData.RandomEventMiniBossWeight;

            randomEventChestWeight =
                saveData.RandomEventChestWeight;

            randomEventShopWeight =
                saveData.RandomEventShopWeight;

            randomEventAnvilWeight =
                saveData.RandomEventAnvilWeight;

            randomEventScientistWeight =
                saveData.RandomEventScientistWeight;

            randomEventCampfireWeight =
                saveData.RandomEventCampfireWeight;

            customNodeNames.Clear();

            if (saveData.CustomNodeNames != null)
            {
                foreach (KeyValuePair<int, string> pair
                    in saveData.CustomNodeNames)
                {
                    customNodeNames[(NodeType)pair.Key] = pair.Value;
                }
            }

            randomEventScenarios.Clear();

            if (saveData.RandomEvents != null)
            {
                foreach (RandomEventSaveData savedEvent in saveData.RandomEvents)
                {
                    randomEventScenarios.Add(
                        new RandomEventScenario(
                            savedEvent.Text,
                            savedEvent.Weight));
                }
            }

            LoadSavedNodes(saveData.Nodes);
        }
        private void LoadBtn_Click(object sender, RoutedEventArgs e)
        {
            LoadMap();
        }
        private void LoadSavedNodes(List<SavedNode> savedNodes)
        {
            currentNodes.Clear();

            if (savedNodes == null)
                return;

            // Create all nodes first
            for (int i = 0; i < savedNodes.Count; i++)
            {
                SavedNode saved = savedNodes[i];

                MapNode node = new MapNode();

                node.Type = (NodeType)saved.Type;
                node.CustomTypeId = saved.CustomTypeId;
                node.Name = saved.Name;
                node.Position = new Point(saved.X, saved.Y);
                node.Level = saved.Level;
                node.Note = saved.Note;
                node.Children = new List<MapNode>();
                node.Parent = null;
                node.ParentCount = 0;

                node.RandomEventResolved = saved.RandomEventResolved;
                node.RandomEventResolvedType = (NodeType)saved.RandomEventResolvedType;
                node.RandomEventResolvedCustomTypeId = saved.RandomEventResolvedCustomTypeId;
                node.RandomEventScenario = saved.RandomEventScenario;
                node.RandomEventRevealed = saved.RandomEventRevealed;

                currentNodes.Add(node);
            }

            // Recreate connections
            for (int i = 0; i < savedNodes.Count; i++)
            {
                SavedNode saved = savedNodes[i];
                MapNode node = currentNodes[i];

                if (saved.Children == null)
                    continue;

                foreach (int childIndex in saved.Children)
                {
                    if (childIndex >= 0 &&
                        childIndex < currentNodes.Count)
                    {
                        MapNode child = currentNodes[childIndex];

                        node.Children.Add(child);
                        child.ParentCount++;

                        if (child.Parent == null)
                        {
                            child.Parent = node;
                        }
                    }
                }
            }

            ExpandCanvasAroundLoadedMap();
            MapCanvas.UpdateLayout();
            MainScroll.UpdateLayout();
            PositionCameraAtStart();
        }

        private void EditNodeNote(MapNode node)
        {
            Window window = new Window();

            window.Title = "Note - " + NodeLabel(node);
            window.Width = 450;
            window.Height = 300;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.Owner = this;

            Grid grid = new Grid();
            grid.Margin = new Thickness(10);

            RowDefinition row1 = new RowDefinition();
            row1.Height = new GridLength(1, GridUnitType.Star);

            RowDefinition row2 = new RowDefinition();
            row2.Height = GridLength.Auto;

            grid.RowDefinitions.Add(row1);
            grid.RowDefinitions.Add(row2);

            TextBox textBox = new TextBox();

            textBox.Text = node.Note;
            textBox.AcceptsReturn = true;
            textBox.TextWrapping = TextWrapping.Wrap;
            textBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;

            Grid.SetRow(textBox, 0);

            Button saveButton = new Button();
            saveButton.Content = "Save Note";
            saveButton.Height = 30;
            saveButton.Margin = new Thickness(0, 10, 0, 0);

            saveButton.Click += delegate
            {
                node.Note = textBox.Text;

                window.DialogResult = true;
                window.Close();
            };

            Grid.SetRow(saveButton, 1);

            grid.Children.Add(textBox);
            grid.Children.Add(saveButton);

            window.Content = grid;

            window.ShowDialog();
        }

        private void ShowNodeNote(MapNode node)
        {
            string text =
                "Node: " + NodeLabel(node) +
                "\n(Level " + node.Level + ")";

            if (!string.IsNullOrWhiteSpace(node.Note))
            {
                text += "\n\n" + node.Note;
            }

            MessageBox.Show(
                text,
                NodeLabel(node),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void MapCanvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            // If the right-click came from a node button,
            // let that node's context menu handle it.
            DependencyObject source = e.OriginalSource as DependencyObject;

            while (source != null)
            {
                if (source is Button)
                {
                    return;
                }

                source = VisualTreeHelper.GetParent(source);
            }

            Point position = e.GetPosition(MapCanvas);

            ContextMenu menu = new ContextMenu();

            MenuItem addNodeItem = new MenuItem();
            addNodeItem.Header = "Add Node";

            MenuItem randomEventItem = new MenuItem();
            randomEventItem.Header = "Random Event";
            randomEventItem.Click += delegate
            {
                AddManualNode(NodeType.RandomEvent, position);
            };
            MenuItem endItem = new MenuItem();
            endItem.Header = "End";
            endItem.Click += delegate
            {
                AddManualNode(NodeType.End, position);
            };

            foreach (CustomNodeTypeDefinition customType in customNodeTypes)
            {
                MenuItem customItem = new MenuItem
                {
                    Header = customType.Name
                };
                customItem.Click += delegate
                {
                    AddManualCustomNode(customType.Id, position);
                };
                addNodeItem.Items.Add(customItem);
            }

            addNodeItem.Items.Add(randomEventItem);
            addNodeItem.Items.Add(endItem);

            menu.Items.Add(addNodeItem);

            menu.IsOpen = true;

            e.Handled = true;
        }
        private void AddManualNode(NodeType type, Point position)
        {

            MapNode node = new MapNode();

            node.Type = type;
            node.Position = position;
            node.Level = 0;
            node.Children = new List<MapNode>();
            node.Parent = null;
            node.ParentCount = 0;
            node.Note = "";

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
                Note = ""
            };

            currentNodes.Add(node);
            RefreshMap();
        }

    }
    public class MapSaveData
    {
        public int Depth { get; set; }
        public int MaxBranches { get; set; }

        public string SeedText { get; set; }
        public int Seed { get; set; }

        public double Zoom { get; set; }
        public double Linearity { get; set; }
        public int MaxNodesPerLevel { get; set; }
        public MainWindow.AdvancedSettings AdvancedSettings { get; set; }

        public Dictionary<int, int> NodeWeights { get; set; }

        public Dictionary<int, string> CustomNodeNames { get; set; }
        public List<MainWindow.CustomNodeTypeDefinition> CustomNodeTypes { get; set; }

        public List<string> RandomEventScenarios { get; set; }

        public List<SavedNode> Nodes { get; set; }

        public double RandomEventSpecialWeight { get; set; }
        public double RandomEventNodeWeight { get; set; }

        public double RandomEventBattleWeight { get; set; }
        public double RandomEventMiniBossWeight { get; set; }
        public double RandomEventChestWeight { get; set; }
        public double RandomEventShopWeight { get; set; }
        public double RandomEventAnvilWeight { get; set; }
        public double RandomEventScientistWeight { get; set; }
        public double RandomEventCampfireWeight { get; set; }

        public List<RandomEventSaveData> RandomEvents { get; set; }

        // Keep this LAST: it is serialized in declaration order, so the (large) base64
        // image data ends up at the bottom of the .cmap file.
        public Dictionary<string, byte[]> Images { get; set; }
    }

    public class RandomEventSaveData
    {
        public string Text { get; set; }
        public double Weight { get; set; }
    }

    public class SavedNode
    {
        public int Type { get; set; }
        public string CustomTypeId { get; set; }
        public string Name { get; set; }

        public double X { get; set; }
        public double Y { get; set; }

        public int Level { get; set; }

        public string Note { get; set; }

        public List<int> Children { get; set; }

        public bool RandomEventResolved { get; set; }
        public int RandomEventResolvedType { get; set; }
        public string RandomEventResolvedCustomTypeId { get; set; }
        public string RandomEventScenario { get; set; }
        public bool RandomEventRevealed { get; set; }
    }



}