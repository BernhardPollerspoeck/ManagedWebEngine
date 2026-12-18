using ManagedWebEngine.Accessibility;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The accessibility tree of the page (<see cref="AccessibilityTree"/>): computed on request from the top-level document and
/// its fragments of the last frame; once the host asked for it, the rendering update compares the tree after every frame and sends the nodes
/// that changed (<see cref="AccessibilityTreeChanged"/>), so updates come at most once per frame.
/// </summary>
internal sealed partial class Page
{
    private readonly AccessibilityTreeBuilder _accessibility = new(InputState.IsFocusable);

    // The nodes the host knows, by id; null until the host asks for the tree.
    private Dictionary<int, AccessibilityNode>? _accessibilityNodes;
    private IReadOnlyDictionary<int, Node> _accessibilityTargets = new Dictionary<int, Node>();

    /// <summary>Publishes the whole tree (empty without a document) and starts the updates after every frame.</summary>
    public void PublishAccessibilityTree(long requestId)
    {
        var nodes = BuildAccessibilityTree();
        _accessibilityNodes = nodes.ToDictionary(node => node.Id);
        Publish(new AccessibilityTree(_id, requestId, nodes));
    }

    /// <summary>
    /// Performs an action on a node of the last published tree: Focus moves the focus to it (if focusable), Click is its
    /// default action (the focus for a focusable node, <see cref="LinkClicked"/> for a link, the file picker for a file input), ScrollIntoView scrolls the
    /// viewport so its bounds are visible. Unknown ids and nodes no longer in the document are ignored.
    /// </summary>
    public void PerformAccessibilityAction(int nodeId, AccessibilityAction action)
    {
        if (!_accessibilityTargets.TryGetValue(nodeId, out var target) || !target.IsConnected)
        {
            return;
        }

        var element = target as Element ?? target.ParentElement;
        switch (action)
        {
            case AccessibilityAction.Focus when element is not null:
                FocusTopElement(element, visible: true);
                break;

            case AccessibilityAction.Click when element is not null:
                Activate(_top);
                FocusTopElement(element, visible: false);
                if (_top.BaseUrl is { } baseUrl && ResolveLink(element, baseUrl) is { } link)
                {
                    FollowLink(_top, element, link);
                }
                else if (element.LocalName == "input" && Forms.InputType(element) == "file" && !Forms.IsDisabled(element))
                {
                    // The default action of a file input is its picker (#1273), so a screen reader or an agent can choose files.
                    RequestFiles(_top, element);
                }

                break;

            case AccessibilityAction.ScrollIntoView when _accessibilityNodes?.GetValueOrDefault(nodeId) is { } node:
                var viewport = Viewport;
                var scroll = _top.Scroll;
                var x = node.X < scroll.X || node.X + node.Width > scroll.X + viewport.Width ? node.X : scroll.X;
                var y = node.Y < scroll.Y || node.Y + node.Height > scroll.Y + viewport.Height ? node.Y : scroll.Y;
                ScrollTo(new Point(x, y));
                break;
        }
    }

    /// <summary>
    /// Chooses options of the select of a node of the last published tree as a user does (<see cref="SelectOptions"/>): each
    /// choice is an option's value or else its label; a single select takes one choice, a multiple select exactly the options
    /// chosen. If the selection changed, <c>input</c> and <c>change</c> fire at the select. Answers with
    /// <see cref="OptionsSelected"/>; nothing changes when it carries an error.
    /// </summary>
    public void ChooseOptions(SelectOptions request)
    {
        Publish(new OptionsSelected(_id, request.RequestId, ChooseOptions(request.Node, request.Choices)));
    }

    private string? ChooseOptions(int nodeId, OptionChoice[] choices)
    {
        if (!_accessibilityTargets.TryGetValue(nodeId, out var target) || !target.IsConnected)
        {
            return "The node is no longer on the page.";
        }

        if (target is not Element { IsHtml: true, LocalName: "select" } select)
        {
            return "The node is not a select.";
        }

        if (Forms.IsDisabled(select))
        {
            return "The select is disabled.";
        }

        var multiple = select.HasAttribute("multiple");
        if (!multiple && choices.Length != 1)
        {
            return "A select without multiple takes exactly one option.";
        }

        var options = Forms.Options(select);
        var chosen = new List<Element>();
        foreach (var choice in choices)
        {
            var text = choice.Text;
            var option = options.FirstOrDefault(o => Forms.OptionValue(o) == text) ?? options.FirstOrDefault(o => Forms.OptionLabel(o) == text);
            if (option is null)
            {
                return $"No option has the value or label \"{text}\".";
            }

            if (Forms.IsDisabled(option))
            {
                return $"The option \"{text}\" is disabled.";
            }

            if (!chosen.Contains(option))
            {
                chosen.Add(option);
            }
        }

        Forms.SelectStateOf(select);
        var before = options.Select(o => o.FormState!.Selected).ToArray();
        if (chosen.Count == 0)
        {
            foreach (var option in options)
            {
                option.FormState!.Selected = false;
            }
        }
        else
        {
            Forms.SelectOption(select, chosen[0]);
            foreach (var option in chosen.Skip(1))
            {
                Forms.SelectOption(select, option, add: true);
            }
        }

        if (!options.Select(o => o.FormState!.Selected).SequenceEqual(before))
        {
            UserChanged(select);
            select.DispatchEvent(new Event("input") { Bubbles = true, Composed = true, IsTrusted = true });
            select.DispatchEvent(new Event("change") { Bubbles = true, IsTrusted = true });
        }

        return null;
    }

    // The focus moves to an element of the top-level document (if focusable), which becomes the focused context; a text
    // field's caret starts blinking.
    private void FocusTopElement(Element element, bool visible)
    {
        _top.Input.FocusElement(element, visible);
        if (_top.Input.Focused == element)
        {
            _focusedContext = _top;
        }

        UpdateCaret();
    }

    // After a frame: the changed and the removed nodes since the tree the host knows, if it asked for one.
    private void UpdateAccessibilityTree(Document? document)
    {
        if (_accessibilityNodes is not { } known || document is null)
        {
            return;
        }

        var snapshot = _accessibility.Build(document, _top.Fragments);
        _accessibilityTargets = snapshot.Targets;
        var changed = snapshot.Nodes.Where(node => !known.TryGetValue(node.Id, out var old) || old != node).ToArray();
        var current = snapshot.Nodes.ToDictionary(node => node.Id);
        var removed = known.Keys.Where(id => !current.ContainsKey(id)).Order().ToArray();
        _accessibilityNodes = current;
        if (changed.Length > 0 || removed.Length > 0)
        {
            Publish(new AccessibilityTreeChanged(_id, changed, removed));
        }
    }

    private AccessibilityNode[] BuildAccessibilityTree()
    {
        if (_top.Document is not { } document)
        {
            _accessibilityTargets = new Dictionary<int, Node>();
            return [];
        }

        var snapshot = _accessibility.Build(document, _top.Fragments);
        _accessibilityTargets = snapshot.Targets;
        return snapshot.Nodes;
    }
}
