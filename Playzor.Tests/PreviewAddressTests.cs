using NUnit.Framework;
using Playzor.Blazor.Editor.Services;

namespace Playzor.Tests;

[TestFixture]
public class PreviewAddressTests
{
    [TestCase("/__main", null, true, "/__main?dark=true&_cb=42")]
    [TestCase("/__main?embed=1", "[]", false, "/__main?embed=1&packages=%5B%5D&light=true&_cb=42")]
    [TestCase("https://demo--preview.apps.example.com/", null, true, "https://demo--preview.apps.example.com/?dark=true&_cb=42")]
    [TestCase("https://x.test/app#top", null, false, "https://x.test/app?light=true&_cb=42#top")]
    [TestCase("https://x.test/#/route?tab=1", null, false, "https://x.test/?light=true&_cb=42#/route?tab=1")]
    public void Compose(string target, string packages, bool dark, string expected) =>
        Assert.That(PreviewAddress.Compose(target, packages, dark, 42), Is.EqualTo(expected));
}
