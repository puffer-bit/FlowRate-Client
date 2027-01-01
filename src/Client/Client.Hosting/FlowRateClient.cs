using Client.Application.Coordinator;
using Client.Core.Coordinator;
using Microsoft.Extensions.Logging;

namespace Client.Hosting;

/// <summary>
/// One account of a host on one server: logs in as the device saved for the profile, or with the login it is given
/// the first time, and stays online until <see cref="DisconnectAsync"/>. Everything else, chats and voice, goes
/// through <see cref="Session"/>. Made by <see cref="FlowRateClientFactory"/>.
/// </summary>
public sealed partial class FlowRateClient : IAsyncDisposable
{
    // The last one repeats for as long as the server stays away
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1)
    ];

    private readonly SavedDevices _devices;
    private readonly ILogger<FlowRateClient> _logger;
    private readonly CancellationTokenSource _lifetime = new();
    private int _isRestoring;
    private bool _isOnline;

    internal FlowRateClient(FlowRateServer server, ICoordinatorSession session, SavedDevices devices,
        ILogger<FlowRateClient> logger, IServiceProvider? services = null)
    {
        Services = services;
        Server = server;
        Session = session;
        _devices = devices;
        _logger = logger;

        Session.StateChanged += OnStateChanged;
        Session.DeviceEnded += OnDeviceEnded;
        Session.AccountDeleted += OnAccountDeleted;
    }

    public FlowRateServer Server { get; }

    /// <summary>The services of the host, for the packages that build on the client, such as hybrid sessions.</summary>
    internal IServiceProvider? Services { get; }

    /// <summary>The connection to the coordinator: users, chats, sessions and voice.</summary>
    public ICoordinatorSession Session { get; }

    public CoordinatorState State => Session.ConnectionStatus;

    /// <summary>
    /// The client stopped trying to connect, in a state only its owner can fix: the account was banned or its device
    /// ended, the certificate is refused by the policy, one side needs an update; or the server was turned off
    /// (<see cref="CoordinatorState.Disconnected"/>, after <see cref="ICoordinatorSession.ServerRestart"/>), and
    /// whether to wait for it is up to the host. Not raised after <see cref="DisconnectAsync"/> or
    /// <see cref="LogoutAsync"/>. Raised on any thread.
    /// </summary>
    public event Action<CoordinatorState>? Stopped;

    /// <summary>
    /// Connects and logs in: as the device saved for the profile, or with <paramref name="login"/> when there is
    /// none or it has ended. A login that adds a device, such as a login code of a bot, leaves it saved for the next
    /// start. A server that cannot be reached is tried again with growing pauses until it answers. Once connected,
    /// the client reconnects on its own.
    /// </summary>
    /// <param name="login">How to log in the first time: <see cref="LoginCodeLoginPlan"/> with a code from the control
    /// panel or the owner of a bot, <see cref="RecoveryLoginPlan"/>, <see cref="UsernameLoginPlan"/> with
    /// <see cref="ICoordinatorSession.LoginPrompt"/> set. Not needed while a saved device works.</param>
    /// <returns><see cref="CoordinatorState.Connected"/>, or the state the client stopped in.</returns>
    /// <exception cref="InvalidOperationException">There is no saved device and no login.</exception>
    public async Task<CoordinatorState> ConnectAsync(LoginPlan? login = null,
        CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var saved = await _devices.LoadAsync(Server.ProfileKey);

        if (saved == null && login == null)
            throw new InvalidOperationException(
                $"Nothing to log in with: no device is saved for {Server.ProfileKey}, give a login the first time");

        CoordinatorState state;
        if (saved != null)
        {
            state = await ConnectAsDeviceAsync(saved, linked.Token);
            if (state == CoordinatorState.DeviceEnded && login != null)
            {
                LogDeviceEnded(Server.ProfileKey);
                state = await ConnectUntilAnsweredAsync(login, null, linked.Token);
            }
        }
        else
            state = await ConnectUntilAnsweredAsync(login!, null, linked.Token);

        if (state != CoordinatorState.Connected)
        {
            Stop(state);
            return state;
        }

        await RememberDeviceAsync();
        var user = Session.GetCurrentUser();
        LogConnected(user.Username, Server.Host, Server.Port);
        _isOnline = true;
        return state;
    }

    /// <summary>
    /// Closes the connection and stops reconnecting, for good: connecting again takes a new client. The saved device
    /// stays for it.
    /// </summary>
    public async Task DisconnectAsync()
    {
        _isOnline = false;
        if (!_lifetime.IsCancellationRequested)
            await _lifetime.CancelAsync();
        await Session.Disconnect();
    }

    /// <summary>
    /// Removes the device from the account and forgets it: the next start needs a login again.
    /// </summary>
    public async Task<RequestResult> LogoutAsync()
    {
        _isOnline = false;
        await _lifetime.CancelAsync();
        var result = await Session.Logout();
        if (result.IsSuccess)
            await _devices.ForgetAsync(Server.ProfileKey);
        return result;
    }

    private Task<CoordinatorState> ConnectAsDeviceAsync(SavedDevice device, CancellationToken cancellationToken) =>
        ConnectUntilAnsweredAsync(new DeviceLoginPlan(device.DeviceId, device.KeyName),
            device.CoordinatorId is { Length: > 0 } coordinatorId ? coordinatorId : null, cancellationToken);

    /// <summary>
    /// Connects until the server answers: connected, or refused in a way trying again cannot change. A certificate
    /// the policy accepts is trusted once on the way.
    /// </summary>
    private async Task<CoordinatorState> ConnectUntilAnsweredAsync(LoginPlan login, string? coordinatorId,
        CancellationToken cancellationToken)
    {
        var hasTrusted = false;

        for (var attempt = 1;; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CoordinatorState state;

            try
            {
                // A connect under way is not waited out once the host stops: disposing the client closes it
                await Session.Connect(Server.Host, Server.Port, Server.Password, login, coordinatorId)
                    .WaitAsync(cancellationToken);
                state = Session.ConnectionStatus;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogAttemptFailed(exception, Server.Host, Server.Port);
                state = CoordinatorState.Failed;
            }

            if (state == CoordinatorState.CertificateNotTrusted && !hasTrusted
                && Session.UntrustedCertificate is { } certificate)
            {
                if (!Server.Certificate.Accepts(certificate))
                {
                    LogCertificateRefused(certificate.Certificate.Fingerprint, certificate.KnownFingerprint);
                    return state;
                }

                await Session.TrustCertificateAsync(certificate);
                LogCertificateTrusted(certificate.Certificate.Fingerprint);
                hasTrusted = true;
                attempt--;
                continue;
            }

            if (state == CoordinatorState.Connected || IsFinal(state))
                return state;

            var delay = RetryDelays[Math.Min(attempt - 1, RetryDelays.Length - 1)];
            LogRetrying(state, delay);
            await Task.Delay(delay, cancellationToken);
        }
    }

    /// <summary>The states trying again cannot change: only the owner of the host or of the server can.</summary>
    internal static bool IsFinal(CoordinatorState state) => state is CoordinatorState.AuthenticationNeeded
        or CoordinatorState.AuthenticationFailed or CoordinatorState.Denied or CoordinatorState.CertificateNotTrusted
        or CoordinatorState.CoordinatorMismatch or CoordinatorState.ClientOutdated or CoordinatorState.ServerOutdated
        or CoordinatorState.PasskeyRequired or CoordinatorState.DeviceEnded or CoordinatorState.LoginFactorsMissing
        or CoordinatorState.DeviceLinkDeclined or CoordinatorState.LoginRefused or CoordinatorState.Disconnected
        or CoordinatorState.Canceled;

    private async Task RememberDeviceAsync()
    {
        if (Session.IsTemporaryDevice)
            return;

        if (Session.GetCurrentUserCredentials() is { DeviceId: { } deviceId, DeviceKey: { } keyName } credentials)
            await _devices.SaveAsync(Server.ProfileKey,
                new SavedDevice(deviceId, keyName, credentials.Id, credentials.CoordinatorId));
    }

    /// <summary>
    /// The session reconnects on its own, but gives up on what a person must decide in the desktop client. A host
    /// has no person to ask: it decides by its policy, and waits out the limits of the server.
    /// </summary>
    private void OnStateChanged(CoordinatorState state)
    {
        // A restore running decides itself how it ends
        if (!_isOnline || Volatile.Read(ref _isRestoring) == 1 || state is CoordinatorState.Connected
                or CoordinatorState.Connecting or CoordinatorState.Reconnecting)
            return;

        if (state is CoordinatorState.OnlineLimitReached or CoordinatorState.UserLimitReached
            or CoordinatorState.CertificateNotTrusted)
        {
            if (Interlocked.Exchange(ref _isRestoring, 1) == 0)
                _ = RestoreAsync();
            return;
        }

        // Disconnected without DisconnectAsync: the server was turned off, or ended the device. The session does not
        // reconnect then; the host decides whether to wait for the server, with a new client, or to exit
        if (IsFinal(state) && state is not CoordinatorState.Canceled)
        {
            _isOnline = false;
            Stop(state);
        }
    }

    private async Task RestoreAsync()
    {
        try
        {
            if (await _devices.LoadAsync(Server.ProfileKey) is not { } device)
            {
                _isOnline = false;
                Stop(CoordinatorState.DeviceEnded);
                return;
            }

            var state = await ConnectAsDeviceAsync(device, _lifetime.Token);
            if (state != CoordinatorState.Connected)
            {
                _isOnline = false;
                Stop(state);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
        catch (Exception exception)
        {
            LogRestoreFailed(exception);
        }
        finally
        {
            Volatile.Write(ref _isRestoring, 0);
        }
    }

    // The device went with the account
    private void OnAccountDeleted() => OnDeviceEnded(null);

    private void OnDeviceEnded(Shared.Enums.Auth.DeviceEndReason? reason)
    {
        LogDeviceEndedByServer(reason?.ToString() ?? "unknown");
        _ = _devices.ForgetAsync(Server.ProfileKey);

        // Told as what it is, not as the disconnect that follows
        if (_isOnline)
        {
            _isOnline = false;
            Stop(CoordinatorState.DeviceEnded);
        }
    }

    private void Stop(CoordinatorState state)
    {
        LogStopped(state);
        Stopped?.Invoke(state);
    }

    public async ValueTask DisposeAsync()
    {
        Session.StateChanged -= OnStateChanged;
        Session.DeviceEnded -= OnDeviceEnded;
        Session.AccountDeleted -= OnAccountDeleted;
        await DisconnectAsync();
        Session.Dispose();
        _lifetime.Dispose();
    }

    [LoggerMessage(LogLevel.Information, "Connected to {Host}:{Port} as {Username}")]
    private partial void LogConnected(string username, string host, int port);

    [LoggerMessage(LogLevel.Warning, "Connecting to {Host}:{Port} failed")]
    private partial void LogAttemptFailed(Exception exception, string host, int port);

    [LoggerMessage(LogLevel.Information, "Not connected ({State}), trying again in {Delay}")]
    private partial void LogRetrying(CoordinatorState state, TimeSpan delay);

    [LoggerMessage(LogLevel.Information, "Trusted the certificate {Fingerprint} of the server")]
    private partial void LogCertificateTrusted(string fingerprint);

    [LoggerMessage(LogLevel.Error,
        "The certificate {Fingerprint} of the server is refused by the policy; trusted before: {KnownFingerprint}")]
    private partial void LogCertificateRefused(string fingerprint, string? knownFingerprint);

    [LoggerMessage(LogLevel.Warning, "The saved device of {Profile} has ended, logging in with the login given")]
    private partial void LogDeviceEnded(string profile);

    [LoggerMessage(LogLevel.Warning, "The server ended the device: {Reason}")]
    private partial void LogDeviceEndedByServer(string reason);

    [LoggerMessage(LogLevel.Error, "Restoring the connection failed")]
    private partial void LogRestoreFailed(Exception exception);

    [LoggerMessage(LogLevel.Error, "Stopped connecting: {State}")]
    private partial void LogStopped(CoordinatorState state);
}
