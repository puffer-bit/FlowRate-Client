using Client.Core.Media;
using Shared.Models.Media;

namespace Client.Application.Sessions.Hybrid;

/// <summary>
/// Whose screens are watched in the hybrid sessions of this client, for every list that shows the
/// peers. A shared screen is not received until it is asked for, so the lists also ask through here:
/// the session that is joined answers the request. The cameras of the joined session are kept here
/// too: which are on and which are shown, since a camera is known only inside its session.
/// </summary>
public interface IScreenWatchService
{
    /// <summary>
    /// Raised with the session id, the user id and whether the screen of the user is watched now,
    /// only on a change. Raised on any thread.
    /// </summary>
    event Action<int, int, bool>? Changed;

    /// <summary>
    /// Raised with the session id, the user id and whether the screen of the user should be watched.
    /// Raised on the thread of the caller of <see cref="Request"/>.
    /// </summary>
    event Action<int, int, bool>? Requested;

    bool IsWatching(int sessionId, int userId);

    void Set(int sessionId, int userId, bool isWatching);

    /// <summary>
    /// Reports nothing watched and no camera on in the session, once its transport goes away.
    /// </summary>
    void Clear(int sessionId);

    /// <summary>
    /// Asks the joined session to start or stop watching. Without one nothing happens.
    /// </summary>
    void Request(int sessionId, int userId, bool isWatching);

    /// <summary>
    /// Raised with the session id and the user id when the camera of the user is turned on or off,
    /// or starts or stops being shown. Raised on any thread.
    /// </summary>
    event Action<int, int>? CameraChanged;

    /// <summary>
    /// Raised with the session id, the user id and whether the camera of the user should be shown.
    /// Raised on the thread of the caller of <see cref="RequestCamera"/>.
    /// </summary>
    event Action<int, int, bool>? CameraRequested;

    /// <summary>Whether the camera of the user is on in the session, and whether we show it.</summary>
    (bool IsOn, bool IsWatched) GetCamera(int sessionId, int userId);

    /// <summary>Records the camera of the user; an off camera is forgotten.</summary>
    void SetCamera(int sessionId, int userId, bool isOn, bool isWatched);

    /// <summary>
    /// Asks the joined session to show the camera of the user or to hide it. Without one nothing happens.
    /// </summary>
    void RequestCamera(int sessionId, int userId, bool isWatching);

    /// <summary>Raised with the session id and the user id when <see cref="GetBlock"/> changed. Raised on any thread.</summary>
    event Action<int, int>? BlockChanged;

    /// <summary>Why the screen or the camera of the user cannot be watched here, and the codec it is sent in.</summary>
    (VideoWatchBlock Block, VideoCodec Codec) GetBlock(int sessionId, int userId, MediaSourceType source);

    /// <summary>Records why the picture cannot be watched; None once it can or is gone.</summary>
    void SetBlock(int sessionId, int userId, MediaSourceType source, VideoWatchBlock block, VideoCodec codec);
}
