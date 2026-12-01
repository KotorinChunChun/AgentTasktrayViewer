using AgentTasktrayViewer.Core;

namespace AgentTasktrayViewer.Core.Tests;

[TestClass]
public sealed class ProductVersionTests
{
    [TestMethod]
    public void 数値3成分と4成分を切り詰めずに保持する()
    {
        foreach (string value in new[] { "0.0.1", "0.0.1.0", "0.0.1.1", "0.0.1.12", "1.2.3.65535" })
            Assert.AreEqual(value, ProductVersion.Normalize(value));
    }

    [TestMethod]
    public void 不正な版とMSIXの範囲外を拒否する()
    {
        foreach (string value in new[] { "0.1", "v0.0.1", "0.0.1-beta", "0.0.1.1.2", "01.2.3", "0.0.1.65536", "1.2.99999999999" })
        {
            bool rejected = false;
            try { ProductVersion.Normalize(value); } catch (ArgumentException) { rejected = true; }
            Assert.IsTrue(rejected, value);
        }
        Assert.AreEqual(ProductVersion.Current, ProductVersion.Normalize(ProductVersion.Current));
    }
}
