using System;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Application.Settings;
using Client.Application.Tasks;
using Client.Avalonia.Localization;
using Client.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using Shared.Protocol;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Main;

/// <summary>
/// The updater menu of the top bar: looks for a newer release, downloads it and restarts the
/// application into it.
/// </summary>
public sealed partial class UpdaterVM : ReactiveObject
{
    public UpdaterState State
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(StatusText));
            this.RaisePropertyChanged(nameof(HasUpdate));
            this.RaisePropertyChanged(nameof(IsAvailable));
            this.RaisePropertyChanged(nameof(IsReadyToRestart));
            this.RaisePropertyChanged(nameof(IsDownloading));
            this.RaisePropertyChanged(nameof(IsBusy));
            this.RaisePropertyChanged(nameof(CanSkip));
            this.RaisePropertyChanged(nameof(CanDownload));
            IsRestartConfirming = false;
        }
    }

    /// <summary>
    /// Percents of the release downloaded.
    /// </summary>
    public int Progress
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(StatusText));
        }
    }

    /// <summary>
    /// The newer release found, or null.
    /// </summary>
    public AppUpdate? Update
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(DownloadText));
            this.RaisePropertyChanged(nameof(StatusText));
            this.RaisePropertyChanged(nameof(IsBreaking));
            this.RaisePropertyChanged(nameof(BreakingText));
            this.RaisePropertyChanged(nameof(IsIncompatible));
            this.RaisePropertyChanged(nameof(IncompatibleText));
            this.RaisePropertyChanged(nameof(CanDownload));
            this.RaisePropertyChanged(nameof(HasUpdate));
        }
    }

    /// <summary>
    /// The release found is the one the user chose to skip: the button shows no mark for it, and it is
    /// still offered in the menu.
    /// </summary>
    public bool IsSkipped
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(StatusText));
            this.RaisePropertyChanged(nameof(DownloadText));
            this.RaisePropertyChanged(nameof(HasUpdate));
            this.RaisePropertyChanged(nameof(CanSkip));
        }
    }

    /// <summary>
    /// The release speaks another protocol than this copy: a newer one is refused by servers not updated yet, an
    /// older one, as when going back from the dev builds, by servers already updated.
    /// </summary>
    public bool IsBreaking => Update?.Protocol is { } protocol && protocol != ProtocolVersion.Current;

    public string BreakingText => Update?.Protocol is { } protocol && IsBreaking
        ? Strings.Format(protocol > ProtocolVersion.Current ? "main.updater.breaking" : "main.updater.breakingOlder",
            ("from", ProtocolVersion.Current), ("to", protocol))
        : "";

    /// <summary>
    /// The release knows fewer database migrations than this copy has applied, as a release after a dev build:
    /// it would refuse to open the database, so it is not offered to install.
    /// </summary>
    public bool IsIncompatible => Update?.Schema is { } schema && schema < _database.SchemaVersion;

    public string IncompatibleText => IsIncompatible
        ? Strings.Format("main.updater.incompatibleSchema", ("version", Update?.Version ?? ""))
        : "";

    public bool CanDownload => IsAvailable && !IsIncompatible;

    public bool CanSkip => IsAvailable && !IsSkipped;

    /// <summary>
    /// The first press of Restart for a breaking release only asks to press again.
    /// </summary>
    public bool IsRestartConfirming
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(RestartText));
        }
    }

    public string RestartText => Strings.Get(IsRestartConfirming
        ? "main.menu.updater.restartConfirm"
        : "main.menu.updater.restart");

    /// <summary>
    /// Whether this copy can update itself; a build run from the sources cannot.
    /// </summary>
    public bool IsSupported => Client.Core.ApplicationRuntime.SupportsUpdates && _updater.IsSupported;

    /// <summary>
    /// A newer release is there, downloaded or not: the menu button shows a mark.
    /// </summary>
    public bool HasUpdate => (State is UpdaterState.Available or UpdaterState.ReadyToRestart
        || (State == UpdaterState.Downloading && Update != null))
        && !((IsSkipped || IsIncompatible) && State == UpdaterState.Available);

    public bool IsAvailable => State == UpdaterState.Available;

    public bool IsReadyToRestart => State == UpdaterState.ReadyToRestart;

    public bool IsDownloading => State == UpdaterState.Downloading;

    public bool IsBusy => State == UpdaterState.Checking || IsDownloading;

    /// <summary>
    /// What the updater knows, the first line of its menu.
    /// </summary>
    public string StatusText => !IsSupported
        ? Strings.Get("main.updater.status.unsupported")
        : State switch
        {
            UpdaterState.Checking => Strings.Get("main.updater.status.checking"),
            UpdaterState.UpToDate => Strings.Format("main.updater.status.upToDate", ("version", CurrentVersion)),
            UpdaterState.Available => Strings.Format(IsSkipped ? "main.updater.status.skipped" : "main.updater.status.available",
                ("version", Update?.Version ?? "")),
            UpdaterState.Downloading => Strings.Format("main.updater.status.downloading", ("progress", Progress)),
            UpdaterState.ReadyToRestart => Strings.Format("main.updater.status.ready", ("version", Update?.Version ?? "")),
            UpdaterState.Failed => Strings.Get("main.updater.status.failed"),
            _ => Strings.Format("main.updater.status.current", ("version", CurrentVersion))
        };

    public string DownloadText => Update == null
        ? ""
        : Strings.Format(IsSkipped ? "main.updater.downloadAnyway" : "main.updater.download",
            ("version", Update.Version), ("size", SizeText.Format(Update.Size)));

    private string CurrentVersion => _updater.CurrentVersion ?? "";

    public ReactiveCommand<RxVoid, RxVoid> CheckCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> DownloadCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> RestartCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> SkipCommand { get; }

    private readonly IAppUpdater _updater;
    private readonly IBehaviorService _behaviorService;
    private readonly IDatabaseInitializer _database;
    private readonly INotificationService _notifications;
    private readonly ILogger<UpdaterVM> _logger;

    // The check and the download are shown in the task list of the status bar
    private readonly ITaskTracker? _tasks;

    public UpdaterVM(IAppUpdater updater, IBehaviorService behaviorService, IDatabaseInitializer database,
        INotificationService notifications, ILogger<UpdaterVM> logger, ITaskTracker? tasks = null)
    {
        _database = database;
        _tasks = tasks;
        _updater = updater;
        _behaviorService = behaviorService;
        _notifications = notifications;
        _logger = logger;

        var isIdle = this.WatchProperty(nameof(IsBusy), vm => vm.IsBusy).Select(busy => !busy && IsSupported);
        CheckCommand = ReactiveCommand.CreateFromTask(() => CheckAsync(isQuiet: false), isIdle);
        DownloadCommand = ReactiveCommand.CreateFromTask(DownloadAsync,
            this.WatchProperty(nameof(CanDownload), vm => vm.CanDownload));
        RestartCommand = ReactiveCommand.Create(Restart,
            this.WatchProperty(nameof(IsReadyToRestart), vm => vm.IsReadyToRestart));
        SkipCommand = ReactiveCommand.CreateFromTask(SkipAsync,
            this.WatchProperty(nameof(CanSkip), vm => vm.CanSkip));
    }

    /// <summary>
    /// Looks for a newer release once the application has started, unless the user turned it off.
    /// Tells only about a release found: a failure goes to the log alone.
    /// </summary>
    public async Task CheckOnStartupAsync()
    {
        if (!IsSupported)
            return;

        try
        {
            if (!(await _behaviorService.GetSettingsAsync()).IsUpdateCheckOnStartupEnabled)
                return;
        }
        catch (Exception exception)
        {
            LogCheckFailed(exception);
            return;
        }

        await CheckAsync(isQuiet: true);
    }

    private async Task CheckAsync(bool isQuiet)
    {
        if (!IsSupported)
            return;

        State = UpdaterState.Checking;
        IsSkipped = false;
        using var task = _tasks?.Begin(TrackedTaskKind.Loading, TrackedTaskStage.Checking,
            Strings.Get("tasks.update.check"));

        try
        {
            // Read every time: the channel may have been changed in the settings since the last check
            var channel = (await _behaviorService.GetSettingsAsync()).UpdateChannel;
            Update = await _updater.CheckAsync(channel);
            task?.Complete();
        }
        catch (Exception exception)
        {
            LogCheckFailed(exception);
            // The check at the start fails quietly: no red row stays for it
            if (!isQuiet)
                task?.Fail(Strings.Get("main.updater.checkFailed"));
            State = UpdaterState.Failed;
            if (!isQuiet)
                _notifications.Show(NotificationType.Error, Strings.Get("main.updater.checkFailed"));
            return;
        }

        if (Update == null)
        {
            State = UpdaterState.UpToDate;
            if (!isQuiet)
                _notifications.Show(NotificationType.Success, StatusText);
            return;
        }

        LogUpdateFound(Update.Version, _updater.CurrentVersion);
        IsSkipped = await IsSkippedAsync(Update);
        State = UpdaterState.Available;

        // A skipped release, and one that cannot open the database, are shown in the menu alone: the check at the
        // start says nothing of them
        if ((IsSkipped || IsIncompatible) && isQuiet)
            return;
        if (IsIncompatible)
            _notifications.Show(NotificationType.Warning, StatusText, IncompatibleText);
        else if (IsBreaking)
            _notifications.Show(NotificationType.Warning, StatusText, BreakingText);
        else
            _notifications.Show(NotificationType.Info, StatusText, Strings.Get("main.updater.availableHint"));
    }

    /// <summary>
    /// Whether the release is the one skipped; another release found forgets the skip, so a newer one is
    /// offered again.
    /// </summary>
    private async Task<bool> IsSkippedAsync(AppUpdate update)
    {
        try
        {
            var skipped = await _behaviorService.GetSkippedUpdateVersionAsync();
            if (skipped == null)
                return false;
            if (skipped == update.Version)
                return true;
            await _behaviorService.SetSkippedUpdateVersionAsync(null);
        }
        catch (Exception exception)
        {
            LogSkipFailed(exception);
        }
        return false;
    }

    private async Task SkipAsync()
    {
        if (Update is not { } update)
            return;

        try
        {
            await _behaviorService.SetSkippedUpdateVersionAsync(update.Version);
        }
        catch (Exception exception)
        {
            LogSkipFailed(exception);
            return;
        }
        IsSkipped = true;
    }

    private async Task DownloadAsync()
    {
        if (!IsSupported || Update is not { } update || IsIncompatible)
            return;

        Progress = 0;
        State = UpdaterState.Downloading;
        using var task = _tasks?.Begin(TrackedTaskKind.Download, TrackedTaskStage.Downloading,
            Strings.Format("tasks.update.download", ("version", update.Version)), totalBytes: update.Size);

        try
        {
            await _updater.DownloadAsync(update, percent =>
            {
                task?.Report(percent / 100.0);
                _ = UiThread.RunAsync(() =>
                {
                    // A report may come after the download has ended
                    if (State == UpdaterState.Downloading)
                        Progress = percent;
                });
            });
            task?.Complete();
        }
        catch (Exception exception)
        {
            LogDownloadFailed(exception, update.Version);
            task?.Fail(Strings.Get("main.updater.downloadFailed"));
            State = UpdaterState.Available;
            _notifications.Show(NotificationType.Error, Strings.Get("main.updater.downloadFailed"));
            return;
        }

        State = UpdaterState.ReadyToRestart;
        _notifications.Show(NotificationType.Success, StatusText, Strings.Get("main.updater.readyHint"));
    }

    private void Restart()
    {
        if (!IsSupported || Update is not { } update)
            return;

        // Servers that are not updated refuse a breaking release: it is applied on the second press
        if (IsBreaking && !IsRestartConfirming)
        {
            IsRestartConfirming = true;
            return;
        }

        try
        {
            _updater.ApplyAndRestart(update);
        }
        catch (Exception exception)
        {
            LogApplyFailed(exception, update.Version);
            _notifications.Show(NotificationType.Error, Strings.Get("main.updater.applyFailed"));
        }
    }
}
