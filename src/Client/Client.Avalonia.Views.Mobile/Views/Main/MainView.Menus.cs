using System;
using System.Linq;
using System.Reactive.Linq;
using Avalonia;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Client.Mobile.Views.Common;
using Client.Mobile.Views.Dialogs;
using Client.ViewModels.Sessions.Hybrid;
using Client.ViewModels.Sessions.List;
using Client.Views.Shared;
using Client.Views.Shared.Dialogs;

namespace Client.Mobile.Views.Main;

// The menus of the home screen and of the session list: the server, a chat, a voice session, a peer,
// a category, the status, moving a session. Their items are bound in the markup, so the handlers live
// in the view; each closes its menu before it acts.
public sealed partial class MainView
{
    // The menu of the server we are connected to, or the connect form while there is none
    private void OnServerTitleClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel == null)
            return;

        if (_viewModel.ServerTitle.IsReady)
            OpenServerMenu();
        else if (!_viewModel.IsConnected)
            _viewModel.ConnectCommand.Execute().Subscribe();
    }

    private void OnProfileClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { IsConnected: true, UserCard.UserId: { } userId })
            _viewModel.UserCard.ViewProfileCommand.Execute(userId).Subscribe();
    }

    // Opened where its item was, once the menu of the home screen is gone
    private void OnStatusMenuClick(object? sender, RoutedEventArgs e) => StatusMenu.IsOpen = true;

    private void OnSettingsClick(object? sender, RoutedEventArgs e) => _navigation.OpenSettings();

    private void OnNotificationsClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
            _navigation.OpenNotifications(_viewModel.Notifications);
    }

    private void OnChatActionClick(object? sender, RoutedEventArgs e) => TryCloseChatMenu();

    private void OpenServerMenu() => ServerMenu.IsOpen = true;

    /// <returns>False when there was no menu to close.</returns>
    private bool TryCloseServerMenu()
    {
        if (!ServerMenu.IsOpen)
            return false;

        ServerMenu.IsOpen = false;
        return true;
    }

    private void OpenChatMenu(ChatSessionVM chat)
    {
        ChatMenu.DataContext = chat;
        ChatMenu.IsOpen = true;
    }

    /// <returns>False when there was no menu to close.</returns>
    private bool TryCloseChatMenu()
    {
        if (!ChatMenu.IsOpen)
            return false;

        ChatMenu.IsOpen = false;
        return true;
    }

    private void OpenPeerMenu(PeerVM peer)
    {
        PeerMenu.DataContext = peer;
        PeerMenu.IsOpen = true;
    }

    /// <summary>The voice session of the list of sessions with the given id, or null.</summary>
    private HybridSessionVM? FindListSession(int sessionId) => _viewModel?.SessionsList.Sessions
        .OfType<HybridSessionVM>()
        .FirstOrDefault(session => session.Model.Id == sessionId);

    // Watching a screen opens it, so the menu goes out of its way
    private void OnPeerMenuClick(object? sender, RoutedEventArgs e) => TryClose(PeerMenu);

    private void OnPeerPokeClick(object? sender, RoutedEventArgs e)
    {
        if (PeerMenu.DataContext is not PeerVM { CanPoke: true } peer)
            return;
        TryClose(PeerMenu);
        PokeMenu.DataContext = peer;
        PokeMenu.IsOpen = true;
    }

    private void OnPokeSendClick(object? sender, RoutedEventArgs e) => TryClose(PokeMenu);

    // A poke without a message, at once
    private void OnPeerPokeNowClick(object? sender, RoutedEventArgs e)
    {
        if (PeerMenu.DataContext is not PeerVM { CanPoke: true } peer)
            return;
        TryClose(PeerMenu);
        peer.PokeMessage = string.Empty;
        peer.Poke();
    }

    private void OnPeerAfkClick(object? sender, RoutedEventArgs e)
    {
        if (PeerMenu.DataContext is not PeerVM { SelfSession: { } session })
            return;
        TryClose(PeerMenu);
        OpenAfkMenu(session);
    }

    // The reason to go away with, chosen from the presets or written
    private void OpenAfkMenu(HybridSessionStatusBarVM session)
    {
        AfkMenu.DataContext = session;
        AfkMenu.IsOpen = true;
    }

    private void OnAfkConfirmClick(object? sender, RoutedEventArgs e) => TryClose(AfkMenu);

    private void OnPeerSelfStatsClick(object? sender, RoutedEventArgs e)
    {
        TryClose(PeerMenu);
        _navigation.OpenHybridStats();
    }

    private void OnPeerStatsClick(object? sender, RoutedEventArgs e)
    {
        if (PeerMenu.DataContext is not PeerVM { ConnectionStats: { } stats })
            return;
        TryClose(PeerMenu);
        PeerStatsMenu.DataContext = stats;
        PeerStatsMenu.IsOpen = true;
    }

    private void OpenSessionMoveMenu(ISessionVM session)
    {
        SessionMoveMenu.DataContext = session;
        SessionMoveMenu.IsOpen = true;
    }

    private void OpenHybridMenu(HybridSessionVM session)
    {
        HybridSessionMenu.DataContext = session;
        HybridSessionMenu.IsOpen = true;
    }

    // The command of the item acts on the session
    private void OnHybridActionClick(object? sender, RoutedEventArgs e) => TryClose(HybridSessionMenu);

    private void OnHybridJoinClick(object? sender, RoutedEventArgs e)
    {
        TryClose(HybridSessionMenu);

        if (HybridSessionMenu.DataContext is HybridSessionVM session)
            session.Connect();
    }

    private void OnMoveHybridClick(object? sender, RoutedEventArgs e)
    {
        TryClose(HybridSessionMenu);

        if (HybridSessionMenu.DataContext is HybridSessionVM session)
            OpenSessionMoveMenu(session);
    }

    private void OpenCategoryMenu(SessionCategoryVM category)
    {
        CategoryMenu.DataContext = category;
        CategoryMenu.IsOpen = true;
    }

    /// <returns>False when there was no menu to close.</returns>
    private static bool TryClose(PopupMenu menu)
    {
        if (!menu.IsOpen)
            return false;

        menu.IsOpen = false;
        return true;
    }

    private void OnMoveChatClick(object? sender, RoutedEventArgs e)
    {
        TryCloseChatMenu();

        if (ChatMenu.DataContext is ChatSessionVM chat)
            OpenSessionMoveMenu(chat);
    }

    private void OnMoveSessionUpClick(object? sender, RoutedEventArgs e) => MoveSessionBy(-1);

    private void OnMoveSessionDownClick(object? sender, RoutedEventArgs e) => MoveSessionBy(1);

    // The menu stays open, so a session can be moved a few places in a row
    private void MoveSessionBy(int step)
    {
        if (SessionMoveMenu.DataContext is ISessionVM session && _viewModel != null)
            _ = _viewModel.SessionsList.MoveSessionBy(session, step);
    }

    private void OnMoveTargetClick(object? sender, RoutedEventArgs e)
    {
        TryClose(SessionMoveMenu);

        if (sender is StyledElement { DataContext: MoveTargetVM target } && SessionMoveMenu.DataContext is ISessionVM session)
            target.MoveHereCommand.Execute(session).Subscribe();
    }

    private void OnCategoryCreateSessionClick(object? sender, RoutedEventArgs e)
    {
        TryClose(CategoryMenu);

        if (CategoryMenu.DataContext is SessionCategoryVM category)
            category.CreateSessionCommand.Execute().Subscribe();
    }

    private void OnCategoryRenameClick(object? sender, RoutedEventArgs e)
    {
        TryClose(CategoryMenu);

        if (CategoryMenu.DataContext is SessionCategoryVM category)
            category.BeginRename();
    }

    // The menu of the category gives way to the choice of its color
    private void OnCategoryColorMenuClick(object? sender, RoutedEventArgs e)
    {
        var category = CategoryMenu.DataContext as SessionCategoryVM;
        TryClose(CategoryMenu);

        if (category == null)
            return;

        CategoryColorMenu.DataContext = category;
        CategoryColorMenu.IsOpen = true;
    }

    // The command of the item sets the color
    private void OnCategoryColorClick(object? sender, RoutedEventArgs e) => TryClose(CategoryColorMenu);

    private void OnCategoryUpClick(object? sender, RoutedEventArgs e) => MoveCategoryBy(-1);

    private void OnCategoryDownClick(object? sender, RoutedEventArgs e) => MoveCategoryBy(1);

    private void MoveCategoryBy(int step)
    {
        if (CategoryMenu.DataContext is SessionCategoryVM category && _viewModel != null)
            _ = _viewModel.SessionsList.MoveCategoryBy(category, step);
    }

    private void OnCategoryDeleteClick(object? sender, RoutedEventArgs e)
    {
        TryClose(CategoryMenu);

        if (CategoryMenu.DataContext is SessionCategoryVM category)
            category.DeleteCommand.Execute().Subscribe();
    }

    // The command of the item sets the status
    private void OnStatusClick(object? sender, RoutedEventArgs e) => TryClose(StatusMenu);

    private void OnCreateCategoryClick(object? sender, RoutedEventArgs e)
    {
        TryCloseServerMenu();
        _viewModel?.ServerTitle.CreateCategoryCommand.Execute().Subscribe();
    }

    // The menu of the chat gives way to the choice of how long it stays muted
    private void OnMuteChatClick(object? sender, RoutedEventArgs e)
    {
        var chat = ChatMenu.DataContext as ChatSessionVM;
        TryCloseChatMenu();

        if (chat == null)
            return;
        ChatMuteMenu.DataContext = chat;
        ChatMuteMenu.IsOpen = true;
    }

    // The command of the item mutes the chat
    private void OnChatMuteChoiceClick(object? sender, RoutedEventArgs e) => TryClose(ChatMuteMenu);

    private void OnToggleChatMuteClick(object? sender, RoutedEventArgs e)
    {
        TryCloseChatMenu();

        if (ChatMenu.DataContext is ChatSessionVM chat)
            chat.ToggleMuteCommand.Execute(chat.Model.Id).Subscribe();
    }

    // The QR code of a link that fills in the connect form on another device; its share button sends the link on
    private void OnShareServerLinkClick(object? sender, RoutedEventArgs e)
    {
        TryCloseServerMenu();

        if (_viewModel?.ServerTitle is { HasServerLink: true } title && DialogPresenter.Current is { } dialogs)
            _ = dialogs.ShowAsync<object?>(new ServerLinkDialog { DataContext = title }, this, null);
    }

    private void OnCopyAddressClick(object? sender, RoutedEventArgs e)
    {
        TryCloseServerMenu();

        if (_viewModel?.ServerTitle.Address is { } address && _topLevel?.Clipboard is { } clipboard)
            UiTask.Run(() => clipboard.SetTextAsync(address));
    }

    private void OnCreateSessionClick(object? sender, RoutedEventArgs e)
    {
        TryCloseServerMenu();
        _viewModel?.ServerTitle.CreateSessionCommand.Execute().Subscribe();
    }

    private void OnContactsClick(object? sender, RoutedEventArgs e)
    {
        TryCloseServerMenu();
        _viewModel?.ServerTitle.OpenContactsCommand.Execute().Subscribe();
    }

    private void OnReportsClick(object? sender, RoutedEventArgs e)
    {
        TryCloseServerMenu();
        _viewModel?.ServerTitle.OpenReportsCommand.Execute().Subscribe();
    }

    private void OnManageSecurityClick(object? sender, RoutedEventArgs e)
    {
        TryCloseServerMenu();
        _viewModel?.ServerTitle.ManageSecurityCommand.Execute().Subscribe();
    }

    private void OnDisconnectClick(object? sender, RoutedEventArgs e)
    {
        TryCloseServerMenu();
        _viewModel?.ServerTitle.DisconnectCommand.Execute().Subscribe();
    }

    /// <summary>Closes the menu that is open, if one is; Back does it before leaving the screen.</summary>
    /// <returns>False when no menu was open.</returns>
    private bool TryCloseAnyMenu() =>
        TryCloseServerMenu() || TryCloseChatMenu() || TryClose(HybridSessionMenu) || TryClose(SessionMoveMenu)
        || TryClose(CategoryMenu) || TryClose(CategoryColorMenu)
        || TryClose(StatusMenu) || TryClose(PeerMenu) || TryClose(PokeMenu) || TryClose(AfkMenu)
        || TryClose(PeerStatsMenu) || TryClose(AudioDevicesMenu) || TryClose(SharedMenu);
}
