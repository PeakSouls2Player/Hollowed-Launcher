using DSCollection.Core.Graphics;

namespace DSCollection.FrameGenHelper;

/// <summary>
/// dsc-framegen sync: one request from %LocalAppData%\DSCollection (FrameGenSync). dsc-framegen install: the elevated
/// one-time setup (FrameGenTask.Install). No window; the exit code says how it went.
/// </summary>
public static class Program
{
    public static int Main(string[] args) => args switch
    {
        ["sync"] => FrameGenSync.Run().Ok ? 0 : 1,
        ["install"] => FrameGenTask.Install(TextWriter.Null),
        _ => 2,
    };
}