using static ShortcutExpert.Detection.NativeUia;
using static ShortcutExpert.Detection.ShellAutomationTree;

namespace ShortcutExpert.Detection;

internal sealed class ShellSearchRowText(nint walker, ShellSearchBudget budget)
{
    private readonly record struct Branch(int Depth, int Group, int Parent);

    private readonly record struct LabelAt(string Text, Branch Branch);

    private int group;

    internal bool Read(nint row, Rectangle bounds, out string[]? labels)
    {
        List<LabelAt> text = new(2);
        bool complete = ReadBranch(row, bounds, text, new(0, 0, -1));
        labels = complete ? SeparateLabels(text) : null;
        return complete;
    }

    // A title and snippet in the same group do not supply a separate type.
    private static string[]? SeparateLabels(List<LabelAt> text) =>
        text is [var title, var kind] && SiblingGroups(title.Branch, kind.Branch)
            ? [title.Text, kind.Text]
            : null;

    private static bool SiblingGroups(Branch title, Branch kind) =>
        title.Group != kind.Group && title.Parent >= 0 && title.Parent == kind.Parent;

    private bool ReadBranch(nint node, Rectangle bounds, List<LabelAt> text, Branch branch)
    {
        foreach (var child in Children(walker, node))
        {
            if (!budget.Take(branch.Depth))
                return false;
            if (!ReadChild(child, bounds, text, branch))
                return false;
            if (text.Count >= 2)
                break;
        }
        return true;
    }

    private bool ReadChild(nint node, Rectangle bounds, List<LabelAt> text, Branch branch)
    {
        if (Offscreen(node))
            return true;
        switch (Type(node))
        {
            case ListItemType or ButtonType:
                return true;
            case 50020:
                var rect = Rectangle(node);
                if (!rect.IsEmpty && bounds.IntersectsWith(rect))
                    text.Add(new(Label(node).Trim(), branch));
                return true;
            default:
                return ReadBranch(node, bounds, text, new(branch.Depth + 1, ++group, branch.Group));
        }
    }
}
