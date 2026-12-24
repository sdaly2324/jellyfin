using System;
using System.Diagnostics;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.MediaEncoding.Encoder;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Encoder;

public class MediaEncoderProcessPriorityTests
{
    // A probe or a cover extraction is a fraction of a second of work, and the library scan waits on each one.
    // Started at BelowNormal on a busy machine, each one took 20+ s (a cover extraction hit its 10 s timeout),
    // so they keep the server's own priority.
    [Theory]
    [InlineData(nameof(MediaProcessKind.Probe), ProcessPriorityClass.Normal)]
    [InlineData(nameof(MediaProcessKind.SingleImage), ProcessPriorityClass.Normal)]
    [InlineData(nameof(MediaProcessKind.LongRunning), ProcessPriorityClass.BelowNormal)]
    public void StartProcess_GivesEachKindOfJobItsPriority(string kindName, ProcessPriorityClass expected)
    {
        // The kind travels by name: the enum is internal, and a public test method cannot take it.
        var kind = Enum.Parse<MediaProcessKind>(kindName);
        using var process = CreateProcess();
        using var wrapper = new MediaEncoder.ProcessWrapper(process, CreateEncoder());
        var encoder = CreateEncoder();

        encoder.StartProcess(wrapper, kind);
        try
        {
            Assert.Equal(expected, process.PriorityClass);
        }
        finally
        {
            process.Kill(true);
            process.WaitForExit();
        }
    }

    private static MediaEncoder CreateEncoder()
        => new(
            Mock.Of<ILogger<MediaEncoder>>(),
            Mock.Of<IServerConfigurationManager>(),
            Mock.Of<IFileSystem>(),
            Mock.Of<IBlurayExaminer>(),
            Mock.Of<ILocalizationManager>(),
            new ConfigurationBuilder().Build(),
            Mock.Of<IServerConfigurationManager>());

    // Lives long enough (~5 s) for its priority to be read back; killed by the test.
    private static Process CreateProcess()
    {
        var startInfo = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c ping -n 6 127.0.0.1 > nul")
            : new ProcessStartInfo("/bin/sh", "-c \"sleep 5\"");

        startInfo.CreateNoWindow = true;
        startInfo.UseShellExecute = false;

        return new Process { StartInfo = startInfo, EnableRaisingEvents = true };
    }
}
