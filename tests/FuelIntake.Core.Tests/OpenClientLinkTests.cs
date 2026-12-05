using FuelIntake.Core.Storage;

namespace FuelIntake.Core.Tests;

public class OpenClientLinkTests
{
    [Fact]
    public void Links_and_the_command_line_name_the_client()
    {
        var id = Guid.Parse("6f1d2c3b-0000-4000-8000-00000000abcd");
        Assert.Equal("nekca-fuel-intake://client/6f1d2c3b-0000-4000-8000-00000000abcd", OpenClientLink.For(id));
        Assert.Equal(id, OpenClientLink.Parse([OpenClientLink.For(id)]));
        Assert.Equal(id, OpenClientLink.Parse(["nekca-fuel-intake://client/6f1d2c3b-0000-4000-8000-00000000abcd/"]));
        Assert.Equal(id, OpenClientLink.Parse(["--client", id.ToString()]));
        Assert.Null(OpenClientLink.Parse([]));
        Assert.Null(OpenClientLink.Parse(["nekca-fuel-intake://client/not-a-guid"]));
        Assert.Null(OpenClientLink.Parse(["https://client/6f1d2c3b-0000-4000-8000-00000000abcd"]));
        Assert.Null(OpenClientLink.Parse(["--client"]));
    }
}
