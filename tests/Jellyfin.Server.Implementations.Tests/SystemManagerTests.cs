using System;
using System.IO;
using Emby.Server.Implementations;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Updates;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests
{
    public class SystemManagerTests
    {
        private const string UpstreamVersion = "12.4.0";

        [Fact]
        public void GetSystemInfo_ForkBuild_ReturnsItsInformationalVersion()
        {
            var systemInfo = CreateSystemManager("12.4.0-sean.2").GetSystemInfo(new DefaultHttpContext().Request);

            Assert.Equal("12.4.0-sean.2", systemInfo.InformationalVersion);
        }

        [Fact]
        public void GetSystemInfo_ForkBuild_KeepsTheUpstreamVersionClientsCompare()
        {
            var systemInfo = CreateSystemManager("12.4.0-sean.2").GetSystemInfo(new DefaultHttpContext().Request);

            Assert.Equal(UpstreamVersion, systemInfo.Version);
        }

        [Fact]
        public void GetSystemInfo_StockBuild_HasNoInformationalVersion()
        {
            var systemInfo = CreateSystemManager(null).GetSystemInfo(new DefaultHttpContext().Request);

            Assert.Null(systemInfo.InformationalVersion);
            Assert.Equal(UpstreamVersion, systemInfo.Version);
        }

        private static SystemManager CreateSystemManager(string? informationalVersion)
        {
            var applicationHost = new Mock<IServerApplicationHost>();
            applicationHost.SetupGet(host => host.ApplicationVersionString).Returns(UpstreamVersion);
            applicationHost.SetupGet(host => host.ApplicationInformationalVersion).Returns(informationalVersion);

            var configurationManager = new Mock<IServerConfigurationManager>();
            configurationManager.Setup(manager => manager.GetConfiguration("encoding"))
                .Returns(new EncodingOptions { TranscodingTempPath = Path.GetTempPath() });
            configurationManager.SetupGet(manager => manager.CommonApplicationPaths).Returns(Mock.Of<IApplicationPaths>());
            configurationManager.SetupGet(manager => manager.CommonConfiguration).Returns(new BaseApplicationConfiguration());
            configurationManager.SetupGet(manager => manager.Configuration).Returns(new ServerConfiguration());

            var installationManager = new Mock<IInstallationManager>();
            installationManager.SetupGet(manager => manager.CompletedInstallations).Returns(Array.Empty<MediaBrowser.Model.Updates.InstallationInfo>());

            return new SystemManager(
                Mock.Of<IHostApplicationLifetime>(),
                applicationHost.Object,
                Mock.Of<IServerApplicationPaths>(),
                configurationManager.Object,
                Mock.Of<IStartupOptions>(),
                installationManager.Object,
                Mock.Of<ILibraryManager>());
        }
    }
}
