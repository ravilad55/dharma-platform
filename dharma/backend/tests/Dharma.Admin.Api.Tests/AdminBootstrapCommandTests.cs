using Dharma.Admin.Api.Operations;

namespace Dharma.Admin.Api.Tests;

public sealed class AdminBootstrapCommandTests
{
    [Fact]
    public void OtherArguments_DoNotSelectTheCommand()
    {
        Assert.Null(AdminBootstrapCommand.TryParse([]));
        Assert.Null(AdminBootstrapCommand.TryParse(["--urls", "http://localhost:5100"]));
    }

    [Fact]
    public void ParsesPhoneAndName()
    {
        var command = AdminBootstrapCommand.TryParse(["bootstrap-admin", "--phone", "+919876543210", "--name", "Ops"]);

        Assert.Equal(new AdminBootstrapCommand("+919876543210", "Ops"), command);
    }

    [Fact]
    public void UnknownArgument_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => AdminBootstrapCommand.TryParse(["bootstrap-admin", "--role", "ADMIN"]));
    }
}
