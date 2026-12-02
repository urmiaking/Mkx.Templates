using Mkx.Templates.Shared.Routes;

namespace Mkx.Templates.Tests;

public sealed class SettingsRouteTests
{
    [Theory]
    [InlineData("/settings")]
    [InlineData("/logs?period=24")]
    [InlineData("audit-trail#details")]
    [InlineData("/users/")]
    [InlineData("USERS/ROLE-CLAIMS")]
    public void RecognizesSettingsDestinations(string path)
        => Assert.True(ClientRoutes.Settings.Contains(path));

    [Theory]
    [InlineData("/")]
    [InlineData("/user-accounts")]
    [InlineData("/users/unknown")]
    [InlineData("/sample-items")]
    public void DoesNotCaptureOtherRoutes(string path)
        => Assert.False(ClientRoutes.Settings.Contains(path));
}
