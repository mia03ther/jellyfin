using System.Collections.Generic;
using System.Net;
using Jellyfin.Networking.Manager;
using MediaBrowser.Common.Net;
using MediaBrowser.Model.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Networking.Tests
{
    public class NetworkManagerTests
    {
        /// <summary>
        /// Checks that the given IP address is in the specified network(s).
        /// </summary>
        /// <param name="network">Network address(es).</param>
        /// <param name="value">The IP to check.</param>
        [Theory]
        [InlineData("192.168.2.1/24", "192.168.2.123")]
        [InlineData("192.168.2.1/24, !192.168.2.122/32", "192.168.2.123")]
        [InlineData("fd23:184f:2029:0::/56", "fd23:184f:2029:0:3139:7386:67d7:d517")]
        [InlineData("fd23:184f:2029:0::/56, !fd23:184f:2029:0:3139:7386:67d7:d518/128", "fd23:184f:2029:0:3139:7386:67d7:d517")]
        public void InNetwork_True_Success(string network, string value)
        {
            var ip = IPAddress.Parse(value);
            var conf = new NetworkConfiguration()
            {
                EnableIPv6 = true,
                EnableIPv4 = true,
                LocalNetworkSubnets = network.Split(',')
            };

            var startupConf = new Mock<IConfiguration>();
            using var networkManager = new NetworkManager(NetworkParseTests.GetMockConfig(conf), startupConf.Object, new NullLogger<NetworkManager>());

            Assert.True(networkManager.IsInLocalNetwork(ip));
        }

        /// <summary>
        /// Checks that the given IP address is not in the network provided.
        /// </summary>
        /// <param name="network">Network address(es).</param>
        /// <param name="value">The IP to check.</param>
        [Theory]
        [InlineData("192.168.10.0/24", "192.168.11.1")]
        [InlineData("192.168.10.0/24, !192.168.10.60/32", "192.168.10.60")]
        [InlineData("192.168.10.0/24", "fd23:184f:2029:0:3139:7386:67d7:d517")]
        [InlineData("fd23:184f:2029:0::/56", "fd24:184f:2029:0:3139:7386:67d7:d517")]
        [InlineData("fd23:184f:2029:0::/56, !fd23:184f:2029:0:3139:7386:67d7:d500/120", "fd23:184f:2029:0:3139:7386:67d7:d517")]
        [InlineData("fd23:184f:2029:0::/56", "192.168.10.60")]
        [InlineData("2001:abcd:abcd:6b40::0/60", "192.168.10.60")]
        public void InNetwork_False_Success(string network, string value)
        {
            var ip = IPAddress.Parse(value);
            var conf = new NetworkConfiguration()
            {
                EnableIPv6 = true,
                EnableIPv4 = true,
                LocalNetworkSubnets = network.Split(',')
            };

            var startupConf = new Mock<IConfiguration>();
            using var networkManager = new NetworkManager(NetworkParseTests.GetMockConfig(conf), startupConf.Object, new NullLogger<NetworkManager>());

            Assert.False(networkManager.IsInLocalNetwork(ip));
        }

        /// <summary>
        /// Checks that a bind address matching no local interface falls back to all interfaces instead of an empty list.
        /// </summary>
        /// <param name="bindAddress">The configured bind address.</param>
        [Theory]
        [InlineData("0.0.0.0")]
        [InlineData("192.168.99.99")]
        public void FilterBindSettings_NoMatchingBindAddress_FallsBackToAllInterfaces(string bindAddress)
        {
            var interfaces = new List<IPData>
            {
                new(IPAddress.Parse("192.168.1.10"), new IPNetwork(IPAddress.Parse("192.168.1.10"), 24), "eth0"),
                new(IPAddress.Parse("10.0.0.5"), new IPNetwork(IPAddress.Parse("10.0.0.5"), 8), "eth1")
            };

            var config = new NetworkConfiguration
            {
                LocalNetworkAddresses = new[] { bindAddress },
                EnableIPv4 = true,
                EnableIPv6 = false
            };

            var result = NetworkManager.FilterBindSettings(NullLogger.Instance, config, interfaces, true, false);

            Assert.Equal(2, result.Count);
            Assert.Contains(result, i => i.Address.Equals(IPAddress.Parse("192.168.1.10")));
            Assert.Contains(result, i => i.Address.Equals(IPAddress.Parse("10.0.0.5")));
        }

        /// <summary>
        /// Checks that a bind address matching a local interface still filters the list.
        /// </summary>
        [Fact]
        public void FilterBindSettings_MatchingBindAddress_FiltersInterfaces()
        {
            var interfaces = new List<IPData>
            {
                new(IPAddress.Parse("192.168.1.10"), new IPNetwork(IPAddress.Parse("192.168.1.10"), 24), "eth0"),
                new(IPAddress.Parse("10.0.0.5"), new IPNetwork(IPAddress.Parse("10.0.0.5"), 8), "eth1")
            };

            var config = new NetworkConfiguration
            {
                LocalNetworkAddresses = new[] { "192.168.1.10" },
                EnableIPv4 = true,
                EnableIPv6 = false
            };

            var result = NetworkManager.FilterBindSettings(NullLogger.Instance, config, interfaces, true, false);

            Assert.Single(result);
            Assert.Equal(IPAddress.Parse("192.168.1.10"), result[0].Address);
        }

        /// <summary>
        /// Checks that binding to loopback still yields the loopback interface.
        /// </summary>
        [Fact]
        public void FilterBindSettings_LoopbackBindAddress_AddsLoopback()
        {
            var interfaces = new List<IPData>
            {
                new(IPAddress.Parse("192.168.1.10"), new IPNetwork(IPAddress.Parse("192.168.1.10"), 24), "eth0")
            };

            var config = new NetworkConfiguration
            {
                LocalNetworkAddresses = new[] { "127.0.0.1" },
                EnableIPv4 = true,
                EnableIPv6 = false
            };

            var result = NetworkManager.FilterBindSettings(NullLogger.Instance, config, interfaces, true, false);

            Assert.Single(result);
            Assert.Equal(IPAddress.Loopback, result[0].Address);
        }
    }
}
