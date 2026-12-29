#!/usr/bin/env python3
"""
Put this and MainWindow.Structure.cs in the folder with MainWindow.xaml.cs, then run:
    python patch_reshape.py
Writes *.reshape.bak backups. If any expected spot is missing, nothing is changed.
"""
import os, re, shutil, sys

HERE = os.path.dirname(os.path.abspath(__file__))
NAMES = ["MainWindow.Features.cs", "MainWindow.xaml.cs", "TheCommonersMap.csproj"]
errors, text = [], {}

for n in NAMES + ["MainWindow.Structure.cs"]:
    if not os.path.exists(os.path.join(HERE, n)):
        sys.exit("Missing " + n + " in this folder.")
for n in NAMES:
    with open(os.path.join(HERE, n), "r", encoding="utf-8-sig", newline="") as f:
        text[n] = f.read().replace("\r\n", "\n")
F, X, P = NAMES
if "ReshapeStructure(levels" in text[F]:
    sys.exit("Already patched.")


def swap(name, old, new):
    count = text[name].count(old)
    if count != 1:
        errors.append("%s: '%s' found %d times" % (name, old, count))
    else:
        text[name] = text[name].replace(old, new)


def after(name, old, extra):
    swap(name, old, old + "\n" + extra)


# ---- reshaping ----
swap(F, "public AdvancedRule Clone()", "public bool Reshape { get; set; }\n\n        public AdvancedRule Clone()")
after(F, "RepairAdvancedRules(c);", "            ReshapeStructure(levels, c);")
swap(F, "moves.Add(new KeyValuePair<MapNode, string>(subject, t.Id));",
     "if (!rule.Reshape) moves.Add(new KeyValuePair<MapNode, string>(subject, t.Id));")
# "links" rules only ask for as many as the neighbouring row can offer
swap(F, 'case "LinksOut": holds = n.Children.Count >= need; break;',
     'case "LinksOut": holds = n.Children.Count >= (r.Reshape && !r.MustNot ? Math.Min(need, c.Levels[row + 1].Count) : need); break;')
swap(F, 'case "LinksIn": holds = c.Parents[n].Count >= need; break;',
     'case "LinksIn": holds = c.Parents[n].Count >= (r.Reshape && !r.MustNot ? Math.Min(need, c.Levels[row - 1].Count) : need); break;')
after(F, "advEditor.Children.Add(scopeLine);",
      '            CheckBox reshapeBox = new CheckBox { Content = "Allow this rule to change the map structure (add/remove nodes and links)", Foreground = Brushes.White, Margin = new Thickness(0, 4, 0, 6) };\n'
      '            advEditor.Children.Add(reshapeBox);')
swap(F, "MustNot = mustBox.SelectedIndex == 1,",
     "Reshape = reshapeBox.IsChecked == true,\n                    MustNot = mustBox.SelectedIndex == 1,")
after(F, "toBox.Text = rule.ToRow.ToString();", "                reshapeBox.IsChecked = rule.Reshape;")
swap(F, 'return subject + " " + must + " " + body + rows;',
     'return subject + " " + must + " " + body + rows + (r.Reshape ? "  [reshapes]" : "");')

# ---- edits being lost ----
# Save now keeps edits to the selected rule even if "Update Rule" wasn't clicked
swap(F, "if (!captureTagRules(true))",
     "int ai = advList.SelectedIndex;\n"
     "                if (ai >= 0 && ai < advWorking.Count)\n"
     "                {\n"
     "                    AdvancedRule editedAdv = readAdv();\n"
     "                    if (editedAdv == null) return;\n"
     "                    advWorking[ai] = editedAdv;\n"
     "                }\n"
     "                RowRule selectedRow = currentRule();\n"
     "                if (selectedRow != null)\n"
     "                {\n"
     "                    RowRule editedRow = readEditor();\n"
     "                    if (editedRow == null) return;\n"
     "                    working[working.IndexOf(selectedRow)] = editedRow;\n"
     "                }\n\n"
     "                if (!captureTagRules(true))")
# switching tabs no longer reloads over unsaved row-rule edits
pattern = r"buildPool\(\);\s*RowRule rule = currentRule\(\);\s*if \(rule != null\)\s*loadEditor\(rule\);"
text[F], count = re.subn(pattern, "buildPool();", text[F])
if count != 1:
    errors.append("tab reload: found %d times" % count)
# Node Types list refreshes after an edit
swap(X, "edit.Click += (s2, e2) => EditCustomNodeType(list.SelectedItem as CustomNodeTypeDefinition);",
     "edit.Click += (s2, e2) => { EditCustomNodeType(list.SelectedItem as CustomNodeTypeDefinition); list.Items.Refresh(); };")

# ---- saving rules to the .cmap (skipped if you already pasted these) ----
if "saveData.AdvancedRules" not in text[X]:
    after(X, "public LandmarkStyle RandomEventLook { get; set; }",
          "        public List<TagRule> TagRules { get; set; }\n"
          "        public List<AdvancedRule> AdvancedRules { get; set; }\n"
          "        public MainWindow.CustomNodeTypeDefinition RandomEventRules { get; set; }")
    after(X, "saveData.RandomEventLook = randomEventLook;",
          "            saveData.TagRules = tagRules;\n"
          "            saveData.AdvancedRules = advancedRules;\n"
          "            saveData.RandomEventRules = randomEventRules;")
    after(X, "randomEventLook = saveData.RandomEventLook;",
          "            tagRules = saveData.TagRules ?? new List<TagRule>();\n"
          "            advancedRules = saveData.AdvancedRules ?? new List<AdvancedRule>();\n"
          "            randomEventRules = saveData.RandomEventRules\n"
          '                ?? new CustomNodeTypeDefinition { Id = RandomEventId, Name = "Random Event", Color = "White" };')

swap(P, '<Compile Include="MainWindow.Features.cs" />',
     '<Compile Include="MainWindow.Features.cs" />\n    <Compile Include="MainWindow.Structure.cs" />')

if errors:
    print("Nothing was changed:")
    for e in errors:
        print("  - " + e)
    sys.exit(1)

for n in NAMES:
    path = os.path.join(HERE, n)
    shutil.copyfile(path, path + ".reshape.bak")
    with open(path, "w", encoding="utf-8-sig", newline="") as f:
        f.write(text[n].replace("\n", "\r\n"))
print("Done. Rebuild the project.")