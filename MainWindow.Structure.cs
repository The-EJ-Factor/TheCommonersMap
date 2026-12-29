using System;
using System.Collections.Generic;
using System.Linq;

namespace TheCommonersMap
{
    // Lets advanced rules marked "can reshape" add or remove nodes and links.
    public partial class MainWindow
    {
        private void ReshapeStructure(List<List<MapNode>> levels, GenContext c)
        {
            List<AdvancedRule> rules = c.Advanced.Where(r => r.Reshape).ToList();
            if (rules.Count == 0)
                return;

            int maxOut = (int)MaxBranchSlider.Value;
            int width = (int)MaxNodesPerLevelSlider.Value;
            int end = c.EndRow;

            // 1. row sizes first, so the link pass sees the final rows
            for (int row = 1; row < end; row++)
                foreach (AdvancedRule rule in rules.Where(r => !r.MustNot && (r.Relation == "RowAtLeast" || r.Relation == "RowAtMost")))
                    for (int guard = 0; guard < 20; guard++)
                    {
                        MapNode subject = levels[row].FirstOrDefault(n => IsViolated(c, rule, n));
                        if (subject == null)
                            break;

                        bool changed = rule.Relation == "RowAtLeast"
                            ? TryAddNode(c, row, subject, maxOut, width)
                            : TryRemoveNode(c, row, maxOut);
                        if (!changed)
                            break;
                        c = Rebuild(c);
                    }

            // 2. links
            string[] linkRelations = { "LinksOut", "LinksIn", "DirectlyBelow", "DirectlyAbove", "LinkedTo" };
            for (int row = 1; row < end; row++)
                foreach (MapNode node in levels[row].ToList())
                    foreach (AdvancedRule rule in rules.Where(r => linkRelations.Contains(r.Relation)))
                        for (int guard = 0; guard < 12 && IsViolated(c, rule, node); guard++)
                        {
                            if (!TryChangeLink(c, rule, node, row, maxOut))
                                break;
                            c = Rebuild(c);
                        }

            // 3. let type swaps settle, and report whatever is still impossible
            lastRuleReport = null;
            RepairAdvancedRules(c);
        }

        private GenContext Rebuild(GenContext old)
        {
            GenContext c = BuildGenContext(old.Levels);
            c.RuleRows.UnionWith(old.RuleRows);
            c.Final.UnionWith(c.AllNodes);
            return c;
        }

        // 0 = left edge of the row, 1 = right edge
        private static double RowPosition(List<MapNode> row, MapNode node)
        {
            return (row.IndexOf(node) + 0.5) / row.Count;
        }

        private bool TryAddNode(GenContext c, int row, MapNode subject, int maxOut, int width)
        {
            List<MapNode> list = c.Levels[row];
            if (list.Count >= width || (row == c.EndRow - 1 && list.Count >= maxOut))
                return false;

            List<MapNode> above = c.Levels[row - 1];
            List<MapNode> below = c.Levels[row + 1];
            MapNode parent = above.OrderBy(p => p.Children.Count).FirstOrDefault(p => p.Children.Count < maxOut);
            if (parent == null)
                return false;

            double position = RowPosition(above, parent);
            MapNode child = below.OrderBy(x => Math.Abs(RowPosition(below, x) - position)).First();

            MapNode node = new MapNode { Level = row };
            AssignGeneratedType(node, RuleTypeId(subject));
            list.Insert(Math.Min(list.Count, (int)Math.Round(position * list.Count)), node);
            parent.Children.Add(node);
            node.Children.Add(child);

            if (!c.RuleRows.Contains(row))
            {
                string type = PickType(Rebuild(c), node, row, 2);
                if (type != null)
                    AssignGeneratedType(node, type);
            }
            return true;
        }

        private bool TryRemoveNode(GenContext c, int row, int maxOut)
        {
            List<MapNode> list = c.Levels[row];
            if (list.Count <= 1)
                return false;

            for (int i = list.Count - 1; i >= 0; i--)
            {
                MapNode dead = list[i];
                MapNode heir = list[i > 0 ? i - 1 : 1];
                List<MapNode> orphans = dead.Children
                    .Where(ch => !list.Any(o => o != dead && o.Children.Contains(ch)))
                    .ToList();
                if (heir.Children.Count + orphans.Count > maxOut)
                    continue;

                heir.Children.AddRange(orphans);
                foreach (MapNode p in c.Levels[row - 1])
                    if (p.Children.Remove(dead) && !p.Children.Contains(heir))
                        p.Children.Add(heir);
                list.RemoveAt(i);
                return true;
            }
            return false;
        }

        private bool TryChangeLink(GenContext c, AdvancedRule rule, MapNode node, int row, int maxOut)
        {
            bool down = rule.Relation == "LinksOut" || rule.Relation == "DirectlyBelow" || rule.Relation == "LinkedTo";
            bool up = rule.Relation == "LinksIn" || rule.Relation == "DirectlyAbove" || rule.Relation == "LinkedTo";
            bool anyTarget = rule.Relation == "LinksOut" || rule.Relation == "LinksIn";

            // every possible (parent, child) pair touching this node
            List<KeyValuePair<MapNode, MapNode>> pairs = new List<KeyValuePair<MapNode, MapNode>>();
            if (down)
                foreach (MapNode other in c.Levels[row + 1])
                    if (anyTarget || SelectorMatches(c, rule.TargetKind, rule.TargetValue, RuleTypeId(other)))
                        pairs.Add(new KeyValuePair<MapNode, MapNode>(node, other));
            if (up)
                foreach (MapNode other in c.Levels[row - 1])
                    if (anyTarget || SelectorMatches(c, rule.TargetKind, rule.TargetValue, RuleTypeId(other)))
                        pairs.Add(new KeyValuePair<MapNode, MapNode>(other, node));

            if (rule.MustNot)
            {
                foreach (KeyValuePair<MapNode, MapNode> p in pairs)
                    if (p.Key.Children.Contains(p.Value) && p.Key.Children.Count > 1 && c.Parents[p.Value].Count > 1)
                        return p.Key.Children.Remove(p.Value);
                return false;
            }

            List<KeyValuePair<MapNode, MapNode>> open = pairs
                .Where(p => !p.Key.Children.Contains(p.Value) && p.Key.Children.Count < maxOut)
                .OrderBy(p => Math.Abs(RowPosition(c.Levels[c.RowOf[p.Key]], p.Key) - RowPosition(c.Levels[c.RowOf[p.Value]], p.Value)))
                .ToList();
            if (open.Count == 0)
                return false;

            open[0].Key.Children.Add(open[0].Value);
            return true;
        }
    }
}