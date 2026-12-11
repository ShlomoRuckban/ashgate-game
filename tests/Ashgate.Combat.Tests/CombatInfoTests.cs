using Ashgate.Combat;

namespace Ashgate.Combat.Tests;

public class CombatInfoTests
{
    [Fact]
    public void Library_is_wired_up()
    {
        Assert.Equal("Ashgate.Combat", CombatInfo.LibraryName);
    }
}
