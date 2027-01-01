using System;
using System.Collections.Generic;
using System.Linq;
using Client.Application.Coordinator;
using Client.Core.Sessions;
using Client.ViewModels.Sessions.List;
using Shared.Enums;

namespace Client.ViewModels.Sessions.Forward;

/// <summary>Where a message can be forwarded or sent, by the sections of the window.</summary>
public sealed record ForwardTargets(
    IReadOnlyList<ForwardTargetVM> Chats,
    IReadOnlyList<ForwardTargetVM> Channels,
    IReadOnlyList<ForwardTargetVM> Contacts)
{
    public IEnumerable<ForwardTargetVM> All => Chats.Concat(Channels).Concat(Contacts);

    /// <summary>Leaves out the chats that would not take the message, and the contacts there is a chat with.</summary>
    public static ForwardTargets Find(ICoordinatorSession session, bool hasFiles,
        IReadOnlyList<ChatSessionVM> privateChats, IReadOnlyList<ChatSessionVM> channels)
    {
        var withPeers = privateChats.Where(chat => chat.IsDirect)
            .SelectMany(chat => ((ChatSessionModel)chat.Model).MemberIds).ToHashSet();
        var contacts = session.UserRelations
            .Where(relation => relation is { IsContact: true, IsBlocked: false } && !withPeers.Contains(relation.User.Id))
            .Select(relation => new ForwardTargetVM(relation.User))
            .OrderBy(contact => contact.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new ForwardTargets(Taking(privateChats), Taking(channels), contacts);

        List<ForwardTargetVM> Taking(IEnumerable<ChatSessionVM> chats) =>
            chats.Where(chat => Takes(session, hasFiles, chat)).Select(chat => new ForwardTargetVM(chat)).ToList();
    }

    private static bool Takes(ICoordinatorSession session, bool hasFiles, ChatSessionVM chat)
    {
        if (chat.Model is not ChatSessionModel { IsReadOnly: false, IsArchived: false } model
            || chat.IsLeaving || chat.IsPeerDeleted || chat.IsPeerBlocked)
            return false;

        var needed = Permission.ViewSessions | Permission.SendMessages;
        if (hasFiles)
        {
            if (!model.IsAttachmentsAllowed)
                return false;
            needed |= Permission.AttachFiles;
        }

        return session.Permissions.HasIn(model, needed);
    }
}
