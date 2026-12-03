using ExcalidrawZ.Domain.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;
namespace ExcalidrawZ.Domain.Tests;
[TestClass]
public sealed class UnlockedContentSessionTests
{
    private sealed class Clock : TimeProvider
    {
        public long Timestamp;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Timestamp;
    }
    [TestMethod] public void AppActivityExtendsButBackgroundTimeExpires()
    {
        Clock time = new(); UnlockedContentSession session = new(time);
        Assert.IsFalse(session.ShouldRelock(true)); time.Timestamp = 599_000;
        Assert.IsFalse(session.ShouldRelock(true)); session.NoteActivity(); time.Timestamp = 1_198_999;
        Assert.IsFalse(session.ShouldRelock(true)); time.Timestamp = 1_199_000;
        Assert.IsTrue(session.ShouldRelock(true)); session.End(); Assert.IsFalse(session.ShouldRelock(false));
        Assert.IsFalse(session.ShouldRelock(true));
    }
}
