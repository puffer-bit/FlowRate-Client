using System;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Avalonia.Localization;
using Client.Core.Moderation;
using Client.Services;
using Client.ViewModels.Reports;
using Client.ViewModels.Sessions.Chat;
using Microsoft.Extensions.Logging;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Main;

// Reporting a message or a user, and the list of reports for those who manage them
public sealed partial class MainWindowVM
{
    private bool _isReporting;
    private ReportsVM? _reports;

    public Interaction<ReportVM, RxVoid> ShowReportWindow { get; } = new();
    public Interaction<ReportsVM, RxVoid> ShowReportsWindow { get; } = new();

    private async Task ReportAsync(ReportTarget target)
    {
        if (_coordinatorSession is not { } session || _isReporting)
            return;

        _isReporting = true;
        try
        {
            using var vm = new ReportVM(session, target);
            await ShowReportWindow.Handle(vm);
            if (!vm.IsSent)
                return;

            _notifications.Show(NotificationType.Success, Strings.Get(vm.BlockResult is { IsSuccess: true }
                ? "report.sent.blocked"
                : "report.sent"));
            // The report went all the same
            if (vm.BlockResult is { IsSuccess: false, IsRejected: false })
                _notifications.Show(NotificationType.Error, Strings.Get("people.block"), Strings.Get("people.error.failed"));
        }
        finally
        {
            _isReporting = false;
        }
    }

    private async Task OpenReports()
    {
        if (_coordinatorSession is not { CanManageReports: true } session || _reports != null)
            return;

        using var vm = new ReportsVM(session, userId => _users.ViewProfileCommand.Execute(userId).Subscribe(),
            (userId, name) => _users.BanUserCommand.Execute((userId, name)).Subscribe(),
            chatId => SessionsList.Channels.Any(channel => channel.Model.Id == chatId));
        _reports = vm;
        try
        {
            await ShowReportsWindow.Handle(vm);
        }
        finally
        {
            _reports = null;
        }

        if (vm.GoTo is { } message)
            await GoToMessageAsync(message);
    }

    private async Task GoToMessageAsync(ReportedMessage message)
    {
        if (SessionsList.Channels.FirstOrDefault(channel => channel.Model.Id == message.ChatId) is not { } channel)
            return;

        try
        {
            SessionsList.IsPrivateMode = false;
            await OpenSession(channel.Model);
            // The chat scrolls in its view, which is there once the new content is laid out
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (CurrentContent is ActiveChatSessionVM chat && chat.Id == message.ChatId)
                await chat.ShowMessageAsync(message.MessageId);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not go to a reported message");
        }
    }
}
