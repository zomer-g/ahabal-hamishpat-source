using Ahabal.Core;
using Xunit;

namespace Ahabal.Core.Tests;

public class SmokeTests
{
    [Fact]
    public void BaseUrl_uses_the_plural_interfaces_path()
    {
        // The 2018 spec documents a singular ".Interface.SI" path for MeetingSI, which 404s.
        // Every service lives under the plural form. See docs/API-NOTES.md.
        Assert.Contains("SoftwareCompaniesInterfaces.SI", AhabalInfo.BaseUrl);
    }
}
