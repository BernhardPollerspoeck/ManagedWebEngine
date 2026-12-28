namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The checks of requestPictureInPicture() (Picture-in-Picture, "request Picture-in-Picture", #1508), in the standard's order,
/// shared by the bindings of both engines. The transient activation is the host's: it checks and consumes it as it enters.
/// </summary>
public static class PictureInPictureSteps
{
    /// <summary>The DOMException the request rejects with before the host is asked, or null when it may go on.</summary>
    /// <param name="supported">Whether the host shows Picture-in-Picture windows at all.</param>
    /// <param name="allowed">Whether the document is allowed to use the "picture-in-picture" feature (Permissions Policy).</param>
    /// <param name="readyState">The video's readyState (0 is HAVE_NOTHING).</param>
    /// <param name="hasVideo">Whether the video has a video track (a video size).</param>
    /// <param name="disabled">Whether the element has the disablePictureInPicture attribute.</param>
    public static (string Name, string Message)? Check(bool supported, bool allowed, int readyState, bool hasVideo, bool disabled) =>
        !supported ? ("NotSupportedError", "Picture-in-Picture is not available.")
        : !allowed ? ("SecurityError", "Access to the feature \"picture-in-picture\" is disallowed by permissions policy.")
        : readyState == 0 ? ("InvalidStateError", "Metadata for the video element are not loaded yet.")
        : !hasVideo ? ("InvalidStateError", "The video element has no video track.")
        : disabled ? ("InvalidStateError", "\"disablePictureInPicture\" attribute is present.")
        : null;
}
