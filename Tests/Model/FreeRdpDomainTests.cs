using Lemora.Model.Protocol;
using Lemora.Model.ProtocolRunner;
using Xunit;

namespace Tests.Model
{
    /// <summary>
    /// FreeRDP with /d keeps "DOMAIN\user" whole as the user name and the server says "wrong password":
    /// the domain written in the user wins over the Domain field, like mstsc
    /// </summary>
    public class FreeRdpDomainTests
    {
        private static System.Collections.Generic.List<string> Args(string user, string domain) =>
            FreeRdpRunner.BuildArguments(new RDP { DisplayName = "pc", Address = "10.0.0.5", Port = "3389", UserName = user, Domain = domain, Password = "x" }, false, "");

        [Theory]
        [InlineData(@"domain\administrator")]
        [InlineData("administrator@domain.local")]
        public void DomainInUser_NoDomainParameter(string user)
        {
            var a = Args(user, "domain");
            Assert.Contains("/u:" + user, a);
            Assert.DoesNotContain(a, x => x.StartsWith("/d:"));
        }

        [Fact]
        public void AntivirusBlock_Recognized()
        {
            // what the home PC logged on 18/12: Defender quarantining the new FreeRDP
            var virus = new System.IO.IOException("Il file contiene un virus", unchecked((int)0x800700E1));
            Assert.True(FreeRdpRunner.IsAntivirusBlock(virus));
            Assert.True(FreeRdpRunner.IsAntivirusBlock(new System.AggregateException(new System.ComponentModel.Win32Exception(225))));
            var denied = new System.AggregateException(new System.ComponentModel.Win32Exception(5));
            Assert.True(FreeRdpRunner.IsAntivirusBlock(denied, startProcess: true));
            Assert.False(FreeRdpRunner.IsAntivirusBlock(denied));   // access denied while extracting: not necessarily the antivirus
            Assert.False(FreeRdpRunner.IsAntivirusBlock(new System.ComponentModel.Win32Exception(2), startProcess: true));
            Assert.False(FreeRdpRunner.IsAntivirusBlock(new System.IO.IOException("disco pieno", unchecked((int)0x80070070))));
        }

        [Fact]
        public void PlainUser_DomainField()
        {
            var a = Args("administrator", "domain");
            Assert.Contains("/u:administrator", a);
            Assert.Contains("/d:domain", a);
        }

        [Fact]
        public void KeyboardLayoutOfThisPc_IsSent()
        {
            // without it FreeRDP on Windows falls back to the US layout (LANG missing) and the server types other symbols
            var kbd = Assert.Single(Args("administrator", ""), x => x.StartsWith("/kbd:layout:0x"));
            Assert.Matches("^/kbd:layout:0x[0-9A-F]{8}$", kbd);
            Assert.NotEqual("/kbd:layout:0x00000000", kbd);
        }

        [Fact]
        public void ImageFormat_FromCodecsInTheLog()
        {
            string? F(params string[] c) => Lemora.View.Host.ProtocolHosts.IntegrateHost.FormatName(c);
            Assert.Null(F());
            Assert.Equal("H.264 (AVC444)", F("RDPGFX_CODECID_PLANAR", "RDPGFX_CODECID_AVC444v2"));
            Assert.Equal("H.264 (AVC420)", F("RDPGFX_CODECID_AVC420", "RDPGFX_CODECID_CLEARCODEC"));
            Assert.Equal("RemoteFX", F("RDPGFX_CODECID_CAPROGRESSIVE", "RDPGFX_CODECID_PLANAR"));
            Assert.Equal("bitmap", F("RDPGFX_CODECID_PLANAR"));
        }

        [Fact]
        public void HighPerformance_KeepsGraphicsPipelineWithH264()
        {
            // with /bpp FreeRDP no longer enables the graphics pipeline by itself: old bitmaps, choppy on slow lines
            var high = FreeRdpRunner.BuildArguments(new RDP { DisplayName = "pc", Address = "10.0.0.5", Port = "3389", DisplayPerformance = EDisplayPerformance.High }, false, "");
            Assert.Contains("/bpp:32", high);
            // every quality level asks for H.264 in thin-client mode (otherwise Windows sent RemoteFX)
            foreach (var level in new[] { EDisplayPerformance.Auto, EDisplayPerformance.Low, EDisplayPerformance.Middle, EDisplayPerformance.High })
            {
                var a = FreeRdpRunner.BuildArguments(new RDP { DisplayName = "pc", Address = "10.0.0.5", Port = "3389", DisplayPerformance = level }, false, "");
                // Low/Middle: AVC420 only (less color, less bandwidth); Auto/High: full color AVC444
                var lowColor = level is EDisplayPerformance.Low or EDisplayPerformance.Middle;
                Assert.Single(a, x => x.StartsWith("/gfx:"));
                Assert.Contains(lowColor ? "/gfx:AVC420,RFX,progressive,thin-client" : "/gfx:AVC444,AVC420,RFX,progressive,thin-client", a);
                // the low levels keep their fewer colors (8/16 bit) together with H.264
                if (level == EDisplayPerformance.Low) Assert.Contains("/bpp:8", a);
                if (level == EDisplayPerformance.Middle) Assert.Contains("/bpp:16", a);
            }
            var auto = FreeRdpRunner.BuildArguments(new RDP { DisplayName = "pc", Address = "10.0.0.5", Port = "3389", DisplayPerformance = EDisplayPerformance.Auto }, false, "");
            Assert.Contains("/network:auto", auto);
            Assert.DoesNotContain(auto, x => x.StartsWith("/bpp"));
        }
    }
}
