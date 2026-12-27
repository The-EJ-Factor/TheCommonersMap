#!/usr/bin/env python3
"""
Adds the Generation Rules feature hooks to your project.
Run from the folder that contains MainWindow.xaml.cs (after replacing MainWindow.Features.cs):

    python patch_generation_rules.py

Writes *.bak backups first. If any expected spot is missing, nothing is changed.
"""
import os, re, shutil, sys

HERE = os.path.dirname(os.path.abspath(__file__))
CS = os.path.join(HERE, "MainWindow.xaml.cs")
XAML = os.path.join(HERE, "MainWindow.xaml")
errors = []


def read(p):
    with open(p, "r", encoding="utf-8-sig", newline="") as f:
        return f.read()


def bom(p):
    with open(p, "rb") as f:
        return f.read(3) == b"\xef\xbb\xbf"


def write(p, text, b):
    with open(p, "w", encoding="utf-8-sig" if b else "utf-8", newline="") as f:
        f.write(text)


def once(text, old, new, label):
    n = text.count(old)
    if n != 1:
        errors.append("%s: expected 1 match, found %d" % (label, n))
        return text
    return text.replace(old, new)


def patch_cs(t):
    t = once(t, "public double RandomEventWeight { get; set; }",
             "public double RandomEventWeight { get; set; }\n\n"
             "            // generation rules (0 = no limit)\n"
             "            public int MinRow { get; set; }\n"
             "            public int MaxRow { get; set; }\n"
             "            public int KeepClearOfEnd { get; set; }\n"
             "            public int MaxPerRow { get; set; }\n"
             "            public int MaxPerMap { get; set; }\n"
             "            public int MinPerMap { get; set; }\n"
             "            public bool NoRepeatLinked { get; set; }",
             "CustomNodeTypeDefinition")
    t = once(t, "var allLevels = new List<List<MapNode>>(levels);",
             "var allLevels = new List<List<MapNode>>(levels);\n            ApplyGenerationRules(allLevels);",
             "GenerateMap hook")
    t = once(t, "public LandmarkStyle EndTemplate { get; set; }",
             "public LandmarkStyle EndTemplate { get; set; }\n        public List<RowRule> RowRules { get; set; }",
             "MapSaveData.RowRules")
    t = once(t, "saveData.EndTemplate = endTemplate;",
             "saveData.EndTemplate = endTemplate;\n            saveData.RowRules = rowRules;",
             "BuildSaveData")
    t = once(t, "endTemplate = saveData.EndTemplate;",
             "endTemplate = saveData.EndTemplate;\n            rowRules = saveData.RowRules ?? new List<RowRule>();",
             "ApplySaveData")
    return t


def patch_xaml(t):
    return once(t,
        '<Button x:Name="EditRandomEventsBtn" Content="Random Events" Click="EditRandomEventsBtn_Click"/>',
        '<Button x:Name="EditRandomEventsBtn" Content="Random Events" Margin="0,0,6,0" Click="EditRandomEventsBtn_Click"/>\n'
        '                <Button x:Name="GenerationRulesBtn" Content="Generation Rules" Click="GenerationRulesBtn_Click"/>',
        "xaml button")


def main():
    for p in (CS, XAML):
        if not os.path.exists(p):
            sys.exit("Missing " + p + " - run this from your project folder.")
    cs, xaml = read(CS), read(XAML)
    if "MinPerMap" in cs:
        sys.exit("Already patched. Nothing to do.")
    new_cs, new_xaml = patch_cs(cs), patch_xaml(xaml)
    if errors:
        print("Nothing was changed. Problems found:")
        for e in errors:
            print("  - " + e)
        sys.exit(1)
    for p in (CS, XAML):
        shutil.copyfile(p, p + ".gr.bak")
    write(CS, new_cs, bom(CS))
    write(XAML, new_xaml, bom(XAML))
    print("Done. Backups saved as *.gr.bak. Rebuild the project.")


if __name__ == "__main__":
    main()