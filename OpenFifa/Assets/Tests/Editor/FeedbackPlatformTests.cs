using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor
{
    [TestFixture]
    [Category("Feedback")]
    public class FeedbackPlatformTests
    {
        [Test]
        public void Name_IPhonePlayerOnAnIPad_IsIPadOS()
        {
            Assert.AreEqual("iPadOS", FeedbackPlatform.Name("IPhonePlayer", "iPad14,1"));
        }

        [Test]
        public void Name_IPhonePlayerOnAPhone_IsIOS()
        {
            Assert.AreEqual("iOS", FeedbackPlatform.Name("IPhonePlayer", "iPhone15,2"));
            Assert.AreEqual("iOS", FeedbackPlatform.Name("IPhonePlayer", null));
        }

        [Test]
        public void Name_DesktopPlayers_MapToOsNames()
        {
            Assert.AreEqual("macOS", FeedbackPlatform.Name("OSXPlayer", "MacBookPro18,3"));
            Assert.AreEqual("Linux", FeedbackPlatform.Name("LinuxPlayer", "x86_64"));
            Assert.AreEqual("Windows", FeedbackPlatform.Name("WindowsPlayer", "PC"));
        }

        [Test]
        public void Name_Editor_WinsOverThePlatform()
        {
            Assert.AreEqual("Unity Editor", FeedbackPlatform.Name("OSXEditor", "Mac", isEditor: true));
        }

        [Test]
        public void Name_UnknownOrEmpty_PassesThroughOrNull()
        {
            Assert.AreEqual("PS5", FeedbackPlatform.Name(" PS5 ", "x"));
            Assert.IsNull(FeedbackPlatform.Name("", "x"));
            Assert.IsNull(FeedbackPlatform.Name(null, null));
        }
    }
}
