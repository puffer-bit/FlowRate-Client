namespace Client.Application.Attenuation;

/// <summary>
/// The factor of one group for a player that lives on one thread: the changes of the controller, which come on
/// any thread and on every step of a ramp, reach the player through <c>post</c>, at most one waiting at a time.
/// </summary>
public sealed class AttenuationFollower : IDisposable
{
    private readonly IAttenuationController? _controller;
    private readonly AttenuationTarget _target;
    private readonly Action<Action> _post;
    private readonly Action _changed;
    private int _isPending;
    private volatile bool _isDisposed;

    /// <param name="controller">Null leaves the volume as it is: a build without attenuation.</param>
    /// <param name="post">Runs an action on the thread of the player.</param>
    /// <param name="changed">Called on the thread of the player once the factor changed; reads <see cref="Factor"/>.</param>
    public AttenuationFollower(IAttenuationController? controller, AttenuationTarget target, Action<Action> post,
        Action changed)
    {
        _controller = controller;
        _target = target;
        _post = post;
        _changed = changed;

        if (_controller != null)
            _controller.FactorChanged += OnFactorChanged;
    }

    public double Factor => _controller?.GetFactor(_target) ?? 1;

    private void OnFactorChanged(AttenuationTarget target, double factor)
    {
        if (target != _target || _isDisposed || Interlocked.Exchange(ref _isPending, 1) == 1)
            return;

        _post(() =>
        {
            Volatile.Write(ref _isPending, 0);
            if (!_isDisposed)
                _changed();
        });
    }

    public void Dispose()
    {
        _isDisposed = true;

        if (_controller != null)
            _controller.FactorChanged -= OnFactorChanged;
    }
}
