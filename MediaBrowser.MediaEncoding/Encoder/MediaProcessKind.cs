namespace MediaBrowser.MediaEncoding.Encoder;

/// <summary>
/// What a media process does, which decides the priority <see cref="MediaEncoder.StartProcess"/> gives it.
/// </summary>
internal enum MediaProcessKind
{
    /// <summary>An ffprobe of one file: short, and a scan waits on it.</summary>
    Probe,

    /// <summary>One image (a cover or a frame): short, and a scan waits on it.</summary>
    SingleImage,

    /// <summary>A job that runs for minutes (trickplay tiles): lowered to BelowNormal.</summary>
    LongRunning
}
