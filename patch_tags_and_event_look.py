#!/usr/bin/env python3
"""
Adds the hooks for tags, row-rule patterns and the editable Random Event.
Run from the folder that contains MainWindow.xaml.cs (after replacing MainWindow.Features.cs
and after patch_generation_rules.py):

    python patch_tags_and_event_look.py

Writes *.tag.bak backups first. If any expected spot is missing, nothing is changed.
"""
import os, shutil, sys

HERE = os.path.dirname(os.path.abspath(__file__))
CS = os.path.join(HERE, "MainWindow.xaml.cs")
errors = []


def read(p):
    with open(p, "r", encoding="utf-8-sig", newline="") as f:
        return f.read()


def bom(p):
    with open(p, "rb") as f:
        return f.read(3) == b"\xef\xbb\xbf"


def once(text, old, new, label):
    n = text.count(old)
    if n != 1:
        errors.append("%s: expected 1 match, found %d" % (label, n))
        return text
    return text.replace(old, new)


def main():
    if not os.path.exists(CS):
        sys.exit("Missing MainWindow.xaml.cs - run this from your project folder.")
    t = read(CS)
    if "RandomEventLook" in t:
        sys.exit("Already patched. Nothing to do.")

    t = once(t, "public bool NoRepeatLinked { get; set; }",
             "public bool NoRepeatLinked { get; set; }\n            public string Tags { get; set; }",
             "CustomNodeTypeDefinition.Tags")
    t = once(t, "public List<RowRule> RowRules { get; set; }",
             "public List<RowRule> RowRules { get; set; }\n        public LandmarkStyle RandomEventLook { get; set; }",
             "MapSaveData.RandomEventLook")
    t = once(t, "saveData.RowRules = rowRules;",
             "saveData.RowRules = rowRules;\n            saveData.RandomEventLook = randomEventLook;",
             "BuildSaveData")
    t = once(t, "rowRules = saveData.RowRules ?? new List<RowRule>();",
             "rowRules = saveData.RowRules ?? new List<RowRule>();\n            randomEventLook = saveData.RandomEventLook;",
             "ApplySaveData")
    t = once(t, 'case NodeType.RandomEvent: return "Random Event";',
             "case NodeType.RandomEvent: return RandomEventDisplayName();",
             "GetTypeDisplayName")

    if errors:
        print("Nothing was changed. Problems found:")
        for e in errors:
            print("  - " + e)
        sys.exit(1)

    shutil.copyfile(CS, CS + ".tag.bak")
    with open(CS, "w", encoding="utf-8-sig" if bom(CS) else "utf-8", newline="") as f:
        f.write(t)
    print("Done. Backup saved as MainWindow.xaml.cs.tag.bak. Rebuild the project.")


if __name__ == "__main__":
    main()