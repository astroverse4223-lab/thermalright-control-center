using TCC.Profiles;

namespace TCC.Integration.Tests;

public class AutomationEvaluatorTests
{
    private sealed class FakeEnvironment : IAutomationEnvironment
    {
        public DateTime Now { get; set; } = new(2026, 12, 5, 12, 0, 0);
        public TimeSpan IdleTime { get; set; }
        public HashSet<string> Processes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int ProcessQueries { get; private set; }
        public IReadOnlySet<string> RunningProcessNames()
        {
            ProcessQueries++;
            return Processes;
        }
    }

    private static AutomationRule Process(string name, string profile = "p-game") =>
        new() { Trigger = AutomationTrigger.ProcessRunning, ProcessName = name, ProfileId = profile };

    private static AutomationRule Time(int startH, int startM, int endH, int endM, string profile = "p-night") =>
        new() { Trigger = AutomationTrigger.TimeOfDay, Start = new TimeOnly(startH, startM), End = new TimeOnly(endH, endM), ProfileId = profile };

    [Theory]
    [InlineData("game", true)]
    [InlineData("GAME", true)]
    [InlineData("game.exe", true)]
    [InlineData("Game.EXE", true)]
    [InlineData(@"C:\Games\Game\game.exe", true)]
    [InlineData("  game.exe  ", true)]
    [InlineData("gam", false)]
    [InlineData("game2", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void ProcessRule_MatchesByNormalizedName(string ruleName, bool matches)
    {
        var env = new FakeEnvironment();
        env.Processes.UnionWith(["explorer", "game"]);
        Assert.Equal(matches, AutomationEvaluator.Matches(Process(ruleName), env));
    }

    [Fact]
    public void ProcessRule_WithoutName_NeverMatches()
    {
        var env = new FakeEnvironment();
        env.Processes.Add("anything");
        Assert.False(AutomationEvaluator.Matches(new AutomationRule { Trigger = AutomationTrigger.ProcessRunning, ProcessName = null }, env));
    }

    [Theory]
    [InlineData(8, 59, false)]
    [InlineData(9, 0, true)]     // start inclusive
    [InlineData(12, 30, true)]
    [InlineData(16, 59, true)]
    [InlineData(17, 0, false)]   // end exclusive
    [InlineData(23, 0, false)]
    public void TimeRule_SameDayWindow(int h, int m, bool matches)
    {
        var env = new FakeEnvironment { Now = new DateTime(2026, 12, 5, h, m, 0) };
        Assert.Equal(matches, AutomationEvaluator.Matches(Time(9, 0, 17, 0), env));
    }

    [Theory]
    [InlineData(21, 59, false)]
    [InlineData(22, 0, true)]
    [InlineData(23, 59, true)]
    [InlineData(0, 0, true)]
    [InlineData(3, 30, true)]
    [InlineData(6, 59, true)]
    [InlineData(7, 0, false)]
    [InlineData(12, 0, false)]
    public void TimeRule_OvernightWindowWrapsMidnight(int h, int m, bool matches)
    {
        var env = new FakeEnvironment { Now = new DateTime(2026, 12, 5, h, m, 0) };
        Assert.Equal(matches, AutomationEvaluator.Matches(Time(22, 0, 7, 0), env));
    }

    [Fact(Skip = "Ambiguous: a window whose start equals its end (e.g. 00:00-00:00) currently never matches. It could " +
                 "equally mean 'all day'. Left for the maintainers to decide; behaviour not changed.")]
    public void TimeRule_StartEqualsEnd_MeansAllDay()
    {
        var env = new FakeEnvironment { Now = new DateTime(2026, 12, 5, 12, 0, 0) };
        Assert.True(AutomationEvaluator.Matches(Time(0, 0, 0, 0), env));
    }

    [Theory]
    [InlineData(10, 9.99, false)]
    [InlineData(10, 10, true)]
    [InlineData(10, 60, true)]
    [InlineData(0, 600, false)]    // 0 minutes disables the rule
    [InlineData(-5, 600, false)]
    public void IdleRule(int idleMinutes, double idleFor, bool matches)
    {
        var env = new FakeEnvironment { IdleTime = TimeSpan.FromMinutes(idleFor) };
        var rule = new AutomationRule { Trigger = AutomationTrigger.UserIdle, IdleMinutes = idleMinutes, Action = AutomationAction.LightsOff };
        Assert.Equal(matches, AutomationEvaluator.Matches(rule, env));
    }

    [Fact]
    public void Evaluate_FirstMatchingEnabledRuleWins()
    {
        var env = new FakeEnvironment { Now = new DateTime(2026, 12, 5, 23, 0, 0), IdleTime = TimeSpan.FromHours(1) };
        env.Processes.Add("game");
        var disabled = Process("game", "p-disabled");
        disabled.Enabled = false;
        var notRunning = Process("other", "p-other");
        var game = Process("game", "p-game");
        var night = Time(22, 0, 7, 0);
        var idle = new AutomationRule { Trigger = AutomationTrigger.UserIdle, IdleMinutes = 5, Action = AutomationAction.LightsOff };

        var d = AutomationEvaluator.Evaluate([disabled, notRunning, game, night, idle], env);
        Assert.Same(game, d.Rule);
        Assert.Equal("p-game", d.ProfileId);
        Assert.False(d.LightsOff);

        d = AutomationEvaluator.Evaluate([idle, game, night], env);
        Assert.Same(idle, d.Rule);
        Assert.True(d.LightsOff);
        Assert.Null(d.ProfileId);

        d = AutomationEvaluator.Evaluate([night, game], env);
        Assert.Equal("p-night", d.ProfileId);
    }

    [Fact]
    public void Evaluate_NoMatch_IsNone()
    {
        var env = new FakeEnvironment();
        Assert.Same(AutomationDecision.None, AutomationEvaluator.Evaluate([Process("game"), Time(22, 0, 7, 0)], env));
        Assert.Same(AutomationDecision.None, AutomationEvaluator.Evaluate([], env));
    }

    [Fact]
    public void Evaluate_IncompleteRuleWithoutProfile_IsSkipped_AndDoesNotShadowLaterRules()
    {
        // A rule saved before a profile was chosen cannot act; it must not block the rules after it.
        var env = new FakeEnvironment();
        env.Processes.Add("game");
        var noProfile = Process("game", profile: null!);
        var later = Time(0, 0, 23, 59);
        var d = AutomationEvaluator.Evaluate([noProfile, later], env);
        Assert.Same(later, d.Rule);
        Assert.Equal("p-night", d.ProfileId);

        Assert.Same(AutomationDecision.None, AutomationEvaluator.Evaluate([noProfile], env));
    }

    [Fact]
    public void Evaluate_QueriesProcessesAtMostOnce_AndOnlyWhenNeeded()
    {
        var env = new FakeEnvironment();
        AutomationEvaluator.Evaluate([Time(22, 0, 7, 0), new AutomationRule { Trigger = AutomationTrigger.UserIdle }], env);
        Assert.Equal(0, env.ProcessQueries);

        AutomationEvaluator.Evaluate([Process("a"), Process("b"), Process("c")], env);
        Assert.Equal(1, env.ProcessQueries);
    }

    [Theory]
    [InlineData("game.exe", "game")]
    [InlineData("GAME.EXE", "GAME")]
    [InlineData(@"C:\x\y\tool.exe", "tool")]
    [InlineData(" spaced name.exe ", "spaced name")]
    [InlineData("noext", "noext")]
    [InlineData("archive.exe.bak", "archive.exe.bak")]
    public void NormalizeProcessName(string input, string expected) => Assert.Equal(expected, AutomationEvaluator.NormalizeProcessName(input));
}
