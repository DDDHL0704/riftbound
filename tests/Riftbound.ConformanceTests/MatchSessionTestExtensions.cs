using System.Reflection;
using Riftbound.Engine;
using Xunit;

namespace Riftbound.ConformanceTests;

internal static class MatchSessionTestExtensions
{
    // The session can normalize its input before it accepts the first command.
    internal static MatchState CommittedState(this MatchSession session) =>
        Assert.IsType<MatchState>(typeof(MatchSession).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session));
}
