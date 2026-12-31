using System.Collections;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Client.Avalonia.Controls.Chat;

/// <summary>
/// The root of a message row. Its look is its control theme (ChatThemes); the classes it carries (mine, bubble,
/// seq-start and the others) pick the variants.
/// <para>
/// The parts of the row have named themes of their own, and a theme sees only its own control, never the root
/// above it. So a part that looks different by the state of its row sets <see cref="FollowsRowProperty"/>, most
/// often from its theme, and the root copies its state classes onto that part and keeps them in step. Each part
/// then checks only its own classes, instead of a style that every control of the chat would match and then walk
/// its ancestors for.
/// </para>
/// </summary>
public sealed class MessageRoot : Border
{
    // The classes of the root a part follows, and the class the part gets for each. Hovering the root becomes
    // "row-over", as a part cannot carry the pseudo-class of another control
    private static readonly Dictionary<string, string> RowClasses = new()
    {
        ["pending"] = "pending",
        ["mine"] = "mine",
        ["seq-start"] = "seq-start",
        ["seq-end"] = "seq-end",
        ["direct"] = "direct",
        ["bubble"] = "bubble",
        ["has-text"] = "has-text",
        ["has-link-preview"] = "has-link-preview",
        ["has-app-link"] = "has-app-link",
        ["has-opened-flyout"] = "has-opened-flyout",
        ["has-album"] = "has-album",
        ["has-reactions"] = "has-reactions",
        ["media-lead"] = "media-lead",
        ["media-end"] = "media-end",
        ["media-only"] = "media-only",
        ["pinned"] = "pinned",
        ["blocked"] = "blocked",
        [":pointerover"] = "row-over",
    };

    /// <summary>
    /// Set on a part of a row, usually by its theme: the part then carries the state classes of the nearest
    /// message root above it while it is in the visual tree.
    /// </summary>
    public static readonly AttachedProperty<bool> FollowsRowProperty =
        AvaloniaProperty.RegisterAttached<MessageRoot, Control, bool>("FollowsRow");

    // The root a part follows right now, so it can leave that root when it leaves the tree
    private static readonly AttachedProperty<MessageRoot?> FollowedRootProperty =
        AvaloniaProperty.RegisterAttached<MessageRoot, Control, MessageRoot?>("FollowedRoot");

    private readonly List<Control> _parts = [];

    static MessageRoot()
    {
        FollowsRowProperty.Changed.AddClassHandler<Control>(OnFollowsRowChanged);
    }

    public MessageRoot()
    {
        Classes.CollectionChanged += OnClassesChanged;
    }

    public static bool GetFollowsRow(Control part) => part.GetValue(FollowsRowProperty);
    public static void SetFollowsRow(Control part, bool value) => part.SetValue(FollowsRowProperty, value);

    private static void OnFollowsRowChanged(Control part, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.GetNewValue<bool>())
        {
            part.AttachedToVisualTree += OnPartAttached;
            part.DetachedFromVisualTree += OnPartDetached;
            if (part.IsAttachedToVisualTree())
                Follow(part);
        }
        else
        {
            part.AttachedToVisualTree -= OnPartAttached;
            part.DetachedFromVisualTree -= OnPartDetached;
            Unfollow(part);
        }
    }

    private static void OnPartAttached(object? sender, VisualTreeAttachmentEventArgs e) => Follow((Control)sender!);
    private static void OnPartDetached(object? sender, VisualTreeAttachmentEventArgs e) => Unfollow((Control)sender!);

    private static void Follow(Control part)
    {
        var root = part.FindAncestorOfType<MessageRoot>();
        if (root == part.GetValue(FollowedRootProperty))
            return;

        Unfollow(part);
        if (root == null)
            return;

        part.SetValue(FollowedRootProperty, root);
        root._parts.Add(part);
        foreach (var name in RowClasses.Keys)
            root.CopyClass(part, name);
    }

    private static void Unfollow(Control part)
    {
        if (part.GetValue(FollowedRootProperty) is not { } root)
            return;

        root._parts.Remove(part);
        part.ClearValue(FollowedRootProperty);
    }

    private void OnClassesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_parts.Count == 0)
            return;

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var part in _parts)
                foreach (var name in RowClasses.Keys)
                    CopyClass(part, name);
            return;
        }

        CopyChanged(e.OldItems);
        CopyChanged(e.NewItems);
    }

    private void CopyChanged(IList? names)
    {
        if (names == null)
            return;

        foreach (string name in names)
        {
            if (!RowClasses.ContainsKey(name))
                continue;
            foreach (var part in _parts)
                CopyClass(part, name);
        }
    }

    // Asks the root itself rather than the change, so a class taken away and given back in one go stays
    private void CopyClass(Control part, string name) => part.Classes.Set(RowClasses[name], Classes.Contains(name));
}
