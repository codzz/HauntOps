using HauntOps.Api.Auth;

namespace HauntOps.Tests;

/// <summary>Return paths after sign-in stay on HauntOps, whatever a crafted ?next= link contains.</summary>
public class ReturnPathTests
{
    [Theory]
    [InlineData("/incidents?status=Open", "/incidents?status=Open")]
    [InlineData("/projects/abc#members", "/projects/abc#members")]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("incidents", "/")]
    [InlineData("//evil.example/x", "/")]
    [InlineData("/\\evil.example/x", "/")]
    [InlineData("/\t/evil.example/x", "/")]
    [InlineData("/\n/evil.example/x", "/")]
    [InlineData("/\r\n/evil.example", "/")]
    [InlineData("/%09/evil.example", "/%09/evil.example")] // still encoded: a path on HauntOps, not a host
    [InlineData("https://evil.example/", "/")]
    [InlineData("/login?next=/x", "/")]
    [InlineData("/ok\u0000", "/")]
    [InlineData("/.//evil.example/x", "/")]
    [InlineData("/..//evil.example", "/")]
    [InlineData("/a/..//evil.example", "/")]
    public void Only_paths_on_this_site_are_kept(string? next, string expected) =>
        Assert.Equal(expected, OidcSignIn.SafePath(next));
}
