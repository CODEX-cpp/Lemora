using Lemora.Service;
using Xunit;

namespace Tests.Service
{
    /// <summary>"Open shared folders": which host and which user name go to Windows</summary>
    public class SmbShareOpenerTests
    {
        [Theory]
        [InlineData("192.168.1.50", "192.168.1.50")]
        [InlineData("192.168.1.50:3390", "192.168.1.50")]
        [InlineData("https://nas.local:5001/webman", "nas.local")]
        [InlineData("http://10.0.0.7", "10.0.0.7")]
        [InlineData(@"\\srv01\dati", "srv01")]
        [InlineData("  srv01  ", "srv01")]
        [InlineData("[fe80::1]:445", "fe80::1")]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void HostFrom_SavedAddress(string? address, string? expected) => Assert.Equal(expected, SmbShareOpener.HostFrom(address));

        [Theory]
        [InlineData("admin", "ACME", @"ACME\admin")]
        [InlineData(@"OTHER\admin", "ACME", @"OTHER\admin")]
        [InlineData("admin@acme.local", "ACME", "admin@acme.local")]
        [InlineData("admin", "", "admin")]
        [InlineData("", "ACME", "")]
        public void UserWithDomain_DomainInUserWins(string user, string domain, string expected) => Assert.Equal(expected, SmbShareOpener.UserWithDomain(user, domain));
    }
}
